using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RemoteProbe;

/// <summary>
/// Read-only probe for the Xiaomi BLE voice remote.
/// It never blocks or injects input; it only logs raw input reports that Windows already received.
/// </summary>
internal static class Program
{
    private const uint RIDI_DEVICENAME = 0x20000007;
    private const uint RIDI_DEVICEINFO = 0x2000000B;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint WM_INPUT = 0x00FF;
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIM_TYPEHID = 2;
    private static readonly IntPtr HwndMessage = new(-3);

    private const ushort TargetVendorId = 0x2717;
    private const ushort TargetProductId = 0x32B8;
    private const string TargetBluetoothAddress = "A842A7A0B0A0";

    private sealed class DeviceInfo
    {
        public IntPtr Handle;
        public uint Type;
        public string Name = "";
        public int VendorId = -1;
        public int ProductId = -1;
        public int VersionNumber = -1;
        public int UsagePage = -1;
        public int Usage = -1;
        public bool IsTarget;
    }

    private static readonly List<DeviceInfo> Devices = new();
    private static readonly Dictionary<IntPtr, DeviceInfo> DeviceByHandle = new();
    private static readonly List<DeviceInfo> TargetDevices = new();
    private static bool _logAll;
    private static StreamWriter? _fileWriter;
    private static WndProcDelegate? _wndProc;
    private static DateTime _startedAt;

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        bool listOnly = false;
        string? outputPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--list":
                    listOnly = true;
                    break;
                case "--all":
                    _logAll = true;
                    break;
                case "--out":
                    if (i + 1 < args.Length) outputPath = args[++i];
                    break;
                case "-h":
                case "--help":
                    PrintHelp();
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    PrintHelp();
                    return 2;
            }
        }

        EnumerateDevices();
        PrintDevices();
        if (listOnly) return 0;

        if (outputPath is null)
        {
            string logDir = Path.Combine(Environment.CurrentDirectory, "logs");
            Directory.CreateDirectory(logDir);
            outputPath = Path.Combine(logDir, $"probe-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl");
        }
        else
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        _fileWriter = new StreamWriter(outputPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        _startedAt = DateTime.Now;

        Console.WriteLine();
        Console.WriteLine($"Log file : {Path.GetFullPath(outputPath)}");
        Console.WriteLine($"Start    : {_startedAt:yyyy-MM-dd HH:mm:ss.fff}");
        Console.WriteLine("Mode     : read-only (no interception, no injection)");
        Console.WriteLine("Press Ctrl+C to stop.");

        if (!CreateProbeWindow(out IntPtr hwnd))
        {
            Console.Error.WriteLine("Failed to create probe window.");
            return 1;
        }

        if (!RegisterUsages(hwnd))
        {
            Console.Error.WriteLine("Failed to register raw input devices.");
            return 1;
        }

        Console.WriteLine("Listening for remote input...");
        Console.Out.Flush();

        try
        {
            while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            _fileWriter?.Flush();
            _fileWriter?.Dispose();
        }
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Usage: RemoteProbe [--list] [--all] [--out <file.jsonl>]");
        Console.WriteLine("  --list  list raw input devices and exit");
        Console.WriteLine("  --all   log events from every raw input device, not only the remote");
        Console.WriteLine("  --out   JSONL log file path (default: ./logs/probe-<timestamp>.jsonl)");
    }

    private static void EnumerateDevices()
    {
        Devices.Clear();
        DeviceByHandle.Clear();
        TargetDevices.Clear();

        uint count = 0;
        uint itemSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
        if (GetRawInputDeviceList(IntPtr.Zero, ref count, itemSize) != 0 && count == 0)
        {
            Console.Error.WriteLine("GetRawInputDeviceList (size query) failed.");
            return;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)(itemSize * count));
        try
        {
            uint result = GetRawInputDeviceList(buffer, ref count, itemSize);
            if (result == unchecked((uint)-1))
            {
                Console.Error.WriteLine($"GetRawInputDeviceList failed: {Marshal.GetLastWin32Error()}");
                return;
            }

            for (uint i = 0; i < result; i++)
            {
                var raw = Marshal.PtrToStructure<RAWINPUTDEVICELIST>(buffer + (int)(i * itemSize));
                var dev = new DeviceInfo
                {
                    Handle = raw.hDevice,
                    Type = raw.dwType,
                    Name = GetDeviceName(raw.hDevice)
                };

                if (raw.dwType == RIM_TYPEHID)
                {
                    ReadHidInfo(raw.hDevice, dev);
                }

                dev.IsTarget = IsTarget(dev);
                Devices.Add(dev);
                if (!DeviceByHandle.ContainsKey(dev.Handle)) DeviceByHandle.Add(dev.Handle, dev);
                if (dev.IsTarget) TargetDevices.Add(dev);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string GetDeviceName(IntPtr handle)
    {
        uint chars = 0;
        GetRawInputDeviceInfoW(handle, RIDI_DEVICENAME, IntPtr.Zero, ref chars);
        if (chars == 0) return "";

        IntPtr buffer = Marshal.AllocHGlobal((int)chars * sizeof(char));
        try
        {
            uint result = GetRawInputDeviceInfoW(handle, RIDI_DEVICENAME, buffer, ref chars);
            if (result == 0 || result == unchecked((uint)-1)) return "";
            return Marshal.PtrToStringUni(buffer) ?? "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void ReadHidInfo(IntPtr handle, DeviceInfo dev)
    {
        IntPtr buffer = Marshal.AllocHGlobal(64);
        try
        {
            for (int i = 0; i < 64; i++) Marshal.WriteByte(buffer, i, 0);
            Marshal.WriteInt32(buffer, 0, 64);
            uint size = 64;
            uint result = GetRawInputDeviceInfoW(handle, RIDI_DEVICEINFO, buffer, ref size);
            if (result == unchecked((uint)-1) || result == 0) return;

            dev.VendorId = Marshal.ReadInt32(buffer, 8);
            dev.ProductId = Marshal.ReadInt32(buffer, 12);
            dev.VersionNumber = Marshal.ReadInt32(buffer, 16);
            dev.UsagePage = (ushort)Marshal.ReadInt16(buffer, 20);
            dev.Usage = (ushort)Marshal.ReadInt16(buffer, 22);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool IsTarget(DeviceInfo dev)
    {
        if (dev.Type == RIM_TYPEHID && dev.VendorId == TargetVendorId && dev.ProductId == TargetProductId)
            return true;

        string name = dev.Name;
        if (name.Contains("012717_PID&32B8", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("VID_2717&PID_32B8", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains(TargetBluetoothAddress, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void PrintDevices()
    {
        Console.WriteLine("Raw input devices:");
        foreach (var d in Devices)
        {
            string type = d.Type switch
            {
                RIM_TYPEMOUSE => "mouse",
                RIM_TYPEKEYBOARD => "keyboard",
                RIM_TYPEHID => "hid",
                _ => $"type{d.Type}"
            };
            string extra = d.Type == RIM_TYPEHID
                ? $" vid=0x{d.VendorId:X4} pid=0x{d.ProductId:X4} usage=0x{d.UsagePage:X4}/0x{d.Usage:X2}"
                : "";
            Console.WriteLine($"  [{(d.IsTarget ? "TARGET" : "      ")}] {type,-8} h=0x{d.Handle.ToInt64():X}{extra}");
            Console.WriteLine($"           {d.Name}");
        }
        Console.WriteLine($"Target devices: {TargetDevices.Count}");
    }

    private static bool RegisterUsages(IntPtr hwnd)
    {
        var usages = new HashSet<(ushort page, ushort usage)>
        {
            (0x01, 0x06), // Generic Desktop / Keyboard
            (0x0C, 0x01), // Consumer / Consumer Control
        };

        foreach (var d in TargetDevices)
        {
            if (d.Type == RIM_TYPEHID && d.UsagePage > 0 && d.Usage > 0)
                usages.Add(((ushort)d.UsagePage, (ushort)d.Usage));
        }

        bool allOk = true;
        foreach (var (page, usage) in usages)
        {
            var rid = new RAWINPUTDEVICE[]
            {
                new()
                {
                    usUsagePage = page,
                    usUsage = usage,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = hwnd
                }
            };
            bool ok = RegisterRawInputDevices(rid, (uint)rid.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            int err = ok ? 0 : Marshal.GetLastWin32Error();
            Console.WriteLine($"  RegisterRawInputDevices usage 0x{page:X4}/0x{usage:X2}: {(ok ? "ok" : $"FAILED ({err})")}");
            if (!ok) allOk = false;
        }
        return allOk;
    }

    private static bool CreateProbeWindow(out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        IntPtr hInstance = GetModuleHandleW(null);
        string className = "XiaomiRemoteProbeWindow";
        _wndProc = WndProc;

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            cbClsExtra = 0,
            cbWndExtra = 0,
            hInstance = hInstance,
            hIcon = IntPtr.Zero,
            hCursor = IntPtr.Zero,
            hbrBackground = IntPtr.Zero,
            lpszMenuName = null,
            lpszClassName = className,
            hIconSm = IntPtr.Zero
        };

        ushort atom = RegisterClassExW(ref wc);
        if (atom == 0)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
            {
                Console.Error.WriteLine($"RegisterClassEx failed: {err}");
                return false;
            }
        }

        hwnd = CreateWindowExW(
            0, className, "XiaomiRemoteProbe", 0,
            0, 0, 0, 0, HwndMessage, IntPtr.Zero, hInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
        {
            Console.Error.WriteLine($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");
            return false;
        }
        return true;
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_INPUT)
        {
            try
            {
                HandleRawInput(lParam);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"HandleRawInput error: {ex}");
            }
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static void HandleRawInput(IntPtr hRawInput)
    {
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        uint size = 0;
        uint first = GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (first != 0 || size == 0) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            uint got = GetRawInputData(hRawInput, RID_INPUT, buffer, ref size, headerSize);
            if (got == unchecked((uint)-1) || got == 0) return;

            uint type = (uint)Marshal.ReadInt32(buffer, 0);
            IntPtr hDevice = Marshal.ReadIntPtr(buffer, 8);
            int dataOffset = (int)headerSize;

            DeviceByHandle.TryGetValue(hDevice, out var dev);
            string name = dev?.Name ?? "";
            if (name.Length == 0)
            {
                name = GetDeviceName(hDevice);
                if (name.Length > 0)
                {
                    dev ??= new DeviceInfo { Handle = hDevice, Type = type, Name = name, IsTarget = IsTargetName(name) };
                    DeviceByHandle[hDevice] = dev;
                }
            }

            bool isTarget = (dev?.IsTarget ?? false) || IsTargetName(name) || TargetDevices.Any(t => t.Handle == hDevice);
            if (!_logAll && !isTarget) return;

            DateTime now = DateTime.Now;
            string time = now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string deviceLabel = isTarget ? "TARGET" : (dev is null ? "unknown" : $"type{type}");

            if (type == RIM_TYPEKEYBOARD)
            {
                ushort makeCode = (ushort)Marshal.ReadInt16(buffer, dataOffset);
                ushort flags = (ushort)Marshal.ReadInt16(buffer, dataOffset + 2);
                ushort vkey = (ushort)Marshal.ReadInt16(buffer, dataOffset + 6);
                uint message = (uint)Marshal.ReadInt32(buffer, dataOffset + 8);
                bool up = (flags & 0x01) != 0;
                string line = $"[{now:HH:mm:ss.fff}] KEYBOARD {(up ? "UP  " : "DOWN")} vkey=0x{vkey:X2} make=0x{makeCode:X2} flags=0x{flags:X2} msg=0x{message:X4}";
                Console.WriteLine($"{line} {deviceLabel}");
                WriteJson(w =>
                {
                    w.WriteStartObject();
                    w.WriteString("time", time);
                    w.WriteString("kind", "keyboard");
                    w.WriteBoolean("target", isTarget);
                    w.WriteString("device", name);
                    w.WriteString("direction", up ? "up" : "down");
                    w.WriteNumber("vkey", vkey);
                    w.WriteNumber("makeCode", makeCode);
                    w.WriteNumber("flags", flags);
                    w.WriteNumber("message", message);
                    w.WriteEndObject();
                });
            }
            else if (type == RIM_TYPEHID)
            {
                int sizeHid = Marshal.ReadInt32(buffer, dataOffset);
                int count = Marshal.ReadInt32(buffer, dataOffset + 4);
                int bytes = sizeHid * Math.Max(1, count);
                var data = new byte[bytes];
                if (bytes > 0)
                    Marshal.Copy(buffer + dataOffset + 8, data, 0, bytes);
                string hex = Convert.ToHexString(data);
                string pretty = string.Join(' ', data.Select(b => b.ToString("X2")));

                string line = $"[{now:HH:mm:ss.fff}] HID report sz={sizeHid} cnt={count} hex={pretty}";
                Console.WriteLine($"{line} {deviceLabel}");
                WriteJson(w =>
                {
                    w.WriteStartObject();
                    w.WriteString("time", time);
                    w.WriteString("kind", "hid");
                    w.WriteBoolean("target", isTarget);
                    w.WriteString("device", name);
                    w.WriteNumber("sizeHid", sizeHid);
                    w.WriteNumber("count", count);
                    w.WriteString("hex", hex);
                    w.WriteNumber("usagePage", dev?.UsagePage ?? -1);
                    w.WriteNumber("usage", dev?.Usage ?? -1);
                    w.WriteEndObject();
                });
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool IsTargetName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.Contains("012717_PID&32B8", StringComparison.OrdinalIgnoreCase)
            || name.Contains("VID_2717&PID_32B8", StringComparison.OrdinalIgnoreCase)
            || name.Contains(TargetBluetoothAddress, StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteJson(Action<Utf8JsonWriter> writeFields)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writeFields(writer);
        }
        string json = Encoding.UTF8.GetString(stream.ToArray());
        lock (Devices)
        {
            _fileWriter?.WriteLine(json);
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(IntPtr pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfoW(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}

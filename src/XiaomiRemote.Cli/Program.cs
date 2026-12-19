using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using XiaomiRemote.Core.Config;
using XiaomiRemote.Core.Etw;
using XiaomiRemote.Core.Input;
using XiaomiRemote.Core.Interop;
using XiaomiRemote.Core.Runtime;

namespace XiaomiRemote.Cli;

internal static class Program
{
    private const string MutexName = "XiaomiRemote.Run.SingleInstance";
    private const string StopEventName = "XiaomiRemote.Run.Stop";
    private const string ReloadEventName = "XiaomiRemote.Run.ReloadConfig";

    private const uint CtrlCloseEvent = 2;
    private const uint CtrlLogoffEvent = 5;
    private const uint CtrlShutdownEvent = 6;

    private delegate bool ConsoleCtrlDelegate(uint ctrlType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handler, bool add);

    private const int ExitOk = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;
    private const int ExitConfig = 3;
    private const int ExitNotAdmin = 4;

    private sealed class CliOptions
    {
        public string? Command { get; set; }
        public string? ConfigPath { get; set; }
        public string? LogFile { get; set; }
        public string? InstanceFilter { get; set; }
        public bool NoRebind { get; set; }
        public bool DryRun { get; set; }
        public bool NoRestore { get; set; }
        public int WaitDeviceSeconds { get; set; }
        public bool Verbose { get; set; }
        public bool Force { get; set; }
        public bool Help { get; set; }
    }

    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch
        {
            // 某些重定向环境下设置编码可能失败，忽略。
        }

        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"未处理的错误: {ex.Message}");
            return ExitError;
        }
    }

    private static int Run(string[] args)
    {
        if (!TryParseArgs(args, out var opt, out var parseError))
        {
            Console.Error.WriteLine($"参数错误: {parseError}");
            Console.Error.WriteLine("使用 `xiaomi-remote help` 查看用法。");
            return ExitUsage;
        }

        if (opt.Help || opt.Command == "help")
        {
            PrintHelp();
            return ExitOk;
        }

        if (opt.Command is null)
        {
            PrintHelp();
            return ExitUsage;
        }

        return opt.Command switch
        {
            "run" => RunCommand(opt),
            "status" => StatusCommand(opt),
            "devices" => DevicesCommand(opt),
            "rebind" => RebindCommand(opt, generic: true),
            "restore" => RebindCommand(opt, generic: false),
            "stop" => StopCommand(opt),
            "reload" => ReloadCommand(opt),
            "validate-config" => ValidateConfigCommand(opt),
            "init-config" => InitConfigCommand(opt),
            _ => UnknownCommand(opt.Command),
        };
    }

    private static bool TryParseArgs(string[] args, out CliOptions options, out string? error)
    {
        options = new CliOptions();
        error = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h":
                case "--help":
                case "-?":
                    options.Help = true;
                    break;
                case "--no-rebind":
                    options.NoRebind = true;
                    break;
                case "--dry-run":
                    options.DryRun = true;
                    break;
                case "--no-restore":
                    options.NoRestore = true;
                    break;
                case "--verbose":
                    options.Verbose = true;
                    break;
                case "--force":
                    options.Force = true;
                    break;
                case "--config":
                    if (i + 1 >= args.Length)
                    {
                        error = "--config 需要一个路径参数。";
                        return false;
                    }
                    options.ConfigPath = args[++i];
                    break;
                case "--wait-device":
                    if (i + 1 >= args.Length)
                    {
                        error = "--wait-device 需要秒数参数（-1 表示无限等待）。";
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var waitSeconds) || waitSeconds < -1 || waitSeconds > 86400)
                    {
                        error = "--wait-device 需要 -1（无限等待）或 0..86400 之间的秒数。";
                        return false;
                    }
                    options.WaitDeviceSeconds = waitSeconds;
                    break;
                case "--log-file":
                    if (i + 1 >= args.Length)
                    {
                        error = "--log-file 需要一个路径参数。";
                        return false;
                    }
                    options.LogFile = args[++i];
                    break;
                case "--instance":
                    if (i + 1 >= args.Length)
                    {
                        error = "--instance 需要一个子串参数。";
                        return false;
                    }
                    options.InstanceFilter = args[++i];
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                    {
                        error = $"未知选项: {arg}";
                        return false;
                    }
                    if (options.Command is not null)
                    {
                        error = $"多余的参数: {arg}";
                        return false;
                    }
                    options.Command = arg.ToLowerInvariant();
                    break;
            }
        }

        return true;
    }

    // ---------------- 配置加载 ----------------

    private static bool TryLoadRaw(CliOptions opt, out AppConfig? raw, out string? path, out string? error)
    {
        raw = null;
        error = null;
        try
        {
            path = ConfigLoader.FindConfigPath(opt.ConfigPath);
            if (path is null)
            {
                raw = AppConfig.CreateDefault();
                return true;
            }
            raw = ConfigLoader.Load(path);
            return true;
        }
        catch (Exception ex)
        {
            path = opt.ConfigPath;
            error = $"读取配置失败: {ex.Message}";
            return false;
        }
    }

    private static bool TryLoadCompiled(CliOptions opt, out CompiledConfig? compiled, out string? path, out List<string> errors)
    {
        compiled = null;
        errors = new List<string>();
        if (!TryLoadRaw(opt, out var raw, out path, out var loadError))
        {
            errors.Add(loadError!);
            return false;
        }
        var (result, compileErrors) = ConfigCompiler.Compile(raw!);
        if (compileErrors.Count > 0)
        {
            errors.AddRange(compileErrors);
            return false;
        }
        compiled = result;
        return true;
    }

    private static string ConfigDisplayName(string? path) =>
        path is null ? "（未找到配置文件，使用内置默认配置）" : path;

    private static string FormatKeys(IReadOnlyList<KeySpec> keys) =>
        keys.Count == 0 ? "(无)" : string.Join("+", keys.Select(k => k.Name));

    private static void PrintBindingSummary(CompiledConfig compiled)
    {
        Console.WriteLine($"配置: {ConfigDisplayName(compiled.Raw.SourcePath)}");
        var dev = compiled.Raw.Device;
        var addr = string.IsNullOrWhiteSpace(dev.BluetoothAddress) ? "(未限定)" : dev.BluetoothAddress;
        Console.WriteLine($"设备: {dev.Name}  蓝牙地址={addr}  型号特征=\"{dev.HardwareIdContains}\"  报告特征=0x{compiled.ReportAttribute:X4}");
        var o = compiled.Raw.Options;
        Console.WriteLine($"选项: rebindOnStart={o.RebindOnStart}, restoreOnExit={o.RestoreOnExit}, tapHoldMs={o.TapHoldMs}, etwDeliveryGraceMs={o.EtwDeliveryGraceMs}, logLevel={o.LogLevel}");
        Console.WriteLine("映射:");
        foreach (var button in ButtonCatalog.DisplayOrder)
        {
            var usage = ButtonCatalog.UsageOf(button);
            var label = $"{ButtonCatalog.DisplayName(button)} {ButtonCatalog.CanonicalName(button)} (0x{usage:X2})";
            if (!compiled.BindingsByUsage.TryGetValue(usage, out var b))
            {
                Console.WriteLine($"  {label,-30} (未配置)");
                continue;
            }
            var line = $"tap={FormatKeys(b.Tap)}";
            if (b.HasDouble) line += $"  double={FormatKeys(b.Double)} @ {b.DoubleThresholdMs}ms";
            if (b.HasHold) line += $"  hold={FormatKeys(b.Hold)} @ {b.HoldThresholdMs}ms";
            Console.WriteLine($"  {label,-30} {line}");
        }
    }

    // ---------------- 设备/驱动工具 ----------------

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>轮询等待注册表反映新驱动绑定（最长约 2 秒）。</summary>
    private static bool VerifyBinding(string instanceId, DriverBinding expected, out RemoteDeviceInfo? info)
    {
        info = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                info = DeviceLocator.Describe(instanceId);
                if (info.Binding == expected) return true;
            }
            catch
            {
                // 忽略临时读取失败，继续重试。
            }
            Thread.Sleep(100);
        }
        return false;
    }

    private static void PrintDeviceLine(RemoteDeviceInfo d, bool verbose)
    {
        Console.WriteLine($"- {d.InstanceId}");
        Console.WriteLine($"    当前驱动: {d.BindingText}  (InfPath={d.InfPath ?? "?"}, Service={d.Service ?? "?"}, DriverDesc={d.DriverDesc ?? "?"})");
        if (verbose) Console.WriteLine($"    DriverKey={d.DriverKey ?? "?"}");
    }

    // ---------------- 命令实现 ----------------

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"未知命令: {command}");
        Console.Error.WriteLine("使用 `xiaomi-remote help` 查看用法。");
        return ExitUsage;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            xiaomi-remote — 小米蓝牙语音遥控器按键重映射（只作用于指定遥控器，不影响物理键盘）

            用法:
              xiaomi-remote <命令> [选项]

            命令:
              run              启动监听：改绑设备（可选）→ 实时读取 BthPort ETW → 按配置注入按键；Ctrl+C 退出并恢复驱动
              status           查看配置、管理员权限、BthPort ETW 注册表、匹配到的设备与当前驱动状态
              devices          列出匹配 device.hardwareIdContains / bluetoothAddress 的在场 HID 设备
              rebind           把匹配到的遥控器键盘子设备改绑为通用 HID 驱动 input.inf（消除原生按键）
              restore          把匹配到的遥控器键盘子设备恢复为原生键盘驱动 keyboard.inf
              stop             通知正在后台运行的 `run` 优雅退出（释放按键并恢复驱动）
              reload           通知正在后台运行的 `run` 重新读取配置文件并热加载按键映射
              validate-config  校验配置文件并打印最终映射
              init-config      写入默认配置文件（默认 ./config/config.json）
              help             显示本帮助

            选项:
              --config <路径>    指定配置文件（未指定时依次搜索: ./config.json, ./config/config.json,
                                 程序目录 config.json, 程序目录 config/config.json, %APPDATA%\XiaomiRemote\config.json）
              --log-file <路径>  run: 把带时间戳的日志同步追加写入该文件（便于留档/排查）
              --instance <子串>  仅 rebind/restore：在已匹配设备中再按实例 ID 子串筛选，确保只操作一个设备
              --no-rebind        run: 不改绑设备（原生按键仍会生效；适合先验证 ETW 读键）
              --dry-run          run: 不真正注入按键，只打印映射动作（适合先验证 12 键识别）
              --no-restore       run: 退出时不恢复原生键盘驱动（设备保持通用 HID，需手动 restore）
              --wait-device <秒> run: 启动时若未找到匹配的遥控器，则等待其连接后再继续（-1 表示无限等待；默认 0 不等待）
              --verbose          run/devices: 输出调试日志（run 等同配置 options.logLevel=debug）
              --force            init-config: 覆盖已存在的配置文件
              -h, --help         显示本帮助

            退出码: 0 成功; 1 运行错误; 2 用法错误; 3 配置错误; 4 需要管理员权限

            说明:
              - run/rebind/restore 以及实时 ETW 会话需要管理员权限（请从“以管理员身份运行”的终端执行）。
              - run 要求 BthPort ETW 注册表三项已生效（EtwLogSensitiveData=1 / MaxEtwBytes>=1024 / EtwDropLargeEvents=0）
                且已完整重启系统。首次启用/恢复（含备份）请用:
                  powershell -ExecutionPolicy Bypass -File tools\EtwProbe\bth-etw.ps1 enable
              - 若 run 被强制结束（崩溃/关窗口），设备可能停留在通用 HID 状态导致遥控器按键暂时无反应；
                重新连接遥控器后运行 `xiaomi-remote restore` 即可恢复原生键盘驱动。
              - 管理员窗口下 SendInput 受 UIPI 限制，不能向更高完整性级别窗口注入按键。
            """);
    }

    private static int InitConfigCommand(CliOptions opt)
    {
        var path = !string.IsNullOrWhiteSpace(opt.ConfigPath)
            ? Path.GetFullPath(opt.ConfigPath)
            : Path.Combine(Environment.CurrentDirectory, "config", "config.json");

        if (File.Exists(path) && !opt.Force)
        {
            Console.Error.WriteLine($"配置文件已存在: {path}（如需覆盖请加 --force）");
            return ExitError;
        }

        try
        {
            ConfigLoader.Save(path, AppConfig.CreateDefault());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"写入配置文件失败: {ex.Message}");
            return ExitError;
        }

        Console.WriteLine($"已写入默认配置: {path}");
        return ExitOk;
    }

    private static int ValidateConfigCommand(CliOptions opt)
    {
        if (!TryLoadCompiled(opt, out var compiled, out var path, out var errors))
        {
            Console.Error.WriteLine("配置无效:");
            foreach (var e in errors) Console.Error.WriteLine("  - " + e);
            return ExitConfig;
        }

        compiled!.Raw.SourcePath = path;
        PrintBindingSummary(compiled);
        Console.WriteLine("配置有效。");
        return ExitOk;
    }

    private static int DevicesCommand(CliOptions opt)
    {
        if (!TryLoadRaw(opt, out var raw, out _, out var error))
        {
            Console.Error.WriteLine(error);
            return ExitConfig;
        }

        Console.WriteLine($"筛选条件: 实例 ID 以 HID\\ 开头，包含 \"{raw!.Device.HardwareIdContains}\"，包含 \"{raw.Device.BluetoothAddress}\"");
        IReadOnlyList<RemoteDeviceInfo> list;
        try
        {
            list = DeviceLocator.FindKeyboards(raw.Device.HardwareIdContains, raw.Device.BluetoothAddress);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"枚举设备失败: {ex.Message}");
            return ExitError;
        }

        if (list.Count == 0)
        {
            Console.WriteLine("未找到匹配的在场 HID 设备。请确认遥控器已通过蓝牙连接（可在“设置 → 蓝牙和其他设备”中查看），然后重试。");
            return ExitOk;
        }

        foreach (var d in list) PrintDeviceLine(d, opt.Verbose);
        Console.WriteLine($"共 {list.Count} 个匹配设备。");
        return ExitOk;
    }

    private static int StatusCommand(CliOptions opt)
    {
        Console.WriteLine($"xiaomi-remote 状态  [{DateTime.Now:yyyy-MM-dd HH:mm:ss}]");
        if (!TryLoadRaw(opt, out var raw, out var path, out var error))
        {
            Console.Error.WriteLine(error);
            return ExitConfig;
        }

        var (_, errors) = ConfigCompiler.Compile(raw!);
        Console.WriteLine($"配置文件: {ConfigDisplayName(path)}");
        Console.WriteLine(errors.Count == 0
            ? "配置校验: 通过"
            : $"配置校验: 有 {errors.Count} 个错误（运行 validate-config 查看详情）");

        Console.WriteLine($"管理员权限: {(IsAdministrator() ? "是" : "否（run/rebind/restore 需要管理员）")}");

        var etw = BthPortRegistry.Read();
        Console.WriteLine($"BthPort ETW 注册表: {etw.Describe()} => {(etw.IsConfigured ? "已配置" : "未配置（run 前需执行 tools\\EtwProbe\\bth-etw.ps1 enable 并重启系统）")}");
        var etwRunning = BthPortEtwSession.IsSessionRunning();
        var etwText = etwRunning == true ? "运行中" : etwRunning == false ? "未运行" : "未知（需要管理员权限查询）";
        Console.WriteLine($"ETW 会话 {BthPortEtwSession.SessionName}: {etwText}");

        Console.WriteLine("匹配设备:");
        try
        {
            var list = DeviceLocator.FindKeyboards(raw!.Device.HardwareIdContains, raw.Device.BluetoothAddress);
            if (list.Count == 0) Console.WriteLine("  （未找到匹配的在场 HID 设备；请确认遥控器已连接蓝牙）");
            foreach (var d in list) PrintDeviceLine(d, opt.Verbose);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  （枚举设备失败: {ex.Message}）");
        }

        if (errors.Count > 0)
        {
            Console.Error.WriteLine("配置错误:");
            foreach (var e in errors) Console.Error.WriteLine("  - " + e);
            return ExitConfig;
        }
        return ExitOk;
    }

    private static int RebindCommand(CliOptions opt, bool generic)
    {
        if (!IsAdministrator())
        {
            Console.Error.WriteLine("错误: 此命令需要管理员权限，请从“以管理员身份运行”的终端执行。");
            return ExitNotAdmin;
        }

        if (!TryLoadRaw(opt, out var raw, out _, out var error))
        {
            Console.Error.WriteLine(error);
            return ExitConfig;
        }

        List<RemoteDeviceInfo> list;
        try
        {
            list = DeviceLocator.FindKeyboards(raw!.Device.HardwareIdContains, raw.Device.BluetoothAddress).ToList();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"枚举设备失败: {ex.Message}");
            return ExitError;
        }

        if (!string.IsNullOrWhiteSpace(opt.InstanceFilter))
        {
            list = list.Where(d => d.InstanceId.Contains(opt.InstanceFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (list.Count == 0)
        {
            Console.Error.WriteLine("错误: 未找到匹配的在场 HID 设备（可先运行 `xiaomi-remote devices`，确认遥控器已连接蓝牙）。");
            return ExitError;
        }
        if (list.Count > 1)
        {
            Console.Error.WriteLine($"错误: 匹配到 {list.Count} 个设备。请用 --instance <子串> 指定，或在 config 中收窄 device.bluetoothAddress：");
            foreach (var d in list) Console.Error.WriteLine("  " + d.InstanceId);
            return ExitError;
        }

        var before = list[0];
        var expected = generic ? DriverBinding.Generic : DriverBinding.Native;
        Console.WriteLine($"目标设备: {before.InstanceId}");
        Console.WriteLine($"操作前驱动: {before.BindingText} (InfPath={before.InfPath ?? "?"}, Service={before.Service ?? "?"}, DriverDesc={before.DriverDesc ?? "?"})");

        if (before.Binding == expected)
        {
            Console.WriteLine(generic ? "设备已是通用 HID 驱动，无需改绑。" : "设备已是原生键盘驱动，无需恢复。");
            return ExitOk;
        }

        try
        {
            var sw = Stopwatch.StartNew();
            var outcome = SetupApiRebind.InstallDriver(before.InstanceId, generic);
            sw.Stop();
            Console.WriteLine($"DiInstallDevice 完成: {outcome.InfFileName} / {outcome.Description}，耗时 {sw.ElapsedMilliseconds} ms，needReboot={outcome.NeedReboot}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"错误: {ex.Message}");
            return ExitError;
        }

        var ok = VerifyBinding(before.InstanceId, expected, out var after);
        if (after is not null)
            Console.WriteLine($"操作后驱动: {after.BindingText} (InfPath={after.InfPath ?? "?"}, Service={after.Service ?? "?"}, DriverDesc={after.DriverDesc ?? "?"})");

        if (ok)
        {
            Console.WriteLine(generic
                ? "成功: 设备已改绑为通用 HID 驱动（原生按键不再生效；请用 `xiaomi-remote run` 接管）。"
                : "成功: 设备已恢复为原生键盘驱动。");
            return ExitOk;
        }

        Console.Error.WriteLine($"错误: 操作后驱动状态未达到预期（期望 {expected}）。请检查上面显示的驱动信息，必要时查看 `xiaomi-remote devices --verbose`。");
        return ExitError;
    }

    private static int StopCommand(CliOptions opt)
    {
        try
        {
            using var stopEvent = EventWaitHandle.OpenExisting(StopEventName);
            stopEvent.Set();
            Console.WriteLine("已向正在运行的 xiaomi-remote run 发送停止信号。");
            return ExitOk;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            Console.Error.WriteLine("没有检测到正在运行的 xiaomi-remote run。");
            return ExitError;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"发送停止信号失败: {ex.Message}");
            return ExitError;
        }
    }

    private static int ReloadCommand(CliOptions opt)
    {
        try
        {
            using var reloadEvent = EventWaitHandle.OpenExisting(ReloadEventName);
            reloadEvent.Set();
            Console.WriteLine("已通知正在运行的 xiaomi-remote 重新加载配置（仅按键映射热生效）。");
            return ExitOk;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            Console.Error.WriteLine("没有检测到正在运行的 xiaomi-remote run。");
            return ExitError;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"发送重载信号失败: {ex.Message}");
            return ExitError;
        }
    }

    /// <summary>配置热加载回调：在管线工作线程上重新读取+编译配置，失败返回 null（保留旧映射）。</summary>
    private static CompiledConfig? ReloadConfigFactory(CliOptions opt)
    {
        try
        {
            if (!TryLoadRaw(opt, out var raw, out _, out _)) return null;
            var (compiled, errors) = ConfigCompiler.Compile(raw!);
            if (errors.Count > 0 || compiled is null) return null;
            return compiled;
        }
        catch
        {
            return null;
        }
    }

    private static int RunCommand(CliOptions opt)
    {
        if (!TryLoadCompiled(opt, out var compiled, out var configPath, out var errors))
        {
            Console.Error.WriteLine("配置错误:");
            foreach (var e in errors) Console.Error.WriteLine("  - " + e);
            return ExitConfig;
        }
        compiled!.Raw.SourcePath = configPath;

        PrintBindingSummary(compiled);
        Console.WriteLine();

        var log = new ConsoleLog(opt.Verbose || compiled.Verbose, opt.LogFile);
        using var logScope = log;

        if (!IsAdministrator())
        {
            log.Error("run 需要管理员权限。请用“以管理员身份运行”的终端执行（或在 PowerShell 中: Start-Process -Verb RunAs ...）。");
            return ExitNotAdmin;
        }

        var etwStatus = BthPortRegistry.Read();
        if (!etwStatus.IsConfigured)
        {
            log.Error($"BthPort ETW 注册表未正确配置: {etwStatus.Describe()}");
            log.Error("请先以管理员身份运行: powershell -ExecutionPolicy Bypass -File tools\\EtwProbe\\bth-etw.ps1 enable，然后完整重启系统。");
            return ExitError;
        }

        using var mutex = new Mutex(false, MutexName);
        var owned = false;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }
        if (!owned)
        {
            log.Error("已有另一个 xiaomi-remote run 正在运行。");
            return ExitError;
        }

        try
        {
            return RunCore(opt, compiled, log);
        }
        finally
        {
            if (owned)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static int RunCore(CliOptions opt, CompiledConfig compiled, ConsoleLog log)
    {
        var rebindEnabled = compiled.RebindOnStart && !opt.NoRebind;
        var restoreOnExit = rebindEnabled && compiled.RestoreOnExit && !opt.NoRestore;
        RemoteDeviceInfo? device = null;
        var restoreDone = 0;

        using var stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName, out _);
        stopEvent.Reset(); // 清理上次异常退出可能残留的置位
        using var reloadEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ReloadEventName, out _);
        reloadEvent.Reset();
        using var cts = new CancellationTokenSource();

        void RestoreDevice()
        {
            if (!restoreOnExit || device is null) return;
            if (Interlocked.Exchange(ref restoreDone, 1) != 0) return;
            try
            {
                RemoteDeviceInfo current;
                try
                {
                    current = DeviceLocator.Describe(device.InstanceId);
                }
                catch (Exception ex)
                {
                    log.Error($"退出恢复: 读取设备状态失败: {ex.Message}");
                    return;
                }

                if (current.Binding == DriverBinding.Native)
                {
                    log.Info("退出恢复: 设备已是原生键盘驱动，无需恢复。");
                    return;
                }

                try
                {
                    var sw = Stopwatch.StartNew();
                    var outcome = SetupApiRebind.InstallDriver(device.InstanceId, generic: false);
                    sw.Stop();
                    var ok = VerifyBinding(device.InstanceId, DriverBinding.Native, out var after);
                    if (ok)
                        log.Info($"已恢复原生键盘驱动: {outcome.InfFileName} / {outcome.Description}，耗时 {sw.ElapsedMilliseconds} ms");
                    else
                        log.Error($"恢复后驱动状态仍未回到原生键盘（当前 InfPath={after?.InfPath ?? "?"}, Service={after?.Service ?? "?"}）。请运行 `xiaomi-remote restore`。");
                }
                catch (Exception ex)
                {
                    log.Error($"退出恢复失败: {ex.Message}。请在遥控器连接状态下以管理员身份运行 `xiaomi-remote restore`。");
                }
            }
            catch (Exception ex)
            {
                log.Error($"退出恢复异常: {ex.Message}");
            }
        }

        // ----- 设备改绑 -----
        if (rebindEnabled)
        {
            List<RemoteDeviceInfo> list;
            var waitSec = opt.WaitDeviceSeconds;
            var waitWatch = Stopwatch.StartNew();
            var waitAnnounced = false;
            while (true)
            {
                try
                {
                    list = DeviceLocator.FindKeyboards(compiled.Raw.Device.HardwareIdContains, compiled.Raw.Device.BluetoothAddress).ToList();
                }
                catch (Exception ex)
                {
                    log.Error($"枚举设备失败: {ex.Message}");
                    return ExitError;
                }

                if (list.Count > 0) break;

                if (waitSec == 0)
                {
                    log.Error("未找到匹配的遥控器 HID 设备。请确认遥控器已通过蓝牙连接后重试（可用 `xiaomi-remote devices` 查看匹配结果）。");
                    return ExitError;
                }
                if (waitSec > 0 && waitWatch.Elapsed.TotalSeconds >= waitSec)
                {
                    log.Error($"等待 {waitSec} 秒后仍未找到匹配的遥控器 HID 设备，退出。");
                    return ExitError;
                }
                if (!waitAnnounced)
                {
                    waitAnnounced = true;
                    log.Warn(waitSec < 0
                        ? "尚未找到匹配的遥控器 HID 设备，将持续等待遥控器连接（收到停止信号可退出）..."
                        : $"尚未找到匹配的遥控器 HID 设备，等待遥控器连接（最多 {waitSec} 秒）...");
                }
                if (stopEvent.WaitOne(1000))
                {
                    log.Info("等待设备期间收到停止信号，退出。");
                    return ExitOk;
                }
            }

            if (list.Count > 1)
            {
                log.Error($"找到 {list.Count} 个匹配的 HID 设备，请在 config.json 的 device.bluetoothAddress 中填入准确地址以只选中一个：");
                foreach (var d in list) log.Error("  " + d.InstanceId);
                return ExitError;
            }

            device = list[0];
            log.Info($"目标设备: {device.InstanceId}");
            log.Info($"当前驱动: {device.BindingText} (InfPath={device.InfPath ?? "?"}, Service={device.Service ?? "?"}, DriverDesc={device.DriverDesc ?? "?"})");

            if (device.Binding == DriverBinding.Generic)
            {
                log.Info("设备已处于通用 HID 改绑状态，跳过改绑。");
            }
            else
            {
                if (device.Binding == DriverBinding.Unknown)
                    log.Warn("无法识别当前驱动类型（不是 keyboard.inf/kbdhid 也不是 input.inf），仍尝试改绑为 input.inf。");
                try
                {
                    var sw = Stopwatch.StartNew();
                    var outcome = SetupApiRebind.InstallDriver(device.InstanceId, generic: true);
                    sw.Stop();
                    log.Info($"已改绑为通用 HID 驱动: {outcome.InfFileName} / {outcome.Description}，耗时 {sw.ElapsedMilliseconds} ms，needReboot={outcome.NeedReboot}");
                }
                catch (Exception ex)
                {
                    log.Error($"改绑失败: {ex.Message}");
                    return ExitError;
                }

                if (!VerifyBinding(device.InstanceId, DriverBinding.Generic, out var after))
                {
                    log.Error($"改绑后驱动状态未变为通用 HID（当前 InfPath={after?.InfPath ?? "?"}, Service={after?.Service ?? "?"}）。尝试恢复原驱动...");
                    restoreOnExit = true;
                    RestoreDevice();
                    return ExitError;
                }
                log.Info($"校验通过: InfPath={after!.InfPath}, Service={after.Service}（原生按键已屏蔽）");
            }
        }
        else
        {
            try
            {
                var list = DeviceLocator.FindKeyboards(compiled.Raw.Device.HardwareIdContains, compiled.Raw.Device.BluetoothAddress);
                if (list.Count == 1)
                {
                    device = list[0];
                    log.Info($"目标设备: {device.InstanceId}");
                    log.Info($"当前驱动: {device.BindingText}（未改绑）");
                }
                else
                {
                    log.Warn("未改绑模式下未定位到唯一匹配设备（不阻断运行）。");
                }
            }
            catch (Exception ex)
            {
                log.Warn($"枚举设备失败（不阻断运行）: {ex.Message}");
            }
            log.Warn(compiled.RebindOnStart
                ? "--no-rebind 已指定：跳过改绑，遥控器原生按键仍会生效。"
                : "配置 options.rebindOnStart=false：不改绑设备，遥控器原生按键仍会生效。");
        }

        // ----- 运行管线 + ETW -----
        // keyEdges 声明在 pipeline 之前：using 逆序释放，保证管道晚于管线关闭
        using var keyEdges = new KeyEdgeServer();
        using var pipeline = new RemotePipeline(compiled, opt.DryRun ? new DryRunInjector() : new SendInputInjector(), log,
            () => ReloadConfigFactory(opt), keyEdges.Publish);
        using var session = new BthPortEtwSession((kind, packet, ts) => pipeline.Enqueue(kind, packet, ts), log);

        void OnProcessExit(object? sender, EventArgs e) => RestoreDevice();

        ConsoleCancelEventHandler cancelHandler = (sender, e) =>
        {
            e.Cancel = true;
            if (!cts.IsCancellationRequested)
            {
                log.Info("收到 Ctrl+C，正在停止...");
                cts.Cancel();
            }
        };

        Console.CancelKeyPress += cancelHandler;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        // 关闭控制台窗口（X）、注销或关机时，Windows 不会触发 CancelKeyPress，ProcessExit 也不保证执行；
        // 用原生控制台控制处理器同步完成停止与驱动恢复。返回 true 后系统会结束本进程。
        ConsoleCtrlDelegate ctrlHandler = ctrlType =>
        {
            if (ctrlType != CtrlCloseEvent && ctrlType != CtrlLogoffEvent && ctrlType != CtrlShutdownEvent)
                return false;
            try { log.Warn("控制台窗口正在关闭或系统会话结束，正在停止并恢复驱动..."); } catch { }
            try { session.Stop(); } catch (Exception ex) { try { log.Error($"停止 ETW 失败: {ex.Message}"); } catch { } }
            try { pipeline.Stop(); } catch (Exception ex) { try { log.Error($"停止按键管线失败: {ex.Message}"); } catch { } }
            try { RestoreDevice(); } catch (Exception ex) { try { log.Error($"恢复驱动失败: {ex.Message}"); } catch { } }
            return true;
        };
        SetConsoleCtrlHandler(ctrlHandler, true);

        var exitCode = ExitOk;
        try
        {
            try
            {
                session.Start();
            }
            catch (Exception ex)
            {
                log.Error($"启动 BthPort ETW 实时会话失败: {ex.Message}");
                exitCode = ExitError;
                return exitCode;
            }

            log.Info($"BthPort ETW 实时监听已启动（会话 {BthPortEtwSession.SessionName}），等待遥控器按键。按 Ctrl+C 或运行 `xiaomi-remote stop` 退出。");
            if (opt.DryRun) log.Warn("--dry-run: 不注入任何按键，仅打印将要执行的动作。");
            if (!rebindEnabled)
                log.Warn("提示: 未改绑设备时，遥控器原生按键仍会触发系统键，且本软件会再注入一次映射键，可能产生双重动作（--dry-run 下不会注入）。");

            uint lastEventsLost = 0, lastRealTimeLost = 0;
            var nextStatsAt = Environment.TickCount64 + 250;
            var waitHandles = new WaitHandle[] { cts.Token.WaitHandle, stopEvent, reloadEvent };
            while (!cts.IsCancellationRequested)
            {
                var signaled = WaitHandle.WaitAny(waitHandles, 100);
                if (signaled == 1)
                {
                    log.Info("收到停止信号，正在停止...");
                    break;
                }
                if (signaled == 0) break;
                if (signaled == 2)
                {
                    reloadEvent.Reset();
                    log.Info("收到配置重载信号，重新读取配置文件…");
                    pipeline.RequestConfigReload();
                    continue;
                }

                var now = Environment.TickCount64;
                if (now < nextStatsAt) continue;
                nextStatsAt = now + 250;

                var stats = session.QueryStats();
                if (stats is not { } st) continue;
                if (st.EventsLost > lastEventsLost || st.RealTimeBuffersLost > lastRealTimeLost)
                {
                    log.Warn($"ETW 事件丢失（EventsLost {lastEventsLost}->{st.EventsLost}, RealTimeBuffersLost {lastRealTimeLost}->{st.RealTimeBuffersLost}）；释放按键并等待下一份报告重新校准。");
                    pipeline.NotifyEventsLost();
                }
                lastEventsLost = st.EventsLost;
                lastRealTimeLost = st.RealTimeBuffersLost;
            }
        }
        finally
        {
            SetConsoleCtrlHandler(ctrlHandler, false);
            Console.CancelKeyPress -= cancelHandler;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;

            if (session.IsStarted)
            {
                log.Info("正在停止 ETW 监听...");
                session.Stop();
            }
            pipeline.Stop();
            RestoreDevice();
            log.Info($"已退出（处理按键帧 {pipeline.ProcessedFrames} 个，收到 ETW Event 402 事件 {session.ReceivedRecords} 条，回调解析错误 {session.CallbackErrors} 次）。");
        }

        return exitCode;
    }
}

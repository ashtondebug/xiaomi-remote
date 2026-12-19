using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using XiaomiRemote.Core.Input;
using XiaomiRemote.Core.Runtime;
using XiaomiRemote.Gui.Services;
using WinForms = System.Windows.Forms;

namespace XiaomiRemote.Gui;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush GreenBrush = MakeBrush("#2E7D32");
    private static readonly SolidColorBrush RedBrush = MakeBrush("#C62828");
    private static readonly SolidColorBrush GrayBrush = MakeBrush("#9E9E9E");
    private static readonly SolidColorBrush DarkBrush = MakeBrush("#1F1F1F");
    private static readonly SolidColorBrush HotBrush = MakeBrush("#55FF6900");
    private static readonly SolidColorBrush SelectedBrush = MakeBrush("#99FF6900");
    private static readonly SolidColorBrush FlashBrush = MakeBrush("#AA00E676");

    private static readonly Dictionary<string, string> KeyDisplay = new()
    {
        ["power"] = "电源",
        ["voice"] = "语音",
        ["up"] = "方向上",
        ["down"] = "方向下",
        ["left"] = "方向左",
        ["right"] = "方向右",
        ["ok"] = "确定",
        ["home"] = "主页",
        ["back"] = "返回",
        ["menu"] = "菜单",
        ["volume_up"] = "音量加",
        ["volume_down"] = "音量减",
    };

    private readonly RootLocator.RootPaths? _paths;
    private readonly DispatcherTimer _cheapTimer;
    private string? _hardwareId;
    private string? _addressHex;
    private int? _battery;
    private bool _cheapBusy;
    private bool _backendRunning;
    private Ellipse? _selectedHotspot;
    private string _editorTitle = "";

    private readonly Dictionary<string, Ellipse> _hotspots = new();
    private readonly DispatcherTimer _flashTimer;
    private Ellipse? _flashingHot;
    private CancellationTokenSource? _pipeCts;
    private bool _pipeAnnounced;

    private WinForms.NotifyIcon? _trayIcon;
    private bool _exitConfirmed;
    private string? _rememberedCloseAction;
    private bool _trayBalloonShown;

    private const double EditorWidth = 440;

    public MainWindow()
    {
        InitializeComponent();
        _paths = RootLocator.Find();

        _cheapTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _cheapTimer.Tick += async (_, _) => await RefreshCheapAsync();

        // 实时高亮：700ms 单发闪烁定时器 + 热区索引
        _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _flashTimer.Tick += OnFlashTick;
        foreach (var child in HotspotCanvas.Children)
        {
            if (child is Ellipse { Tag: string key } hot) _hotspots[key] = hot;
        }

        Loaded += async (_, _) =>
        {
            _cheapTimer.Start();
            await RefreshAllAsync("启动");
        };
        Closed += (_, _) =>
        {
            _cheapTimer.Stop();
            _pipeCts?.Cancel();
            _trayIcon?.Dispose();
            _trayIcon = null;
        };

        StartKeyListener();

        // 关闭行为：记住上次选择；系统注销/关机时不弹窗直接退出
        _rememberedCloseAction = GuiSettings.LoadCloseAction();
        Application.Current.SessionEnding += (_, _) => _exitConfirmed = true;
        CreateTrayIcon();

        if (_paths is null)
        {
            StatusText.Text = "未找到仓库根目录（需要 dist\\xiaomi-remote.exe），请在仓库内启动本程序。";
            RefreshBtn.IsEnabled = false;
            ToggleBtn.IsEnabled = false;
        }
        else
        {
            // 初始状态先同步一次，避免启动瞬间按钮颜色与实际状态不符
            _backendRunning = BackendStatus.IsRunProcessRunning();
            UpdateToggleButton();
        }

        Editor.Saved += (summary, reloaded) =>
        {
            CloseEditor();
            SetStatus(reloaded
                ? $"已保存并热加载：{_editorTitle} — {summary}"
                : $"已保存：{_editorTitle} — {summary}（后台未运行，启动后生效）");
        };
        Editor.Canceled += CloseEditor;
    }

    private static SolidColorBrush MakeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static void SetText(TextBlock target, string? value, string placeholder = "—")
    {
        target.Text = string.IsNullOrWhiteSpace(value) ? placeholder : value;
        target.Foreground = DarkBrush;
    }

    private void SetStatus(string message) =>
        StatusText.Text = $"[{DateTime.Now:HH:mm:ss}] {message}";

    // ---------- 配置 ----------

    private sealed record DeviceConfig(string Name, string AddressHex, string HardwareId);

    private bool TryLoadDeviceConfig(out DeviceConfig config, out string error)
    {
        config = new DeviceConfig("", "", "");
        error = "";
        try
        {
            var path = _paths!.ConfigPath;
            if (!File.Exists(path))
            {
                error = $"配置文件不存在: {path}";
                return false;
            }
            using var doc = JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var device = doc.RootElement.GetProperty("device");
            var name = device.GetProperty("name").GetString() ?? "小米蓝牙语音遥控器";
            var address = device.GetProperty("bluetoothAddress").GetString() ?? "";
            var hwid = device.GetProperty("hardwareIdContains").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(address))
            {
                error = "config.json 中 device.bluetoothAddress 为空";
                return false;
            }
            config = new DeviceConfig(name, address, hwid);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static ulong ParseAddress(string addressHex)
    {
        var hex = new string(addressHex.Where(Uri.IsHexDigit).ToArray());
        return ulong.Parse(hex, NumberStyles.HexNumber);
    }

    // ---------- 刷新 ----------

    private async Task RefreshAllAsync(string reason)
    {
        if (_paths is null) return;
        RefreshBtn.IsEnabled = false;
        try
        {
            SetStatus($"正在读取遥控器信息（{reason}）…");
            await RefreshCheapAsync();

            if (!TryLoadDeviceConfig(out var cfg, out var error))
            {
                StatusText.Text = $"[{DateTime.Now:HH:mm:ss}] 配置错误: {error}";
                return;
            }

            _hardwareId = cfg.HardwareId;
            _addressHex = cfg.AddressHex;
            SetText(HardwareIdText, cfg.HardwareId);
            SetText(AddressText, FormatAddress(cfg.AddressHex));

            var info = await GattInfoReader.ReadAsync(ParseAddress(cfg.AddressHex));

            SetText(NameText, info.DeviceName ?? cfg.Name);
            SetText(ModelText, info.Model);
            SetText(FirmwareText, info.Firmware);
            SetText(MfrText, info.Manufacturer);

            ConnText.Text = info.Connected switch
            {
                true => "已连接",
                false => "未连接（按遥控器任意键唤醒后点“刷新”）",
                null => "未知",
            };
            ConnText.Foreground = info.Connected == true ? GreenBrush : RedBrush;

            ApplyBattery(info);

            if (info.Error is not null)
                StatusText.Text = $"[{DateTime.Now:HH:mm:ss}] {info.Error}";
            else
                SetStatus($"读取完成（{reason}）");
        }
        catch (Exception ex)
        {
            SetStatus("刷新失败: " + ex.Message);
        }
        finally
        {
            RefreshBtn.IsEnabled = true;
        }
    }

    private void ApplyBattery(GattInfo info)
    {
        if (info.BatteryPercent is int p)
        {
            _battery = p;
            BatteryBar.Value = p;
            BatteryText.Text = $"{p}%";
            BatteryText.Foreground = p <= 20 ? RedBrush : DarkBrush;
        }
        else if (_battery is int old)
        {
            // 保留上次读数
            BatteryText.Text = $"{old}%（本次未读到）";
            BatteryText.Foreground = GrayBrush;
        }
        else
        {
            BatteryBar.Value = 0;
            BatteryText.Text = info.BatteryError is null ? "—" : "读取失败";
            BatteryText.Foreground = GrayBrush;
        }
    }

    /// <summary>便宜的状态字段：进程/计划任务/驱动/ETW 注册表（5 秒定时 + 每次全量刷新）。</summary>
    private async Task RefreshCheapAsync()
    {
        if (_paths is null || _cheapBusy) return;
        _cheapBusy = true;
        try
        {
            var hardwareId = _hardwareId;
            var addressHex = _addressHex;

            var result = await Task.Run(() =>
            {
                var running = BackendStatus.IsRunProcessRunning();
                var taskInstalled = BackendStatus.QueryTaskInstalled();
                var driver = hardwareId is null || addressHex is null
                    ? "—（等待读取配置）"
                    : BackendStatus.QueryDriverState(hardwareId, addressHex);
                var etw = BackendStatus.QueryEtwRegistry();
                return (running, taskInstalled, driver, etw);
            });

            BackendText.Text = result.running ? "运行中" : "未运行";
            BackendText.Foreground = result.running ? GreenBrush : GrayBrush;
            _backendRunning = result.running;
            UpdateToggleButton();

            TaskText.Text = result.taskInstalled
                ? "已安装"
                : "未安装（运行 tools\\autostart.ps1 install 安装）";
            TaskText.Foreground = result.taskInstalled ? DarkBrush : RedBrush;

            DriverText.Text = result.driver;
            DriverText.Foreground = result.driver.Contains("通用 HID") ? GreenBrush
                : result.driver.Contains("原生键盘") ? DarkBrush
                : RedBrush;

            EtwText.Text = result.etw.Text;
            EtwText.Foreground = result.etw.Configured ? GreenBrush : RedBrush;
        }
        catch (Exception ex)
        {
            SetStatus("状态刷新失败: " + ex.Message);
        }
        finally
        {
            _cheapBusy = false;
        }
    }

    private static string FormatAddress(string addressHex)
    {
        var hex = new string(addressHex.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return addressHex;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    // ---------- 按钮 ----------

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await RefreshAllAsync("手动刷新");

    /// <summary>单按钮启停切换：绿=“启动后台”，红=“停止后台”，随后台实际状态同步。</summary>
    private void UpdateToggleButton()
    {
        ToggleBtn.Content = _backendRunning ? "停止后台" : "启动后台";
        ToggleBtn.Background = _backendRunning ? RedBrush : GreenBrush;
    }

    // ---------- 照片热区（M4 显示层；编辑面板在 M3 接入） ----------

    private void OnHotEnter(object sender, MouseEventArgs e)
    {
        if (sender is not Ellipse hot || hot.Tag is not string key) return;
        if (!ReferenceEquals(hot, _selectedHotspot)) hot.Fill = HotBrush;
        hot.ToolTip = $"{KeyDisplay.GetValueOrDefault(key, key)}\n{BindingSummary(key)}";
    }

    private void OnHotLeave(object sender, MouseEventArgs e)
    {
        if (sender is not Ellipse hot) return;
        if (!ReferenceEquals(hot, _selectedHotspot)) hot.Fill = Brushes.Transparent;
    }

    private void OnHotClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Ellipse hot || hot.Tag is not string key) return;
        if (_selectedHotspot is not null) _selectedHotspot.Fill = Brushes.Transparent;
        _selectedHotspot = hot;
        hot.Fill = SelectedBrush;
        var display = KeyDisplay.GetValueOrDefault(key, key);
        _editorTitle = $"{display}（{key}）";

        if (_paths is null)
        {
            SetStatus("未找到配置文件，无法编辑映射。");
            e.Handled = true;
            return;
        }

        OpenEditor(key, display);
        e.Handled = true;
    }

    /// <summary>右侧滑出编辑面板。</summary>
    private void OpenEditor(string key, string display)    {
        Editor.Open(_paths!.ConfigPath, key, display);
        EditorLayer.Visibility = Visibility.Visible;
        EditorSlide.X = EditorWidth;
        var slideIn = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        EditorSlide.BeginAnimation(TranslateTransform.XProperty, slideIn);
    }

    private void CloseEditor()
    {
        if (EditorLayer.Visibility != Visibility.Visible) return;
        var slideOut = new DoubleAnimation(EditorWidth, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        slideOut.Completed += (_, _) =>
        {
            EditorLayer.Visibility = Visibility.Collapsed;
            EditorSlide.BeginAnimation(TranslateTransform.XProperty, null);
            EditorSlide.X = EditorWidth;
        };
        EditorSlide.BeginAnimation(TranslateTransform.XProperty, slideOut);
    }

    private void OnEditorScrimClick(object sender, MouseButtonEventArgs e) => CloseEditor();

    // ---------- 实时按键高亮（M5）：命名管道接收后台按键边沿，照片热区闪亮 ----------

    /// <summary>按遥控器真键时，照片对应热区绿色闪亮 700ms（后台经命名管道推送，与映射无关）。</summary>
    private void FlashHotspot(string keyId)
    {
        if (!_hotspots.TryGetValue(keyId, out var el)) return;
        if (_flashingHot is not null && !ReferenceEquals(_flashingHot, el))
            RestoreHotspot(_flashingHot);
        _flashingHot = el;
        el.Fill = FlashBrush;
        _flashTimer.Stop();
        _flashTimer.Start();
    }

    private void OnFlashTick(object? sender, EventArgs e)
    {
        _flashTimer.Stop();
        if (_flashingHot is null) return;
        RestoreHotspot(_flashingHot);
        _flashingHot = null;
    }

    private void RestoreHotspot(Ellipse el) =>
        el.Fill = ReferenceEquals(el, _selectedHotspot) ? SelectedBrush : Brushes.Transparent;

    private void StartKeyListener()
    {
        _pipeCts = new CancellationTokenSource();
        _ = Task.Run(() => ListenForKeyEdgesAsync(_pipeCts.Token));
    }

    private async Task ListenForKeyEdgesAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", RemotePipeline.KeyEdgesPipeName, PipeDirection.In, PipeOptions.Asynchronous);
                await client.ConnectAsync(2000, ct);

                if (!_pipeAnnounced)
                {
                    _pipeAnnounced = true;
                    _ = Dispatcher.InvokeAsync(() => SetStatus("实时按键监视已连接：按遥控器真键，照片对应热区会闪亮"));
                }

                using var reader = new StreamReader(client, Encoding.UTF8);
                while (!ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line is null) break;
                    HandlePipeLine(line);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 后台未运行或管道断开：1 秒后重连
            }

            try { await Task.Delay(1000, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void HandlePipeLine(string line)
    {
        // 行格式："0x52 down" / "0x52 up"（只响应 down 触发闪烁）
        var parts = line.Split(' ');
        if (parts.Length != 2 || parts[1] != "down") return;
        var hex = parts[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? parts[0][2..] : parts[0];
        if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var usage)) return;
        if (!ButtonCatalog.TryFromUsage(usage, out var button)) return;
        var keyId = ButtonCatalog.CanonicalName(button);
        Dispatcher.InvokeAsync(() => FlashHotspot(keyId));
    }

    // ---------- 关闭逻辑：询问“退出 / 返回托盘”并记住选择（#3） ----------

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_exitConfirmed) return; // 已决定真退出：放行

        e.Cancel = true;

        var choice = _rememberedCloseAction;
        if (choice is null)
        {
            var dialog = new CloseChoiceDialog { Owner = this };
            if (dialog.ShowDialog() != true) return; // 点 ✕ / Esc：取消本次关闭，窗口保持打开
            choice = dialog.Choice;
            if (dialog.Remember)
            {
                GuiSettings.SaveCloseAction(choice);
                _rememberedCloseAction = choice;
                SetStatus(choice == "tray"
                    ? "已记住：下次关闭将直接最小化到托盘（托盘右键可重置）"
                    : "已记住：下次关闭将直接退出程序（托盘右键可重置）");
            }
        }

        if (choice == "exit")
        {
            _exitConfirmed = true;
            Close(); // 重入 OnClosing → 放行
        }
        else
        {
            Hide();
            if (!_trayBalloonShown)
            {
                _trayBalloonShown = true;
                _trayIcon?.ShowBalloonTip(3000, "小米蓝牙语音遥控器",
                    "已最小化到托盘（后台接管继续运行），双击图标重新打开窗口",
                    WinForms.ToolTipIcon.Info);
            }
        }
    }

    private void CreateTrayIcon()
    {
        try
        {
            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = LoadAppIcon(),
                Text = "小米蓝牙语音遥控器",
                Visible = true,
            };

            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("打开主窗口", null, (_, _) => ShowFromTray());
            menu.Items.Add("重置关闭时的选择", null, (_, _) =>
            {
                GuiSettings.ClearCloseAction();
                _rememberedCloseAction = null;
                SetStatus("已重置关闭行为：下次关闭窗口会重新询问");
            });
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("退出", null, (_, _) => ExitFromTray());
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (_, _) => ShowFromTray();
        }
        catch
        {
            // 托盘创建失败不影响主功能（关闭逻辑退化为每次询问）
            _trayIcon = null;
        }
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitFromTray()
    {
        _exitConfirmed = true;
        Close();
    }

    private static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("AppIcon.ico", UriKind.Relative));
            if (info?.Stream is not null)
                return new System.Drawing.Icon(info.Stream);
        }
        catch
        {
            // 回退到系统图标
        }
        return System.Drawing.SystemIcons.Application;
    }

    /// <summary>从 config.json 读取该键当前映射的可读摘要（悬停提示/选中状态用，按需实时读取）。</summary>
    private string BindingSummary(string keyId)
    {
        if (_paths is null) return "";
        try
        {
            using var doc = JsonDocument.Parse(
                File.ReadAllText(_paths.ConfigPath),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var bindings = doc.RootElement.GetProperty("bindings");
            if (!bindings.TryGetProperty(keyId, out var binding))
                return "未配置 = 无动作";

            var tap = ReadKeyList(binding, "tap");
            var hold = ReadKeyList(binding, "hold");
            var threshold = binding.TryGetProperty("holdThresholdMs", out var t) && t.ValueKind == JsonValueKind.Number
                ? t.GetInt32()
                : 400;
            var dbl = ReadKeyList(binding, "double");
            var dblWindow = binding.TryGetProperty("doubleThresholdMs", out var d) && d.ValueKind == JsonValueKind.Number
                ? d.GetInt32()
                : 350;

            var summary = "点按: " + (tap.Length == 0 ? "无动作" : tap);
            if (hold.Length == 0)
                summary += dbl.Length == 0
                    ? "；无长按（按住=按住映射键，自动连发）"
                    : "；无长按（双击键不镜像按住）";
            else
                summary += $"；长按: {hold} @{threshold}ms";
            if (dbl.Length > 0)
                summary += $"；双击: {dbl} @{dblWindow}ms";
            return summary;
        }
        catch (Exception ex)
        {
            return "读取配置失败: " + ex.Message;
        }

        static string ReadKeyList(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out var arr) || arr.ValueKind != JsonValueKind.Array) return "";
            return string.Join("+", arr.EnumerateArray().Select(x => x.GetString() ?? ""));
        }
    }

    private async void OnToggleClick(object sender, RoutedEventArgs e)
    {
        if (_paths is null) return;
        ToggleBtn.IsEnabled = false;
        try
        {
            if (_backendRunning)
            {
                SetStatus("正在停止后台接管…");
                var (_, message) = BackendStatus.StopRun();
                SetStatus(message);
                await Task.Delay(3000); // 等待释放按键并恢复原生键盘驱动
                await RefreshAllAsync("停止后台后");
            }
            else
            {
                SetStatus("正在启动后台接管…");
                var (_, message) = await BackendStatus.StartTaskAsync();
                SetStatus(message);
                await Task.Delay(4000); // 等待改绑 + ETW 启动
                await RefreshAllAsync("启动后台后");
            }
        }
        finally
        {
            ToggleBtn.IsEnabled = true;
        }
    }
}

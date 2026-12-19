using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using XiaomiRemote.Core.Config;
using XiaomiRemote.Core.Input;

namespace XiaomiRemote.Gui;

/// <summary>
/// 右侧滑出的单键映射编辑面板：点按组合键录制、长按开关 + 录制 + 阈值、双击开关 + 录制 + 窗口；
/// 保存前用 ConfigCompiler 全量校验，原子写回 config.json，并通过命名事件触发热加载。
/// 通过 <see cref="Saved"/> / <see cref="Canceled"/> 通知主窗口关闭滑出面板。
/// </summary>
public partial class MappingEditorControl : UserControl
{
    private const string ReloadEventName = "XiaomiRemote.Run.ReloadConfig";

    private string _configPath = "";
    private string _keyId = "";
    private string _displayName = "";

    private List<string> _tap = new();
    private List<string> _hold = new();
    private int _threshold = 400;
    private List<string> _double = new();
    private int _doubleWindow = 350;
    private string? _recording; // "tap" | "hold" | "double" | null

    /// <summary>保存成功：参数为结果摘要、是否已触发热加载。</summary>
    public event Action<string, bool>? Saved;

    /// <summary>用户取消/关闭（按钮、遮罩、Esc）。</summary>
    public event Action? Canceled;

    public MappingEditorControl()
    {
        InitializeComponent();
    }

    /// <summary>打开（或切换到）某个键的编辑状态；每次打开都从 config.json 重新装载。</summary>
    public void Open(string configPath, string keyId, string displayName)
    {
        _configPath = configPath;
        _keyId = keyId;
        _displayName = displayName;
        _recording = null;
        _tap = new List<string>();
        _hold = new List<string>();
        _threshold = 400;
        _double = new List<string>();
        _doubleWindow = 350;

        TitleText.Text = $"{displayName}（{keyId}）— 点“录制”后直接在键盘上按组合键";
        LoadState();
        UpdateAll();
    }

    // ---------- 状态装载 ----------

    private void LoadState()
    {
        try
        {
            if (!File.Exists(_configPath)) return;
            var root = JsonNode.Parse(File.ReadAllText(_configPath)) as JsonObject;
            if (root?["bindings"] is not JsonObject bindings) return;
            if (bindings[_keyId] is not JsonObject binding) return;

            _tap = ReadKeyList(binding["tap"]);
            _hold = ReadKeyList(binding["hold"]);
            if (binding["holdThresholdMs"] is JsonValue tv && tv.TryGetValue<int>(out var t))
                _threshold = Math.Clamp(t, 0, 60000);
            _double = ReadKeyList(binding["double"]);
            if (binding["doubleThresholdMs"] is JsonValue dv && dv.TryGetValue<int>(out var dw))
                _doubleWindow = Math.Clamp(dw, 100, 2000);
        }
        catch
        {
            // 装载失败保持默认（保存时会全量校验）
        }

        static List<string> ReadKeyList(JsonNode? node)
        {
            if (node is not JsonArray arr) return new List<string>();
            return arr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList();
        }
    }

    // ---------- UI 同步 ----------

    private void UpdateAll()
    {
        TapText.Text = _tap.Count == 0 ? "（无动作）" : string.Join("+", _tap);
        HoldText.Text = _hold.Count == 0 ? "（无动作）" : string.Join("+", _hold);
        HoldCheck.IsChecked = _hold.Count > 0;
        ThresholdSlider.Value = Math.Min(_threshold, 5000);
        UpdateThresholdText();
        UpdateHoldEnabled();
        DoubleKeysText.Text = _double.Count == 0 ? "（无动作）" : string.Join("+", _double);
        DoubleCheck.IsChecked = _double.Count > 0;
        DoubleWindowSlider.Value = Math.Min(Math.Max(_doubleWindow, 100), 2000);
        UpdateDoubleWindowText();
        UpdateDoubleEnabled();
        UpdateSemantics();
        RecordHint.Text = "点击“录制”后直接在键盘上按下组合键（如 Ctrl+V）；修饰键需与主键一起按。";
    }

    private void UpdateThresholdText() =>
        ThresholdText.Text = $"{_threshold} ms（{_threshold / 1000.0:F1} 秒）";

    private void UpdateDoubleWindowText() =>
        DoubleWindowText.Text = $"{_doubleWindow} ms（{_doubleWindow / 1000.0:F1} 秒）";

    private void UpdateHoldEnabled()
    {
        var on = HoldCheck.IsChecked == true;
        ThresholdSlider.IsEnabled = on;
        RecordHoldBtn.IsEnabled = on;
        HoldText.Opacity = on ? 1.0 : 0.45;
    }

    private void UpdateDoubleEnabled()
    {
        var on = DoubleCheck.IsChecked == true;
        DoubleWindowSlider.IsEnabled = on;
        RecordDoubleBtn.IsEnabled = on;
        DoubleKeysText.Opacity = on ? 1.0 : 0.45;
    }

    private void UpdateSemantics()
    {
        var dblOn = DoubleCheck.IsChecked == true;
        var holdOn = HoldCheck.IsChecked == true;
        SemanticsHint.Text = (holdOn, dblOn) switch
        {
            (true, true) => "语义：快速连按两下触发双击动作（窗口见上）；长按仍可用且优先；双击键的单击会延迟到窗口超时后补发，且不再镜像按住/连发。",
            (true, false) => "语义：短按（松手时）执行点按；按住 ≥ 阈值 触发长按动作，按住期间保持到松手。",
            (false, true) => "语义：快速连按两下触发双击动作；单击在双击窗口超时后补发；该键不再镜像按住/连发。",
            _ => "语义：未启用长按 — 按住遥控器键 = 按住点按中的键（按系统重复速率自动连发），松手释放。",
        };
    }

    // ---------- 录制 ----------

    private void OnRecordTapClick(object sender, RoutedEventArgs e) => ToggleRecording("tap");

    private void OnRecordHoldClick(object sender, RoutedEventArgs e) => ToggleRecording("hold");

    private void OnRecordDoubleClick(object sender, RoutedEventArgs e) => ToggleRecording("double");

    private void ToggleRecording(string target)
    {
        if (_recording == target)
        {
            _recording = null;
        }
        else
        {
            _recording = target;
            // 保证键盘焦点在面板内，PreviewKeyDown 才能截获
            (target switch
            {
                "tap" => RecordTapBtn,
                "hold" => RecordHoldBtn,
                _ => RecordDoubleBtn,
            }).Focus();
        }
        UpdateRecordButtons();
    }

    private void UpdateRecordButtons()
    {
        RecordTapBtn.Content = _recording == "tap" ? "录制中…（点击取消）" : "录制";
        RecordHoldBtn.Content = _recording == "hold" ? "录制中…（点击取消）" : "录制";
        RecordDoubleBtn.Content = _recording == "double" ? "录制中…（点击取消）" : "录制";
        RecordHint.Text = _recording switch
        {
            "tap" => "请在键盘上按下点按组合键（修饰键+主键；Esc 会被录制为 Esc）。",
            "hold" => "请在键盘上按长长按组合键（修饰键+主键）。",
            "double" => "请在键盘上按双击动作的组合键（修饰键+主键）。",
            _ => "点击“录制”后直接在键盘上按下组合键（如 Ctrl+V）；修饰键需与主键一起按。",
        };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        if (_recording is null)
        {
            // 未录制时：Esc 关闭面板
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Canceled?.Invoke();
            }
            return;
        }

        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // 只按了修饰键：继续等待主键
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            RecordHint.Text = "已按住修饰键，请继续按主键完成录制…";
            return;
        }

        var virtualKey = (ushort)KeyInterop.VirtualKeyFromKey(key);
        if (!KeyCatalog.TryResolveVirtualKey(virtualKey, out var spec))
        {
            RecordHint.Text = $"不支持的键（{key}），请换一个键，或点“录制”按钮取消。";
            return;
        }

        var combo = new List<string>();
        if (Keyboard.IsKeyDown(Key.LeftCtrl)) combo.Add("LeftCtrl");
        if (Keyboard.IsKeyDown(Key.RightCtrl)) combo.Add("RightCtrl");
        if (Keyboard.IsKeyDown(Key.LeftShift)) combo.Add("LeftShift");
        if (Keyboard.IsKeyDown(Key.RightShift)) combo.Add("RightShift");
        if (Keyboard.IsKeyDown(Key.LeftAlt)) combo.Add("LeftAlt");
        if (Keyboard.IsKeyDown(Key.RightAlt)) combo.Add("RightAlt");
        if (Keyboard.IsKeyDown(Key.LWin)) combo.Add("LeftWin");
        if (Keyboard.IsKeyDown(Key.RWin)) combo.Add("RightWin");
        combo.Add(spec.Name);

        if (_recording == "tap") _tap = combo;
        else if (_recording == "hold") _hold = combo;
        else _double = combo;
        _recording = null;

        TapText.Text = _tap.Count == 0 ? "（无动作）" : string.Join("+", _tap);
        HoldText.Text = _hold.Count == 0 ? "（无动作）" : string.Join("+", _hold);
        DoubleKeysText.Text = _double.Count == 0 ? "（无动作）" : string.Join("+", _double);
        UpdateRecordButtons();
        RecordHint.Text = $"已录制：{string.Join("+", combo)}";
    }

    // ---------- 清空 / 开关 / 阈值 ----------

    private void OnClearTapClick(object sender, RoutedEventArgs e)
    {
        _tap.Clear();
        TapText.Text = "（无动作）";
        RecordHint.Text = "点按已清空（无动作）。";
    }

    private void OnClearHoldClick(object sender, RoutedEventArgs e)
    {
        _hold.Clear();
        HoldText.Text = "（无动作）";
        HoldCheck.IsChecked = false;
        RecordHint.Text = "长按已清空并停用。";
    }

    private void OnClearDoubleClick(object sender, RoutedEventArgs e)
    {
        _double.Clear();
        DoubleKeysText.Text = "（无动作）";
        DoubleCheck.IsChecked = false;
        RecordHint.Text = "双击已清空并停用。";
    }

    private void OnHoldToggle(object sender, RoutedEventArgs e)
    {
        UpdateHoldEnabled();
        UpdateSemantics();
    }

    private void OnDoubleToggle(object sender, RoutedEventArgs e)
    {
        UpdateDoubleEnabled();
        UpdateSemantics();
    }

    private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThresholdText is null) return;
        _threshold = (int)Math.Round(e.NewValue);
        UpdateThresholdText();
    }

    private void OnDoubleWindowChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DoubleWindowText is null) return;
        _doubleWindow = (int)Math.Round(e.NewValue);
        UpdateDoubleWindowText();
    }

    // ---------- 保存 / 取消 ----------

    private void ShowMessage(string text, string caption, MessageBoxImage image)
    {
        var owner = Window.GetWindow(this);
        if (owner is null)
            MessageBox.Show(text, caption, MessageBoxButton.OK, image);
        else
            MessageBox.Show(owner, text, caption, MessageBoxButton.OK, image);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Canceled?.Invoke();

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var holdEnabled = HoldCheck.IsChecked == true;
        if (holdEnabled && _hold.Count == 0)
        {
            ShowMessage("已启用长按，但还没有录制长按动作。\n请先录制组合键，或取消勾选“启用长按”。",
                "无法保存", MessageBoxImage.Warning);
            return;
        }
        var doubleEnabled = DoubleCheck.IsChecked == true;
        if (doubleEnabled && _double.Count == 0)
        {
            ShowMessage("已启用双击，但还没有录制双击动作。\n请先录制组合键，或取消勾选“启用双击”。",
                "无法保存", MessageBoxImage.Warning);
            return;
        }

        try
        {
            var original = File.Exists(_configPath) ? File.ReadAllText(_configPath) : "{}";
            var root = JsonNode.Parse(original) as JsonObject
                       ?? throw new InvalidDataException("config.json 顶层不是 JSON 对象。");

            if (root["bindings"] is not JsonObject bindings)
            {
                bindings = new JsonObject();
                root["bindings"] = bindings;
            }

            var binding = bindings[_keyId] as JsonObject ?? new JsonObject();
            binding["tap"] = new JsonArray(_tap.Select(n => (JsonNode?)n).ToArray());
            binding["hold"] = holdEnabled ? new JsonArray(_hold.Select(n => (JsonNode?)n).ToArray()) : null;
            binding["holdThresholdMs"] = _threshold;
            binding["double"] = doubleEnabled ? new JsonArray(_double.Select(n => (JsonNode?)n).ToArray()) : null;
            binding["doubleThresholdMs"] = _doubleWindow;
            bindings[_keyId] = binding;

            var json = root.ToJsonString(ConfigLoader.JsonOptions) + Environment.NewLine;

            // 保存前全量校验（与 CLI validate-config 同一套）
            AppConfig cfg;
            try
            {
                cfg = ConfigLoader.Deserialize(json);
            }
            catch (Exception ex)
            {
                ShowMessage("配置解析失败，未保存：\n" + ex.Message, "无法保存", MessageBoxImage.Error);
                return;
            }
            var (_, errors) = ConfigCompiler.Compile(cfg);
            if (errors.Count > 0)
            {
                ShowMessage("配置校验失败，未保存：\n" + string.Join("\n", errors.Take(8)),
                    "无法保存", MessageBoxImage.Error);
                return;
            }

            // 原子写回
            var tmp = _configPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _configPath, overwrite: true);

            var reloaded = TriggerHotReload();
            var summary = "点按: " + (_tap.Count == 0 ? "无动作" : string.Join("+", _tap))
                          + (holdEnabled
                              ? $"；长按: {string.Join("+", _hold)} @{_threshold}ms"
                              : "；无长按")
                          + (doubleEnabled
                              ? $"；双击: {string.Join("+", _double)} @{_doubleWindow}ms"
                              : "");
            Saved?.Invoke(summary, reloaded);
        }
        catch (Exception ex)
        {
            ShowMessage("保存失败：\n" + ex.Message, "无法保存", MessageBoxImage.Error);
        }
    }

    private static bool TriggerHotReload()
    {
        try
        {
            using var reloadEvent = EventWaitHandle.OpenExisting(ReloadEventName);
            reloadEvent.Set();
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }
}

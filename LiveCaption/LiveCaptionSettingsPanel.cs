using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WarningIsland.LiveCaption.Models;
using WarningIsland.LiveCaption.Services;

namespace WarningIsland.LiveCaption.Views;

/// <summary>
/// 「实时字幕」设置面板：并入国家预警设置页的「额外功能 → 实验性功能」里。
/// </summary>
public class LiveCaptionSettingsPanel : UserControl
{
    private static readonly string[] ModeNames =
    {
        "外部推送（HTTP，推荐）",
        "Windows 离线识别（实验性）",
        "演示字幕",
        "关闭",
        "方案 A：抓电脑播放声（回环，不用麦克风）",
        "方案 B：抓线路输入（Line In / USB 声卡，不用麦克风）"
    };

    private readonly ComboBox _modeBox = new() { Width = 260, ItemsSource = ModeNames };
    private readonly ComboBox _deviceBox = new() { Width = 260 };
    private static readonly string[] EngineNames = { "本地 Whisper（准确，需 Python）", "系统 SAPI（零依赖，准确率一般）" };
    private static readonly string[] ModelNames = { "tiny（最快，最不准）", "base（快）", "small（推荐）", "medium（准，占用大）" };
    private static readonly string[] ModelValues = { "tiny", "base", "small", "medium" };
    private readonly ComboBox _engineBox = new() { Width = 260, ItemsSource = EngineNames };
    private readonly ComboBox _modelBox = new() { Width = 260, ItemsSource = ModelNames };
    private readonly TextBox _promptBox = new() { Width = 260, Watermark = "如：岳阳楼记，滕子京，谪守巴陵郡" };
    private readonly TextBlock _deviceHint = new() { FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap };
    private readonly NumericUpDown _portBox = new() { Width = 160, Minimum = 1024, Maximum = 65535, Increment = 1 };
    private readonly NumericUpDown _historyBox = new() { Width = 160, Minimum = 1, Maximum = 5, Increment = 1 };
    private readonly NumericUpDown _fontSizeBox = new() { Width = 160, Minimum = 14, Maximum = 72, Increment = 2 };
    private readonly NumericUpDown _autoClearBox = new() { Width = 160, Minimum = 3, Maximum = 120, Increment = 1 };
    private readonly Slider _opacitySlider = new() { Width = 220, Minimum = 0, Maximum = 1 };
    private readonly TextBlock _statusText = new() { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _endpointText = new() { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private bool _loading;

    public LiveCaptionSettingsPanel()
    {
        LoadFromSettings();
        HookEvents();

        var panel = new StackPanel
        {
            Spacing = 4,
            MaxWidth = 820,
            Margin = new Thickness(24, 16, 24, 24)
        };

        panel.Children.Add(SectionHeader("字幕来源"));
        panel.Children.Add(Row("来源", "字幕从哪里来。电脑在放音视频就用方案 A；讲台有扩声/录播系统就用方案 B；都没有就用外部推送。", _modeBox));
        panel.Children.Add(Row("采集设备", "留空用系统默认。方案 A 选播放设备（抓它放出的声音），方案 B 选录音设备（线路输入/USB 声卡）。", _deviceBox));
        panel.Children.Add(_deviceHint);
        panel.Children.Add(Row("识别引擎", "决定谁来把声音转成文字。Whisper 准确得多，但要机器上装了 Python 和 faster-whisper；SAPI 零依赖但错字多。", _engineBox));
        panel.Children.Add(Row("Whisper 模型", "small 是准确率和速度的平衡点；机器慢就 base，机器强可以 medium。首次切换会自动下载模型。", _modelBox));
        panel.Children.Add(Row("专业词提示", "把这节课的课文名、人名、地名、术语写进去（逗号分隔），专有名词准确率提升非常明显。改了会重启识别。", _promptBox));
        panel.Children.Add(Row("监听端口", "外部推送使用的本机端口，只监听 127.0.0.1，不会暴露到局域网。", _portBox));
        panel.Children.Add(_endpointText);
        panel.Children.Add(Row("连接状态", "启动后如果失败，详情见日志文件（页面底部有路径）。", _statusText));

        panel.Children.Add(SectionHeader("显示"));
        panel.Children.Add(Row("同时显示条数", "包含当前句在内，最多显示几条字幕。", _historyBox));
        panel.Children.Add(Row("当前句字号", "主界面上当前句的文字大小。历史句按比例自动缩小。", _fontSizeBox));
        panel.Children.Add(Row("背景不透明度", "字幕条黑色底板的深浅，0 为全透明。", _opacitySlider));
        panel.Children.Add(Row("自动清空", "超过这么多秒没有新字幕就自动清空，避免旧内容一直挂在屏幕上。", _autoClearBox));

        panel.Children.Add(SectionHeader("调试"));
        var testButton = new Button { Content = "推送一条测试字幕" };
        testButton.Click += (_, _) => CaptionHub.Current.Push("这是一条测试字幕，用来检查字号和背景是否合适。", true);
        panel.Children.Add(Row("测试", "不接任何语音识别也能先看效果。", testButton));

        var clearButton = new Button { Content = "清空字幕" };
        clearButton.Click += (_, _) => CaptionHub.Current.Clear();
        panel.Children.Add(Row("清空", "立刻清掉主界面上正在显示的字幕。", clearButton));

        panel.Children.Add(new TextBlock
        {
            Text = $"日志文件：{Log.LogFilePath}",
            FontSize = 12,
            Opacity = 0.55,
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        Content = new ScrollViewer
        {
            Content = panel
        };

        AttachedToVisualTree += (_, _) =>
        {
            UpdateStatus();
            UpdateEndpoint();
            _statusTimer.Start();
        };
        DetachedFromVisualTree += (_, _) => _statusTimer.Stop();

        _statusTimer.Tick += (_, _) => UpdateStatus();
    }

    private LiveCaptionSettings? Cfg => CaptionHost.Settings;

    private const string DefaultDeviceLabel = "（系统默认设备）";

    /// <summary>按当前来源刷新采集设备下拉框。</summary>
    private void LoadDevices()
    {
        var mode = Cfg?.SourceMode ?? CaptionSourceMode.Off;
        var items = new List<string> { DefaultDeviceLabel };
        string hint;

        if (mode == CaptionSourceMode.Loopback)
        {
            items.AddRange(AudioCaptureCaptionSource.GetRenderDeviceNames());
            hint = "方案 A 抓的是「播放设备」的声音：电脑放什么，字幕就跟什么。老师现场讲话不会被识别。";
        }
        else if (mode == CaptionSourceMode.LineIn)
        {
            items.AddRange(AudioCaptureCaptionSource.GetCaptureDeviceNames());
            hint = "方案 B 抓的是「录音设备」：把调音台/录播主机的音频输出接到 Line In 或 USB 声卡后，在这里选中它。";
        }
        else
        {
            hint = "只有方案 A / 方案 B 需要选择采集设备，其它来源忽略这一项。";
        }

        _loading = true;
        _deviceBox.ItemsSource = items;

        var current = Cfg?.CaptureDeviceName;
        var match = string.IsNullOrWhiteSpace(current)
            ? DefaultDeviceLabel
            : items.FirstOrDefault(i => i.Contains(current, StringComparison.OrdinalIgnoreCase)) ?? DefaultDeviceLabel;
        _deviceBox.SelectedItem = match;
        _loading = false;

        _deviceHint.Text = hint;
    }

    private void HookEvents()
    {
        _modeBox.SelectionChanged += (_, _) =>
        {
            if (_loading || Cfg == null || _modeBox.SelectedIndex < 0)
                return;
            Cfg.SourceMode = (CaptionSourceMode)_modeBox.SelectedIndex;
            LoadDevices();
        };

        _deviceBox.SelectionChanged += (_, _) =>
        {
            if (_loading || Cfg == null)
                return;
            var selected = _deviceBox.SelectedItem as string;
            Cfg.CaptureDeviceName = selected is null || selected == DefaultDeviceLabel ? "" : selected;
        };

        _engineBox.SelectionChanged += (_, _) =>
        {
            if (_loading || Cfg == null || _engineBox.SelectedIndex < 0)
                return;
            Cfg.AsrEngine = _engineBox.SelectedIndex == 0 ? AsrEngine.Whisper : AsrEngine.Sapi;
        };

        _modelBox.SelectionChanged += (_, _) =>
        {
            if (_loading || Cfg == null || _modelBox.SelectedIndex < 0)
                return;
            Cfg.WhisperModel = ModelValues[_modelBox.SelectedIndex];
        };

        _promptBox.TextChanged += (_, _) =>
        {
            if (_loading || Cfg == null)
                return;
            Cfg.WhisperPrompt = _promptBox.Text ?? "";
        };

        _portBox.ValueChanged += (_, _) =>
        {
            if (_loading || Cfg == null || _portBox.Value == null)
                return;
            Cfg.ListenPort = (int)_portBox.Value.Value;
            UpdateEndpoint();
        };

        _historyBox.ValueChanged += (_, _) =>
        {
            if (_loading || Cfg == null || _historyBox.Value == null)
                return;
            Cfg.HistoryCount = (int)_historyBox.Value.Value;
        };

        _fontSizeBox.ValueChanged += (_, _) =>
        {
            if (_loading || Cfg == null || _fontSizeBox.Value == null)
                return;
            Cfg.FontSize = (double)_fontSizeBox.Value.Value;
        };

        _autoClearBox.ValueChanged += (_, _) =>
        {
            if (_loading || Cfg == null || _autoClearBox.Value == null)
                return;
            Cfg.AutoClearSeconds = (int)_autoClearBox.Value.Value;
        };

        _opacitySlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty || _loading || Cfg == null)
                return;
            Cfg.BackgroundOpacity = _opacitySlider.Value;
        };
    }

    private void LoadFromSettings()
    {
        var cfg = Cfg ?? new LiveCaptionSettings();

        _loading = true;
        _modeBox.SelectedIndex = (int)cfg.SourceMode;
        _portBox.Value = cfg.ListenPort;
        _historyBox.Value = cfg.HistoryCount;
        _fontSizeBox.Value = (decimal)cfg.FontSize;
        _opacitySlider.Value = cfg.BackgroundOpacity;
        _autoClearBox.Value = cfg.AutoClearSeconds;
        _engineBox.SelectedIndex = cfg.AsrEngine == AsrEngine.Whisper ? 0 : 1;
        var modelIndex = Array.IndexOf(ModelValues, cfg.WhisperModel);
        _modelBox.SelectedIndex = modelIndex >= 0 ? modelIndex : 1;
        _promptBox.Text = cfg.WhisperPrompt;
        _loading = false;

        LoadDevices();
    }

    private void UpdateEndpoint()
    {
        var port = Cfg?.ListenPort ?? 8987;
        _endpointText.Text =
            $"推送地址：POST http://127.0.0.1:{port}/caption    " +
            "请求体：{\"text\":\"字幕内容\",\"final\":true}";
    }

    private void UpdateStatus()
    {
        var mode = Cfg?.SourceMode ?? CaptionSourceMode.Off;
        if (mode == CaptionSourceMode.Off)
        {
            _statusText.Text = "当前：已关闭";
            _statusText.Foreground = Brushes.Gray;
            return;
        }

        var error = CaptionHost.LastError;
        _statusText.Text = error is null
            ? $"当前：{CaptionHost.CurrentSourceName} 运行中"
            : $"当前：{CaptionHost.CurrentSourceName}{Environment.NewLine}⚠ {error}";
        _statusText.Foreground = error is null ? Brushes.Gray : Brushes.OrangeRed;
    }

    private static TextBlock SectionHeader(string text) => new()
    {
        Text = text,
        FontSize = 13,
        FontWeight = FontWeight.SemiBold,
        Opacity = 0.55,
        Margin = new Thickness(0, 18, 0, 8)
    };

    private static Control Row(string header, string description, Control right)
    {
        var text = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = header, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = description,
                    FontSize = 12,
                    Opacity = 0.6,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(16, 0, 0, 0);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 0, 0, 14)
        };
        grid.Children.Add(text);
        Grid.SetColumn(text, 0);
        grid.Children.Add(right);
        Grid.SetColumn(right, 1);

        return grid;
    }
}



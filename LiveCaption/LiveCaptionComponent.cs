using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using WarningIsland.LiveCaption.Services;

namespace WarningIsland.LiveCaption.Controls;

/// <summary>
/// 主界面「实时字幕」组件：显示最近几条字幕，最新一条大字号高亮。
/// 界面完全用 C# 构建，避免额外 XAML 资源依赖，样式由插件设置控制。
/// </summary>
[ComponentInfo(
    "8F3C2A51-6B7E-4D2C-9A11-5E7C2B90D4A1",
    "实时字幕",
    "\uE7F4",
    "显示语音识别的实时字幕，需要配合字幕来源使用。")]
public class LiveCaptionComponent : ComponentBase
{
    private readonly TextBlock _historyText;
    private readonly TextBlock _currentText;
    private readonly Border _root;
    private bool _hooked;

    public LiveCaptionComponent()
    {
        _historyText = new TextBlock
        {
            FontSize = 16,
            Opacity = 0.62,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            IsVisible = false
        };

        _currentText = new TextBlock
        {
            FontSize = 30,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center
        };

        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(_historyText);
        panel.Children.Add(_currentText);

        _root = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18, 10, 18, 12),
            Child = panel,
            IsVisible = false
        };

        Content = _root;
        MinWidth = 360;

        AttachedToVisualTree += (_, _) => Hook();
        DetachedFromVisualTree += (_, _) => Unhook();

        // 主界面每条行高有限（约 45px），组件随实际高度自动缩放字号、决定是否显示历史句
        SizeChanged += (_, _) =>
        {
            ApplyStyle();
            Refresh();
        };
    }

    private void Hook()
    {
        if (_hooked)
            return;
        _hooked = true;

        Log.Write("[组件] 已挂到主界面");

        CaptionHub.Current.LinePushed += OnLinePushed;
        CaptionHub.Current.Cleared += OnCleared;

        if (CaptionHost.Settings != null)
            CaptionHost.Settings.PropertyChanged += OnSettingsChanged;

        ApplyStyle();
        Refresh();
    }

    private void Unhook()
    {
        if (!_hooked)
            return;
        _hooked = false;

        CaptionHub.Current.LinePushed -= OnLinePushed;
        CaptionHub.Current.Cleared -= OnCleared;

        if (CaptionHost.Settings != null)
            CaptionHost.Settings.PropertyChanged -= OnSettingsChanged;
    }

    private void OnLinePushed(Models.SubtitleLine line) => Dispatcher.UIThread.Post(Refresh);

    private void OnCleared() => Dispatcher.UIThread.Post(Refresh);

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => Dispatcher.UIThread.Post(() =>
        {
            ApplyStyle();
            Refresh();
        });

    private void ApplyStyle()
    {
        var settings = CaptionHost.Settings;
        var fontSize = settings?.FontSize ?? 30;
        var opacity = settings?.BackgroundOpacity ?? 0.6;

        // 行高只有 40~50px 时按可用高度收字号，避免被主界面窗口裁掉下半截
        var height = Bounds.Height;
        var tight = height > 8 && height < 72;
        if (tight)
            fontSize = Math.Min(fontSize, Math.Max(13, height * 0.52));

        _root.Padding = tight ? new Thickness(14, 2, 14, 3) : new Thickness(18, 10, 18, 12);
        _currentText.FontSize = fontSize;
        _historyText.FontSize = Math.Max(11, fontSize * 0.52);
        _root.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), 0, 0, 0));
    }

    private void Refresh()
    {
        var settings = CaptionHost.Settings;
        var height = Bounds.Height;
        var tight = height > 8 && height < 72;
        var count = tight ? 1 : Math.Clamp(settings?.HistoryCount ?? 2, 1, 5);

        var lines = CaptionHub.Current.Snapshot();
        if (lines.Count == 0)
        {
            _root.IsVisible = false;
            _currentText.Text = string.Empty;
            _historyText.Text = string.Empty;
            return;
        }

        var take = Math.Min(count, lines.Count);
        var visible = lines.Skip(lines.Count - take).ToArray();

        _currentText.Text = visible[^1].Text;

        if (visible.Length > 1)
        {
            _historyText.Text = string.Join("\n", visible[..^1].Select(l => l.Text));
            _historyText.IsVisible = true;
        }
        else
        {
            _historyText.Text = string.Empty;
            _historyText.IsVisible = false;
        }

        _root.IsVisible = true;
    }
}


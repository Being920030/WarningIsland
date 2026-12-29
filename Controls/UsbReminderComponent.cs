using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Controls;
using ClassIsland.Core.Icons;
using WarningIsland.Models;
using WarningIsland.Services;

namespace WarningIsland.Controls;

/// <summary>
/// 主界面上的「U 盘下课提醒」组件：只在课间（下课休息时段）显示一行
/// 「下课时请注意拔下 U 盘」，上课与放学后自动隐藏，不占位置。
/// </summary>
[ComponentInfo(
    UsbReminderComponentIds.ComponentId,
    "U 盘下课提醒",
    "\ue7ba",
    "只在下课时显示「下课时请注意拔下 U 盘」，上课、放学后，以及 U 盘已拔出或没插盘时自动隐藏。")]
public class UsbReminderComponent : ComponentBase<UsbReminderSettings>
{
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#FFD93025"));

    private readonly IconText _icon;
    private readonly TextBlock _text;
    private readonly DispatcherTimer _tick;

    private static UsbReminderComponent? _instance;
    private DateTime _forceUntil;

    public UsbReminderComponent()
    {
        _instance = this;
        _icon = new IconText
        {
            Glyph = FluentIcons.WarningFilled,
            FontSize = Math.Max(10, CurrentFontSize() - 2),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = TextBrush
        };

        _text = new TextBlock
        {
            Text = "下课时请注意拔下 U 盘",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = CurrentFontSize(),
            FontWeight = FontWeight.SemiBold,
            Foreground = TextBrush,
            TextWrapping = TextWrapping.NoWrap
        };

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(_icon);
        panel.Children.Add(_text);

        Content = new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            Child = panel
        };

        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Apply();

        Apply();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LessonStateService.Instance?.Refresh();
        Apply();
        _tick.Start();
        PluginLog.Write("U 盘下课提醒组件已挂到主界面，当前课间 " +
                        (LessonStateService.Instance?.IsBreaking == true ? "是" : "否"));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _tick.Stop();
        if (ReferenceEquals(_instance, this))
        {
            _instance = null;
        }
    }

    /// <summary>设置页「预览」用：不管课程表，先显示一段时间，方便检查样式。</summary>
    public static void Preview(double seconds = 10)
    {
        if (_instance is null)
        {
            PluginLog.Write("预览下课提醒：主界面上还没有这个组件");
            return;
        }

        _instance._forceUntil = DateTime.Now.AddSeconds(seconds);
        _instance.Apply();
    }

    /// <summary>课间且插着 U 盘才露面；没插盘、盘已弹出，或上课/放学后都隐藏。</summary>
    private void Apply()
    {
        // 字号跟插件设置里的「字体大小」一致，和预警组件同口径，改了不用重启。
        var size = CurrentFontSize();
        if (Math.Abs(_text.FontSize - size) > 0.1)
        {
            _text.FontSize = size;
            _icon.FontSize = Math.Max(10, size - 2);
        }

        var force = DateTime.Now < _forceUntil;
        bool plugged;
        try
        {
            plugged = UsbWatchService.CurrentLetters().Length > 0;
        }
        catch
        {
            plugged = false;
        }

        var show = force || (plugged && LessonStateService.Instance?.IsBreaking == true);
        if (IsVisible != show)
        {
            IsVisible = show;
        }

        // 没有提示时连占位一起收起来；这一行没别的可见组件时，ClassIsland 会把整行收掉。
        PresenterAutoHide.SetHidden(this, !show);
    }

    private static double CurrentFontSize()
    {
        var size = PluginSettings.Current.FontSize;
        return size > 0 ? size : 16;
    }
}

/// <summary>组件 ID 常量，注册和测试都从这里取。</summary>
public static class UsbReminderComponentIds
{
    public const string ComponentId = "6A1D2E74-58C3-4B90-9F21-77E4C0B5A8D2";
}

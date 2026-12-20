using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using WarningIsland.Models;
using WarningIsland.Services;

namespace WarningIsland.Controls;

/// <summary>
/// 主界面上的「天气预报」组件：显示「☀ 晴 12°C（8~16°C） · 出门记得带伞」，
/// 数据 15 分钟刷一次，位置用插件设置里的经纬度。
/// </summary>
[ComponentInfo(
    WeatherComponentIds.ComponentId,
    "天气预报",
    "\ue7ba",
    "显示本地天气预报和一句温馨提示，例如「☀ 晴 12°C（8~16°C） · 出门记得带伞」。")]
public class WeatherComponent : ComponentBase<WeatherSettings>
{
    private static readonly IBrush TipBrush = new SolidColorBrush(Color.Parse("#FF1E6FD9"));

    private readonly TextBlock _main;
    private readonly TextBlock _tip;
    private readonly StackPanel _panel;
    private readonly DispatcherTimer _tick;

    public WeatherComponent()
    {
        _main = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = CurrentFontSize(),
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.NoWrap
        };

        _tip = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = CurrentFontSize(),
            Margin = new Thickness(10, 0, 0, 0),
            Foreground = TipBrush,
            TextWrapping = TextWrapping.NoWrap
        };

        _panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        _panel.Children.Add(_main);
        _panel.Children.Add(_tip);

        Content = new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            Child = _panel
        };

        // 天气 15 分钟才变，这里 5 秒对一次文本，顺带跟上字号设置。
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _tick.Tick += (_, _) => Render();

        Render();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WeatherService.Updated += OnUpdated;
        Render();
        _tick.Start();
        PluginLog.Write("天气预报组件已挂到主界面");
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        WeatherService.Updated -= OnUpdated;
        _tick.Stop();
    }

    private void OnUpdated()
    {
        Dispatcher.UIThread.Post(Render);
    }

    private void Render()
    {
        var size = CurrentFontSize();
        if (Math.Abs(_main.FontSize - size) > 0.1)
        {
            _main.FontSize = size;
            _tip.FontSize = size;
        }

        var line = WeatherService.Line;
        if (_main.Text != line)
        {
            _main.Text = line;
        }

        var tip = WeatherService.Tip;
        if (_tip.Text != tip)
        {
            _tip.Text = tip;
            _tip.IsVisible = !string.IsNullOrWhiteSpace(tip);
        }
    }

    private static double CurrentFontSize()
    {
        var size = PluginSettings.Current.FontSize;
        return size > 0 ? size : 16;
    }

}

/// <summary>组件 ID 常量。</summary>
public static class WeatherComponentIds
{
    public const string ComponentId = "B92F4C61-7D38-4A5E-8C1B-3E6A90F27D54";
}

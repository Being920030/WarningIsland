using System;
using System.Collections.Generic;
using System.Linq;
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
/// 主界面上的「国家预警」组件：有预警时按等级配色显示「大风蓝色预警 · 上海市浦东新区」，
/// 多条时轮播；没有预警显示灰色「无预警」。
/// </summary>
[ComponentInfo(
    WarningComponentIds.ComponentId,
    "国家预警",
    "\ue7ba",
    "显示本地气象预警信号。数据来自中国气象局公开预警接口，按等级配色，多条自动轮播。")]
public class WarningComponent : ComponentBase<WarningSettings>
{
    private static readonly IBrush RedBrush = new SolidColorBrush(Color.Parse("#FFD93025"));
    private static readonly IBrush OrangeBrush = new SolidColorBrush(Color.Parse("#FFE06C00"));
    private static readonly IBrush YellowBrush = new SolidColorBrush(Color.Parse("#FFB8860B"));
    private static readonly IBrush BlueBrush = new SolidColorBrush(Color.Parse("#FF1E6FD9"));
    private static readonly IBrush NoneBrush = new SolidColorBrush(Color.Parse("#FF9AA0A6"));

    private readonly IconText _icon;
    private readonly TextBlock _text;
    private readonly StackPanel _content;
    private readonly Border _container;
    private readonly DispatcherTimer _rotate;
    private readonly DispatcherTimer _autoHide;

    private IReadOnlyList<WarningItem> _items = Array.Empty<WarningItem>();
    private int _index;

    public WarningComponent()
    {
        _icon = new IconText
        {
            Glyph = FluentIcons.WarningFilled,
            FontSize = 16,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = NoneBrush,
            IsVisible = false
        };

        _text = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            MaxWidth = 820,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        _content.Children.Add(_icon);
        _content.Children.Add(_text);

        _container = new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            Child = _content
        };

        Content = _container;

        // 多条预警轮流显示
        _rotate = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _rotate.Tick += (_, _) =>
        {
            if (_items.Count <= 1)
            {
                return;
            }

            _index = (_index + 1) % _items.Count;
            Render();
        };

        // 布局被重新下发（集控、改组件设置）时 presenter 会重建，这里每秒把「无预警就收起」按回来。
        _autoHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _autoHide.Tick += (_, _) => SyncHidden();

        Render();
        PluginLog.Write("预警组件实例已创建");
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WarningService.Updated += OnUpdated;
        Apply(WarningService.Current);
        _autoHide.Start();
        PluginLog.Write("国家预警组件已挂到主界面");
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        WarningService.Updated -= OnUpdated;
        _rotate.Stop();
        _autoHide.Stop();
    }

    private void OnUpdated()
    {
        Dispatcher.UIThread.Post(() => Apply(WarningService.Current));
    }

    private void Apply(IReadOnlyList<WarningItem> items)
    {
        _items = items ?? Array.Empty<WarningItem>();
        _index = 0;
        Render();

        if (_items.Count > 1)
        {
            _rotate.Start();
        }
        else
        {
            _rotate.Stop();
        }
    }

    private void Render()
    {
        var s = PluginSettings.Current;
        var fontSize = s.FontSize > 0 ? s.FontSize : 16;

        if (_items.Count == 0)
        {
            _icon.IsVisible = false;
            // 无预警时用主题默认字号，和主界面其他组件保持一致
            _text.ClearValue(TextBlock.FontSizeProperty);
            _text.FontWeight = FontWeight.Normal;
            _text.Foreground = NoneBrush;

            if (s.HideWhenNone)
            {
                _container.IsVisible = false;
                SyncHidden();
                return;
            }

            _container.IsVisible = true;
            _text.Text = WarningService.LastRefresh == null ? "正在获取预警…" : "无预警";
            SyncHidden();
            return;
        }

        var item = _items[Math.Clamp(_index, 0, _items.Count - 1)];
        var brush = BrushFor(item.Level, s.TextColor);

        _container.IsVisible = true;
        _icon.IsVisible = true;
        _icon.Foreground = brush;
        _text.FontSize = fontSize;
        _text.FontWeight = FontWeight.SemiBold;
        _text.Foreground = brush;
        _text.Text = s.CompactMode
            ? CompactLine(item)
            : s.ShowArea && !string.IsNullOrWhiteSpace(item.Area)
                ? $"{item.ShortText} · {item.Area}"
                : item.ShortText;

        SyncHidden();
    }

    /// <summary>
    /// 没有预警、并且开着「无预警时隐藏」时，把组件连占位一起收起来；
    /// 同一行没有别的可见组件时，ClassIsland 会把整行也收掉。
    /// </summary>
    private void SyncHidden()
    {
        var s = PluginSettings.Current;
        PresenterAutoHide.SetHidden(this, _items.Count == 0 && s.HideWhenNone);
    }

    /// <summary>精简界面：只要类型 + 等级 + 区县，例如「低温黄色 · 浦东新区」。</summary>
    private static string CompactLine(WarningItem item)
    {
        var area = WarningItem.ShortAreaOf(item.Area);
        return area.Length > 0 ? $"{item.CompactText} · {area}" : item.CompactText;
    }

    private static IBrush BrushFor(WarningLevel level, string? mode)
    {
        return (mode ?? "Level") switch
        {
            "Red" => RedBrush,
            "Yellow" => YellowBrush,
            _ => BrushOf(level)
        };
    }

    private static IBrush BrushOf(WarningLevel level) => level switch
    {
        WarningLevel.Red => RedBrush,
        WarningLevel.Orange => OrangeBrush,
        WarningLevel.Yellow => YellowBrush,
        WarningLevel.Blue => BlueBrush,
        _ => NoneBrush
    };
}

/// <summary>组件标识。</summary>
public static class WarningComponentIds
{
    public const string ComponentId = "7C3A1D92-5E4B-4F27-9A61-2B8D4E7C1F33";
}

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace WarningIsland.Views;

/// <summary>
/// U 盘插拔的独立提示窗：屏幕中央一张卡片，带标题、关闭叉、正文与「确定」，
/// 不走 ClassIsland 的通知队列，也不遮挡主界面轮播。
/// </summary>
internal sealed class UsbPromptWindow : Window
{
    private static UsbPromptWindow? _current;

    private readonly DispatcherTimer _timer;
    private readonly double _seconds;

    private UsbPromptWindow(string title, string body, double seconds)
    {
        _seconds = seconds;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };

        var dark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

        var cardBg = dark ? Color.Parse("#242424") : Colors.White;
        var cardBorder = dark ? Color.Parse("#3A3A3A") : Color.Parse("#DCDCDC");
        var titleColor = dark ? Color.Parse("#F2F2F2") : Color.Parse("#1A1A1A");
        var bodyColor = dark ? Color.Parse("#C8C8C8") : Color.Parse("#3C3C3C");
        var lineColor = dark ? Color.Parse("#3A3A3A") : Color.Parse("#EDEDED");
        var btnBg = dark ? Color.Parse("#2E2E2E") : Color.Parse("#F5F5F5");
        var btnBorder = dark ? Color.Parse("#464646") : Color.Parse("#C9C9C9");
        var btnText = dark ? Color.Parse("#EDEDED") : Color.Parse("#202020");
        var closeColor = dark ? Color.Parse("#9A9A9A") : Color.Parse("#8A8A8A");

        Width = 420;
        MinHeight = 205;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Title = title;

        var close = new Button
        {
            Content = "✕",
            FontSize = 13,
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(closeColor),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        close.Click += (_, _) => Close();

        var header = new Grid
        {
            Margin = new Thickness(20, 14, 10, 12),
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(titleColor),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(close, 1);
        header.Children.Add(titleText);
        header.Children.Add(close);

        var divider = new Border
        {
            Height = 1,
            Background = new SolidColorBrush(lineColor)
        };

        var bodyText = new TextBlock
        {
            Text = body,
            FontSize = 14,
            LineHeight = 24,
            Foreground = new SolidColorBrush(bodyColor),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(24, 22, 24, 22)
        };

        var ok = new Button
        {
            Content = "确定",
            FontSize = 13,
            Padding = new Thickness(26, 7),
            Background = new SolidColorBrush(btnBg),
            BorderBrush = new SolidColorBrush(btnBorder),
            BorderThickness = new Thickness(1),
            Foreground = new SolidColorBrush(btnText),
            CornerRadius = new CornerRadius(4),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        ok.Click += (_, _) => Close();

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(20, 0, 20, 18)
        };
        footer.Children.Add(ok);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(divider);
        if (!string.IsNullOrWhiteSpace(body))
        {
            stack.Children.Add(bodyText);
        }
        else
        {
            // 只有标题时留一段空白，让「确定」沉到底部，卡片不至于挤成一条。
            stack.Children.Add(new Border { Height = 70 });
        }
        stack.Children.Add(footer);

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(cardBg),
            BorderBrush = new SolidColorBrush(cardBorder),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 10 36 0 #33000000"),
            Child = stack
        };
        card.Opacity = CurrentOpacity();
        Content = card;

        _timer.Tick += (_, _) => Close();
        // 弹出来就开始计时，到点自动关，鼠标停在上面也不 prolong。
        Opened += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromSeconds(_seconds);
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            if (ReferenceEquals(_current, this))
            {
                _current = null;
            }
        };
    }

    /// <summary>设置里的卡片不透明度，没设过就按 0.88。</summary>
    private static double CurrentOpacity()
    {
        var value = Models.PluginSettings.Current.UsbPromptOpacity;
        return value <= 0 ? 0.88 : Math.Clamp(value, 0.3, 1);
    }

    /// <summary>设置页拖滑条时，让正在显示的卡片立刻跟着变透明。</summary>
    public static void ApplyOpacity(double value)
    {
        if (_current?.Content is Visual visual)
        {
            visual.Opacity = Math.Clamp(value, 0.3, 1);
        }
    }

    /// <summary>弹出提示；已有旧窗口先关掉，避免叠成一摞。</summary>
    public static void Show(string title, string body, double seconds)
    {
        void Open()
        {
            try
            {
                _current?.Close();
                _current = null;

                var window = new UsbPromptWindow(title, body, seconds);
                _current = window;
                window.Show();
                window.Activate();
            }
            catch (Exception ex)
            {
                Services.PluginLog.Write("U 盘提示窗打开失败：" + ex.Message);
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Open();
        }
        else
        {
            Dispatcher.UIThread.Post(Open);
        }
    }
}

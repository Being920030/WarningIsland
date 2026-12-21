using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Enums.SettingsWindow;
using WarningIsland.Models;
using WarningIsland.Services;

namespace WarningIsland.Views;

/// <summary>
/// 插件设置页：数据源、地区过滤、显示样式、刷新节奏全在这里，改完即时保存。
/// </summary>
[SettingsPageInfo(
    "doubao.warning.island.settings",
    "国家预警",
    "\ue7ba",
    "\ue7ba",
    SettingsPageCategory.External)]
public class WarningSettingsPage : SettingsPageBase
{
    private static readonly IBrush Divider = new SolidColorBrush(Color.Parse("#22808080"));
    private bool _loading;

    public WarningSettingsPage()
    {
        var settings = PluginSettings.Current;
        _loading = true;

        var root = new StackPanel
        {
            Spacing = 0,
            Margin = new Thickness(20, 14, 0, 24),
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        root.Children.Add(new TextBlock
        {
            Text = "国家预警",
            FontSize = 24,
            FontWeight = FontWeight.SemiBold
        });
        root.Children.Add(new TextBlock
        {
            Text = "从中国气象局的公开预警接口读取本地气象预警信号，按等级配色显示在主界面组件上。只读取公开页面，不修改任何第三方程序。",
            FontSize = 13,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 8)
        });

        root.Children.Add(SectionTitle("数据源"));

        var sourceBox = new ComboBox
        {
            ItemsSource = SourceCatalog.All,
            SelectedItem = SourceCatalog.Find(settings.Source),
            Width = 260,
            VerticalAlignment = VerticalAlignment.Center
        };
        sourceBox.SelectionChanged += (_, _) =>
        {
            if (_loading || sourceBox.SelectedItem is not SourceOption option)
            {
                return;
            }

            settings.Source = option.Value;
            settings.Save();
            PluginLog.Write("数据源改为「" + option.Label + "」，正在刷新");
            _ = WarningService.Instance?.RefreshAsync(false);
        };
        root.Children.Add(Row("预警数据源",
            "自动：两边的预警都拉一遍，哪边命中你选的地区就用哪边；两边都有时以国家应急广播为主、中国天气网补充。",
            sourceBox));

        root.Children.Add(SectionTitle("地区"));

        var currentCity = CityCatalog.FindCity(settings.RegionCity);
        var cityBox = new ComboBox
        {
            ItemsSource = CityCatalog.All,
            SelectedItem = currentCity,
            Width = 200,
            VerticalAlignment = VerticalAlignment.Center
        };
        var districtBox = new ComboBox
        {
            ItemsSource = currentCity.Districts,
            SelectedItem = CityCatalog.FindDistrict(currentCity, settings.RegionDistrict),
            Width = 150,
            VerticalAlignment = VerticalAlignment.Center
        };

        void Reselect()
        {
            if (_loading) return;
            _ = WarningService.Instance?.RefreshAsync(false);
        }

        cityBox.SelectionChanged += (_, _) =>
        {
            if (_loading || cityBox.SelectedItem is not CityOption city)
            {
                return;
            }

            _loading = true;
            districtBox.ItemsSource = city.Districts;
            districtBox.SelectedIndex = 0;
            _loading = false;

            settings.RegionCity = city.Display;
            settings.RegionDistrict = city.Districts[0].Display;
            settings.Save();
            PluginLog.Write("地区改为「" + city.Display + "」，正在刷新");
            Reselect();
        };
        districtBox.SelectionChanged += (_, _) =>
        {
            if (_loading || districtBox.SelectedItem is not DistrictOption district)
            {
                return;
            }

            settings.RegionDistrict = district.Display;
            settings.Save();
            Reselect();
        };

        var regionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        regionRow.Children.Add(cityBox);
        regionRow.Children.Add(districtBox);
        root.Children.Add(Row("地区", "先选城市再选区；区选「全市」就是整个城市。选「不限地区」显示全国。",
            regionRow));

        root.Children.Add(Row("再按经纬度距离过滤",
            "开启后只保留你所在位置附近若干公里内发布的预警，适合关键字命中太宽的情况。",
            Toggle(settings.UseGeoFilter, v => { settings.UseGeoFilter = v; settings.Save(); })));

        var lat = Num((decimal)settings.Latitude, -90, 90, 0.0001m, "0.####", 120, v =>
        {
            settings.Latitude = (double)v;
            settings.Save();
        });
        root.Children.Add(Row("纬度", "例如上海约 31.23。", lat));

        var lon = Num((decimal)settings.Longitude, -180, 180, 0.0001m, "0.####", 120, v =>
        {
            settings.Longitude = (double)v;
            settings.Save();
        });
        root.Children.Add(Row("经度", "例如上海约 121.47。", lon));

        var locateStatus = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.7,
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Text = "位置按网络出口 IP 估算，校园网可能只能精确到城市；下面的纬度、经度仍可随时手改。"
        };

        var locateButton = new Button { Content = "自动定位坐标", Padding = new Thickness(18, 6) };
        locateButton.Click += async (_, _) =>
        {
            locateButton.IsEnabled = false;
            locateStatus.Text = "正在定位…";
            try
            {
                var result = await GeoLocator.LocateAsync();
                if (result.Ok)
                {
                    settings.Latitude = result.Latitude;
                    settings.Longitude = result.Longitude;
                    settings.Save();
                    lat.Value = (decimal)result.Latitude;
                    lon.Value = (decimal)result.Longitude;
                    locateStatus.Text = $"已定位到 {result.Place}（{result.Latitude:0.####}, {result.Longitude:0.####}）";
                    _ = WarningService.Instance?.RefreshAsync(false);
                }
                else
                {
                    locateStatus.Text = "定位失败：" + result.Error + "。可以直接手填下面的经纬度。";
                }
            }
            catch (Exception ex)
            {
                locateStatus.Text = "定位出错：" + ex.Message;
            }
            finally
            {
                locateButton.IsEnabled = true;
            }
        };

        root.Children.Add(Row("自动定位坐标", "点一下按当前网络估算经纬度，省得自己查地图。", locateButton));
        root.Children.Add(Row("启动时自动定位",
            "打开后每次启动 ClassIsland 都会重新估一次，坐标变了会覆盖手填值并立即刷新；关掉就只用手填的坐标。",
            Toggle(settings.AutoLocate, v => { settings.AutoLocate = v; settings.Save(); })));
        root.Children.Add(locateStatus);

        var radius = Num(settings.RadiusKm, 1, 500, 1, "0", 120, v =>
        {
            settings.RadiusKm = (int)v;
            settings.Save();
        });
        root.Children.Add(Row("半径（公里）", "距离过滤的范围，默认 40 公里。", radius));

        root.Children.Add(SectionTitle("显示"));

        var colorBox = new ComboBox
        {
            ItemsSource = new List<ColorOption>
            {
                new(TextColorMode.Level),
                new(TextColorMode.Red),
                new(TextColorMode.Yellow)
            },
            SelectedIndex = settings.TextColor switch
            {
                "Red" => 1,
                "Yellow" => 2,
                _ => 0
            },
            Width = 260,
            VerticalAlignment = VerticalAlignment.Center
        };
        colorBox.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (colorBox.SelectedItem is ColorOption option)
            {
                settings.TextColor = option.Mode.ToString();
                settings.Save();
            }
        };
        root.Children.Add(Row("文字颜色",
            "按等级时红橙黄蓝各用各的颜色；也可以固定成红色或黄色，看板上更醒目。",
            colorBox));

        var fontSize = Num((decimal)settings.FontSize, 10, 40, 1, "0", 120, v =>
        {
            settings.FontSize = (double)v;
            settings.Save();
        });
        root.Children.Add(Row("字体大小", "预警正文的字号，默认 16，和主界面其他组件保持一致。", fontSize));

        var maxItems = Num(settings.MaxItems, 1, 6, 1, "0", 120, v =>
        {
            settings.MaxItems = (int)v;
            settings.Save();
        });
        root.Children.Add(Row("同时轮播几条", "命中的预警按等级排序后轮播显示，默认 3 条。", maxItems));

        root.Children.Add(Row("显示发布地区", "在预警后面带上「· 上海市浦东新区」这样的地区名。",
            Toggle(settings.ShowArea, v => { settings.ShowArea = v; settings.Save(); })));

        root.Children.Add(Row("无预警时隐藏组件", "关闭时没有预警会显示一行灰色「无预警」；打开则整段不显示。",
            Toggle(settings.HideWhenNone, v => { settings.HideWhenNone = v; settings.Save(); })));

        root.Children.Add(Row("新预警时弹提醒", "检测到本地新预警时，额外弹一次 ClassIsland 原生提醒。",
            Toggle(settings.NativeNotify, v => { settings.NativeNotify = v; settings.Save(); })));

        root.Children.Add(Row("自动放进主界面", "主界面里没有这个组件时自动插入到第一行，重启后生效。",
            Toggle(settings.AutoInsertComponent, v => { settings.AutoInsertComponent = v; settings.Save(); })));

        root.Children.Add(SectionTitle("地震"));

        root.Children.Add(Row("显示地震信息",
            "从中国地震台网的公开目录读取，按时间窗、震级、距离三个条件筛；颜色按震级：≥6 红、≥5 橙、≥4 黄、其余蓝。",
            Toggle(settings.UseQuake, v =>
            {
                settings.UseQuake = v;
                settings.Save();
                _ = WarningService.Instance?.RefreshAsync(false);
            })));

        var quakeMagnitude = Num((decimal)settings.QuakeMinMagnitude, 1, 9, 0.1m, "0.0", 120, v =>
        {
            settings.QuakeMinMagnitude = (double)v;
            settings.Save();
        });
        root.Children.Add(Row("最低震级", "默认 3.0，低于这个震级不显示。", quakeMagnitude));

        var quakeWindow = Num(settings.QuakeWindowMinutes, 5, 720, 5, "0", 120, v =>
        {
            settings.QuakeWindowMinutes = (int)v;
            settings.Save();
        });
        root.Children.Add(Row("时间窗（分钟）", "只显示最近这么多分钟内发生的地震，默认 30。", quakeWindow));

        var quakeRadius = Num(settings.QuakeRadiusKm, 50, 3000, 50, "0", 120, v =>
        {
            settings.QuakeRadiusKm = (int)v;
            settings.Save();
        });
        root.Children.Add(Row("距离半径（公里）",
            "以上面的经纬度为准，默认 500 公里内；想看全国就调大。", quakeRadius));

        root.Children.Add(Row("地震波到达倒计时",
            "用中国地震预警网（手机厂商系统级地震预警的同一数据源）算出「预计 N 秒后到达」，没有预警序列时自动退回中国地震台网目录。",
            Toggle(settings.UseEew, v =>
            {
                settings.UseEew = v;
                settings.Save();
                WarningService.Instance?.Restart();
                _ = WarningService.Instance?.RefreshAsync(false);
            })));

        var quakePoll = Num(settings.QuakePollSeconds, 5, 300, 5, "0", 120, v =>
        {
            settings.QuakePollSeconds = (int)v;
            settings.Save();
            WarningService.Instance?.Restart();
        });
        root.Children.Add(Row("地震轮询间隔（秒）",
            "只影响地震，默认 5 秒；倒计时只在震后几十秒内有效，慢一点会错过。气象等其他预警仍按下面的刷新间隔。", quakePoll));

        root.Children.Add(SectionTitle("更多类型"));

        root.Children.Add(Row("台风",
            "只显示中央气象台预报路径经过本区域的台风，形如「台风 查帕卡（2632）」；不经过就不显示。",
            Toggle(settings.UseTyphoon, v => { settings.UseTyphoon = v; settings.Save(); })));

        var typhoonRadius = Num(settings.TyphoonRadiusKm, 50, 3000, 50, "0", 120, v =>
        {
            settings.TyphoonRadiusKm = (int)v;
            settings.Save();
        });
        root.Children.Add(Row("台风路径半径（公里）",
            "预报点离本地最近距离在半径内才显示，默认 500 公里。", typhoonRadius));

        root.Children.Add(Row("地质灾害气象风险预警",
            "中央气象台每日发布的图文预警，按预警色显示；只保留和所选城市相关的，没有就不显示。",
            Toggle(settings.UseGeohazard, v => { settings.UseGeohazard = v; settings.Save(); })));

        var geohazardAge = Num(settings.GeohazardMaxAgeDays, 1, 30, 1, "0", 120, v =>
        {
            settings.GeohazardMaxAgeDays = (int)v;
            settings.Save();
        });
        root.Children.Add(Row("地质灾害有效期（天）",
            "预警稿发布超过这么多天就当过期不显示，默认 7 天。", geohazardAge));

        root.Children.Add(Row("空气重污染",
            "按上面的经纬度取实时 PM2.5，达到阈值才显示，形如「空气 PM2.5 168 · 上海市」。",
            Toggle(settings.UseAirQuality, v => { settings.UseAirQuality = v; settings.Save(); })));

        var airThreshold = Num(settings.AirPm25Threshold, 10, 500, 10, "0", 120, v =>
        {
            settings.AirPm25Threshold = (int)v;
            settings.Save();
        });
        root.Children.Add(Row("PM2.5 阈值",
            "默认 150（国内重度污染起点）；调到 115 会连中度污染一起报。", airThreshold));

        root.Children.Add(SectionTitle("数据"));

        var interval = Num(settings.RefreshSeconds, 60, 3600, 30, "0", 120, v =>
        {
            settings.RefreshSeconds = (int)v;
            settings.Save();
            WarningService.Instance?.Restart();
        });
        root.Children.Add(Row("刷新间隔（秒）",
            "默认 300 秒。接口返回全国预警，太频繁没必要，也对数据源不友好。", interval));

        var url = new TextBox
        {
            Text = settings.ProviderUrl,
            Width = 380,
            VerticalAlignment = VerticalAlignment.Center
        };
        url.TextChanged += (_, _) =>
        {
            if (_loading) return;
            settings.ProviderUrl = url.Text ?? "";
            settings.Save();
        };
        root.Children.Add(Row("天气网接口地址",
            "自动模式和「只用中国天气网」都会请求这个地址，一般不用改。", url));

        root.Children.Add(SectionTitle("自检"));

        var status = new TextBlock
        {
            Text = "",
            FontSize = 13,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var testNames = new[]
        {
            "气象预警（原文）", "地震", "台风（带预测）", "地质灾害", "空气重污染", "U盘插入提醒", "U盘弹出提醒"
        };
        var testBox = new ComboBox
        {
            ItemsSource = testNames,
            SelectedIndex = 0,
            Width = 170,
            VerticalAlignment = VerticalAlignment.Center
        };
        var testButton = new Button
        {
            Content = "发送测试",
            Padding = new Thickness(16, 6),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        testButton.Click += (_, _) =>
        {
            var index = Math.Clamp(testBox.SelectedIndex, 0, testNames.Length - 1);

            if (index is 5 or 6)
            {
                var letters = UsbWatchService.CurrentLetters();
                if (letters.Length == 0)
                {
                    letters = "E:";
                }

                WarningNotificationProvider.Instance?.ShowUsb(index == 5, letters);
                status.Text = "已发送测试：" + (index == 5 ? "U盘插入提醒" : "U盘弹出提醒") + "。";
                return;
            }

            var item = BuildTestWarning(index);
            WarningService.Instance?.InjectTest(item);
            WarningNotificationProvider.Instance?.ShowFor(item);
            status.Text = $"已发送测试：{item.ShortText}。组件会显示这条，下一次刷新自动恢复真实预警。";
        };

        var testPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        testPanel.Children.Add(testBox);
        testPanel.Children.Add(testButton);
        root.Children.Add(Row("发送测试",
            "弹出一条模拟预警，标题和正文都用原文样例；用来检查配色、轮播和原生提醒，不影响真实数据。",
            testPanel));

        var refreshButton = new Button
        {
            Content = "立即刷新",
            Padding = new Thickness(16, 6),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        refreshButton.Click += async (_, _) =>
        {
            status.Text = "刷新中…";
            var svc = WarningService.Instance;
            if (svc == null)
            {
                status.Text = "预警服务还没启动，重启 ClassIsland 试试。";
                return;
            }

            var (ok, message) = await svc.RefreshAsync(true);
            status.Text = ok
                ? "刷新成功：" + message + "。上次刷新 " + (WarningService.LastRefresh?.ToString("HH:mm:ss") ?? "-")
                : "刷新失败：" + message;
        };

        root.Children.Add(Row("立即刷新", "手动拉一次，验证地区设置和数据源是否正常。", refreshButton));
        root.Children.Add(status);

        root.Children.Add(SectionTitle("额外功能"));

        root.Children.Add(Row("U 盘插拔提醒",
            "插入或拔出 U 盘、移动硬盘时，在屏幕中央弹一张独立提示卡（插入提示注意黑板推拉以免损坏 U 盘和电脑接口，弹出时致谢）。" +
            "样式可在上面「自检 → 发送测试」里选「U盘插入提醒 / U盘弹出提醒」预览。" +
            UsbWatchService.DescribeCurrent(),
            Toggle(settings.NotifyUsb, v =>
            {
                settings.NotifyUsb = v;
                settings.Save();
                WarningNotificationProvider.Instance?.SyncUsb();
            })));

        var usbOpacity = new Slider
        {
            Minimum = 0.3,
            Maximum = 1,
            TickFrequency = 0.02,
            IsSnapToTickEnabled = true,
            Width = 220,
            Value = Math.Clamp(settings.UsbPromptOpacity <= 0 ? 0.88 : settings.UsbPromptOpacity, 0.3, 1),
            VerticalAlignment = VerticalAlignment.Center
        };
        var usbOpacityText = new TextBlock
        {
            Width = 46,
            VerticalAlignment = VerticalAlignment.Center,
            Text = (usbOpacity.Value * 100).ToString("0") + "%"
        };
        usbOpacity.PropertyChanged += (_, e) =>
        {
            if (e.Property?.Name != "Value")
            {
                return;
            }

            settings.UsbPromptOpacity = usbOpacity.Value;
            settings.Save();
            usbOpacityText.Text = (usbOpacity.Value * 100).ToString("0") + "%";
            UsbPromptWindow.ApplyOpacity(usbOpacity.Value);
        };
        var usbOpacityRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        usbOpacityRow.Children.Add(usbOpacity);
        usbOpacityRow.Children.Add(usbOpacityText);
        root.Children.Add(Row("提示卡透明度",
            "插入、弹出提示卡的透明程度，拖动即时生效；100% 为完全不透明，默认 88%。",
            usbOpacityRow));

        var previewReminder = new Button
        {
            Content = "预览 10 秒",
            Padding = new Thickness(18, 6)
        };
        previewReminder.Click += (_, _) =>
        {
            Controls.UsbReminderComponent.Preview(10);
            status.Text = "已让「U 盘下课提醒」组件显示 10 秒，没看到就先把组件加进主界面。";
        };
        root.Children.Add(Row("U 盘下课提醒（文本组件）",
            "课间且 U 盘还插着时才显示一行「下课时请注意拔下 U 盘」；U 盘已弹出或没插盘、上课与放学后都自动隐藏。" +
            "用法：主界面「添加组件」里选「U 盘下课提醒」。",
            previewReminder));

        root.Children.Add(Row("天气预报带温馨提示",
            "打开时天气后面跟一句蓝色提示（如「天冷了，记得添件衣服。」）；关掉只显示天气和温度，主界面更干净。",
            Toggle(settings.WeatherTip, v =>
            {
                settings.WeatherTip = v;
                settings.Save();
                Controls.WeatherComponent.ApplyTipSetting();
            })));

        // 原「实时字幕」插件已并入这里，做成可折叠的实验性功能，平时不占版面。
        root.Children.Add(new Expander
        {
            Header = "实验性功能：实时字幕",
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 12, 0, 0),
            Content = new LiveCaption.Views.LiveCaptionSettingsPanel()
        });

        _loading = false;
        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
    }

    /// <summary>设置页「发送测试」用的样例条目，文案按真实发布格式写。</summary>
    private static WarningItem BuildTestWarning(int index) => index switch
    {
        1 => WarningItem.FromQuake("test-quake", "上海市浦东新区", 4.2, "2026-12-19 10:00", 31.2304, 121.4737, "12秒"),
        2 => WarningItem.FromTyphoon("测试台风", "9999", "测试用示例", "预计24小时超强台风 距320公里", WarningLevel.Red),
        3 => WarningItem.FromGeohazard("海南东南部部分地区", WarningLevel.Yellow, "地质灾害气象风险预警",
            "自然资源部与中国气象局2026年12月18日18时联合发布地质灾害气象风险预警：预计，12月18日20时至19日20时，海南东南部部分地区发生地质灾害的气象风险较高（黄色预警）。"),
        4 => WarningItem.FromAir(168, "上海市浦东新区"),
        _ => new WarningItem
        {
            Id = "test-weather",
            Category = "weather",
            Kind = "大风",
            Title = "上海市浦东新区发布大风蓝色预警",
            Area = "上海市浦东新区",
            Publisher = "浦东新区气象台",
            PublishName = "大风",
            Summary = "浦东新区气象台2026年12月13日20时07分发布大风蓝色预警[Ⅳ级/一般]：预计未来24小时内，本区大部分街镇将出现陆地阵风6-7级，沿江沿海地区7-8级的偏北大风，请注意防范大风对高空作业、交通出行、设施农业等的不利影响。",
            Level = WarningLevel.Blue
        }
    };

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 17,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, 20, 0, 4)
    };

    private static Border Row(string title, string description, Control right)
    {
        var left = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center
        };
        left.Children.Add(new TextBlock { Text = title, FontSize = 15 });
        left.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 12,
            Opacity = 0.62,
            TextWrapping = TextWrapping.Wrap
        });

        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(16, 0, 0, 0);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);

        return new Border
        {
            Child = grid,
            Padding = new Thickness(0, 12),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = Divider
        };
    }

    private NumericUpDown Num(decimal value, double min, double max, decimal step, string format, double width,
        Action<decimal> onChanged)
    {
        var box = new NumericUpDown
        {
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Increment = step,
            FormatString = format,
            Value = value,
            Width = width
        };
        box.ValueChanged += (_, e) =>
        {
            if (_loading) return;
            onChanged(e.NewValue ?? value);
        };
        return box;
    }

    private static ToggleSwitch Toggle(bool value, Action<bool> onChanged)
    {
        var state = value;
        var box = new ToggleSwitch
        {
            IsChecked = value,
            OnContent = null,
            OffContent = null,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 0
        };
        // 只在用户真的改了状态时才写配置
        box.IsCheckedChanged += (_, _) =>
        {
            var current = box.IsChecked == true;
            if (current == state)
            {
                return;
            }

            state = current;
            onChanged(current);
        };
        return box;
    }
}

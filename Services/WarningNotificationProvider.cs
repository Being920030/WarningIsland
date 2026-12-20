using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using WarningIsland.Models;

namespace WarningIsland.Services;

/// <summary>
/// 预警处理入口：负责组件自动插入，并在出现新预警时（可选）补一次原生提醒。
/// </summary>
[NotificationProviderInfo(
    "9B4E6F12-3A7C-4D51-8E29-1C6B5A0D7F48",
    "国家预警",
    "\ue7ba",
    "从中国气象局公开接口获取本地气象预警，在 ClassIsland 主界面显示。")]
public class WarningNotificationProvider : NotificationProviderBase
{
    public static WarningNotificationProvider? Instance { get; private set; }

    private readonly PluginSettings _settings;
    private readonly ComponentInjector _injector;
    private readonly UsbWatchService _usb;

    public WarningNotificationProvider(PluginSettings settings, IComponentsService components, UsbWatchService usb)
    {
        Instance = this;
        _settings = settings;
        _injector = new ComponentInjector(components);
        _usb = usb;
        PluginLog.Write("预警处理入口已创建");

        WarningService.NewWarnings += OnNewWarnings;
        _usb.Changed += OnUsbChanged;
        SyncUsb();

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                _injector.Start();
            }
            catch (Exception ex)
            {
                PluginLog.Write("启动组件注入失败：" + ex);
            }
        });
    }

    /// <summary>按设置启停 U 盘监测。</summary>
    public void SyncUsb()
    {
        try
        {
            if (_settings.NotifyUsb)
            {
                _usb.Start();
            }
            else
            {
                _usb.Stop();
            }
        }
        catch (Exception ex)
        {
            PluginLog.Write("U 盘监测开关失败：" + ex.Message);
        }
    }

    private void OnUsbChanged(bool inserted, string drives)
    {
        try
        {
            if (!_settings.NotifyUsb)
            {
                return;
            }

            ShowUsb(inserted, drives);
        }
        catch (Exception ex)
        {
            PluginLog.Write("弹出 U 盘提醒失败：" + ex.Message);
        }
    }

    /// <summary>
    /// U 盘插入 / 拔出提醒。插入时照教室一体机的口径提醒注意黑板推拉、别掰坏插口；
    /// 拔出时提示可以安全拿走。设置页的「发送测试」也走这里。
    /// </summary>
    public void ShowUsb(bool inserted, string drives)
    {
        var suffix = string.IsNullOrWhiteSpace(drives) ? "" : "（" + drives.Trim() + "）";
        var title = (inserted ? "U盘已插入" : "U盘已拔出") + suffix;
        var body = inserted
            ? "请注意黑板的推拉，防止 U 盘和白板插口损坏；请小心操作，避免损坏设备。"
            : "U 盘已安全拔出，请及时收纳，避免遗失。";

        PluginLog.Write("弹出 U 盘提醒：" + title);

        var seconds = TimeSpan.FromSeconds(inserted ? 8 : 6);

        ShowNotification(new NotificationRequest
        {
            MaskContent = NotificationContent.CreateSimpleTextContent(title, c =>
            {
                c.Duration = seconds;
                c.SpeechContent = title;
            }),
            OverlayContent = NotificationContent.CreateSimpleTextContent(body, c =>
            {
                c.Duration = seconds;
                c.SpeechContent = body;
            })
        });
    }

    private void OnNewWarnings(IReadOnlyList<WarningItem> items)
    {
        try
        {
            if (!_settings.NativeNotify || items.Count == 0)
            {
                return;
            }

            // 空气重污染只在组件里显示，不弹提醒；其余取等级最高的一条来提醒
            WarningItem? head = null;
            var best = -1;
            foreach (var item in items)
            {
                if (item.Category == "air")
                {
                    continue;
                }

                var rank = item.Level switch
                {
                    WarningLevel.Red => 3,
                    WarningLevel.Orange => 2,
                    WarningLevel.Yellow => 1,
                    _ => 0
                };

                if (rank > best)
                {
                    best = rank;
                    head = item;
                }
            }

            if (head == null)
            {
                return;
            }

            ShowFor(head);
        }
        catch (Exception ex)
        {
            PluginLog.Write("弹出预警提醒失败：" + ex.Message);
        }
    }

    /// <summary>按发布方原文弹一次原生提醒；设置页的「发送测试」也走这里。</summary>
    public void ShowFor(WarningItem head)
    {
        try
        {
            string title;
            string body;

            if (head.Category == "quake")
            {
                // 标题：地区 + 震级（有预警到达时间就带上）
                var area = head.Area?.Trim() ?? "";
                var arrival = string.IsNullOrWhiteSpace(head.Arrival) ? "" : $"，预计{head.Arrival}后到达";
                title = (area.Length == 0 ? "" : area + " ") + $"地震 M{head.Magnitude:0.0}" + arrival;

                // 正文：地区 + 震级 + 预测时间 + 影响范围与防范提示
                body = (area.Length == 0 ? "" : area + "，") + $"M{head.Magnitude:0.0} 地震" + arrival +
                       (string.IsNullOrWhiteSpace(head.Summary) ? "。" : "。" + head.Summary.Trim());
            }
            else if (head.Category is "geohazard" or "typhoon")
            {
                var geoPub = head.Publisher?.Trim() ?? "";
                title = geoPub.Length > 0
                    ? geoPub + "发布" + head.ShortText
                    : head.ShortText + (string.IsNullOrWhiteSpace(head.Area) ? "" : " · " + head.Area);
                body = head.Category == "geohazard" && !string.IsNullOrWhiteSpace(head.Summary)
                    ? head.Summary.Trim()
                    : title;
            }
            else
            {
                // 按国家应急广播的发布口径：
                // 标题「浦东新区气象台发布大风蓝色预警」，正文是发布原文
                // 「浦东新区气象台2026年12月13日20时07分发布大风蓝色预警[Ⅳ级/一般]：预计……」
                var area = head.Area?.Trim() ?? "";
                var name = !string.IsNullOrWhiteSpace(head.PublishName)
                    ? head.PublishName + head.LevelText + "预警"
                    : head.ShortText;
                var publisher = head.Publisher?.Trim() ?? "";

                title = publisher.Length > 0
                    ? publisher + "发布" + name
                    : area.Length > 0 && !string.IsNullOrWhiteSpace(name)
                        ? area + "发布" + name
                        : (string.IsNullOrWhiteSpace(head.Title) ? head.ShortText : head.Title.Trim());
                body = !string.IsNullOrWhiteSpace(head.Summary)
                    ? head.Summary.Trim()
                    : title;
            }

            PluginLog.Write($"弹出提醒：{title}");

            // 超过一行能放下的宽度就改用原生滚动文本，否则照常用静态文本
            var isWeather = head.Category == "weather";
            var maskSeconds = TimeSpan.FromSeconds(5);

            // 气象预警照搬 ClassIsland 原生天气预警的节奏：滚动时长 = 字数 ÷ 7 字每秒，
            // 限制在 10～90 秒，正文显示两轮；原生对气象预警正文一律用滚动呈现
            var scrollSeconds = Math.Clamp(body.Length / 7.0, 10, 90);
            var bodySeconds = isWeather
                ? TimeSpan.FromSeconds(scrollSeconds * 2)
                : TimeSpan.FromSeconds(Math.Clamp(8 + body.Length * 0.25, 12, 30));

            var rollingBody = WideText(body, BodyLineUnits) || (isWeather && body.Length > 24);
            var speechOfBody = isWeather ? body : title;

            ShowNotification(new NotificationRequest
            {
                MaskContent = WideText(title, MaskLineUnits)
                    ? NotificationContent.CreateRollingTextContent(title, maskSeconds, 1, c =>
                    {
                        c.Duration = maskSeconds;
                        c.SpeechContent = title;
                    })
                    : NotificationContent.CreateSimpleTextContent(title, c =>
                    {
                        c.Duration = maskSeconds;
                        c.SpeechContent = title;
                    }),
                OverlayContent = rollingBody
                    ? NotificationContent.CreateRollingTextContent(body, bodySeconds, 1, c =>
                    {
                        c.Duration = bodySeconds;
                        c.SpeechContent = speechOfBody;
                    })
                    : NotificationContent.CreateSimpleTextContent(body, c =>
                    {
                        c.Duration = bodySeconds;
                        c.SpeechContent = speechOfBody;
                    })
            });
        }
        catch (Exception ex)
        {
            PluginLog.Write("弹出预警提醒失败：" + ex.Message);
        }
    }

    /// <summary>正文一行大约能放下的全角字符数。</summary>
    private const double BodyLineUnits = 30;

    /// <summary>遮罩条（标题那行）大约能放下的全角字符数。</summary>
    private const double MaskLineUnits = 26;

    /// <summary>
    /// 按全角字符折算宽度：中文/全角符号算 1，半角算 0.5。
    /// 超过一行能放下的量就说明要换行或截断，这时交回给原生滚动文本处理。
    /// </summary>
    private static bool WideText(string text, double limit)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        double units = 0;
        foreach (var ch in text)
        {
            // 中日韩文字与全角标点
            units += ch >= 0x2E80 ? 1 : 0.5;
        }

        return units > limit;
    }
}

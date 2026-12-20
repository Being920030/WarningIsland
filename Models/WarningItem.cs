using System;
using System.Text.RegularExpressions;

namespace WarningIsland.Models;

/// <summary>预警等级，数值越大越严重。</summary>
public enum WarningLevel
{
    None = 0,
    Blue = 1,
    Yellow = 2,
    Orange = 3,
    Red = 4
}

/// <summary>一条预警（气象信号或地震）。</summary>
public sealed class WarningItem
{
    public string Area { get; init; } = "";
    public string Title { get; init; } = "";
    public string DetailUrl { get; init; } = "";
    public string Id { get; init; } = "";
    public double Longitude { get; init; }
    public double Latitude { get; init; }
    public WarningLevel Level { get; init; }
    public string Kind { get; init; } = "";

    /// <summary>正文摘要（国家应急广播有，天气网没有）。</summary>
    public string Summary { get; init; } = "";

    /// <summary>是不是地震条目。</summary>
    public bool IsQuake { get; init; }

    /// <summary>条目类别：weather / quake / typhoon / geohazard / air。</summary>
    public string Category { get; init; } = "weather";

    /// <summary>震级，只有地震条目有效。</summary>
    public double Magnitude { get; init; }

    /// <summary>地震预警的预计到达时间（例如「12秒」），没有预警信息时为空。</summary>
    public string Arrival { get; init; } = "";

    /// <summary>
    /// 国家应急广播发布原文里的预警名（如「中心城区低温」）。
    /// 原文形如：上海市气象台2026年12月20日17时00分发布中心城区低温蓝色预警[Ⅳ级/一般]：……
    /// </summary>
    public string PublishName { get; init; } = "";

    /// <summary>发布机构（如「浦东新区气象台」「上海市气象台」「茂名市气象台」），从原文里取。</summary>
    public string Publisher { get; init; } = "";

    public string LevelText => Level switch
    {
        WarningLevel.Red => "红色",
        WarningLevel.Orange => "橙色",
        WarningLevel.Yellow => "黄色",
        WarningLevel.Blue => "蓝色",
        _ => ""
    };

    /// <summary>例如「大风蓝色预警」「地震 M3.0」「台风 查帕卡（2632）」「空气 PM2.5 160」。</summary>
    public string ShortText => Category switch
    {
        "quake" => $"地震 M{Magnitude:0.0}",
        "typhoon" or "air" => string.IsNullOrEmpty(Kind) ? Title : Kind + " " + Title,
        _ => string.IsNullOrEmpty(Kind)
            ? (string.IsNullOrEmpty(LevelText) ? Title : LevelText + "预警")
            : Kind + LevelText + "预警"
    };

    private static readonly Regex KindPattern =
        new(@"(?:发布|发布?)(?<kind>[^发布]{1,12}?)(?<level>红色|橙色|黄色|蓝色)预警", RegexOptions.Compiled);

    /// <summary>「上海市松江区发布大风蓝色预警」里的「上海市松江区」。</summary>
    private static readonly Regex AreaPattern =
        new(@"^(?<area>.{2,30}?)(?:变更发布|更新发布|更新|发布|解除|升级|降级)", RegexOptions.Compiled);

    /// <summary>从发布原文里取预警名：「……发布中心城区低温蓝色预警[Ⅳ级/一般]」→「中心城区低温」。</summary>
    private static readonly Regex PublishNamePattern =
        new(@"发布\s*(?<name>[^：:\[\]（）()，。]{2,24}?)(?:红色|橙色|黄色|蓝色)预警", RegexOptions.Compiled);

    /// <summary>发布机构：原文里的「××气象台」「××气象局」「××预警信息发布中心」等。</summary>
    private static readonly Regex PublisherPattern = new(
        @"(?<org>[\u4e00-\u9fa5]{2,24}?(?:气象台|气象局|气象服务中心|预警信息发布中心|应急管理局|应急管理厅|海洋预报台|水文局|生态环境局|环境监测中心))",
        RegexOptions.Compiled);

    /// <summary>机构名与「发布」之间的日期时间、动词，拼标题前去掉。</summary>
    private static readonly Regex PublisherNoise = new(
        @"(\d{4}年)?(\d{1,2}月)?\d{1,2}日(\d{1,2}时(\d{1,2}分)?)?|\d{1,2}时(\d{1,2}分)?|\d{1,2}分|继续发布|继续|再次发布|再次|联合发布|联合|决定于|决定|同时|已于|已|将|于",
        RegexOptions.Compiled);

    /// <summary>取发布机构：先看「发布」之前那段（去掉时间与动词），取不到再按「××气象台」这类后缀找。</summary>
    private static string ParsePublisher(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        try
        {
            var idx = text.IndexOf("发布", StringComparison.Ordinal);
            if (idx > 3)
            {
                var head = text.Substring(0, idx).Trim().TrimStart('[', '【', ' ');
                head = PublisherNoise.Replace(head, "").Trim('，', '。', '、', '：', ' ');
                if (head.Length is >= 4 and <= 30 &&
                    (head.Contains("台", StringComparison.Ordinal) ||
                     head.Contains("局", StringComparison.Ordinal) ||
                     head.Contains("中心", StringComparison.Ordinal) ||
                     head.Contains("部", StringComparison.Ordinal)))
                {
                    return head;
                }
            }

            var m = PublisherPattern.Match(text);
            if (m.Success)
            {
                return m.Groups["org"].Value.Trim();
            }
        }
        catch
        {
            // 忽略
        }

        return "";
    }

    /// <summary>把中国天气网返回的一行数据转成预警对象。</summary>
    public static WarningItem FromRow(string area, string detail, string lon, string lat, string id, string title)
    {
        double.TryParse(lon, out var x);
        double.TryParse(lat, out var y);

        return new WarningItem
        {
            Area = area,
            Title = title,
            DetailUrl = detail,
            Id = id,
            Longitude = x,
            Latitude = y,
            Level = ParseLevel(title),
            Kind = ParseKind(title)
        };
    }

    /// <summary>国家应急广播（CMG）：title + iconDesc（「暴雪 | 橙色预警」）。</summary>
    public static WarningItem FromCmg(string id, string title, string iconDesc, string url, string summary,
        string lon = "", string lat = "")
    {
        var kind = "";
        var level = WarningLevel.None;

        if (!string.IsNullOrWhiteSpace(iconDesc))
        {
            var parts = iconDesc.Split('|');
            kind = parts[0].Trim();
            if (parts.Length > 1)
            {
                level = ParseLevel(parts[1]);
            }
        }

        if (level == WarningLevel.None)
        {
            level = ParseLevel(title);
        }

        if (kind.Length == 0)
        {
            kind = ParseKind(title);
        }

        var area = "";
        try
        {
            var m = AreaPattern.Match(title);
            if (m.Success)
            {
                area = m.Groups["area"].Value.Trim();
            }
        }
        catch
        {
            // 忽略
        }

        // 发布原文（docabstract）里带「发布××蓝色预警[Ⅳ级/一般]：…」，取预警名与发布机构
        var publishName = "";
        if (!string.IsNullOrWhiteSpace(summary))
        {
            try
            {
                var pm = PublishNamePattern.Match(summary);
                if (pm.Success)
                {
                    publishName = pm.Groups["name"].Value.Trim();
                }
            }
            catch
            {
                // 忽略
            }
        }

        var publisher = ParsePublisher(summary);

        double.TryParse(lon, out var x);
        double.TryParse(lat, out var y);

        return new WarningItem
        {
            Id = id,
            Title = title,
            Area = area,
            DetailUrl = url,
            Summary = summary ?? "",
            Level = level,
            Kind = kind,
            PublishName = publishName,
            Publisher = publisher,
            Longitude = x,
            Latitude = y
        };
    }

    /// <summary>
    /// 和风天气（QWeather / weatheralert v1）：一个 alerts 节点。
    /// color 是 blue/yellow/amber/orange/red/purple/black 这类颜色代码，severity 是 minor…extreme。
    /// </summary>
    public static WarningItem FromQWeather(string id, string sender, string eventName, string colorCode,
        string severity, string headline, string description, string area, string published = "")
    {
        var level = colorCode.Trim().ToLowerInvariant() switch
        {
            "blue" => WarningLevel.Blue,
            "yellow" => WarningLevel.Yellow,
            "amber" => WarningLevel.Orange,
            "orange" => WarningLevel.Orange,
            "red" => WarningLevel.Red,
            "purple" => WarningLevel.Red,
            "black" => WarningLevel.Red,
            _ => WarningLevel.None
        };

        if (level == WarningLevel.None)
        {
            level = severity.Trim().ToLowerInvariant() switch
            {
                "minor" => WarningLevel.Blue,
                "moderate" => WarningLevel.Yellow,
                "severe" => WarningLevel.Orange,
                "extreme" => WarningLevel.Red,
                _ => WarningLevel.None
            };
        }

        if (level == WarningLevel.None)
        {
            level = ParseLevel(headline);
        }

        if (level == WarningLevel.None)
        {
            level = ParseLevel(description);
        }

        var kind = eventName.Trim();
        if (kind.Length == 0)
        {
            kind = ParseKind(headline);
        }

        var levelText = level switch
        {
            WarningLevel.Red => "红色",
            WarningLevel.Orange => "橙色",
            WarningLevel.Yellow => "黄色",
            WarningLevel.Blue => "蓝色",
            _ => ""
        };

        var title = sender.Trim().Length > 0
            ? sender.Trim() + "发布" + kind + levelText + "预警"
            : (headline.Trim().Length > 0 ? headline.Trim() : kind + levelText + "预警");

        var publisher = sender.Trim();
        if (publisher.Length == 0)
        {
            publisher = ParsePublisher(description);
        }

        var finalArea = area.Trim();
        if (finalArea.Length == 0)
        {
            finalArea = AreaOfPublisher(publisher);
        }

        return new WarningItem
        {
            Id = id,
            Title = title,
            Area = finalArea,
            Summary = description.Trim().Length > 0 ? description.Trim() : headline.Trim(),
            Level = level,
            Kind = kind,
            PublishName = kind,
            Publisher = publisher,
            Category = "qweather",
            DetailUrl = "",
            Latitude = 0,
            Longitude = 0
        };
    }

    /// <summary>「浦东新区气象台」→「浦东新区」，只用于显示地区。</summary>
    public static string AreaOfPublisher(string publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher))
        {
            return "";
        }

        var text = publisher.Trim();
        foreach (var suffix in new[]
                 {
                     "预警信息发布中心", "气象服务中心", "气象台", "气象局", "应急管理局", "应急管理厅",
                     "海洋预报台", "水文局", "生态环境局", "环境监测中心"
                 })
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                text = text[..^suffix.Length];
                break;
            }
        }

        return text;
    }

    /// <summary>中国地震台网：按震级换算颜色，并附影响范围与防范提示。</summary>
    public static WarningItem FromQuake(string id, string location, double magnitude, string time,
        double lat, double lon, string arrival = "")
    {
        var level = magnitude switch
        {
            >= 6.0 => WarningLevel.Red,
            >= 5.0 => WarningLevel.Orange,
            >= 4.0 => WarningLevel.Yellow,
            _ => WarningLevel.Blue
        };

        var (impact, tip) = QuakeAdvice(magnitude);

        return new WarningItem
        {
            Id = id,
            Area = location,
            Title = $"{location} {time} M{magnitude:0.0}",
            Level = level,
            Kind = "地震",
            IsQuake = true,
            Category = "quake",
            Magnitude = magnitude,
            Arrival = arrival,
            Summary = $"影响范围：{impact}。防范提示：{tip}。",
            Latitude = lat,
            Longitude = lon
        };
    }

    /// <summary>按震级给出影响范围与防范提示（中国地震台网烈度经验的粗略描述）。</summary>
    private static (string Impact, string Tip) QuakeAdvice(double magnitude) => magnitude switch
    {
        >= 7.0 => ("震中区严重破坏，房屋可能大面积损坏，并容易引发山体滑坡、崩塌等次生灾害",
            "立即撤到空旷地带，远离建筑外墙、山体边坡和河道；听从应急部门安排，警惕余震与次生灾害"),
        >= 6.0 => ("震中区破坏较重，可能出现房屋损坏、围墙倒塌、山体滑坡",
            "立即到空旷地带，远离建筑与边坡，注意余震与次生灾害，听从应急部门安排"),
        >= 5.0 => ("震中区震感强烈，老旧房屋可能出现裂缝，个别物品掉落",
            "远离窗户、吊灯和高大家具，备好应急包，关注余震与官方通报"),
        >= 4.0 => ("震中附近明显有感，门窗作响、悬挂物晃动，多数人可感觉到",
            "远离窗户和高大家具，留意余震；在教室里按老师指挥有序避险，不要拥挤下楼"),
        >= 3.0 => ("震中附近少数人有感，室内悬挂物轻微摆动",
            "一般无需避险，留意官方信息即可"),
        _ => ("仅仪器可记录，通常无感",
            "无需避险")
    };

    /// <summary>中央气象台地质灾害气象风险预警。</summary>
    public static WarningItem FromGeohazard(string area, WarningLevel level, string text, string summary = "")
    {
        return new WarningItem
        {
            Id = "geo-" + area + "-" + level,
            Category = "geohazard",
            Kind = "地质灾害气象风险",
            Area = area,
            Title = text,
            Summary = summary,
            Publisher = ParsePublisher(string.IsNullOrWhiteSpace(summary) ? text : summary),
            Level = level
        };
    }

    /// <summary>中央气象台台风网：正在活动的台风，可带中央气象台的路径预测摘要。</summary>
    public static WarningItem FromTyphoon(string name, string number, string meaning,
        string forecast = "", WarningLevel level = WarningLevel.Orange)
    {
        return new WarningItem
        {
            Id = "typhoon-" + number,
            Category = "typhoon",
            Kind = "台风",
            Title = $"{name}（{number}）",
            Area = forecast,
            Summary = meaning,
            Level = level
        };
    }

    /// <summary>空气质量（按 PM2.5 折算等级，口径接近国内 AQI 分级）。</summary>
    public static WarningItem FromAir(double pm25, string place)
    {
        var level = pm25 switch
        {
            >= 250 => WarningLevel.Red,
            >= 150 => WarningLevel.Orange,
            >= 115 => WarningLevel.Yellow,
            _ => WarningLevel.Blue
        };

        return new WarningItem
        {
            Id = "air-" + place + "-" + DateTime.Now.ToString("yyyyMMdd"),
            Category = "air",
            Kind = "空气",
            Title = $"PM2.5 {pm25:0}",
            Area = place,
            Level = level
        };
    }

    public static WarningLevel ParseLevel(string title)
    {
        if (title.Contains("红色", StringComparison.Ordinal)) return WarningLevel.Red;
        if (title.Contains("橙色", StringComparison.Ordinal)) return WarningLevel.Orange;
        if (title.Contains("黄色", StringComparison.Ordinal)) return WarningLevel.Yellow;
        if (title.Contains("蓝色", StringComparison.Ordinal)) return WarningLevel.Blue;
        return WarningLevel.None;
    }

    private static string ParseKind(string title)
    {
        try
        {
            var m = KindPattern.Match(title);
            if (m.Success)
            {
                return m.Groups["kind"].Value.Trim();
            }
        }
        catch
        {
            // 忽略
        }

        return "";
    }
}

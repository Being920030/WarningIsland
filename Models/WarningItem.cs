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
    public string Area
    {
        get => CleanArea(_area);
        init => _area = value ?? "";
    }

    private readonly string _area = "";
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

    /// <summary>发布时间，从发布原文里的「2026年12月28日05时45分」解析；取不到为 null。</summary>
    public DateTime? PublishedAt { get; init; }

    public string LevelText => Level switch
    {
        WarningLevel.Red => "红色",
        WarningLevel.Orange => "橙色",
        WarningLevel.Yellow => "黄色",
        WarningLevel.Blue => "蓝色",
        _ => ""
    };

    /// <summary>外部清洗地区名用（和组件显示同一套规则）。</summary>
    public static string NormalizeArea(string? area) => CleanArea(area);

    /// <summary>
    /// 精简界面的短地区：去掉省级前缀和「市」，只留区县一级。
    /// 「上海市浦东新区」→「浦东新区」，「江苏省南京市玄武区」→「玄武区」，「上海市」→「上海」。
    /// </summary>
    public static string ShortAreaOf(string? area)
    {
        var s = CleanArea(area);
        if (s.Length == 0)
        {
            return "";
        }

        try
        {
            var original = s;
            s = Regex.Replace(s, @"^(?:北京市|天津市|上海市|重庆市|[\u4e00-\u9fa5]{2,8}?省|[\u4e00-\u9fa5]{2,10}?自治区)", "").Trim();
            if (s.Length == 0)
            {
                // 本来就只有市名（「上海市」）就去掉「市」
                s = original.EndsWith("市", StringComparison.Ordinal)
                    ? original.Substring(0, original.Length - 1)
                    : original;
                return s.Length >= 2 ? s : original;
            }

            var at = s.IndexOf('市');
            if (at >= 0)
            {
                var tail = s.Substring(at + 1).Trim();
                s = tail.Length > 0 ? tail : s.Substring(0, at);
            }

            // 中心城区统一叫「市中心」
            if (s is "中心城区" or "市区" or "城区")
            {
                return "市中心";
            }

            // 「区」也去掉：浦东新区 → 浦东新，奉贤区 → 奉贤
            if (s.Length > 2 && s.EndsWith("区", StringComparison.Ordinal))
            {
                s = s.Substring(0, s.Length - 1);
            }
        }
        catch
        {
            // 出问题就用原值
        }

        return s.Length >= 2 ? s : CleanArea(area);
    }

    /// <summary>精简界面用的文本：只要类型，例如「大风」「低温」；等级交给字体颜色表达。</summary>
    public string CompactText => Category switch
    {
        "quake" or "typhoon" or "air" or "health" => ShortText,
        _ => string.IsNullOrEmpty(Kind) ? ShortText : Kind
    };

    /// <summary>从发布原文里取发布时间：「浦东新区气象台2026年12月28日05时45分发布……」。</summary>
    private static readonly Regex PublishTimePattern = new(
        @"(?:(\d{4})年)?(\d{1,2})月(\d{1,2})日(\d{1,2})时(?:(\d{1,2})分)?",
        RegexOptions.Compiled);

    private static DateTime? ParsePublishedAt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            var m = PublishTimePattern.Match(text);
            if (!m.Success)
            {
                return null;
            }

            var now = DateTime.Now;
            var year = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : now.Year;
            var month = int.Parse(m.Groups[2].Value);
            var day = int.Parse(m.Groups[3].Value);
            var hour = int.Parse(m.Groups[4].Value);
            var minute = m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0;

            if (year < 2000 || month is < 1 or > 12 || day is < 1 or > 31 || hour > 23 || minute > 59)
            {
                return null;
            }

            var at = new DateTime(year, month, day, hour, minute, 0);
            // 原文没写年份时按月日算：算出来比现在晚太多就是上一年的
            if (!m.Groups[1].Success && (at - now).TotalDays > 30)
            {
                at = at.AddYears(-1);
            }

            return at;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>地区名清洗：应急广播原文里的地区是从发布机构名上截出来的，会带出
    /// 「上海市浦东新区气象台2026年12月13日20时07分」这种尾巴。
    /// 这里砍掉机构后缀和时间，只留「上海市浦东新区」，避免组件上出现两种地区写法。
    /// </summary>
    private static string CleanArea(string? area)
    {
        if (string.IsNullOrWhiteSpace(area))
        {
            return "";
        }

        var s = area.Trim();
        try
        {
            var m = Regex.Match(s, @"^(?<area>.+?)(?:气象台|气象局|气象服务中心|预警信息发布中心|应急管理局|应急管理厅|海洋预报台|水文局|生态环境局|环境监测中心)");
            if (m.Success && m.Groups["area"].Value.Trim().Length >= 2)
            {
                s = m.Groups["area"].Value.Trim();
            }

            s = PublisherNoise.Replace(s, "");
            s = s.Trim('，', '。', '、', '：', ' ', '\u3000');
        }
        catch
        {
            // 清洗失败就用原值
        }

        return s.Length >= 2 ? s : area.Trim();
    }

    /// <summary>例如「大风蓝色预警」「地震 M3.0」「台风 查帕卡（2632）」「空气 PM2.5 160」。</summary>
    public string ShortText => Category switch
    {
        "quake" => $"地震 M{Magnitude:0.0}",
        "typhoon" or "air" => string.IsNullOrEmpty(Kind) ? Title : Kind + " " + Title,
        "health" => string.IsNullOrEmpty(Title) ? Kind : Kind + " · " + Title,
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
            PublishedAt = ParsePublishedAt(summary) ?? ParsePublishedAt(title),
            Longitude = x,
            Latitude = y
        };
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

    /// <summary>水利部 + 中国气象局联合发布的山洪灾害气象预警。</summary>
    public static WarningItem FromMountainFlood(string area, WarningLevel level, string text, string summary = "")
    {
        return new WarningItem
        {
            Id = "flood-" + area + "-" + level,
            Category = "geohazard",
            Kind = "山洪灾害气象",
            Area = area,
            Title = text,
            Summary = summary,
            Publisher = ParsePublisher(string.IsNullOrWhiteSpace(summary) ? text : summary),
            Level = level
        };
    }

    /// <summary>空气重污染预警（按 HJ 633 折算 AQI，对照上海预案黄/橙/红分级）。</summary>
    public static WarningItem FromAirPollution(int aqi, WarningLevel level, string place, string note)
    {
        var levelText = level switch
        {
            WarningLevel.Red => "红色",
            WarningLevel.Orange => "橙色",
            WarningLevel.Yellow => "黄色",
            _ => "蓝色"
        };

        return new WarningItem
        {
            Id = "air-" + place + "-" + DateTime.Now.ToString("yyyyMMdd"),
            Category = "air",
            Kind = "空气重污染" + levelText,
            Title = $"AQI {aqi}",
            Area = place,
            Summary = note,
            Level = level
        };
    }

    /// <summary>突发公共卫生事件提示（中国疾控中心，公共卫生类，无官方预警 API 时作为替代信息）。</summary>
    public static WarningItem FromCdc(string title, string url, string note)
    {
        // 原文标题形如「2026年12月健康风险提示」，只留月份，显示成「公共卫生事件 · 2026年12月」
        var clean = Regex.Replace(title ?? "", @"\s*健康风险提示\s*", "").Trim();

        return new WarningItem
        {
            Id = "cdc-" + title,
            Category = "health",
            Kind = "公共卫生事件",
            Title = clean,
            Area = "",
            DetailUrl = url,
            Summary = note,
            Publisher = "中国疾病预防控制中心",
            Level = WarningLevel.Blue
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

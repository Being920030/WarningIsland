using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WarningIsland.Services;

/// <summary>
/// 按网络出口 IP 估算当前所在位置，供经纬度设置和距离过滤使用。
/// 依次尝试几个免 Key 的公开接口，任意一个成功就返回。
/// </summary>
public static class GeoLocator
{
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WarningIsland/1.0";

    public sealed class Result
    {
        public bool Ok { get; init; }

        public double Latitude { get; init; }

        public double Longitude { get; init; }

        public string Place { get; init; } = "";

        public string Error { get; init; } = "";
    }

    public static async Task<Result> LocateAsync(CancellationToken ct = default)
    {
        var errors = new List<string>();

        // 1) ip-api.com：国内一般能直连，还能直接给中文地名
        try
        {
            using var http = CreateClient();
            var json = await http.GetStringAsync("http://ip-api.com/json/?fields=status,country,regionName,city,lat,lon&lang=zh-CN", ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("status", out var status) && status.GetString() == "success")
            {
                var lat = root.GetProperty("lat").GetDouble();
                var lon = root.GetProperty("lon").GetDouble();
                if (InRange(lat, lon))
                {
                    return new Result
                    {
                        Ok = true,
                        Latitude = lat,
                        Longitude = lon,
                        Place = Join(root, "country", "regionName", "city")
                    };
                }
            }

            errors.Add("ip-api 没有返回坐标");
        }
        catch (Exception ex)
        {
            errors.Add("ip-api：" + ex.Message);
        }

        // 2) ip.sb：HTTPS，国内可直连
        try
        {
            using var http = CreateClient();
            var json = await http.GetStringAsync("https://api.ip.sb/geoip", ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (TryRead(root, out var lat, out var lon) && InRange(lat, lon))
            {
                return new Result
                {
                    Ok = true,
                    Latitude = lat,
                    Longitude = lon,
                    Place = Join(root, "country", "region", "city")
                };
            }

            errors.Add("ip.sb 没有返回坐标");
        }
        catch (Exception ex)
        {
            errors.Add("ip.sb：" + ex.Message);
        }

        // 3) ipapi.co：最后兜一层
        try
        {
            using var http = CreateClient();
            var json = await http.GetStringAsync("https://ipapi.co/json/", ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (TryRead(root, out var lat, out var lon) && InRange(lat, lon))
            {
                return new Result
                {
                    Ok = true,
                    Latitude = lat,
                    Longitude = lon,
                    Place = Join(root, "country_name", "region", "city")
                };
            }

            errors.Add("ipapi 没有返回坐标");
        }
        catch (Exception ex)
        {
            errors.Add("ipapi：" + ex.Message);
        }

        return new Result { Ok = false, Error = string.Join("；", errors) };
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }

    private static bool TryRead(JsonElement root, out double lat, out double lon)
    {
        lat = 0;
        lon = 0;
        if (root.TryGetProperty("latitude", out var la) && la.ValueKind == JsonValueKind.Number &&
            root.TryGetProperty("longitude", out var lo) && lo.ValueKind == JsonValueKind.Number)
        {
            lat = la.GetDouble();
            lon = lo.GetDouble();
            return true;
        }

        return false;
    }

    private static bool InRange(double lat, double lon) =>
        lat is >= -90 and <= 90 && lon is >= -180 and <= 180 && !(Math.Abs(lat) < 0.0001 && Math.Abs(lon) < 0.0001);

    private static string Join(JsonElement root, params string[] names)
    {
        var parts = new List<string>();
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text.Trim());
                }
            }
        }

        return string.Join(" ", parts);
    }
}

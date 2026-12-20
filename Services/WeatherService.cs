using System;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using WarningIsland.Models;

namespace WarningIsland.Services;

/// <summary>
/// 天气预报 + 温馨提示：用 Open-Meteo 的公开预报接口（无需 Key）取当前温度、天气现象、
/// 今日最高最低和降水概率，再按天气写一句人话提示，供主界面的「天气预报」组件显示。
/// </summary>
public sealed class WeatherService
{
    private const string ForecastUrl = "https://api.open-meteo.com/v1/forecast";

    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

    /// <summary>天气十几分钟才变一次，默认 15 分钟拉一回。</summary>
    private const int RefreshSeconds = 900;

    public static WeatherService? Instance { get; private set; }

    /// <summary>数据更新后触发（已切到 UI 线程）。</summary>
    public static event Action? Updated;

    /// <summary>主显示行，例如「☀ 晴 12°C（8~16°C）」。没数据时是「正在获取天气…」。</summary>
    public static string Line { get; private set; } = "正在获取天气…";

    /// <summary>WMO 天气代码，供组件挑图标。</summary>
    public static int Code { get; private set; }
    public static string Tip { get; private set; } = "";

    public static DateTime? LastRefresh { get; private set; }

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly PluginSettings _settings;
    private readonly Timer _timer;
    private int _busy;

    public WeatherService(PluginSettings settings)
    {
        Instance = this;
        _settings = settings;
        _timer = new Timer(_ => _ = RefreshAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        _ = RefreshAsync();
        _timer.Change(TimeSpan.FromSeconds(RefreshSeconds), TimeSpan.FromSeconds(RefreshSeconds));
    }

    public void Stop()
    {
        try
        {
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        catch
        {
            // 忽略关闭异常
        }
    }

    private async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return;
        }

        try
        {
            var lat = _settings.Latitude.ToString("0.0000", CultureInfo.InvariantCulture);
            var lon = _settings.Longitude.ToString("0.0000", CultureInfo.InvariantCulture);
            var url = ForecastUrl +
                      "?latitude=" + lat +
                      "&longitude=" + lon +
                      "&current=temperature_2m,weather_code,wind_speed_10m" +
                      "&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                      "&timezone=Asia%2FShanghai&forecast_days=1";

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var response = await Client.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var current = root.GetProperty("current");
            var temp = current.GetProperty("temperature_2m").GetDouble();
            var code = current.GetProperty("weather_code").GetInt32();
            var wind = current.TryGetProperty("wind_speed_10m", out var w) ? w.GetDouble() : 0;

            double max = temp, min = temp;
            var pop = 0;
            if (root.TryGetProperty("daily", out var daily))
            {
                max = FirstDouble(daily, "temperature_2m_max", temp);
                min = FirstDouble(daily, "temperature_2m_min", temp);
                pop = (int)FirstDouble(daily, "precipitation_probability_max", 0);
            }

            Code = code;
            Line = $"{Describe(code)} {temp:0}°C（{min:0}~{max:0}°C）";
            Tip = BuildTip(code, temp, max, min, pop, wind);
            LastRefresh = DateTime.Now;
            PluginLog.Write("天气预报：" + Line + "，" + Tip);

            Dispatcher.UIThread.Post(() => Updated?.Invoke());
        }
        catch (Exception ex)
        {
            PluginLog.Write("获取天气预报失败：" + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static double FirstDouble(JsonElement daily, string name, double fallback)
    {
        if (!daily.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array ||
            array.GetArrayLength() == 0)
        {
            return fallback;
        }

        var item = array[0];
        if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var value))
        {
            return value;
        }

        return fallback;
    }

    /// <summary>WMO 天气代码 -> 中文。</summary>
    private static string Describe(int code) => code switch
    {
        0 => "晴",
        1 => "晴间多云",
        2 => "多云",
        3 => "阴",
        45 or 48 => "雾",
        51 or 53 or 55 => "毛毛雨",
        56 or 57 => "冻雨",
        61 => "小雨",
        63 => "中雨",
        65 => "大雨",
        66 or 67 => "冻雨",
        71 => "小雪",
        73 => "中雪",
        75 => "大雪",
        77 => "米雪",
        80 => "阵雨",
        81 => "强阵雨",
        82 => "暴雨",
        85 or 86 => "阵雪",
        95 => "雷阵雨",
        96 or 99 => "雷阵雨伴冰雹",
        _ => "多云"
    };

    /// <summary>按天气、温度、温差、降水概率、风速给一句温馨提示。</summary>
    private static string BuildTip(int code, double temp, double max, double min, int pop, double wind)
    {
        var snow = code is 71 or 73 or 75 or 77 or 85 or 86;
        var freezing = code is 56 or 57 or 66 or 67;
        var rain = code is 51 or 53 or 55 or 61 or 63 or 65 or 80 or 81 or 82;
        var thunder = code is 95 or 96 or 99;
        var fog = code is 45 or 48;

        if (snow)
        {
            return "有雪，路面湿滑，注意防滑保暖。";
        }

        if (freezing)
        {
            return "有冻雨，路面易结冰，走路当心。";
        }

        if (thunder)
        {
            return "有雷阵雨，别在树下躲雨，关好门窗。";
        }

        if (rain)
        {
            return "有雨，出门记得带伞。";
        }

        if (fog)
        {
            return "有雾，能见度低，出行注意安全。";
        }

        if (temp >= 33)
        {
            return "天气炎热，注意防暑、多喝水。";
        }

        if (temp <= 5)
        {
            return "天冷了，记得添件衣服。";
        }

        if (max - min >= 10)
        {
            return "早晚温差大，备件外套。";
        }

        if (pop >= 50)
        {
            return "可能有雨，出门带把伞更稳。";
        }

        if (wind >= 30)
        {
            return "风有点大，注意防风。";
        }

        if (temp >= 29)
        {
            return "有点热，注意补水。";
        }

        return "天气不错，注意适时增减衣物。";
    }
}

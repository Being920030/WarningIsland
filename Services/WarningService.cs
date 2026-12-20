using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using WarningIsland.Models;

namespace WarningIsland.Services;

/// <summary>
/// 拉预警数据：默认走「自动」——国家应急广播（CMG）和中国天气网都拉一遍，
/// 哪边有命中就用哪边；两边都有就以应急广播为主、天气网补缺。
/// 另外可选叠加中国地震台网的地震目录。解析、过滤后广播给主界面组件。
/// </summary>
public sealed class WarningService
{
    public const string SourceAuto = "auto";
    public const string SourceCmg = "cmg";
    public const string SourceWeather = "weather";
    public const string SourceQWeather = "qweather";

    private const string CmgUrl = "https://gdapi.cnr.cn/yjwnews";
    private const string WeatherUrl = "http://product.weather.com.cn/alarm/grepalarm_cn.php";
    private const string QuakeUrl = "http://www.ceic.ac.cn/data/data.json";

    /// <summary>中国地震预警网（小米、华为等手机厂商的地震预警走的就是这套服务）。</summary>
    private const string EewUrl = "https://mobile-new.chinaeew.cn/v1/earlywarnings";

    /// <summary>地震波（S 波）传播速度，公里/秒，用来估算到家还有几秒。</summary>
    private const double SWaveSpeedKmps = 3.5;

    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

    public static WarningService? Instance { get; private set; }

    /// <summary>每次刷新完成后触发（UI 线程）。</summary>
    public static event Action? Updated;

    /// <summary>出现新预警时触发（UI 线程），参数是新增的那些。</summary>
    public static event Action<IReadOnlyList<WarningItem>>? NewWarnings;

    public static IReadOnlyList<WarningItem> Current { get; private set; } = Array.Empty<WarningItem>();

    public static DateTime? LastRefresh { get; private set; }

    public static string LastError { get; private set; } = "";

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly PluginSettings _settings;
    private readonly Timer _timer;
    private readonly Timer _quakeTimer;
    private int _busy;
    private HashSet<string> _seenIds = new(StringComparer.OrdinalIgnoreCase);
    private string _lastQuakeKey = "";

    public WarningService(PluginSettings settings)
    {
        Instance = this;
        _settings = settings;
        _timer = new Timer(_ => _ = RefreshAsync(false), null, Timeout.Infinite, Timeout.Infinite);
        _quakeTimer = new Timer(_ => _ = RefreshQuakesAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        var interval = Math.Max(60, _settings.RefreshSeconds) * 1000;
        _timer.Change(3000, interval);

        // 地震单独快轮询：预警网的倒计时只在震后几十秒内有效，跟着主刷新走会错过窗口
        var quakeSeconds = Math.Clamp(_settings.QuakePollSeconds, 5, 300);
        if (_settings.UseQuake && _settings.UseEew)
        {
            _quakeTimer.Change(quakeSeconds * 1000, quakeSeconds * 1000);
            PluginLog.Write($"地震轮询已启动，每 {quakeSeconds} 秒一次（中国地震预警网）");
        }
        else
        {
            _quakeTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        PluginLog.Write($"预警服务已启动，每 {Math.Max(60, _settings.RefreshSeconds)} 秒刷新一次");
    }

    public void Restart()
    {
        Start();
    }

    /// <summary>设置页「发送测试」：把一条模拟预警塞进组件，下一次刷新会自动恢复真实数据。</summary>
    public void InjectTest(WarningItem item)
    {
        try
        {
            Current = new List<WarningItem> { item };
            LastRefresh = DateTime.Now;
            Dispatcher.UIThread.Post(() => Updated?.Invoke());
            PluginLog.Write($"注入测试预警：{item.ShortText}（保留到下一次刷新）");
        }
        catch (Exception ex)
        {
            PluginLog.Write("注入测试预警失败：" + ex.Message);
        }
    }

    public void Stop()
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _quakeTimer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// 地震单独轮询：只拉中国地震预警网，把新地震并进当前列表并立刻弹提醒；
    /// 气象等其他类别不受影响，也没有事件时不重绘界面。
    /// </summary>
    private async Task RefreshQuakesAsync()
    {
        if (!_settings.UseQuake || !_settings.UseEew || Volatile.Read(ref _busy) == 1)
        {
            return;
        }

        try
        {
            var quakes = await FetchEewAsync().ConfigureAwait(false);

            var hasOld = Current.Any(w => w.Category == "quake");
            if (quakes.Count == 0 && !hasOld)
            {
                return;
            }

            if (Volatile.Read(ref _busy) == 1)
            {
                return;
            }

            var others = Current.Where(w => w.Category != "quake").ToList();
            var ordered = others.Concat(quakes)
                .OrderByDescending(w => w.Level)
                .ThenBy(w => w.Area, StringComparer.Ordinal)
                .ToList();

            var key = string.Join("|", ordered.Select(w => w.Id + w.ShortText));
            if (key == _lastQuakeKey)
            {
                return;
            }

            _lastQuakeKey = key;

            var fresh = quakes.Where(q => !_seenIds.Contains(q.Id + "|" + q.Title)).ToList();
            foreach (var q in quakes)
            {
                _seenIds.Add(q.Id + "|" + q.Title);
            }

            Current = ordered;
            LastRefresh = DateTime.Now;

            Dispatcher.UIThread.Post(() =>
            {
                Updated?.Invoke();
                if (fresh.Count > 0)
                {
                    NewWarnings?.Invoke(fresh);
                }
            });

            PluginLog.Write($"地震轮询：中国地震预警网 {quakes.Count} 条" +
                            (fresh.Count > 0 ? $"，新地震 {fresh.Count} 条（{fresh[0].ShortText}）" : ""));
        }
        catch (Exception ex)
        {
            PluginLog.Write("地震轮询失败：" + ex.Message);
        }
    }

    /// <summary>拉一次数据。manual=true 表示用户点的「立即刷新」。</summary>
    public async Task<(bool Ok, string Message)> RefreshAsync(bool manual)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return (false, "上一次刷新还没结束");
        }

        try
        {
            var source = (_settings.Source ?? SourceAuto).Trim().ToLowerInvariant();
            var weather = new List<WarningItem>();
            var sourceName = "自动";
            List<WarningItem> matched;

            if (source == SourceWeather)
            {
                sourceName = "中国天气网";
                weather = await FetchWeatherAsync().ConfigureAwait(false);
                matched = Filter(weather, true);
            }
            else if (source == SourceQWeather)
            {
                sourceName = "和风天气";
                weather = await FetchQWeatherAsync().ConfigureAwait(false);
                matched = Filter(weather, true);
            }
            else if (source == SourceAuto)
            {
                // 自动：两边都拉，各自按地区过滤；一边有、另一边没有就用有的一边
                async Task<List<WarningItem>> SafeFetchAsync(Func<Task<List<WarningItem>>> fetch, string label)
                {
                    try
                    {
                        return await fetch().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Write("自动模式：" + label + "失败 " + ex.Message);
                        return new List<WarningItem>();
                    }
                }

                var cmgTask = SafeFetchAsync(FetchCmgAsync, "国家应急广播");
                var wxTask = SafeFetchAsync(FetchWeatherAsync, "中国天气网");
                var qwTask = SafeFetchAsync(FetchQWeatherAsync, "和风天气");
                await Task.WhenAll(cmgTask, wxTask, qwTask).ConfigureAwait(false);

                var cmgAll = cmgTask.Result;
                var wxAll = wxTask.Result;
                var qwAll = qwTask.Result;
                weather = cmgAll.Concat(wxAll).Concat(qwAll).ToList();

                var cmgMatched = Filter(cmgAll, true);
                var wxMatched = Filter(wxAll, true);
                var qwMatched = Filter(qwAll, true);

                var hasQw = (_settings.QWeatherKey ?? "").Trim().Length > 0;

                if (cmgMatched.Count == 0 && wxMatched.Count == 0 && qwMatched.Count > 0)
                {
                    matched = qwMatched;
                    sourceName = "自动 · 和风天气";
                }
                else if (cmgMatched.Count == 0 && qwMatched.Count == 0 && wxMatched.Count > 0)
                {
                    matched = wxMatched;
                    sourceName = "自动 · 中国天气网";
                }
                else if (wxMatched.Count == 0 && qwMatched.Count == 0 && cmgMatched.Count > 0)
                {
                    matched = cmgMatched;
                    sourceName = "自动 · 国家应急广播";
                }
                else if (cmgMatched.Count == 0 && qwMatched.Count > 0 && wxMatched.Count > 0)
                {
                    // 应急广播没条目时，和风为主、天气网补缺
                    var seenQw = new HashSet<string>(qwMatched.Select(w => w.ShortText), StringComparer.Ordinal);
                    matched = new List<WarningItem>(qwMatched);
                    foreach (var w in wxMatched)
                    {
                        if (seenQw.Add(w.ShortText))
                        {
                            matched.Add(w);
                        }
                    }

                    sourceName = $"自动 · 和风 {qwMatched.Count} / 天气网 {wxMatched.Count}";
                }
                else
                {
                    // 有应急广播：以它为主，和风、天气网依次补它没有的条目
                    var seen = new HashSet<string>(cmgMatched.Select(w => w.ShortText), StringComparer.Ordinal);
                    matched = new List<WarningItem>(cmgMatched);
                    foreach (var w in qwMatched)
                    {
                        if (seen.Add(w.ShortText))
                        {
                            matched.Add(w);
                        }
                    }

                    foreach (var w in wxMatched)
                    {
                        if (seen.Add(w.ShortText))
                        {
                            matched.Add(w);
                        }
                    }

                    sourceName = hasQw
                        ? $"自动 · 应急广播 {cmgMatched.Count} / 和风 {qwMatched.Count} / 天气网 {wxMatched.Count}"
                        : $"自动 · 应急广播 {cmgMatched.Count} / 天气网 {wxMatched.Count}";
                }
            }
            else
            {
                try
                {
                    weather = await FetchCmgAsync().ConfigureAwait(false);
                    sourceName = "国家应急广播";
                }
                catch (Exception ex)
                {
                    PluginLog.Write("国家应急广播接口失败，回退中国天气网：" + ex.Message);
                    sourceName = "中国天气网";
                    weather = await FetchWeatherAsync().ConfigureAwait(false);
                }

                matched = Filter(weather, true);
            }

            var quakes = new List<WarningItem>();
            if (_settings.UseQuake)
            {
                // 先试中国地震预警网（有预警序列，能算地震波到达秒数），没有命中再用中国地震台网目录
                if (_settings.UseEew)
                {
                    try
                    {
                        quakes = await FetchEewAsync().ConfigureAwait(false);
                        if (quakes.Count > 0)
                        {
                            PluginLog.Write($"地震源：中国地震预警网 {quakes.Count} 条");
                        }
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Write("中国地震预警网获取失败：" + ex.Message);
                    }
                }

                if (quakes.Count == 0)
                {
                    try
                    {
                        quakes = await FetchQuakesAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Write("地震目录获取失败：" + ex.Message);
                    }
                }
            }

            var extras = new List<WarningItem>();

            if (_settings.UseTyphoon)
            {
                try
                {
                    extras.AddRange(await FetchTyphoonsAsync().ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    PluginLog.Write("台风列表获取失败：" + ex.Message);
                }
            }

            if (_settings.UseGeohazard)
            {
                try
                {
                    var geo = await FetchGeohazardAsync().ConfigureAwait(false);
                    if (geo != null)
                    {
                        extras.AddRange(Filter(new List<WarningItem> { geo }, false));
                    }
                }
                catch (Exception ex)
                {
                    PluginLog.Write("地质灾害预警获取失败：" + ex.Message);
                }
            }

            if (_settings.UseAirQuality)
            {
                try
                {
                    var air = await FetchAirAsync().ConfigureAwait(false);
                    if (air != null)
                    {
                        extras.Add(air);
                    }
                }
                catch (Exception ex)
                {
                    PluginLog.Write("空气质量获取失败：" + ex.Message);
                }
            }

            var ordered = matched
                .Concat(quakes)
                .Concat(extras)
                .OrderByDescending(w => w.Level)
                .ThenBy(w => w.Area, StringComparer.Ordinal)
                .ToList();

            var fresh = new List<WarningItem>();
            if (_seenIds.Count > 0)
            {
                foreach (var w in ordered)
                {
                    if (!_seenIds.Contains(w.Id + "|" + w.Title))
                    {
                        fresh.Add(w);
                    }
                }
            }

            _seenIds = new HashSet<string>(ordered.Select(w => w.Id + "|" + w.Title), StringComparer.OrdinalIgnoreCase);
            LastRefresh = DateTime.Now;
            LastError = "";
            Current = ordered;

            PluginLog.Write($"刷新完成（{sourceName}）：气象 {weather.Count} 条，命中 {matched.Count} 条" +
                            (quakes.Count > 0 ? $"，地震 {quakes.Count} 条" : "") +
                            (extras.Count > 0 ? $"，其他 {extras.Count} 条" : "") +
                            (ordered.Count > 0 ? "，最高 " + ordered[0].ShortText : "") +
                            (fresh.Count > 0 ? $"，新预警 {fresh.Count} 条" : ""));

            Dispatcher.UIThread.Post(() =>
            {
                Updated?.Invoke();
                if (fresh.Count > 0 && ordered.Count > 0)
                {
                    NewWarnings?.Invoke(fresh);
                }
            });

            var msg = $"{sourceName}：气象 {weather.Count} 条，命中 {matched.Count} 条";
            if (quakes.Count > 0)
            {
                msg += $"，地震 {quakes.Count} 条";
            }

            return (true, msg);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            PluginLog.Write("刷新预警失败：" + ex.Message);
            Dispatcher.UIThread.Post(() => Updated?.Invoke());
            return (false, ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>国家应急广播（CMG）预警列表。</summary>
    private async Task<List<WarningItem>> FetchCmgAsync()
    {
        var result = new List<WarningItem>();

        // 预警条目会随天气过程大幅增长：12 月一次寒潮就有 300 条以上，
        // 上海这类东部地区的条目可能落在第 3 页之后，只翻 2 页会漏成「无预警」。
        const int maxPages = 10;

        for (var page = 1; page <= maxPages; page++)
        {
            if (page > 1)
            {
                // 接口对连续翻页会 429，间隔放宽一点，配合下面的退避重试。
                await Task.Delay(400).ConfigureAwait(false);
            }

            var body = "{\"from\":\"home\",\"keyword\":\"\",\"province\":\"\",\"city\":\"\",\"level\":\"\"," +
                       "\"starttime\":\"\",\"endtime\":\"\",\"page\":" + page + ",\"size\":100}";

            string? text = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(1200 * attempt).ConfigureAwait(false);
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, CmgUrl)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                request.Headers.TryAddWithoutValidation("Referer", "http://www.cneb.gov.cn/yjxx/");
                request.Headers.TryAddWithoutValidation("Origin", "http://www.cneb.gov.cn");

                try
                {
                    using var response = await Client.SendAsync(request).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        break;
                    }

                    if ((int)response.StatusCode == 429 && attempt < 2)
                    {
                        PluginLog.Write($"应急广播第 {page} 页被限流，退避重试");
                        continue;
                    }

                    PluginLog.Write($"应急广播第 {page} 页返回 {(int)response.StatusCode}，停止翻页");
                    break;
                }
                catch (Exception ex)
                {
                    PluginLog.Write($"应急广播第 {page} 页请求失败（第 {attempt + 1} 次）：{ex.Message}");
                }
            }

            if (string.IsNullOrEmpty(text))
            {
                break;
            }

            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("datas", out var array) || array.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var count = 0;
            foreach (var row in array.EnumerateArray())
            {
                count++;
                var title = GetString(row, "doctitle");
                if (title.Length == 0 || title.Contains("解除", StringComparison.Ordinal))
                {
                    continue;
                }

                result.Add(WarningItem.FromCmg(
                    GetString(row, "docid"),
                    title,
                    GetString(row, "iconDesc"),
                    GetString(row, "docpuburl"),
                    GetString(row, "docabstract")));
            }

            if (count < 100)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>中国天气网 grepalarm_cn.php（备用源）。</summary>
    private async Task<List<WarningItem>> FetchWeatherAsync()
    {
        var url = string.IsNullOrWhiteSpace(_settings.ProviderUrl) ? WeatherUrl : _settings.ProviderUrl.Trim();

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Referer", "http://www.weather.com.cn/");

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return ParseWeather(text);
    }

    /// <summary>
    /// 和风天气实时预警（weatheralert v1）：按设置里的坐标查当前生效的官方预警。
    /// 未填 API Key 时直接返回空，自动模式不会因此报错。
    /// </summary>
    private async Task<List<WarningItem>> FetchQWeatherAsync()
    {
        var result = new List<WarningItem>();

        var key = (_settings.QWeatherKey ?? "").Trim();
        if (key.Length == 0)
        {
            return result;
        }

        var host = (_settings.QWeatherHost ?? "").Trim().TrimEnd('/');
        if (host.Length == 0)
        {
            host = "devapi.qweather.com";
        }

        if (!host.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            host = "https://" + host;
        }

        var lat = _settings.Latitude;
        var lon = _settings.Longitude;

        // 单独填了坐标就用自己的，格式「纬度,经度」
        var loc = (_settings.QWeatherLocation ?? "").Trim();
        if (loc.Length > 0)
        {
            var parts = loc.Split(new[] { ',', '，', ' ', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var la) &&
                double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var lo) &&
                Math.Abs(la) <= 90 && Math.Abs(lo) <= 180)
            {
                lat = la;
                lon = lo;
            }
        }

        var latText = lat.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var lonText = lon.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        var url = $"{host}/weatheralert/v1/current/{latText}/{lonText}?localTime=true&lang=zh";

        // 形如 xxx.yyy.zzz 的是 JWT，走 Bearer；否则按 API Key 传 key 参数
        var isJwt = key.Count(c => c == '.') == 2;

        using var request = new HttpRequestMessage(HttpMethod.Get, isJwt ? url : url + "&key=" + Uri.EscapeDataString(key));
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        // HttpClient 默认不自动解压，明确要明文，避免拿到 gzip 二进制
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (isJwt)
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        }

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            PluginLog.Write($"和风天气返回 {(int)response.StatusCode}，跳过");
            return result;
        }

        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("alerts", out var alerts) || alerts.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        // 地区名只用于显示，取不到就用设置里选的城市/区
        var qwCity = CityCatalog.FindCity(_settings.RegionCity);
        var qwDistrict = CityCatalog.FindDistrict(qwCity, _settings.RegionDistrict);
        var regionDisplay = qwCity.Display;
        if (!string.IsNullOrWhiteSpace(qwDistrict.Display) && qwDistrict.Display != "全市")
        {
            regionDisplay += qwDistrict.Display;
        }

        foreach (var alert in alerts.EnumerateArray())
        {
            try
            {
                var msgType = "";
                if (alert.TryGetProperty("messageType", out var mt) && mt.ValueKind == JsonValueKind.Object &&
                    mt.TryGetProperty("code", out var mc))
                {
                    msgType = mc.GetString() ?? "";
                }

                if (string.Equals(msgType, "cancel", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (alert.TryGetProperty("expireTime", out var et) &&
                    DateTimeOffset.TryParse(et.GetString(), out var expireTime) &&
                    expireTime < DateTimeOffset.Now)
                {
                    continue;
                }

                var id = GetString(alert, "id");
                if (id.Length == 0)
                {
                    id = "qw-" + GetString(alert, "issuedTime") + "-" + GetString(alert, "headline");
                }

                var sender = GetString(alert, "senderName");
                var headline = GetString(alert, "headline");
                var description = GetString(alert, "description");
                var severity = GetString(alert, "severity");

                var eventName = "";
                if (alert.TryGetProperty("eventType", out var ev) && ev.ValueKind == JsonValueKind.Object)
                {
                    eventName = GetString(ev, "name");
                }

                var color = "";
                if (alert.TryGetProperty("color", out var cl) && cl.ValueKind == JsonValueKind.Object)
                {
                    color = GetString(cl, "code");
                }

                var area = WarningItem.AreaOfPublisher(sender);
                if (area.Length == 0)
                {
                    area = regionDisplay;
                }

                result.Add(WarningItem.FromQWeather(id, sender, eventName, color, severity, headline, description, area));
            }
            catch
            {
                // 单条异常跳过
            }
        }

        return result;
    }

    /// <summary>解析 grepalarm_cn.php 的 <c>var alarminfo={...};</c> 结构。</summary>
    private static List<WarningItem> ParseWeather(string text)
    {
        var result = new List<WarningItem>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return result;
        }

        var json = text.Substring(start, end - start + 1);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var row in data.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 7)
            {
                continue;
            }

            try
            {
                result.Add(WarningItem.FromRow(
                    row[0].GetString() ?? "",
                    row[1].GetString() ?? "",
                    row[2].GetString() ?? "0",
                    row[3].GetString() ?? "0",
                    row[4].GetString() ?? "",
                    row[6].GetString() ?? ""));
            }
            catch
            {
                // 单条数据异常跳过
            }
        }

        return result;
    }

    /// <summary>
    /// 中国地震预警网早期预警序列：按时间窗 / 震级 / 距离筛，并按「震源距 / S 波速度 - 已过时间」
    /// 估算地震波到达本地的剩余秒数（与手机系统级地震预警的倒计时口径一致）。
    /// </summary>
    private async Task<List<WarningItem>> FetchEewAsync()
    {
        var result = new List<WarningItem>();
        var window = Math.Max(1, _settings.QuakeWindowMinutes);
        var since = DateTimeOffset.Now.ToUnixTimeSeconds() - window * 60 - 60;

        var json = await GetAsync($"{EewUrl}?updates=10&start_at={since}", null).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var now = DateTime.Now;
        var minMagnitude = _settings.QuakeMinMagnitude;
        var radius = Math.Max(50, _settings.QuakeRadiusKm);

        foreach (var row in data.EnumerateArray())
        {
            if (result.Count >= 3)
            {
                break;
            }

            if (!row.TryGetProperty("startAt", out var startElement) || startElement.ValueKind != JsonValueKind.Number)
            {
                continue;
            }

            var startMs = startElement.GetInt64();
            var time = DateTimeOffset.FromUnixTimeMilliseconds(startMs).ToLocalTime().DateTime;
            if ((now - time).TotalMinutes > window)
            {
                continue;
            }

            if (!row.TryGetProperty("magnitude", out var magElement) || !magElement.TryGetDouble(out var magnitude)
                || magnitude < minMagnitude)
            {
                continue;
            }

            row.TryGetProperty("latitude", out var latElement);
            row.TryGetProperty("longitude", out var lonElement);
            row.TryGetProperty("depth", out var depthElement);
            var lat = latElement.TryGetDouble(out var la) ? la : 0;
            var lon = lonElement.TryGetDouble(out var lo) ? lo : 0;
            var depth = depthElement.TryGetDouble(out var dp) ? dp : 10;

            var distance = DistanceKm(_settings.Latitude, _settings.Longitude, lat, lon);
            if (distance > radius)
            {
                continue;
            }

            // 震源距（含深度），除以 S 波速度得到走时，再减掉地震已经过去的时间
            var hypocentral = Math.Sqrt(distance * distance + depth * depth);
            var remain = hypocentral / SWaveSpeedKmps - (now - time).TotalSeconds;

            var arrival = "";
            if (remain > 0 && remain <= 180)
            {
                arrival = $"{Math.Round(remain)}秒";
            }

            var epicenter = row.TryGetProperty("epicenter", out var epi) ? epi.GetString() ?? "" : "";
            var eventId = row.TryGetProperty("eventId", out var eid) ? eid.ToString() : startMs.ToString();

            result.Add(WarningItem.FromQuake("eew-" + eventId, epicenter, magnitude,
                time.ToString("yyyy-MM-dd HH:mm:ss"), lat, lon, arrival));
        }

        return result;
    }

    /// <summary>中国地震台网目录，按时间窗 / 震级 / 距离筛。</summary>
    private async Task<List<WarningItem>> FetchQuakesAsync()
    {
        var result = new List<WarningItem>();

        using var request = new HttpRequestMessage(HttpMethod.Get, QuakeUrl);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Referer", "http://www.ceic.ac.cn/");

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var now = DateTime.Now;
        var window = Math.Max(1, _settings.QuakeWindowMinutes);
        var minMagnitude = _settings.QuakeMinMagnitude;
        var radius = Math.Max(50, _settings.QuakeRadiusKm);
        var lat0 = _settings.Latitude;
        var lon0 = _settings.Longitude;

        var scanned = 0;
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            if (++scanned > 300 || result.Count >= 3)
            {
                break;
            }

            var timeText = GetString(row, "time");
            if (!DateTime.TryParse(timeText, out var time))
            {
                continue;
            }

            if ((now - time).TotalMinutes > window)
            {
                continue;
            }

            if (!row.TryGetProperty("magnitude", out var magElement) || !magElement.TryGetDouble(out var magnitude))
            {
                continue;
            }

            if (magnitude < minMagnitude)
            {
                continue;
            }

            row.TryGetProperty("latitude", out var latElement);
            row.TryGetProperty("longitude", out var lonElement);
            var lat = latElement.TryGetDouble(out var la) ? la : 0;
            var lon = lonElement.TryGetDouble(out var lo) ? lo : 0;

            if (DistanceKm(lat0, lon0, lat, lon) > radius)
            {
                continue;
            }

            result.Add(WarningItem.FromQuake(GetString(row, "id"), GetString(row, "location"), magnitude,
                timeText, lat, lon));
        }

        return result;
    }

    /// <summary>中央气象台台风网：只取正在活动（status=start）的台风。</summary>
    private async Task<List<WarningItem>> FetchTyphoonsAsync()
    {
        var result = new List<WarningItem>();
        var text = await GetAsync("http://typhoon.nmc.cn/weatherservice/typhoon/jsons/list_default",
            "http://typhoon.nmc.cn/web.html").ConfigureAwait(false);

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return result;
        }

        using var doc = JsonDocument.Parse(text.Substring(start, end - start + 1));
        if (!doc.RootElement.TryGetProperty("typhoonList", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var row in list.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 8)
            {
                continue;
            }

            var status = TextOf(row[7], "");
            if (!string.Equals(status, "start", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = TextOf(row[2], "");
            if (name.Length == 0)
            {
                name = TextOf(row[1], "");
            }

            var number = TextOf(row[3], "");

            var forecast = "";
            var level = WarningLevel.Orange;
            var minDistance = double.MaxValue;
            try
            {
                var id = row[0].ValueKind == JsonValueKind.Number ? row[0].GetInt64().ToString() : TextOf(row[0], "");
                if (id.Length > 0)
                {
                    var detail = await FetchTyphoonDetailAsync(id).ConfigureAwait(false);
                    forecast = detail.Forecast;
                    level = detail.Level;
                    minDistance = detail.MinDistance;
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write($"台风 {name} 路径解析失败：{ex.Message}");
            }

            // 只保留「预测路线经过本区域」的台风：取中央气象台预报点与本地的最小距离
            var radius = Math.Max(50, _settings.TyphoonRadiusKm);
            if (!string.IsNullOrEmpty(_settings.RegionCity) && minDistance > radius)
            {
                PluginLog.Write(minDistance == double.MaxValue
                    ? $"台风 {name}（{number}）：没有预测数据，无法判断是否经过本地，跳过"
                    : $"台风 {name}（{number}）：预测路线最近 {minDistance:0} 公里，超出 {radius} 公里，跳过");
                continue;
            }

            result.Add(WarningItem.FromTyphoon(name, number, TextOf(row[6], ""), forecast, level));
            PluginLog.Write($"台风 {name}（{number}）：{(forecast.Length == 0 ? "无预测数据" : forecast)}");
        }

        if (result.Count == 0)
        {
            PluginLog.Write($"台风列表：共 {list.GetArrayLength()} 条，没有正在活动的台风");
        }

        return result;
    }

    /// <summary>台风详情（路径预测 + 预测点距本地最近距离）。</summary>
    private readonly record struct TyphoonDetail(string Forecast, WarningLevel Level, double MinDistance = double.MaxValue);

    /// <summary>
    /// 台风网 view_&lt;id&gt;：typhoon[8] 是全部观测点，最后一点的第 11 项挂各家机构预报，
    /// 其中 BABJ 是中央气象台，补齐是这样 [时效小时, 起报时间, 经度, 纬度, 气压, 风速, 机构, 强度]。
    /// </summary>
    private async Task<TyphoonDetail> FetchTyphoonDetailAsync(string id)
    {
        var none = new TyphoonDetail("", WarningLevel.Orange);
        var text = await GetAsync($"http://typhoon.nmc.cn/weatherservice/typhoon/jsons/view_{id}",
            "http://typhoon.nmc.cn/web.html").ConfigureAwait(false);

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return none;
        }

        using var doc = JsonDocument.Parse(text.Substring(start, end - start + 1));
        if (!doc.RootElement.TryGetProperty("typhoon", out var tym) || tym.ValueKind != JsonValueKind.Array
            || tym.GetArrayLength() < 9)
        {
            return none;
        }

        var points = tym[8];
        if (points.ValueKind != JsonValueKind.Array || points.GetArrayLength() == 0)
        {
            return none;
        }

        var last = points[points.GetArrayLength() - 1];
        if (last.ValueKind != JsonValueKind.Array || last.GetArrayLength() < 4)
        {
            return none;
        }

        var level = LevelOfTyphoon(TextOf(last[3], ""));

        if (last.GetArrayLength() <= 11 || last[11].ValueKind != JsonValueKind.Object
            || !last[11].TryGetProperty("BABJ", out var fc) || fc.ValueKind != JsonValueKind.Array)
        {
            return new TyphoonDetail("", level);
        }

        var withDistance = Math.Abs(_settings.Latitude) > 0.01 || Math.Abs(_settings.Longitude) > 0.01;
        var bestHours = 0;
        var bestDistance = double.MaxValue;
        var bestLevel = "";

        foreach (var p in fc.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 8
                || p[0].ValueKind != JsonValueKind.Number
                || p[2].ValueKind != JsonValueKind.Number
                || p[3].ValueKind != JsonValueKind.Number)
            {
                continue;
            }

            var hours = p[0].GetInt32();
            if (hours <= 0)
            {
                continue;
            }

            var dist = DistanceKm(_settings.Latitude, _settings.Longitude, p[3].GetDouble(), p[2].GetDouble());
            if (dist < bestDistance)
            {
                bestDistance = dist;
                bestHours = hours;
                bestLevel = TextOf(p[7], "");
            }
        }

        if (bestHours <= 0)
        {
            return new TyphoonDetail("", level);
        }

        var zh = ZhTyphoonLevel(bestLevel);
        var forecast = withDistance
            ? $"预计{bestHours}小时{zh} 距{bestDistance:0}公里"
            : $"预计{bestHours}小时{zh}";

        return new TyphoonDetail(forecast, level, withDistance ? bestDistance : double.MaxValue);
    }

    private static string ZhTyphoonLevel(string code) => code switch
    {
        "SuperTY" => "超强台风",
        "STY" => "强台风",
        "TY" => "台风",
        "STS" => "强热带风暴",
        "TS" => "热带风暴",
        "TD" => "热带低压",
        _ => ""
    };

    private static WarningLevel LevelOfTyphoon(string code) => code switch
    {
        "SuperTY" or "STY" => WarningLevel.Red,
        "TY" => WarningLevel.Orange,
        "STS" => WarningLevel.Yellow,
        _ => WarningLevel.Blue
    };

    /// <summary>中央气象台「地质灾害气象风险预警」页面，正文内嵌在 HTML 里。</summary>
    private async Task<WarningItem?> FetchGeohazardAsync()
    {
        var html = await GetAsync("http://www.nmc.cn/publish/geohazard.html", "http://www.nmc.cn/")
            .ConfigureAwait(false);

        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = Regex.Replace(text, @"\s+", " ");

        // 正文是「预计，10月9日20时至10日20时，海南东南部部分地区发生地质灾害的气象风险较高（黄色预警）」
        var risk = Regex.Match(text,
            @"([\u4e00-\u9fa5]{2,14}?)(?:部分地区|局部地区|等地)发生地质灾害的气象风险(?:较高|很高|高)?" +
            @"[（(](?<color>红|橙|黄|蓝)色预警[）)]");
        if (!risk.Success)
        {
            return null;
        }

        var level = risk.Groups["color"].Value switch
        {
            "红" => WarningLevel.Red,
            "橙" => WarningLevel.Orange,
            "黄" => WarningLevel.Yellow,
            _ => WarningLevel.Blue
        };

        // 有效期：「预计，10月9日20时至10日20时」
        var dateMatch = Regex.Match(text, @"预计[，,]?\s*(?<month>\d{1,2})月(?<day>\d{1,2})日(?<hour>\d{1,2})时至");
        if (dateMatch.Success)
        {
            var month = int.Parse(dateMatch.Groups["month"].Value);
            var day = int.Parse(dateMatch.Groups["day"].Value);
            var now = DateTime.Now;
            var issued = new DateTime(now.Year, month, day);
            if (issued > now.AddDays(1))
            {
                issued = issued.AddYears(-1);
            }

            if ((now - issued).TotalDays > Math.Max(1, _settings.GeohazardMaxAgeDays))
            {
                PluginLog.Write($"地质灾害预警是 {month} 月 {day} 日发布的，已超过 {_settings.GeohazardMaxAgeDays} 天，跳过");
                return null;
            }
        }

        var area = risk.Groups[1].Value + "部分地区";

        // 通知正文用页面原文整句：自然资源部与中国气象局 X月X日X时联合发布……（黄色预警）
        var summary = "";
        var full = Regex.Match(text, @"自然资源部与中国气象局.{0,220}?（(?:红|橙|黄|蓝)色预警）");
        if (full.Success)
        {
            summary = Regex.Replace(full.Value, @"\s+", "").Trim();
        }
        else
        {
            var from = Math.Max(0, risk.Index - 40);
            summary = Regex.Replace(text.Substring(from, Math.Min(200, text.Length - from)), @"\s+", "").Trim();
        }

        return WarningItem.FromGeohazard(area, level, "地质灾害气象风险预警", summary);
    }

    /// <summary>空气质量：按设置的经纬度取 PM2.5，超过阈值才算一条。</summary>
    private async Task<WarningItem?> FetchAirAsync()
    {
        var lat = _settings.Latitude.ToString("0.0000");
        var lon = _settings.Longitude.ToString("0.0000");
        var url = $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat}&longitude={lon}" +
                  "&current=pm2_5";

        var json = await GetAsync(url, null).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("current", out var current) ||
            !current.TryGetProperty("pm2_5", out var pmElement) ||
            !pmElement.TryGetDouble(out var pm25))
        {
            return null;
        }

        if (pm25 < Math.Max(10, _settings.AirPm25Threshold))
        {
            return null;
        }

        var place = string.IsNullOrWhiteSpace(_settings.AirPlace) ? _settings.RegionCity ?? "" : _settings.AirPlace;
        return WarningItem.FromAir(pm25, place);
    }

    private static async Task<string> GetAsync(string url, string? referer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (!string.IsNullOrEmpty(referer))
        {
            request.Headers.TryAddWithoutValidation("Referer", referer);
        }

        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    private static string TextOf(JsonElement element, string fallback)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? fallback,
            JsonValueKind.Number => element.ToString(),
            _ => fallback
        };
    }

    private List<WarningItem> Filter(List<WarningItem> items, bool strictDistrict)
    {
        var city = CityCatalog.FindCity(_settings.RegionCity);
        var district = CityCatalog.FindDistrict(city, _settings.RegionDistrict);
        var cityKey = city.Key.Trim();
        var districtKey = strictDistrict ? district.Key.Trim() : "";

        var useGeo = _settings.UseGeoFilter;
        var lat0 = _settings.Latitude;
        var lon0 = _settings.Longitude;
        var radius = Math.Max(1, _settings.RadiusKm);

        return items.Where(w =>
        {
            // 和风天气按坐标取数，返回的本身就是该位置生效的预警，不再按地名二次过滤
            if (string.Equals(w.Category, "qweather", StringComparison.Ordinal))
            {
                return true;
            }

            if (cityKey.Length > 0 && !w.Area.Contains(cityKey, StringComparison.Ordinal))
            {
                return false;
            }

            if (districtKey.Length > 0 && !w.Area.Contains(districtKey, StringComparison.Ordinal))
            {
                return false;
            }

            // 没有经纬度的条目（国家应急广播不提供）就只按地区文字过滤
            if (useGeo && (Math.Abs(w.Latitude) > 0.01 || Math.Abs(w.Longitude) > 0.01))
            {
                if (DistanceKm(lat0, lon0, w.Latitude, w.Longitude) > radius)
                {
                    return false;
                }
            }

            return true;
        }).ToList();
    }

    private static string GetString(JsonElement row, string name)
    {
        if (row.TryGetProperty(name, out var value))
        {
            return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
        }

        return "";
    }

    private static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371.0;
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLon = (lon2 - lon1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}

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

    /// <summary>本轮刷新里官方已发「解除」的地区 + 类型，对应的生效条目要一起撤下。</summary>
    private readonly HashSet<string> _lifted = new(StringComparer.OrdinalIgnoreCase);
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
            _lifted.Clear();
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
            else if (source == SourceAuto)
            {
                // 自动：两边都拉，各自按地区过滤；一边有、另一边没有就用有的一边
                async Task<(List<WarningItem> Items, bool Ok)> SafeFetchAsync(
                    Func<Task<List<WarningItem>>> fetch, string label)
                {
                    try
                    {
                        return (await fetch().ConfigureAwait(false), true);
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Write("自动模式：" + label + "失败 " + ex.Message);
                        return (new List<WarningItem>(), false);
                    }
                }

                var cmgTask = SafeFetchAsync(FetchCmgAsync, "国家应急广播");
                var wxTask = SafeFetchAsync(FetchWeatherAsync, "中国天气网");
                var nmcTask = SafeFetchAsync(() => FetchNmccAsync(), "中央气象台");
                await Task.WhenAll(cmgTask, wxTask, nmcTask).ConfigureAwait(false);

                var cmgAll = cmgTask.Result.Items;
                var wxAll = wxTask.Result.Items;
                weather = cmgAll.Concat(wxAll).ToList();

                var cmgMatched = Filter(cmgAll, true);
                if (_settings.VerifyWithWeather)
                {
                    // 天气网这次没拉到（超时 / 0 条）也要核一次，交给里面按「新发布」兜底，
                    // 不能让应急广播里的旧新闻条目当成有效预警一直显示。
                    cmgMatched = VerifyAgainstWeather(cmgMatched, wxAll, nmcTask.Result.Items);
                }

                var wxMatched = Filter(wxAll, true);

                cmgMatched = Dedup(cmgMatched);
                wxMatched = Dedup(wxMatched);

                if (cmgMatched.Count == 0 && wxMatched.Count > 0)
                {
                    matched = wxMatched;
                    sourceName = "自动 · 中国天气网";
                }
                else if (wxMatched.Count == 0 && cmgMatched.Count > 0)
                {
                    matched = cmgMatched;
                    sourceName = "自动 · 国家应急广播";
                }
                else
                {
                    // 两边都有：以应急广播为主，天气网只补它没有的条目
                    var seen = new HashSet<string>(cmgMatched.Select(w => w.ShortText), StringComparer.Ordinal);
                    matched = new List<WarningItem>(cmgMatched);
                    foreach (var w in wxMatched)
                    {
                        if (seen.Add(w.ShortText))
                        {
                            matched.Add(w);
                        }
                    }

                    sourceName = $"自动 · 应急广播 {cmgMatched.Count} / 天气网 {wxMatched.Count}";
                }
            }
            else
            {
                var fromCmg = true;
                try
                {
                    weather = await FetchCmgAsync().ConfigureAwait(false);
                    sourceName = "国家应急广播";
                }
                catch (Exception ex)
                {
                    PluginLog.Write("国家应急广播接口失败，回退中国天气网：" + ex.Message);
                    sourceName = "中国天气网";
                    fromCmg = false;
                    weather = await FetchWeatherAsync().ConfigureAwait(false);
                }

                matched = Filter(weather, true);

                if (fromCmg && _settings.VerifyWithWeather)
                {
                    try
                    {
                        var wxCheck = await FetchWeatherAsync().ConfigureAwait(false);
                        var nmcCheck = new List<WarningItem>();
                        try
                        {
                            nmcCheck = await FetchNmccAsync().ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            PluginLog.Write("中央气象台核对源获取失败：" + ex.Message);
                        }

                        matched = VerifyAgainstWeather(matched, wxCheck, nmcCheck);
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Write("天气网核对失败：" + ex.Message);
                        matched = VerifyAgainstWeather(matched, new List<WarningItem>(), null);
                    }
                }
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
                    PluginLog.Write("空气重污染预警获取失败：" + ex.Message);
                }
            }

            if (_settings.UseMountainFlood)
            {
                try
                {
                    var flood = await FetchMountainFloodAsync().ConfigureAwait(false);
                    if (flood != null)
                    {
                        extras.AddRange(Filter(new List<WarningItem> { flood }, false));
                    }
                }
                catch (Exception ex)
                {
                    PluginLog.Write("山洪灾害气象预警获取失败：" + ex.Message);
                }
            }

            if (_settings.UseNmccAll)
            {
                try
                {
                    var nmccAll = await FetchNmccAllAsync().ConfigureAwait(false);
                    var nmccHits = Filter(nmccAll, true);
                    PluginLog.Write($"中央气象台全量预警：{nmccAll.Count} 条，命中本地 {nmccHits.Count} 条");
                    extras.AddRange(nmccHits);
                }
                catch (Exception ex)
                {
                    PluginLog.Write("中央气象台全量预警获取失败：" + ex.Message);
                }
            }

            if (_settings.UseCdcTip)
            {
                try
                {
                    var cdc = await FetchCdcAsync().ConfigureAwait(false);
                    if (cdc != null)
                    {
                        extras.Add(cdc);
                    }
                }
                catch (Exception ex)
                {
                    PluginLog.Write("公共卫生事件获取失败：" + ex.Message);
                }
            }

            var ordered = matched
                .Concat(quakes)
                .Concat(extras)
                .OrderByDescending(w => w.Level)
                .ThenBy(w => w.Area, StringComparer.Ordinal)
                .ToList();

            // 应急广播、天气网、中央气象台三路会有同一条预警，按显示文本去重
            ordered = Dedup(ordered);

            // 官方发了「解除」的同区同类预警，生效的那条也一起撤下
            if (_lifted.Count > 0)
            {
                ordered = RemoveLifted(ordered);
            }

            // 同一地区同一类型的多条（比如低温蓝色之后又发了低温黄色）只留最新那条
            ordered = CollapseSameKind(ordered);

            // 再按发布时间算时效：默认关闭，只按官方发布 / 解除来增减
            if (_settings.UseWeatherMaxAge)
            {
                ordered = DropExpired(ordered);
            }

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
                if (title.Length == 0)
                {
                    continue;
                }

                // 「××解除××预警」本身不是预警，但要把同区同类的生效条目一起撤下来
                if (title.Contains("解除", StringComparison.Ordinal))
                {
                    var liftKey = LiftKeyOf(title);
                    if (liftKey.Length > 0)
                    {
                        _lifted.Add(liftKey);
                        PluginLog.Write($"官方已解除：{title}");
                    }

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

    /// <summary>空气重污染预警：按经纬度取未来 24~48 小时 PM2.5，折算 AQI 后分级，只有达到预案条件才算一条。</summary>
    private async Task<WarningItem?> FetchAirAsync()
    {
        var lat = _settings.Latitude.ToString("0.0000");
        var lon = _settings.Longitude.ToString("0.0000");
        var url = $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat}&longitude={lon}" +
                  "&current=pm2_5&hourly=pm2_5&forecast_days=3&timezone=Asia%2FShanghai";

        var json = await GetAsync(url, null).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);

        var hourly = new List<int>();
        if (doc.RootElement.TryGetProperty("hourly", out var hourlyElement) &&
            hourlyElement.TryGetProperty("pm2_5", out var pmList) &&
            pmList.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in pmList.EnumerateArray())
            {
                hourly.Add(item.ValueKind == JsonValueKind.Number ? AqiFromPm25(item.GetDouble()) : 0);
            }
        }

        var currentAqi = 0;
        if (doc.RootElement.TryGetProperty("current", out var current) &&
            current.TryGetProperty("pm2_5", out var pmElement) &&
            pmElement.TryGetDouble(out var pm25))
        {
            currentAqi = AqiFromPm25(pm25);
        }

        if (hourly.Count == 0)
        {
            hourly.Add(currentAqi);
        }

        int Cnt(int hours, int threshold)
        {
            return hourly.Take(Math.Min(hours, hourly.Count)).Count(a => a >= threshold);
        }

        var max24 = hourly.Take(Math.Min(24, hourly.Count)).DefaultIfEmpty(0).Max();
        var h200In24 = Cnt(24, 200);
        var h200In48 = Cnt(48, 200);
        var h300In72 = Cnt(72, 300);

        WarningLevel level;
        string basis;
        if (h200In48 >= 24 && h300In72 >= 12)
        {
            level = WarningLevel.Red;
            basis = $"未来 48 小时有 {h200In48} 小时 AQI≥200，其中 {h300In72} 小时 AQI≥300";
        }
        else if (h200In48 >= 24)
        {
            level = WarningLevel.Orange;
            basis = $"未来 48 小时有 {h200In48} 小时 AQI≥200";
        }
        else if (h200In24 >= 12)
        {
            level = WarningLevel.Yellow;
            basis = $"未来 24 小时有 {h200In24} 小时 AQI≥200";
        }
        else
        {
            PluginLog.Write($"空气：实测 AQI {currentAqi}，未来 24 小时最高 {max24}，" +
                            $"AQI≥200 合计 {h200In48} 小时（48 小时内），未达重污染预警条件");
            return null;
        }

        var place = string.IsNullOrWhiteSpace(_settings.AirPlace) ? _settings.RegionCity ?? "" : _settings.AirPlace;
        var note = $"实测 AQI {currentAqi}，未来 24 小时最高 {max24}；{basis}，按《上海市空气重污染专项应急预案》分级";
        return WarningItem.FromAirPollution(Math.Max(currentAqi, max24), level, place, note);
    }

    /// <summary>PM2.5 浓度（μg/m³）按 HJ 633-2012 折算 AQI。</summary>
    private static int AqiFromPm25(double pm)
    {
        if (pm <= 0)
        {
            return 0;
        }

        (double Low, double High, int IndexLow, int IndexHigh)[] segments =
        {
            (0, 35, 0, 50),
            (35, 75, 50, 100),
            (75, 115, 100, 150),
            (115, 150, 150, 200),
            (150, 250, 200, 300),
            (250, 350, 300, 400),
            (350, 500, 400, 500)
        };

        foreach (var segment in segments)
        {
            if (pm <= segment.High)
            {
                return (int)Math.Round(
                    (segment.IndexHigh - segment.IndexLow) / (segment.High - segment.Low) * (pm - segment.Low) +
                    segment.IndexLow);
            }
        }

        return 500;
    }

    /// <summary>山洪灾害气象预警（水利部 + 中国气象局联合发布），页面长期保留最后一期，按有效期过滤。</summary>
    private async Task<WarningItem?> FetchMountainFloodAsync()
    {
        var html = await GetAsync("https://www.nmc.cn/publish/mountainflood.html", "http://www.nmc.cn/")
            .ConfigureAwait(false);

        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = Regex.Replace(text, @"\s+", " ");

        // 正文是「预计，10月23日20时至24日20时，浙江东部等地局部地区可能发生山洪灾害（蓝色预警）」
        var risk = Regex.Match(text,
            @"(?<area>[\u4e00-\u9fa5、，]{2,30}?)(?:等地)?(?:局部地区|部分地区|地区)?可能发生山洪灾害" +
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

        var dateMatch = Regex.Match(text, @"(?<month>\d{1,2})月(?<day>\d{1,2})日(?<hour>\d{1,2})时(?:联合)?发布");
        if (!dateMatch.Success)
        {
            dateMatch = Regex.Match(text, @"预计[，,]?\s*(?<month>\d{1,2})月(?<day>\d{1,2})日(?<hour>\d{1,2})时至");
        }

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

            if ((now - issued).TotalDays > Math.Max(1, _settings.MountainFloodMaxAgeDays))
            {
                PluginLog.Write($"山洪预警是 {month} 月 {day} 日发布的，已超过 {_settings.MountainFloodMaxAgeDays} 天，跳过");
                return null;
            }
        }

        var area = risk.Groups["area"].Value.Trim();
        if (area.Length == 0)
        {
            area = "全国";
        }

        var summary = "";
        var full = Regex.Match(text, @"水利部和?中国气象局.{0,240}?（(?:红|橙|黄|蓝)色预警）");
        if (full.Success)
        {
            summary = Regex.Replace(full.Value, @"\s+", "").Trim();
        }
        else
        {
            var from = Math.Max(0, risk.Index - 60);
            summary = Regex.Replace(text.Substring(from, Math.Min(240, text.Length - from)), @"\s+", "").Trim();
        }

        return WarningItem.FromMountainFlood(area, level, "山洪灾害气象预警", summary);
    }

    /// <summary>大范围关键词：命中才认为公共卫生事件影响范围较大。</summary>
    private static readonly string[] WideSpreadWords =
    {
        "多个省份", "多省份", "多省", "跨省", "跨地区", "大范围", "波及", "多地", "区域流行", "全国性"
    };

    /// <summary>公共卫生事件关键词：和范围词同时出现才算一条。</summary>
    private static readonly string[] PublicHealthWords =
    {
        "突发公共卫生事件", "暴发", "聚集性疫情", "流行", "疫情", "传染病"
    };

    /// <summary>中国疾控中心公共卫生事件：只保留影响范围较大的一条，普通月度提示不提醒也不显示。</summary>
    private async Task<WarningItem?> FetchCdcAsync()
    {
        var html = await GetAsync("https://www.chinacdc.cn/jkts/", null).ConfigureAwait(false);

        var matches = Regex.Matches(html, @"<h6><a href='(?<url>[^']+)'[^>]*>(?<title>[^<]{4,80})</a></h6>");
        foreach (Match match in matches)
        {
            var title = Regex.Replace(match.Groups["title"].Value, @"\s+", "").Trim();
            if (!title.Contains("提示", StringComparison.Ordinal) &&
                !title.Contains("预警", StringComparison.Ordinal) &&
                !title.Contains("事件", StringComparison.Ordinal))
            {
                continue;
            }

            var href = match.Groups["url"].Value.Trim();
            var link = href;
            try
            {
                link = new Uri(new Uri("https://www.chinacdc.cn/jkts/"), href).ToString();
            }
            catch
            {
                // 保留原始相对路径
            }

            var dateMatch = Regex.Match(href, @"t(?<y>\d{4})(?<m>\d{2})(?<d>\d{2})_");
            var issued = DateTime.MinValue;
            if (dateMatch.Success)
            {
                issued = new DateTime(
                    int.Parse(dateMatch.Groups["y"].Value),
                    int.Parse(dateMatch.Groups["m"].Value),
                    int.Parse(dateMatch.Groups["d"].Value));

                var age = (DateTime.Now.Date - issued.Date).TotalDays;
                if (age > Math.Max(1, _settings.CdcTipMaxAgeDays))
                {
                    PluginLog.Write($"公共卫生事件（{title}）已发布 {age:0} 天，超过 {_settings.CdcTipMaxAgeDays} 天，跳过");
                    return null;
                }
            }

            // 只有影响范围较大的事件才提醒、才显示：读正文找「多个省份 / 跨省 / 大范围 / 波及」这类说法
            var body = "";
            try
            {
                var article = await GetAsync(link, null).ConfigureAwait(false);
                var marker = article.IndexOf("id=\"articleCon\"", StringComparison.Ordinal);
                var slice = marker >= 0
                    ? article.Substring(marker, Math.Min(30000, article.Length - marker))
                    : article;
                body = Regex.Replace(slice, "<[^>]+>", " ");
                body = Regex.Replace(body, @"\s+", " ");
            }
            catch (Exception ex)
            {
                PluginLog.Write("公共卫生事件正文读取失败：" + ex.Message);
            }

            var scopeHit = WideSpreadWords.FirstOrDefault(k => body.Contains(k, StringComparison.Ordinal));
            var eventHit = PublicHealthWords.FirstOrDefault(k => body.Contains(k, StringComparison.Ordinal));
            if (scopeHit == null || eventHit == null)
            {
                PluginLog.Write($"公共卫生事件（{title}）影响范围未达较大（未同时出现范围词与事件词），不提醒也不显示");
                return null;
            }

            var summary = $"中国疾病预防控制中心 {(issued == DateTime.MinValue ? "" : issued.ToString("yyyy-MM-dd") + " 发布：")}" +
                          $"正文涉及「{scopeHit}」，属影响范围较大的公共卫生事件，点击查看原文";
            return WarningItem.FromCdc(title, link, summary.Trim());
        }

        return null;
    }

    /// <summary>中央气象台全国预警列表（补充源）。</summary>
    private async Task<List<WarningItem>> FetchNmccAllAsync()
    {
        var result = new List<WarningItem>();
        var city = (_settings.RegionCity ?? "").Trim();

        if (city.Length > 0)
        {
            result.AddRange(await FetchNmccPageAsync(city, 1).ConfigureAwait(false));
        }

        if (result.Count == 0)
        {
            result.AddRange(await FetchNmccPageAsync("", 2).ConfigureAwait(false));
        }

        return result;
    }

    private async Task<List<WarningItem>> FetchNmccPageAsync(string province, int pages)
    {
        var result = new List<WarningItem>();
        var encoded = Uri.EscapeDataString(province);

        for (var page = 1; page <= pages; page++)
        {
            var url = $"http://www.nmc.cn/rest/findAlarm?pageNo={page}&pageSize=100&signaltype=&signallevel=&province={encoded}";
            string json;
            try
            {
                json = await GetAsync(url, "http://www.nmc.cn/publish/alarm.html").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                PluginLog.Write($"中央气象台预警第 {page} 页获取失败：" + ex.Message);
                break;
            }

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("page", out var pageElement) ||
                !pageElement.TryGetProperty("list", out var list) ||
                list.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var count = 0;
            foreach (var row in list.EnumerateArray())
            {
                count++;
                var title = GetString(row, "title");
                if (title.Length == 0 ||
                    title.Contains("解除", StringComparison.Ordinal) ||
                    title.Contains("健康气象风险", StringComparison.Ordinal) ||
                    title.Contains("脑卒中", StringComparison.Ordinal))
                {
                    continue;
                }

                var path = GetString(row, "url");
                var detail = path.Length == 0 ? "" : "http://www.nmc.cn" + path;
                result.Add(WarningItem.FromCmg(GetString(row, "alertid"), title, "", detail, ""));
            }

            if (count < 100)
            {
                break;
            }
        }

        return result;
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

    // 天气网、中央气象台都核对不了时，应急广播条目只认这个时长内发布的：
    // 应急广播是「发布」新闻流，已解除的预警仍挂在列表里，不能按原样放行。
    private static readonly TimeSpan FreshWindow = TimeSpan.FromHours(2);

    /// <summary>
    /// 用中国天气网核对应急广播的条目：同地区、同预警类型在天气网已经找不到，说明这条预警已解除 / 过期，
    /// 只是应急广播那边作为「发布」新闻一直挂着，这里把它丢掉。
    /// 天气网这次没数据时，先改用中央气象台核对；两个源都核不了，只保留刚发布的，避免旧条目误显示。
    /// </summary>
    private static List<WarningItem> VerifyAgainstWeather(List<WarningItem> cmgItems,
        List<WarningItem> weatherItems, List<WarningItem>? nmcItems = null)
    {
        if (cmgItems.Count == 0)
        {
            return cmgItems;
        }

        var nmc = nmcItems ?? new List<WarningItem>();

        if (weatherItems == null || weatherItems.Count == 0)
        {
            // 天气网这次没有数据（超时 / 全国 0 条）：不能整批放行，否则应急广播里
            // 已经解除的旧新闻条目会一直被当成有效预警显示。
            // 先用中央气象台单独核对；两个源都核不了，就只认刚发布的。
            if (nmc.Count > 0)
            {
                var aliveByNmcList = cmgItems.Where(item =>
                {
                    var kind = NormalizeKind(item.Kind);
                    return nmc.Any(w => SameKind(kind, NormalizeKind(w.Kind)) && SameArea(item.Area, w.Area));
                }).ToList();

                PluginLog.Write(
                    $"天气网核对：天气网 0 条，改用中央气象台核对，应急广播 {cmgItems.Count} 条里 " +
                    $"{aliveByNmcList.Count} 条仍有对应预警，其余按已解除丢弃");
                return aliveByNmcList;
            }

            var fresh = new List<WarningItem>();
            var stale = new List<string>();
            foreach (var item in cmgItems)
            {
                if (item.PublishedAt is DateTime t && DateTime.Now - t > FreshWindow)
                {
                    stale.Add($"{item.Area}{item.Kind}{item.LevelText}预警（{t:MM-dd HH:mm}）");
                    continue;
                }

                fresh.Add(item);
            }

            PluginLog.Write(stale.Count > 0
                ? $"天气网核对：核对源都不可用，只保留 {FreshWindow.TotalHours:0} 小时内发布的，" +
                  $"丢弃 {stale.Count} 条旧预警：" + string.Join("、", stale.Take(6)) + (stale.Count > 6 ? " 等" : "")
                : $"天气网核对：核对源都不可用，应急广播 {cmgItems.Count} 条都是新发布的，原样保留");

            return fresh;
        }

        var kept = new List<WarningItem>();
        var dropped = new List<string>();
        var keptByNmc = 0;

        foreach (var item in cmgItems)
        {
            var kind = NormalizeKind(item.Kind);
            var aliveByWeather = weatherItems.Any(w =>
                SameKind(kind, NormalizeKind(w.Kind)) && SameArea(item.Area, w.Area));

            if (aliveByWeather)
            {
                kept.Add(item);
                continue;
            }

            // 天气网没收录时再问一次中央气象台：它还挂着就说明没解除，保留。
            var aliveByNmc = nmc.Any(w =>
                SameKind(kind, NormalizeKind(w.Kind)) && SameArea(item.Area, w.Area));

            if (aliveByNmc)
            {
                kept.Add(item);
                keptByNmc++;
                continue;
            }

            dropped.Add($"{item.Area}{item.Kind}{item.LevelText}预警");
        }

        var nmcNote = keptByNmc > 0 ? $"其中 {keptByNmc} 条由中央气象台确认仍有效" : "";
        PluginLog.Write(dropped.Count > 0
            ? $"天气网核对：应急广播 {cmgItems.Count} 条里 {dropped.Count} 条在天气网和中央气象台都已无对应预警，按已解除丢弃" +
              (nmcNote.Length > 0 ? $"（{nmcNote}）" : "") + "：" +
              string.Join("、", dropped.Take(6)) + (dropped.Count > 6 ? " 等" : "")
            : $"天气网核对：应急广播 {cmgItems.Count} 条全部仍有对应预警" + (nmcNote.Length > 0 ? $"（{nmcNote}）" : ""));

        return kept;
    }

    /// <summary>
    /// 中央气象台预警列表（www.nmc.cn/rest/findAlarm），按设置的城市过滤。
    /// 用作天气网之外的第二核对源：天气网没收录、但中央气象台还挂着的预警不判失效。
    /// 注意：实测上海的气象预警不进这个列表（province=上海市 返回 0 条），对上海只会是空列表。
    /// </summary>
    private async Task<List<WarningItem>> FetchNmccAsync()
    {
        var result = new List<WarningItem>();
        var province = (_settings.RegionCity ?? "").Trim();
        if (province.Length == 0)
        {
            return result;
        }

        var encoded = Uri.EscapeDataString(province);
        var url = $"http://www.nmc.cn/rest/findAlarm?pageNo=1&pageSize=50&signaltype=&signallevel=&province={encoded}";

        var json = await GetAsync(url, "http://www.nmc.cn/publish/alarm.html").ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("page", out var page) ||
            !page.TryGetProperty("list", out var list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var row in list.EnumerateArray())
        {
            var title = GetString(row, "title");
            if (title.Length == 0 || title.Contains("解除", StringComparison.Ordinal))
            {
                continue;
            }

            var path = GetString(row, "url");
            var detail = path.Length == 0 ? "" : "http://www.nmc.cn" + path;
            result.Add(WarningItem.FromCmg(GetString(row, "alertid"), title, "", detail, ""));
        }

        return result;
    }

    /// <summary>去掉「预警 / 信号」后缀，方便两边对预警类型。</summary>
    private static string NormalizeKind(string kind)
    {
        return (kind ?? "").Trim()
            .Replace("预警信号", "")
            .Replace("预警", "")
            .Replace("信号", "")
            .Trim();
    }

    private static bool SameKind(string a, string b)
    {
        // 有一边解析不出类型时只按地区判断，宁可多留也不误删。
        if (a.Length == 0 || b.Length == 0)
        {
            return true;
        }

        return string.Equals(a, b, StringComparison.Ordinal)
               || a.Contains(b, StringComparison.Ordinal)
               || b.Contains(a, StringComparison.Ordinal);
    }

    /// <summary>地区名互相包含即算同一地区（「上海市」与「上海市浦东新区」）。</summary>
    private static bool SameArea(string a, string b)
    {
        a = (a ?? "").Trim();
        b = (b ?? "").Trim();
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return true;
        }

        var shorter = a.Length <= b.Length ? a : b;
        var longer = a.Length <= b.Length ? b : a;
        return shorter.Length >= 3 && longer.Contains(shorter, StringComparison.Ordinal);
    }

    /// <summary>同一条预警会同时出现在应急广播、天气网、中央气象台，按「显示文本 + 地区」去重。</summary>
    private static List<WarningItem> Dedup(List<WarningItem> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return items.Where(w => seen.Add(w.ShortText + "|" + w.Area)).ToList();
    }

    /// <summary>「上海市浦东新区解除低温黄色预警」→「低温|上海市浦东新区」，用来撤掉同区同类的生效条目。</summary>
    private static readonly Regex LiftPattern = new(
        @"^(?<area>.{2,30}?)(?:已?解除)(?<kind>[^\s解除]{0,12}?)(?:红色|橙色|黄色|蓝色)预警",
        RegexOptions.Compiled);

    private static string LiftKeyOf(string title)
    {
        try
        {
            var m = LiftPattern.Match(title.Trim());
            if (!m.Success)
            {
                return "";
            }

            var area = WarningItem.NormalizeArea(m.Groups["area"].Value);
            var kind = NormalizeKind(m.Groups["kind"].Value);
            if (area.Length < 2 || kind.Length == 0)
            {
                return "";
            }

            return kind + "|" + area;
        }
        catch
        {
            return "";
        }
    }

    private List<WarningItem> RemoveLifted(List<WarningItem> items)
    {
        var kept = new List<WarningItem>();
        foreach (var w in items)
        {
            if (w.IsQuake || w.Category is "typhoon" or "geohazard" or "health" or "air")
            {
                kept.Add(w);
                continue;
            }

            var key = NormalizeKind(w.Kind) + "|" + (w.Area ?? "").Trim();
            if (_lifted.Contains(key))
            {
                PluginLog.Write($"{w.ShortText} · {w.Area} 已被官方解除，撤下");
                continue;
            }

            kept.Add(w);
        }

        return kept;
    }

    /// <summary>
    /// 同一地区、同一类型只留一条：气象台升级发布（低温蓝色 → 低温黄色）后，旧那条就作废了。
    /// 有发布时间的按时间取最新，都没有时间就取等级最高的。
    /// </summary>
    private static List<WarningItem> CollapseSameKind(List<WarningItem> items)
    {
        var result = new List<WarningItem>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in items)
        {
            // 地震、台风、地质灾害、公共卫生各自独立，不参与合并
            if (w.IsQuake || w.Category is "typhoon" or "geohazard" or "health" or "air")
            {
                result.Add(w);
                continue;
            }

            var key = NormalizeKind(w.Kind) + "|" + (w.Area ?? "").Trim();
            if (key.Length <= 1 || !index.TryGetValue(key, out var at))
            {
                index[key] = result.Count;
                result.Add(w);
                continue;
            }

            var old = result[at];
            if (IsNewer(w, old))
            {
                PluginLog.Write($"同区同类取最新：{old.ShortText} · {old.Area} 被更新的 {w.ShortText} 取代");
                result[at] = w;
            }
            else
            {
                PluginLog.Write($"同区同类取最新：{w.ShortText} · {w.Area} 已有更新的 {old.ShortText}，丢弃");
            }
        }

        return result;
    }

    private static bool IsNewer(WarningItem a, WarningItem b)
    {        if (a.PublishedAt.HasValue && b.PublishedAt.HasValue)
        {
            if (a.PublishedAt.Value != b.PublishedAt.Value)
            {
                return a.PublishedAt.Value > b.PublishedAt.Value;
            }

            return a.Level > b.Level;
        }

        // 一个有发布时间、一个没有：以有时间的为准（天气网那路不带时间，不能拿它顶掉刚发的）
        if (a.PublishedAt.HasValue != b.PublishedAt.HasValue)
        {
            return a.PublishedAt.HasValue;
        }

        return a.Level > b.Level;
    }

    /// <summary>
    /// 气象预警按发布时间算时效：超过设置的小时数（默认 24）就当作已过期，不再显示也不再提醒。
    /// 台风、地质灾害、山洪、公共卫生有自己的有效期字段，不走这条。
    /// </summary>
    private List<WarningItem> DropExpired(List<WarningItem> items)
    {
        var hours = Math.Clamp(_settings.WeatherMaxAgeHours, 1, 240);
        var limit = TimeSpan.FromHours(hours);
        var now = DateTime.Now;
        var kept = new List<WarningItem>();

        foreach (var w in items)
        {
            if (w.IsQuake || w.Category is "typhoon" or "geohazard" or "health" or "air" || !w.PublishedAt.HasValue)
            {
                kept.Add(w);
                continue;
            }

            var age = now - w.PublishedAt.Value;
            if (age > limit)
            {
                PluginLog.Write($"{w.ShortText} · {w.Area} 发布于 {w.PublishedAt.Value:MM-dd HH:mm}，" +
                                $"已超过 {hours} 小时，按过期不再显示");
                continue;
            }

            kept.Add(w);
        }

        return kept;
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

using System.IO;
using System.Text.Json;

namespace WarningIsland.Models;

/// <summary>
/// 插件配置，首次运行在插件配置目录生成 settings.json。
/// </summary>
public sealed class PluginSettings
{
    private static string _configFolder = "";

    public static PluginSettings Current { get; private set; } = new();

    /// <summary>数据源：auto（自动，谁有预警用谁）/ cmg（国家应急广播）/ weather（中国天气网）。</summary>
    public string Source { get; set; } = "auto";

    /// <summary>旧版本只有 cmg/weather 两档，首次加载搬到「自动」。</summary>
    public bool SourceMigrated { get; set; }

    /// <summary>数据源地址（中国气象局公开预警接口，作备用）。</summary>
    public string ProviderUrl { get; set; } = "http://product.weather.com.cn/alarm/grepalarm_cn.php";

    /// <summary>
    /// 用中国天气网核对：应急广播里还挂着、但天气网同地区已没有同类预警的，视为已解除，不再显示。
    /// 应急广播的「发布」新闻不会随预警失效自动撤下，只有这个核对才能清掉过期条目。
    /// </summary>
    public bool VerifyWithWeather { get; set; } = true;

    /// <summary>是否同时显示中国地震台网的地震信息。</summary>
    public bool UseQuake { get; set; } = true;

    /// <summary>只显示最近多少分钟内发生的地震。</summary>
    public int QuakeWindowMinutes { get; set; } = 30;

    /// <summary>地震最低震级。</summary>
    public double QuakeMinMagnitude { get; set; } = 3.0;

    /// <summary>地震距离过滤半径（公里），相对下面设置的经纬度。</summary>
    public int QuakeRadiusKm { get; set; } = 500;

    /// <summary>用中国地震预警网（手机厂商同一数据源）取地震预警，可算出地震波到达秒数。</summary>
    public bool UseEew { get; set; } = true;

    /// <summary>地震单独轮询间隔（秒），默认 5 秒，只在启用预警网时生效。</summary>
    public int QuakePollSeconds { get; set; } = 5;

    /// <summary>是否显示正在活动的台风（中央气象台台风网）。</summary>
    public bool UseTyphoon { get; set; } = true;

    /// <summary>台风预报路径距本地的最大距离（公里），超出则不显示。</summary>
    public int TyphoonRadiusKm { get; set; } = 500;

    /// <summary>是否显示地质灾害气象风险预警（中央气象台）。</summary>
    public bool UseGeohazard { get; set; } = true;

    /// <summary>地质灾害预警的有效期（天），超过就当过期不显示。</summary>
    public int GeohazardMaxAgeDays { get; set; } = 7;

    /// <summary>是否显示空气重污染预警（按 AQI 分级）。</summary>
    public bool UseAirQuality { get; set; } = true;

    /// <summary>PM2.5 达到多少才显示（国内 115 起算中度、150 起算重度）。</summary>
    public int AirPm25Threshold { get; set; } = 150;

    /// <summary>空气质量取数用的地名，仅用于显示。</summary>
    public string AirPlace { get; set; } = "";

    /// <summary>是否显示山洪灾害气象预警（水利部 + 中国气象局）。</summary>
    public bool UseMountainFlood { get; set; } = true;

    /// <summary>山洪预警的有效期（天），页面长期保留旧内容，超过就当过期不显示。</summary>
    public int MountainFloodMaxAgeDays { get; set; } = 3;

    /// <summary>是否把中央气象台全国预警列表作为补充源。</summary>
    public bool UseNmccAll { get; set; } = true;

    /// <summary>是否显示中国疾控中心的公共卫生事件（公共卫生类，无官方预警接口时的替代）。</summary>
    public bool UseCdcTip { get; set; } = true;

    /// <summary>公共卫生事件的有效期（天），超过就当过期不显示。</summary>
    public int CdcTipMaxAgeDays { get; set; } = 30;

    /// <summary>是否在启动时把天气预报组件自动放进主界面第一行；默认关，需要时手动加。</summary>
    public bool AutoMountWeather { get; set; }

    /// <summary>选中的城市名，例如「上海市」；空表示不限地区。</summary>
    public string RegionCity { get; set; } = "上海市";

    /// <summary>选中的区县名，例如「金山区」；「全市」表示不按区过滤。</summary>
    public string RegionDistrict { get; set; } = "全市";

    /// <summary>旧版的关键字字段，只为兼容旧配置保留，不再使用。</summary>
    public string RegionKeyword { get; set; } = "";

    /// <summary>是否已经完成「关键字 -> 城市/区」的一次性迁移。</summary>
    public bool RegionMigrated { get; set; }

    /// <summary>正文配色：Level / Red / Yellow。</summary>
    public string TextColor { get; set; } = "Level";

    /// <summary>是否再按经纬度距离过滤。</summary>
    public bool UseGeoFilter { get; set; }

    public double Latitude { get; set; } = 31.2304;

    public double Longitude { get; set; } = 121.4737;

    /// <summary>启动时按网络出口 IP 自动定位，覆盖上面两个坐标。</summary>
    public bool AutoLocate { get; set; } = true;

    /// <summary>距离过滤半径（公里）。</summary>
    public int RadiusKm { get; set; } = 40;

    /// <summary>自动刷新间隔（秒）。</summary>
    public int RefreshSeconds { get; set; } = 300;

    /// <summary>最多显示几条预警。</summary>
    public int MaxItems { get; set; } = 3;

    /// <summary>正文字号，默认和其他主界面组件一致。</summary>
    public double FontSize { get; set; } = 16;

    /// <summary>没有预警时把组件连占位一起收起来（整行没别的组件时这行也会消失）；关着则显示灰色「无预警」。默认开。</summary>
    public bool HideWhenNone { get; set; } = true;

    /// <summary>是否在预警文字后面带上发布地区。</summary>
    public bool ShowArea { get; set; } = true;

    /// <summary>上课时只显示不弹提醒：组件照常显示预警，上课期间普通预警不弹原生提醒。</summary>
    public bool OnlyShowInBreak { get; set; } = true;

    /// <summary>紧急等级下限（Red / Orange / Yellow / Blue），这个等级及以上上课时也照常弹提醒。</summary>
    public string UrgentLevel { get; set; } = "Red";

    /// <summary>是否按发布时间算时效（默认关：只按官方发布 / 解除来增减预警）。</summary>
    public bool UseWeatherMaxAge { get; set; }

    /// <summary>精简界面：组件只显示「预警类型 + 等级 · 区县」，不带省市区前缀。默认开。</summary>
    public bool CompactMode { get; set; } = true;

    /// <summary>气象预警按发布时间算的时效（小时）：超过就当作已过期。默认 24。</summary>
    public int WeatherMaxAgeHours { get; set; } = 24;

    /// <summary>接到新预警时额外弹一次 ClassIsland 原生提醒。</summary>
    public bool NativeNotify { get; set; } = true;

    /// <summary>U 盘插入 / 拔出时弹一次原生提醒，提醒注意黑板推拉和插口。</summary>
    public bool NotifyUsb { get; set; } = true;

    /// <summary>U 盘提示卡的不透明度，1 为完全不透明。</summary>
    public double UsbPromptOpacity { get; set; } = 0.88;

    /// <summary>自动把组件插进主界面（没有时）。</summary>
    public bool AutoInsertComponent { get; set; } = true;

    /// <summary>天气预报后面是否跟一句温馨提示。</summary>
    public bool WeatherTip { get; set; } = true;

    public static PluginSettings Load(string configFolder)
    {
        _configFolder = configFolder;
        try
        {
            Directory.CreateDirectory(configFolder);
            var path = Path.Combine(configFolder, "settings.json");
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<PluginSettings>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded != null)
                {
                    // 旧版本默认字号是 20，比主界面其他组件大一圈，这里迁到 16。
                    if (Math.Abs(loaded.FontSize - 20) < 0.01)
                    {
                        loaded.FontSize = 16;
                    }

                    if (string.IsNullOrWhiteSpace(loaded.TextColor))
                    {
                        loaded.TextColor = "Level";
                    }

                    // 旧版本默认就是 cmg，没有「自动」这一档，首次加载升级到 auto。
                    if (!loaded.SourceMigrated)
                    {
                        loaded.SourceMigrated = true;
                        if (string.IsNullOrWhiteSpace(loaded.Source) ||
                            string.Equals(loaded.Source, "cmg", StringComparison.OrdinalIgnoreCase))
                        {
                            loaded.Source = "auto";
                        }
                    }

                    // 旧配置只有 RegionKeyword（如「上海」「浦东」），一次性搬进两级选项。
                    if (!loaded.RegionMigrated)
                    {
                        loaded.RegionMigrated = true;
                        var old = (loaded.RegionKeyword ?? "").Trim();
                        loaded.RegionCity = "上海市";
                        loaded.RegionDistrict = "全市";
                        if (old.Length >= 2)
                        {
                            var matched = false;
                            foreach (var city in CityCatalog.All)
                            {
                                foreach (var district in city.Districts)
                                {
                                    if (district.Key.Length >= 2 &&
                                        (old.Contains(district.Key) || district.Key.Contains(old)))
                                    {
                                        loaded.RegionCity = city.Display;
                                        loaded.RegionDistrict = district.Display;
                                        matched = true;
                                        break;
                                    }
                                }

                                if (matched)
                                {
                                    break;
                                }
                            }

                            if (!matched)
                            {
                                foreach (var city in CityCatalog.All)
                                {
                                    if (city.Key.Length >= 2 && old.Contains(city.Key))
                                    {
                                        loaded.RegionCity = city.Display;
                                        break;
                                    }
                                }
                            }
                        }

                        loaded.RegionKeyword = "";
                    }

                    if (string.IsNullOrWhiteSpace(loaded.RegionDistrict))
                    {
                        loaded.RegionDistrict = "全市";
                    }

                    Current = loaded;
                    loaded.Save();
                    return loaded;
                }
            }

            var defaults = new PluginSettings();
            File.WriteAllText(path, JsonSerializer.Serialize(defaults,
                new JsonSerializerOptions { WriteIndented = true }));
            Current = defaults;
            return defaults;
        }
        catch
        {
            Current = new PluginSettings();
            return Current;
        }
    }

    public void Save()
    {
        try
        {
            if (string.IsNullOrEmpty(_configFolder))
            {
                return;
            }

            Directory.CreateDirectory(_configFolder);
            File.WriteAllText(Path.Combine(_configFolder, "settings.json"),
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            Current = this;
        }
        catch (Exception ex)
        {
            Services.PluginLog.Write("保存设置失败：" + ex.Message);
        }
    }
}

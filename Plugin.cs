using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Core.Models.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WarningIsland.LiveCaption.Controls;
using WarningIsland.LiveCaption.Models;
using WarningIsland.LiveCaption.Services;
using WarningIsland.Models;
using WarningIsland.Services;

namespace WarningIsland;

[PluginEntrance]
public class Plugin : PluginBase
{
    private static WarningService? _service;
    private static WeatherService? _weather;

    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        var configFolder = PluginConfigFolder;
        PluginLog.Init(configFolder);
        var settings = PluginSettings.Load(configFolder);
        PluginLog.Write("插件初始化，地区 " + settings.RegionCity + " / " + settings.RegionDistrict +
                        "，数据源 " + settings.Source + "，地震 " + (settings.UseQuake ? "开" : "关") +
                        "，刷新 " + settings.RefreshSeconds + " 秒");

        services.AddSingleton(settings);
        services.AddSingleton<UsbWatchService>();
        services.AddSingleton<LessonStateService>();
        services.AddNotificationProvider<WarningNotificationProvider>();
        services.AddComponent<Controls.WarningComponent, Models.WarningSettings>();
        services.AddComponent<Controls.UsbReminderComponent, Models.UsbReminderSettings>();
        services.AddComponent<Controls.WeatherComponent, Models.WeatherSettings>();
        services.AddComponent<LiveCaptionComponent>();
        services.AddSettingsPage<Views.WarningSettingsPage>();

        try
        {
            _service?.Stop();
            _service = new WarningService(settings);
            _service.Start();
        }
        catch (Exception ex)
        {
            PluginLog.Write("启动预警服务出错：" + ex);
        }

        try
        {
            _weather?.Stop();
            _weather = new WeatherService(settings);
            _weather.Start();
        }
        catch (Exception ex)
        {
            PluginLog.Write("启动天气服务出错：" + ex);
        }

        if (settings.AutoMountWeather)
        {
            ScheduleWeatherMount();
        }

        try
        {
            InitLiveCaption(configFolder);
        }
        catch (Exception ex)
        {
            PluginLog.Write("启动实时字幕出错：" + ex);
        }

        if (settings.AutoLocate)
        {
            ScheduleAutoLocate(settings);
        }
    }

    /// <summary>启动几秒后按 IP 估一次位置，坐标真的变了才写盘并刷新。</summary>
    private static void ScheduleAutoLocate(PluginSettings settings)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(5000);
                var result = await GeoLocator.LocateAsync();
                if (!result.Ok)
                {
                    PluginLog.Write("自动定位失败：" + result.Error);
                    return;
                }

                var moved = Math.Abs(settings.Latitude - result.Latitude) > 0.001 ||
                            Math.Abs(settings.Longitude - result.Longitude) > 0.001;
                if (!moved)
                {
                    PluginLog.Write("自动定位：" + result.Place + "，与当前坐标一致");
                    return;
                }

                settings.Latitude = result.Latitude;
                settings.Longitude = result.Longitude;
                settings.Save();
                PluginLog.Write($"自动定位：{result.Place}（{result.Latitude:0.####}, {result.Longitude:0.####}）");
                _ = WarningService.Instance?.RefreshAsync(false);
            }
            catch (Exception ex)
            {
                PluginLog.Write("自动定位出错：" + ex.Message);
            }
        });
    }

    /// <summary>
    /// 实时字幕（实验性功能）：读 LiveCaptionSettings.json，按设置起字幕来源，应用退出时关掉。
    /// </summary>
    private static void InitLiveCaption(string configFolder)
    {
        var path = Path.Combine(configFolder, "LiveCaptionSettings.json");
        var caption = new LiveCaptionSettings();
        try
        {
            if (File.Exists(path))
            {
                caption = JsonSerializer.Deserialize<LiveCaptionSettings>(File.ReadAllText(path)) ?? new LiveCaptionSettings();
            }
        }
        catch (Exception ex)
        {
            PluginLog.Write("实时字幕设置读取失败：" + ex.Message);
        }

        caption.PropertyChanged += (_, e) =>
        {
            try
            {
                File.WriteAllText(path, JsonSerializer.Serialize(caption, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                PluginLog.Write("实时字幕设置保存失败：" + ex.Message);
            }

            // 换来源/换端口/换设备/换引擎才需重启采集，调字号之类的只重绘。
            if (e.PropertyName is nameof(LiveCaptionSettings.SourceMode) or nameof(LiveCaptionSettings.ListenPort)
                or nameof(LiveCaptionSettings.CaptureDeviceName) or nameof(LiveCaptionSettings.AsrEngine)
                or nameof(LiveCaptionSettings.WhisperModel) or nameof(LiveCaptionSettings.WhisperPrompt))
            {
                CaptionHost.Apply(caption);
            }
            else
            {
                CaptionHost.ApplyDisplayOnly(caption);
            }
        };

        CaptionHost.Apply(caption);
        AppBase.Current.AppStopping += (_, _) => CaptionHost.StopSource();
        PluginLog.Write("实时字幕已接入，当前来源：" + CaptionHost.CurrentSourceName);
    }

    /// <summary>
    /// 主界面启动完成后，把「天气预报」自动挂到主界面第一行末尾（已经存在就不再重复添加）。
    /// </summary>
    private static void ScheduleWeatherMount()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(8000);
            Dispatcher.UIThread.Post(MountWeatherComponent);
        });
    }

    private static void MountWeatherComponent()
    {
        try
        {
            var appType = Type.GetType("ClassIsland.App, ClassIsland");
            var getService = appType?.GetMethod("GetService", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (getService == null)
            {
                PluginLog.Write("挂载天气组件：没有找到 App.GetService");
                return;
            }

            var service = getService.MakeGenericMethod(typeof(IComponentsService)).Invoke(null, null) as IComponentsService;
            var profile = service?.CurrentComponents;
            if (service == null || profile == null)
            {
                PluginLog.Write("挂载天气组件：组件服务不可用");
                return;
            }

            foreach (var line in profile.Lines)
            {
                foreach (var child in line.Children)
                {
                    if (string.Equals(child.Id, Controls.WeatherComponentIds.ComponentId, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }
            }

            if (profile.Lines.Count == 0)
            {
                profile.Lines.Add(new MainWindowLineSettings { IsMainLine = true });
            }

            profile.Lines[0].Children.Add(new ComponentSettings
            {
                Id = Controls.WeatherComponentIds.ComponentId,
                NameCache = "天气预报",
                Settings = new WeatherSettings()
            });

            service.SaveConfig();
            PluginLog.Write("已把「天气预报」挂到主界面第一行末尾");
        }
        catch (Exception ex)
        {
            PluginLog.Write("挂载天气组件失败：" + ex.Message);
        }
    }
}

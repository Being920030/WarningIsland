using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Core.Models.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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

        ScheduleWeatherMount();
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

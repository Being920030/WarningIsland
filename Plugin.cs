using System;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WarningIsland.Models;
using WarningIsland.Services;

namespace WarningIsland;

[PluginEntrance]
public class Plugin : PluginBase
{
    private static WarningService? _service;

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
    }
}

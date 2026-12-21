using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Models.Components;
using ClassIsland.Core.Services.Registry;
using Microsoft.Extensions.Hosting;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 启动自检：
/// 1) 确认组件已在宿主注册；
/// 2) 主界面还没有「实时字幕」时自动补一条，省得用户去找组件库。
/// </summary>
public sealed class StartupProbe : IHostedService
{
    private const string CaptionId = "8f3c2a51-6b7e-4d2c-9a11-5e7c2b90d4a1";

    private readonly IComponentsService _componentsService;

    public StartupProbe(IComponentsService componentsService) => _componentsService = componentsService;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var registered = ComponentRegistryService.Registered;
            var info = registered.FirstOrDefault(c => c.Guid.ToString().Equals(CaptionId, StringComparison.OrdinalIgnoreCase));
            Log.Write($"[自检] 宿主已注册组件 {registered.Count} 个；实时字幕注册：{(info == null ? "否" : "是")}");

            if (info == null)
                return Task.CompletedTask;

            var profile = _componentsService.CurrentComponents;
            var exists = profile.Lines.Any(line => line.Children.Any(c =>
                string.Equals(c.Id, CaptionId, StringComparison.OrdinalIgnoreCase)));

            if (exists)
            {
                Log.Write("[自检] 主界面已存在「实时字幕」组件");
                return Task.CompletedTask;
            }

            var target = profile.Lines.LastOrDefault(l => !l.IsMainLine);
            if (target == null)
            {
                target = new MainWindowLineSettings { IsMainLine = false, IsVisible = true };
                profile.Lines.Add(target);
            }

            target.Children.Add(new ComponentSettings
            {
                Id = CaptionId,
                NameCache = "实时字幕"
            });

            _componentsService.SaveConfig();
            Log.Write("[自检] 主界面没有「实时字幕」，已自动添加到一条独立行");
        }
        catch (Exception ex)
        {
            Log.Write(ex, "自检");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

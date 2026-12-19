using System;
using System.Linq;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Models.Components;
using WarningIsland.Controls;
using WarningIsland.Models;

namespace WarningIsland.Services;

/// <summary>
/// 把「国家预警」组件塞进主界面第一行；主界面布局是后加载的，所以定时重试到成功为止。
/// </summary>
public sealed class ComponentInjector
{
    private readonly IComponentsService _components;
    private readonly DispatcherTimer _timer;
    private bool _loggedReady;

    public ComponentInjector(IComponentsService components)
    {
        _components = components;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => TryEnsure();
    }

    public void Start()
    {
        TryEnsure();
        _timer.Start();
    }

    public bool TryEnsure()
    {
        try
        {
            if (!PluginSettings.Current.AutoInsertComponent)
            {
                if (!_loggedReady)
                {
                    _loggedReady = true;
                    PluginLog.Write("自动插入已关闭");
                }

                _timer.Stop();
                return false;
            }

            var profile = _components.CurrentComponents;
            if (profile?.Lines == null || profile.Lines.Count == 0)
            {
                return false;
            }

            if (FindExisting(profile) != null)
            {
                if (!_loggedReady)
                {
                    _loggedReady = true;
                    PluginLog.Write("主界面里已有预警组件");
                }

                _timer.Stop();
                return true;
            }

            var line = profile.Lines.FirstOrDefault(l => l.IsVisible) ?? profile.Lines[0];
            var settings = new ComponentSettings
            {
                Id = WarningComponentIds.ComponentId,
                NameCache = "国家预警",
                Settings = new WarningSettings()
            };

            var index = Math.Clamp(1, 0, line.Children.Count);
            line.Children.Insert(index, settings);
            PluginLog.Write($"已把预警组件插入主界面（第 {profile.Lines.IndexOf(line) + 1} 行，第 {index + 1} 个）");
            _loggedReady = true;
            _timer.Stop();
            return true;
        }
        catch (Exception ex)
        {
            PluginLog.Write("插入预警组件失败：" + ex.Message);
            return false;
        }
    }

    private static ComponentSettings? FindExisting(ComponentProfile profile)
    {
        foreach (var line in profile.Lines)
        {
            foreach (var child in line.Children)
            {
                if (string.Equals(child.Id, WarningComponentIds.ComponentId, StringComparison.OrdinalIgnoreCase))
                {
                    return child;
                }
            }
        }

        return null;
    }
}

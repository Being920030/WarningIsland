using System;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;

namespace WarningIsland.Services;

/// <summary>
/// 课间状态：从 ClassIsland 的课程表服务读当前时间状态（上课 / 课间 / 放学），
/// 供「U 盘下课提醒」组件判断该不该显示。
/// </summary>
public class LessonStateService
{
    public static LessonStateService? Instance { get; private set; }

    private readonly ILessonsService _lessons;

    /// <summary>当前是否在课间（下课休息时段）。</summary>
    public bool IsBreaking { get; private set; }

    /// <summary>当前是否已放学。</summary>
    public bool IsAfterSchool { get; private set; }

    /// <summary>状态变化（已切到 UI 线程）。</summary>
    public event Action? Changed;

    public LessonStateService(ILessonsService lessons)
    {
        _lessons = lessons;
        Instance = this;

        try
        {
            _lessons.CurrentTimeStateChanged += (_, _) => Refresh();
        }
        catch (Exception ex)
        {
            PluginLog.Write("订阅课表状态失败：" + ex.Message);
        }

        Refresh();
    }

    /// <summary>手动重读一次状态，例如组件刚挂到主界面时。</summary>
    public void Refresh()
    {
        var state = ReadState();
        var breaking = state == "Breaking";
        var afterSchool = state == "AfterSchool";

        if (breaking == IsBreaking && afterSchool == IsAfterSchool)
        {
            return;
        }

        IsBreaking = breaking;
        IsAfterSchool = afterSchool;
        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    private string ReadState()
    {
        try
        {
            // ILessonsService 接口上不暴露 CurrentState，实现类上有，读一次字符串即可。
            var property = _lessons.GetType().GetProperty("CurrentState");
            return property?.GetValue(_lessons)?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }
}

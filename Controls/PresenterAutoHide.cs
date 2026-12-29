using System;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using WarningIsland.Services;

namespace WarningIsland.Controls;

/// <summary>
/// 让「没有内容」的组件连占位一起消失。
/// 做法是改 ClassIsland 包着我们的那个 ComponentPresenter 的 IsVisibleInternal，
/// 再让它重算一次隐藏状态（顺带把 Settings.IsVisible 同步为 false）。
/// 同一行里的组件都藏起来时，MainWindowLine 自己会把整行收起，不留空白。
/// </summary>
internal static class PresenterAutoHide
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>记一下每个 presenter 上次按下去的可见状态，状态没变就不重复算。</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, SyncMark> Marks = new();

    private sealed class SyncMark
    {
        public bool Has;
        public bool Last;
    }

    /// <summary>hidden=true 让组件（连同这一行）收起，hidden=false 放回来。</summary>
    public static void SetHidden(Control component, bool hidden)
    {
        try
        {
            var presenter = FindAncestor(component, "ComponentPresenter");
            if (presenter is null)
            {
                return;
            }

            var type = presenter.GetType();

            // 正在这个组件里调设置时不要藏，否则面板一收就没法再点开。
            if (type.GetProperty("IsPresentingSettings", All)?.GetValue(presenter) is true)
            {
                return;
            }

            var prop = type.GetProperty("IsVisibleInternal", All);
            if (prop?.CanWrite != true)
            {
                return;
            }

            var want = !hidden;
            var current = prop.GetValue(presenter) is bool b && b;
            var mark = Marks.GetOrCreateValue(presenter);

            // 组件状态没变、而且上一次已经同步过，就不用再算一遍（每秒都会来一次）。
            if (!(mark.Has && mark.Last == want && current == want))
            {
                prop.SetValue(presenter, want);
                type.GetMethod("UpdateComponentHidState", All)?.Invoke(presenter, null);
                mark.Has = true;
                mark.Last = want;
                PluginLog.Write(want ? "组件重新出现" : "组件无内容，连占位一起收起");
            }

            // 顺手让所在行重算「是不是所有组件都收了」。ClassIsland 只在组件可见状态变化时自己算一次，
            // 组件一开始就是隐藏的时候不会触发，所以这里每次都按一下（幂等，很轻）。
            var line = FindAncestor(presenter, "MainWindowLine");
            line?.GetType().GetMethod("UpdateHiddenState", All)?.Invoke(line, null);
        }
        catch (Exception ex)
        {
            PluginLog.Write("自动隐藏组件失败：" + ex.Message);
        }
    }

    private static Control? FindAncestor(Control start, string typeName)
    {
        Visual? node = start;
        while (node is not null)
        {
            if (node.GetType().Name == typeName)
            {
                return (Control)node;
            }

            node = node.GetVisualParent();
        }

        return null;
    }
}

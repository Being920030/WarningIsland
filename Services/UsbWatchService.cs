using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Threading;

namespace WarningIsland.Services;

/// <summary>
/// 盯着可移动磁盘（U 盘、移动硬盘、读卡器里的卡）：插上或拔掉时回调一次，
/// 用来仿照教室一体机的做法提醒「注意黑板推拉、别掰坏插口」。
/// 2 秒轮询一次盘符 + 卷标，避开 WMI 事件在部分一体机上不触发的问题。
/// </summary>
public sealed class UsbWatchService
{
    public static UsbWatchService? Instance { get; private set; }

    /// <summary>第一项是插入（true）还是拔出（false），第二项是盘符，如「E:」或「E:、F:」。</summary>
    public event Action<bool, string>? Changed;

    private readonly Timer _timer;
    private HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _letters = new(StringComparer.OrdinalIgnoreCase);
    private int _busy;
    private bool _primed;

    public UsbWatchService()
    {
        Instance = this;
        _timer = new Timer(_ => Scan(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        // 先取一次基线，避免启动瞬间把已经在插着的盘当成新插入
        if (!_primed)
        {
            Apply(Snapshot(), out _, out _);
            _primed = true;
        }

        _timer.Change(1500, 2000);
    }

    public void Stop() => _timer.Change(Timeout.Infinite, Timeout.Infinite);

    /// <summary>当前插着的可移动磁盘盘符，例如「E:、F:」；没有则为空。</summary>
    public static string CurrentLetters()
    {
        var list = Snapshot().Select(x => x.Letter).Distinct().ToList();
        return string.Join("、", list);
    }

    /// <summary>当前插着的可移动磁盘盘符，用于设置页显示。</summary>
    public static string DescribeCurrent()
    {
        var letters = CurrentLetters();
        return letters.Length == 0 ? "当前没有插着 U 盘" : "当前：" + letters;
    }

    private void Scan()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return;
        }

        try
        {
            var now = Snapshot();
            var inserted = Apply(now, out var added, out var removed);

            string drives;
            if (inserted)
            {
                drives = added;
            }
            else
            {
                drives = removed;
            }

            if (drives.Length == 0)
            {
                return;
            }

            Dispatcher.UIThread.Post(() => Changed?.Invoke(inserted, drives));
        }
        catch (Exception ex)
        {
            PluginLog.Write("U 盘监测失败：" + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>比对并更新缓存，返回是插入（true）还是拔出（false）。</summary>
    private bool Apply(List<(string Key, string Letter)> now, out string added, out string removed)
    {
        var newKeys = new HashSet<string>(now.Select(x => x.Key), StringComparer.OrdinalIgnoreCase);
        var add = now.Where(x => !_keys.Contains(x.Key)).Select(x => x.Letter).Distinct().ToList();
        var remove = _keys.Where(k => !newKeys.Contains(k))
            .Select(k => _letters.TryGetValue(k, out var v) ? v : "")
            .Where(v => v.Length > 0)
            .Distinct()
            .ToList();

        _keys = newKeys;
        _letters.Clear();
        foreach (var item in now)
        {
            _letters[item.Key] = item.Letter;
        }

        added = string.Join("、", add);
        removed = string.Join("、", remove);

        if (add.Count > 0)
        {
            return true;
        }

        if (remove.Count > 0)
        {
            return false;
        }

        return false;
    }

    /// <summary>取当前所有可移动磁盘，键里带卷标，这样同一个读卡器换卡也能识别成插入。</summary>
    private static List<(string Key, string Letter)> Snapshot()
    {
        var list = new List<(string, string)>();

        DriveInfo[] all;
        try
        {
            all = DriveInfo.GetDrives();
        }
        catch
        {
            return list;
        }

        foreach (var drive in all)
        {
            try
            {
                if (drive.DriveType != DriveType.Removable)
                {
                    continue;
                }

                var letter = drive.Name.TrimEnd('\\');
                var label = drive.IsReady ? drive.VolumeLabel : "";
                list.Add(($"{letter}|{label}", letter));
            }
            catch
            {
                // 单个盘读取异常忽略
            }
        }

        return list;
    }
}

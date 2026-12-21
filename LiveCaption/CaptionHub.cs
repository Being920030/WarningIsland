using WarningIsland.LiveCaption.Models;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 字幕总线：所有字幕来源都往这里推，主界面组件从这里取。
/// 单例，线程安全，可以从任意线程调用 Push。
/// </summary>
public sealed class CaptionHub
{
    /// <summary>全局实例。</summary>
    public static CaptionHub Current { get; } = new();

    private const int MaxBufferedLines = 20;

    private readonly object _gate = new();
    private readonly List<SubtitleLine> _lines = new();
    private readonly System.Threading.Timer _sweepTimer;

    /// <summary>有新字幕时触发（可能在后台线程，UI 侧请自行切回 UI 线程）。</summary>
    public event Action<SubtitleLine>? LinePushed;

    /// <summary>字幕被清空时触发。</summary>
    public event Action? Cleared;

    /// <summary>超过该秒数没有新字幕就自动清空，0 表示不自动清空。</summary>
    public int AutoClearSeconds { get; set; } = 15;

    private CaptionHub()
    {
        _sweepTimer = new System.Threading.Timer(_ => Sweep(), null, 1000, 1000);
    }

    /// <summary>取当前字幕快照（按时间从旧到新）。</summary>
    public IReadOnlyList<SubtitleLine> Snapshot()
    {
        lock (_gate)
        {
            return _lines.ToArray();
        }
    }

    /// <summary>推入一条字幕。</summary>
    /// <param name="text">文本。</param>
    /// <param name="isFinal">是否最终结果。</param>
    public void Push(string? text, bool isFinal)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0)
            return;

        SubtitleLine line;
        lock (_gate)
        {
            var last = _lines.Count > 0 ? _lines[^1] : null;
            if (!isFinal && last is { IsFinal: false })
            {
                // 中间结果：覆盖上一条中间结果，避免屏幕闪烁
                line = new SubtitleLine(normalized, false, DateTime.Now);
                _lines[^1] = line;
            }
            else
            {
                line = new SubtitleLine(normalized, isFinal, DateTime.Now);
                _lines.Add(line);
                if (_lines.Count > MaxBufferedLines)
                    _lines.RemoveRange(0, _lines.Count - MaxBufferedLines);
            }
        }

        LinePushed?.Invoke(line);
    }

    /// <summary>清空所有字幕。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (_lines.Count == 0)
                return;
            _lines.Clear();
        }

        Cleared?.Invoke();
    }

    private void Sweep()
    {
        if (AutoClearSeconds <= 0)
            return;

        bool expired;
        lock (_gate)
        {
            expired = _lines.Count > 0 &&
                      (DateTime.Now - _lines[^1].Time).TotalSeconds > AutoClearSeconds;
        }

        if (expired)
            Clear();
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var sb = new System.Text.StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var c in text)
        {
            var isSpace = char.IsWhiteSpace(c);
            if (isSpace)
            {
                if (lastWasSpace || sb.Length == 0)
                    continue;
                sb.Append(' ');
                lastWasSpace = true;
                continue;
            }

            sb.Append(c);
            lastWasSpace = false;
        }

        var result = sb.ToString().Trim();
        return result.Length > 200 ? result[..200] : result;
    }
}

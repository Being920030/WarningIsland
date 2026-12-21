namespace WarningIsland.LiveCaption.Models;

/// <summary>
/// 一条字幕。
/// </summary>
/// <param name="Text">文本内容。</param>
/// <param name="IsFinal">是否为识别完成的最终结果。非最终结果会被后续的中间结果覆盖。</param>
/// <param name="Time">产生时间。</param>
public sealed record SubtitleLine(string Text, bool IsFinal, DateTime Time);

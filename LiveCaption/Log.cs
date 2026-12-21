using System.IO;
using System.Text;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 极简日志：写入 <插件目录>\LiveCaption.log（找不到插件目录时退回 %TEMP%）。
/// ClassIsland 是 WinExe，Console 输出看不到，排查问题时请直接看这个文件。
/// </summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string LogFilePath { get; } = ResolvePath();

    private static string ResolvePath()
    {
        try
        {
            var dir = Path.GetDirectoryName(typeof(Log).Assembly.Location);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                return Path.Combine(dir, "LiveCaption.log");
            }
        }
        catch
        {
            // 忽略，退回临时目录
        }

        return Path.Combine(Path.GetTempPath(), "WarningIsland.LiveCaption.log");
    }

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                File.AppendAllText(LogFilePath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}",
                    Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    public static void Write(Exception ex, string? tag = null)
        => Write($"[{tag ?? "ERR"}] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
}

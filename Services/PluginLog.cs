using System;
using System.IO;

namespace WarningIsland.Services;

/// <summary>写到插件配置目录下的 log.txt，排查问题用。</summary>
public static class PluginLog
{
    private static readonly object Gate = new();
    private static string _path = "";

    public static void Init(string configFolder)
    {
        try
        {
            Directory.CreateDirectory(configFolder);
            _path = Path.Combine(configFolder, "log.txt");
        }
        catch
        {
            _path = "";
        }
    }

    public static void Write(string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
        try
        {
            if (string.IsNullOrEmpty(_path))
            {
                return;
            }

            lock (Gate)
            {
                File.AppendAllText(_path, line + Environment.NewLine);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }
}

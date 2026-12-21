using WarningIsland.LiveCaption.Models;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 字幕来源的启停管理：根据设置创建/销毁当前来源，并同步字幕总线的自动清空时间。
/// </summary>
public static class CaptionHost
{
    private static readonly object Gate = new();
    private static ICaptionSource? _source;

    /// <summary>当前生效的插件设置。设置页也通过它读写配置。</summary>
    public static LiveCaptionSettings? Settings { get; private set; }

    /// <summary>当前来源名称。</summary>
    public static string CurrentSourceName
    {
        get
        {
            lock (Gate)
            {
                return _source?.Name ?? "未启动";
            }
        }
    }

    /// <summary>上一次启动失败的原因，设置页会显示它。</summary>
    public static string? LastError { get; private set; }

    /// <summary>按设置重启字幕来源。</summary>
    public static void Apply(LiveCaptionSettings settings)
    {
        lock (Gate)
        {
            Settings = settings;
            CaptionHub.Current.AutoClearSeconds = settings.AutoClearSeconds;
            LastError = null;

            StopSource();

            ICaptionSource? source = settings.SourceMode switch
            {
                CaptionSourceMode.ExternalPush => new HttpCaptionSource(settings.ListenPort),
                CaptionSourceMode.WindowsSpeech => new WindowsSpeechSource(),
                CaptionSourceMode.Loopback => new LoopbackCaptionSource(BuildEngine(settings), settings.CaptureDeviceName),
                CaptionSourceMode.LineIn => new LineInCaptionSource(BuildEngine(settings), settings.CaptureDeviceName),
                CaptionSourceMode.Demo => new DemoCaptionSource(),
                _ => null
            };

            if (source == null)
            {
                Log.Write("字幕来源：已关闭");
                return;
            }

            try
            {
                source.Start();
                _source = source;
                LastError = source.LastError;
                Log.Write($"字幕来源：{source.Name} 启动{(source.IsRunning ? "成功" : "失败")}" +
                          (LastError is null ? "" : $"（{LastError}）"));
            }
            catch (Exception ex)
            {
                LastError = $"启动 {source.Name} 时出错：{ex.Message}";
                Log.Write(ex, "CaptionHost.Apply");
                source.Dispose();
            }
        }
    }

    /// <summary>按设置选识别引擎。方案 A / B 都会用到。</summary>
    private static ICaptionEngine BuildEngine(LiveCaptionSettings settings) => settings.AsrEngine switch
    {
        AsrEngine.Whisper => new WhisperCaptionEngine(settings.WhisperModel, settings.WhisperPrompt),
        _ => new SapiCaptionEngine()
    };

    /// <summary>只更新与显示有关的设置，不重启来源。</summary>
    public static void ApplyDisplayOnly(LiveCaptionSettings settings)
    {
        Settings = settings;
        CaptionHub.Current.AutoClearSeconds = settings.AutoClearSeconds;
    }

    /// <summary>停止当前来源。</summary>
    public static void StopSource()
    {
        if (_source == null)
            return;

        try
        {
            _source.Stop();
            _source.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "CaptionHost.StopSource");
        }
        finally
        {
            _source = null;
        }
    }
}

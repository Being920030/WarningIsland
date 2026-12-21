namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 识别引擎：吃 16k 单声道音频流，吐出字幕。
/// 目前两种实现：系统 SAPI（零依赖、准确率一般）、本地 Whisper（需 Python，准确率高）。
/// </summary>
public interface ICaptionEngine : IDisposable
{
    /// <summary>引擎名，显示在设置页状态行。</summary>
    string Name { get; }

    /// <summary>启动失败的原因，正常为 null。</summary>
    string? LastError { get; }

    /// <summary>是否正在识别。</summary>
    bool IsRunning { get; }

    /// <summary>开始识别。<paramref name="stream"/> 是持续的 16k 单声道 16bit 音频。</summary>
    bool Start(FifoAudioStream stream);

    /// <summary>停止识别。</summary>
    void Stop();
}

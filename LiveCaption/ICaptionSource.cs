namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 字幕来源。实现类需要自己保证 Start/Stop 可重复调用。
/// </summary>
public interface ICaptionSource : IDisposable
{
    /// <summary>来源名称，用于设置页显示。</summary>
    string Name { get; }

    /// <summary>是否正在运行。</summary>
    bool IsRunning { get; }

    /// <summary>启动失败的原因，正常时为 null。会显示在设置页上。</summary>
    string? LastError => null;

    /// <summary>启动。</summary>
    void Start();

    /// <summary>停止。</summary>
    void Stop();
}

using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 方案 A：抓「电脑正在播放的声音」（WASAPI 回环），不需要麦克风。
///
/// 适用：课件视频、网课、B 站、录音、任何在本机播放的音频。
/// 不适用：老师现场讲话（没有声音进入电脑，抓不到）。
/// </summary>
public sealed class LoopbackCaptionSource : AudioCaptureCaptionSource
{
    private readonly string? _deviceName;
    private MMDevice? _device;

    /// <param name="engine">识别引擎。</param>
    /// <param name="deviceName">播放设备名（含即可），为空则用系统默认输出设备。</param>
    public LoopbackCaptionSource(ICaptionEngine engine, string? deviceName = null)
        : base(engine)
    {
        _deviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;
    }

    protected override string CaptureName => "方案 A · 抓电脑播放声（回环）";

    protected override WasapiCapture CreateCapture()
    {
        if (_deviceName is null)
            return new WasapiLoopbackCapture();

        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
            .FirstOrDefault(d => d.FriendlyName.Contains(_deviceName, StringComparison.OrdinalIgnoreCase));

        if (device is null)
            return new WasapiLoopbackCapture();

        _device = device;
        return new WasapiLoopbackCapture(device);
    }

    public override void Stop()
    {
        base.Stop();
        try
        {
            _device?.Dispose();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _device = null;
        }
    }
}

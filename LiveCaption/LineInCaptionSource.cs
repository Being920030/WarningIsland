using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 方案 B：抓「线路输入」（Line In / USB 声卡 / 调音台 AUX / 教室录播主机输出），
/// 走录音设备通道，不需要麦克风。
/// </summary>
public sealed class LineInCaptionSource : AudioCaptureCaptionSource
{
    private readonly string? _deviceName;
    private MMDevice? _device;

    /// <param name="engine">识别引擎。</param>
    /// <param name="deviceName">录音设备名（含即可），为空则用系统默认录音设备。</param>
    public LineInCaptionSource(ICaptionEngine engine, string? deviceName = null)
        : base(engine)
    {
        _deviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;
    }

    protected override string CaptureName => "方案 B · 抓线路输入（Line In / USB 声卡）";

    protected override WasapiCapture CreateCapture()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);

        MMDevice? device = _deviceName is null
            ? null
            : devices.FirstOrDefault(d => d.FriendlyName.Contains(_deviceName, StringComparison.OrdinalIgnoreCase));

        device ??= devices.FirstOrDefault();

        if (device is null)
            throw new InvalidOperationException("系统里没有任何可用的录音设备（线路输入 / USB 声卡）。");

        _device = device;
        return new WasapiCapture(device);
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

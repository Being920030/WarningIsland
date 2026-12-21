using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 采集基类：把 WASAPI 采集到的声音统一转成 16k 单声道 16bit 的流，
/// 再交给识别引擎（系统 SAPI 或本地 Whisper）。
///
/// 子类只决定「从哪个设备采」。
/// </summary>
public abstract class AudioCaptureCaptionSource : ICaptionSource
{
    private const int TargetRate = 16000;

    private readonly ICaptionEngine _engine;

    private WasapiCapture? _capture;
    private FifoAudioStream? _stream;

    protected AudioCaptureCaptionSource(ICaptionEngine engine)
    {
        _engine = engine;
    }

    /// <summary>采集部分的名称（方案 A / 方案 B）。</summary>
    protected abstract string CaptureName { get; }

    public string Name => $"{CaptureName} · {_engine.Name}";

    public bool IsRunning => _engine.IsRunning;

    public string? LastError => _engine.LastError;

    /// <summary>创建具体的采集器（回环 / 录音设备）。</summary>
    protected abstract WasapiCapture CreateCapture();

    public void Start()
    {
        if (_engine.IsRunning)
            return;

        try
        {
            _stream = new FifoAudioStream(TargetRate);

            var capture = CreateCapture();
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null)
                    Log.Write(e.Exception, $"{Name}.RecordingStopped");
            };
            capture.StartRecording();
            _capture = capture;

            var ok = _engine.Start(_stream);
            Log.Write($"{Name} {(ok ? "已启动" : "启动失败")}：采集 {capture.WaveFormat.SampleRate}Hz {capture.WaveFormat.Channels}ch"
                      + (_engine.LastError is null ? "" : $"（{_engine.LastError}）"));

            if (!ok)
                CleanupCapture();
        }
        catch (Exception ex)
        {
            Log.Write(ex, $"{Name}.Start");
            CleanupCapture();
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var format = _capture?.WaveFormat;
        if (format == null || _stream == null)
            return;
        try
        {
            _stream.Write(e.Buffer, e.BytesRecorded, format);
        }
        catch (Exception ex)
        {
            Log.Write(ex, $"{Name}.Write");
        }
    }

    public virtual void Stop()
    {
        try
        {
            _engine.Stop();
        }
        catch (Exception ex)
        {
            Log.Write(ex, $"{Name}.Stop");
        }
        finally
        {
            CleanupCapture();
        }
    }

    public void Dispose() => Stop();

    private void CleanupCapture()
    {
        try
        {
            if (_capture != null)
            {
                _capture.DataAvailable -= OnDataAvailable;
                _capture.StopRecording();
                _capture.Dispose();
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            _capture = null;
            _stream = null;
        }
    }

    /// <summary>列出可用的录音设备名（线路输入、USB 声卡、麦克风都会出现在这里）。</summary>
    public static IReadOnlyList<string> GetCaptureDeviceNames()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                .Select(d => d.FriendlyName)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "GetCaptureDeviceNames");
            return Array.Empty<string>();
        }
    }

    /// <summary>列出可用的播放设备名（方案 A 想指定回环设备时用）。</summary>
    public static IReadOnlyList<string> GetRenderDeviceNames()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                .Select(d => d.FriendlyName)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "GetRenderDeviceNames");
            return Array.Empty<string>();
        }
    }
}

/// <summary>
/// 把任意格式的采集数据（float32 / 16bit，任意声道与采样率）转成 16k 单声道 16bit，
/// 放进队列里供识别引擎连续读取。读空时补静音而不是返回 0。
///
/// SAPI 的 SpStreamWrapper 会读 Length / Position，所以这里伪装成「无限长、只进不退」的流。
/// </summary>
public sealed class FifoAudioStream : Stream
{
    private readonly object _gate = new();
    private readonly Queue<short> _queue = new();
    private readonly int _targetRate;
    private double _phase;
    private long _position;

    public FifoAudioStream(int targetRate)
    {
        _targetRate = targetRate;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => long.MaxValue;

    public override long Position
    {
        get => Interlocked.Read(ref _position);
        set => Interlocked.Exchange(ref _position, value);
    }

    public void Write(byte[] buffer, int bytes, WaveFormat format)
    {
        int channels = Math.Max(1, format.Channels);
        int bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample <= 0)
            return;
        int frames = bytes / bytesPerSample / channels;
        double step = (double)_targetRate / format.SampleRate;

        lock (_gate)
        {
            for (int f = 0; f < frames; f++)
            {
                double mono = 0;
                for (int c = 0; c < channels; c++)
                {
                    int index = (f * channels + c) * bytesPerSample;
                    if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
                        mono += BitConverter.ToSingle(buffer, index);
                    else if (format.BitsPerSample == 16)
                        mono += BitConverter.ToInt16(buffer, index) / 32768.0;
                }
                mono /= channels;

                _phase += step;
                if (_phase < 1.0)
                    continue;
                _phase -= 1.0;
                _queue.Enqueue((short)Math.Clamp(mono * short.MaxValue, short.MinValue, short.MaxValue));
            }

            while (_queue.Count > _targetRate * 20) // 最多积压 20 秒
                _queue.Dequeue();
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        count -= count % 2;
        int need = count / 2;
        int got;

        lock (_gate)
            got = Drain(buffer, offset, need);

        if (got < need)
        {
            var deadline = Environment.TickCount64 + 50;
            while (got < need && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(5);
                lock (_gate)
                    got += Drain(buffer, offset + got * 2, need - got);
            }

            if (got < need)
            {
                Array.Clear(buffer, offset + got * 2, (need - got) * 2); // 补静音
                got = need;
            }
        }

        Position += count;
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset
        };
        Position = Math.Max(0, target);
        return Position;
    }

    private int Drain(byte[] buffer, int offset, int max)
    {
        int n = 0;
        while (n < max && _queue.Count > 0)
        {
            short s = _queue.Dequeue();
            buffer[offset + n * 2] = (byte)(s & 0xFF);
            buffer[offset + n * 2 + 1] = (byte)((s >> 8) & 0xFF);
            n++;
        }
        return n;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

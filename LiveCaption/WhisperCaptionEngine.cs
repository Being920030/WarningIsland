using System.Diagnostics;
using System.Text;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 本地 Whisper 识别（faster-whisper，跑在插件的 Python 子进程里）。
///
/// 准确率比 SAPI 高一个档次，代价是要机器上有 Python + faster-whisper。
/// 插件负责切句（按音量静音判断），Python 只负责把一段音频转成文字。
/// 协议：4 字节小端长度 + 16k 单声道 s16le PCM，回一行 UTF-8 文本。
/// </summary>
public sealed class WhisperCaptionEngine : ICaptionEngine
{
    private const int SampleRate = 16000;
    private const int BlockSamples = SampleRate / 5; // 200ms
    private const double VoiceThreshold = 0.010;
    private const double SilenceSeconds = 0.8;
    private const double MinSpeechSeconds = 2.0;
    private const double MaxSegmentSeconds = 10.0;

    private readonly string _model;
    private readonly string _prompt;

    private Process? _worker;
    private Thread? _thread;
    private volatile bool _running;
    private FifoAudioStream? _stream;

    public WhisperCaptionEngine(string model, string? prompt = null)
    {
        _model = string.IsNullOrWhiteSpace(model) ? "base" : model.Trim();
        _prompt = prompt?.Trim() ?? "";
    }

    public string Name => $"本地 Whisper（{_model}）";

    public string? LastError { get; private set; }

    public bool IsRunning => _running;

    public bool Start(FifoAudioStream stream)
    {
        if (_running)
            return true;

        LastError = null;
        _stream = stream;

        // class 文件跟着插件 dll 一起落在插件目录里，不能用 AppContext.BaseDirectory（那是宿主程序目录）
        var pluginDir = Path.GetDirectoryName(typeof(WhisperCaptionEngine).Assembly.Location) ?? AppContext.BaseDirectory;
        var script = Path.Combine(pluginDir, "tools", "asr_worker.py");
        if (!File.Exists(script))
        {
            LastError = $"找不到识别脚本：{script}（插件目录下的 tools 文件夹缺失）";
            Log.Write(LastError);
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = "python",
            Arguments = $"\"{script}\"",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = pluginDir
        };
        psi.Environment["ASR_MODEL"] = _model;
        psi.Environment["ASR_PROMPT"] = _prompt;
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HF_ENDPOINT")))
            psi.Environment["HF_ENDPOINT"] = "https://hf-mirror.com";

        try
        {
            _worker = Process.Start(psi);
        }
        catch (Exception ex)
        {
            LastError = "启动 Python 失败：请确认已安装 Python 并加入 PATH（命令提示符里能跑 `python --version`）。";
            Log.Write(ex, "WhisperCaptionEngine.Start");
            return false;
        }

        if (_worker == null)
        {
            LastError = "启动识别进程失败（Process.Start 返回 null）。";
            return false;
        }

        _worker.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                Log.Write($"[whisper] {e.Data}");
        };
        _worker.BeginErrorReadLine();

        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "LiveCaption-Whisper"
        };
        _thread.Start();

        Log.Write($"Whisper 识别进程已启动（模型 {_model}，python pid {_worker.Id}）");
        return true;
    }

    private void Loop()
    {
        var stream = _stream;
        var worker = _worker;
        if (stream == null || worker == null)
            return;

        var block = new byte[BlockSamples * 2];
        var buffer = new List<short[]>(64);
        double speechSeconds = 0;
        double silenceSeconds = 0;
        var inSpeech = false;

        try
        {
            while (_running)
            {
                stream.Read(block, 0, block.Length);

                var samples = new short[BlockSamples];
                Buffer.BlockCopy(block, 0, samples, 0, block.Length);

                double sum = 0;
                foreach (var s in samples)
                    sum += (double)s * s;
                var rms = Math.Sqrt(sum / samples.Length) / short.MaxValue;
                var isVoice = rms > VoiceThreshold;

                if (isVoice)
                {
                    inSpeech = true;
                    silenceSeconds = 0;
                    speechSeconds += 0.2;
                    buffer.Add(samples);
                }
                else if (inSpeech)
                {
                    silenceSeconds += 0.2;
                    buffer.Add(samples);
                }

                if (!inSpeech)
                    continue;

                var finished = (silenceSeconds >= SilenceSeconds && speechSeconds >= MinSpeechSeconds)
                               || speechSeconds >= MaxSegmentSeconds;

                if (!finished)
                    continue;

                var segment = buffer.ToArray();
                buffer.Clear();
                inSpeech = false;
                silenceSeconds = 0;

                if (speechSeconds >= MinSpeechSeconds)
                    Transcribe(worker, segment);

                speechSeconds = 0;
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "WhisperCaptionEngine.Loop");
        }
    }

    private void Transcribe(Process worker, short[][] segment)
    {
        try
        {
            var total = segment.Sum(s => s.Length);
            var payload = new byte[total * 2];
            var offset = 0;
            foreach (var part in segment)
            {
                Buffer.BlockCopy(part, 0, payload, offset, part.Length * 2);
                offset += part.Length * 2;
            }

            var header = BitConverter.GetBytes((uint)payload.Length);
            var stdin = worker.StandardInput.BaseStream;
            stdin.Write(header, 0, 4);
            stdin.Write(payload, 0, payload.Length);
            stdin.Flush();

            var line = worker.StandardOutput.ReadLine();
            if (line == null)
            {
                Log.Write("Whisper 进程已退出，识别停止。");
                _running = false;
                return;
            }

            var text = line.Trim();
            if (text.Length == 0)
                return;

            Log.Write($"[whisper] {text}");
            CaptionHub.Current.Push(text, true);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "WhisperCaptionEngine.Transcribe");
        }
    }

    public void Stop()
    {
        _running = false;

        try
        {
            if (_worker is { HasExited: false })
            {
                _worker.StandardInput.Close();
                if (!_worker.WaitForExit(1500))
                    _worker.Kill(true);
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "WhisperCaptionEngine.Stop");
        }
        finally
        {
            try
            {
                _worker?.Dispose();
            }
            catch
            {
                // ignore
            }
            _worker = null;
            _stream = null;
        }

        try
        {
            _thread?.Join(1500);
        }
        catch
        {
            // ignore
        }
        _thread = null;
    }

    public void Dispose() => Stop();
}

using System.Speech.AudioFormat;
using System.Speech.Recognition;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 系统 SAPI（System.Speech）离线识别：零依赖、装好中文语音包就能用，但准确率一般。
/// </summary>
public sealed class SapiCaptionEngine : ICaptionEngine
{
    private SpeechRecognitionEngine? _engine;

    public string Name => "系统 SAPI";

    public string? LastError { get; private set; }

    public bool IsRunning => _engine != null;

    public bool Start(FifoAudioStream stream)
    {
        if (_engine != null)
            return true;

        LastError = null;

        try
        {
            var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
            if (recognizers.Count == 0)
            {
                LastError = "系统没有可用的语音识别器：设置 → 时间和语言 → 语言和区域 → 中文(简体) → 语言选项 → 语音，下载语音包。";
                Log.Write(LastError);
                return false;
            }

            var info = recognizers.FirstOrDefault(r => r.Culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                       ?? recognizers[0];

            var engine = new SpeechRecognitionEngine(info);
            engine.LoadGrammar(new DictationGrammar());
            engine.SetInputToAudioStream(
                stream,
                new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));

            engine.SpeechHypothesized += (_, e) =>
            {
                var text = e.Result?.Text;
                if (!string.IsNullOrWhiteSpace(text))
                    CaptionHub.Current.Push(text, false);
            };

            engine.SpeechRecognized += (_, e) =>
            {
                var result = e.Result;
                if (result == null || string.IsNullOrWhiteSpace(result.Text))
                    return;
                if (result.Confidence < 0.05f)
                    return;
                Log.Write($"[SAPI] {result.Text} ({result.Confidence:0.00})");
                CaptionHub.Current.Push(result.Text, true);
            };

            engine.RecognizeAsync(RecognizeMode.Multiple);

            _engine = engine;
            Log.Write($"SAPI 识别器：{info.Name} ({info.Culture.Name})");
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"SAPI 启动失败：{ex.Message}";
            Log.Write(ex, "SapiCaptionEngine.Start");
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        try
        {
            _engine?.RecognizeAsyncCancel();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "SapiCaptionEngine.Stop");
        }
        finally
        {
            try
            {
                _engine?.Dispose();
            }
            catch
            {
                // ignore
            }
            _engine = null;
        }
    }

    public void Dispose() => Stop();
}

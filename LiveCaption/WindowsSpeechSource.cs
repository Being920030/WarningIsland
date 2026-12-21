using System.Speech.Recognition;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// Windows 离线识别来源：使用系统自带的 SAPI 语音识别（System.Speech）。
/// 完全离线、无需联网，但需要系统安装中文语音识别组件，且教室环境下准确率一般，
/// 适合作备用方案。
///
/// 安装中文识别组件：
/// 设置 → 时间和语言 → 语言和区域 → 中文(简体) → 语言选项 → 语音 → 下载语音包。
/// </summary>
public sealed class WindowsSpeechSource : ICaptionSource
{
    private SpeechRecognitionEngine? _engine;

    public string Name => "Windows 离线识别（实验性）";

    public bool IsRunning => _engine != null;

    /// <summary>启动失败的原因，会显示在设置页。</summary>
    public string? LastError { get; private set; }

    public void Start()
    {
        if (_engine != null)
            return;

        LastError = null;

        try
        {
            var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
            if (recognizers.Count == 0)
            {
                LastError = "系统没有可用的语音识别器：设置 → 时间和语言 → 语言和区域 → 中文(简体) → 语言选项 → 语音，下载语音包。";
                Log.Write(LastError);
                return;
            }

            var info = recognizers.FirstOrDefault(r => r.Culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                       ?? recognizers[0];

            var engine = new SpeechRecognitionEngine(info);
            engine.LoadGrammar(new DictationGrammar());
            engine.SetInputToDefaultAudioDevice();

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
                if (result.Confidence < 0.15f)
                    return;
                CaptionHub.Current.Push(result.Text, true);
            };

            engine.RecognizeCompleted += (_, _) => Log.Write("Windows 语音识别已停止。");

            engine.RecognizeAsync(RecognizeMode.Multiple);
            _engine = engine;
            Log.Write($"Windows 语音识别已启动，识别器：{info.Name} ({info.Culture.Name})");
        }
        catch (Exception ex)
        {
            LastError = $"麦克风识别启动失败：{ex.Message}（检查系统默认录音设备是否正常）";
            Log.Write(ex, "WindowsSpeechSource.Start");
            SafeDisposeEngine();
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
            Log.Write(ex, "WindowsSpeechSource.Stop");
        }
        finally
        {
            SafeDisposeEngine();
        }
    }

    public void Dispose() => Stop();

    private void SafeDisposeEngine()
    {
        try
        {
            _engine?.Dispose();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _engine = null;
        }
    }
}

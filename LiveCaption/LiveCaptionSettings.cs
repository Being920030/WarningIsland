using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WarningIsland.LiveCaption.Models;

/// <summary>
/// 字幕来源。
/// </summary>
public enum CaptionSourceMode
{
    /// <summary>外部程序通过本机 HTTP 接口推送识别结果。</summary>
    ExternalPush = 0,

    /// <summary>使用 Windows 自带（SAPI）离线语音识别。</summary>
    WindowsSpeech = 1,

    /// <summary>演示字幕，仅用于调试界面。</summary>
    Demo = 2,

    /// <summary>关闭字幕。</summary>
    Off = 3,

    /// <summary>方案 A：抓电脑正在播放的声音（WASAPI 回环），不需要麦克风。</summary>
    Loopback = 4,

    /// <summary>方案 B：抓线路输入（Line In / USB 声卡），不需要麦克风。</summary>
    LineIn = 5
}

/// <summary>
/// 识别引擎：方案 A / 方案 B 采集到声音后，用谁来转文字。
/// </summary>
public enum AsrEngine
{
    /// <summary>系统自带 SAPI：零依赖，准确率一般。</summary>
    Sapi = 0,

    /// <summary>本地 Whisper（faster-whisper）：准确率高，需要机器上有 Python。</summary>
    Whisper = 1
}

/// <summary>
/// 插件全局设置，保存在插件配置目录下的 Settings.json。
/// </summary>
public class LiveCaptionSettings : INotifyPropertyChanged
{
    private CaptionSourceMode _sourceMode = CaptionSourceMode.WindowsSpeech;
    private int _listenPort = 8987;
    private int _historyCount = 2;
    private double _fontSize = 30;
    private double _backgroundOpacity = 0.6;
    private int _autoClearSeconds = 15;
    private string _captureDeviceName = "";
    private AsrEngine _asrEngine = AsrEngine.Whisper;
    private string _whisperModel = "base";
    private string _whisperPrompt = "";

    /// <summary>字幕来源。</summary>
    public CaptionSourceMode SourceMode
    {
        get => _sourceMode;
        set => Set(ref _sourceMode, value);
    }

    /// <summary>外部推送的监听端口（仅本机 127.0.0.1）。</summary>
    public int ListenPort
    {
        get => _listenPort;
        set => Set(ref _listenPort, value);
    }

    /// <summary>主界面同时显示的字幕条数（含当前句）。</summary>
    public int HistoryCount
    {
        get => _historyCount;
        set => Set(ref _historyCount, Math.Clamp(value, 1, 5));
    }

    /// <summary>当前句字号。</summary>
    public double FontSize
    {
        get => _fontSize;
        set => Set(ref _fontSize, Math.Clamp(value, 14, 72));
    }

    /// <summary>字幕条背景不透明度（0~1）。</summary>
    public double BackgroundOpacity
    {
        get => _backgroundOpacity;
        set => Set(ref _backgroundOpacity, Math.Clamp(value, 0, 1));
    }

    /// <summary>超过该秒数没有新字幕就自动清空。</summary>
    public int AutoClearSeconds
    {
        get => _autoClearSeconds;
        set => Set(ref _autoClearSeconds, Math.Clamp(value, 3, 120));
    }

    /// <summary>
    /// 采集设备名（包含匹配）。方案 A 指播放设备（回环），方案 B 指录音设备（线路输入）。
    /// 留空表示用系统默认设备。
    /// </summary>
    public string CaptureDeviceName
    {
        get => _captureDeviceName;
        set => Set(ref _captureDeviceName, value ?? "");
    }

    /// <summary>方案 A / B 使用哪个识别引擎。</summary>
    public AsrEngine AsrEngine
    {
        get => _asrEngine;
        set => Set(ref _asrEngine, value);
    }

    /// <summary>本地 Whisper 的模型大小：tiny / base / small / medium。</summary>
    public string WhisperModel
    {
        get => _whisperModel;
        set => Set(ref _whisperModel, string.IsNullOrWhiteSpace(value) ? "base" : value.Trim());
    }

    /// <summary>
    /// 提示词：写本节课的关键词（课文名、人名、地名、专业术语），
    /// Whisper 会照着这些词去听，专有名词的准确率提升明显。留空则不用。
    /// </summary>
    public string WhisperPrompt
    {
        get => _whisperPrompt;
        set => Set(ref _whisperPrompt, value ?? "");
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

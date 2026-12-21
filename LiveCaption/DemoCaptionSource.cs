namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 演示来源：定时推几条假字幕，用来预览组件外观、调字号和透明度。
/// </summary>
public sealed class DemoCaptionSource : ICaptionSource
{
    private static readonly string[] Sentences =
    {
        "同学们好，这节课我们讲《岳阳楼记》。",
        "先看第一段，注意“谪守巴陵郡”的读音。",
        "请大家把课本翻到第五十二页。",
        "这里的“衔远山，吞长江”用了什么修辞手法？",
        "好，课代表把作业收一下，下课前交到我办公桌。"
    };

    private System.Threading.Timer? _timer;
    private int _index;

    public string Name => "演示字幕";

    public bool IsRunning => _timer != null;

    public void Start()
    {
        Stop();
        _index = 0;
        CaptionHub.Current.Clear();
        _timer = new System.Threading.Timer(_ => Tick(), null, 500, 3200);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose() => Stop();

    private void Tick()
    {
        var sentence = Sentences[_index % Sentences.Length];
        _index++;
        CaptionHub.Current.Push(sentence, true);
    }
}

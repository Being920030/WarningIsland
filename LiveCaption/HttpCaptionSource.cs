using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace WarningIsland.LiveCaption.Services;

/// <summary>
/// 外部推送来源：在 127.0.0.1 上监听一个极简 HTTP 接口，任何语音识别程序
/// （讯飞/阿里/本地 Whisper/AutoHotkey…）把识别文本 POST 过来即可上屏。
///
/// 用 TcpListener 手写 HTTP，而不使用 HttpListener —— 后者在非管理员账户下
/// 绑定端口需要预留 URL ACL，容易在教室机上失败。
/// </summary>
public sealed class HttpCaptionSource : ICaptionSource
{
    private readonly int _port;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public HttpCaptionSource(int port) => _port = port;

    public string Name => $"外部推送 (127.0.0.1:{_port})";

    public bool IsRunning => _listener != null;

    public void Start()
    {
        Stop();

        var cts = new CancellationTokenSource();
        TcpListener listener;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, _port);
            listener.Start();
        }
        catch (Exception ex)
        {
            Log.Write(ex, $"HttpCaptionSource.Start(port={_port})");
            return;
        }

        _cts = cts;
        _listener = listener;
        Log.Write($"字幕服务已启动：http://127.0.0.1:{_port}/caption");
        _ = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _listener?.Stop();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "HttpCaptionSource.Stop");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _listener = null;
        }
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var (method, rawPath, body) = await ReadRequestAsync(stream, ct).ConfigureAwait(false);

                var (path, query) = SplitPath(rawPath);
                CaptionHub hub = CaptionHub.Current;

                if (path.Equals("/health", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, 200, "OK", "{\"status\":\"ok\"}", ct).ConfigureAwait(false);
                    return;
                }

                if (!path.Equals("/caption", StringComparison.OrdinalIgnoreCase) ||
                    (method != "POST" && method != "GET" && method != "PUT"))
                {
                    await WriteResponseAsync(stream, 404, "Not Found", "{\"error\":\"unknown path\"}", ct)
                        .ConfigureAwait(false);
                    return;
                }

                var (text, isFinal, clear) = ParsePayload(body, query);
                if (clear)
                    hub.Clear();
                if (!string.IsNullOrWhiteSpace(text))
                    hub.Push(text, isFinal);

                await WriteResponseAsync(stream, 200, "OK", "{\"ok\":true}", ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write(ex, "HttpCaptionSource.HandleClient");
            }
        }
    }

    /// <summary>
    /// 请求体支持两种格式：
    /// 1) JSON：{"text":"今天讲第三单元","final":true,"clear":false}
    /// 2) 纯文本：请求体直接就是字幕内容（默认当作最终结果）
    /// 也可以在查询串里传：/caption?text=xxx&amp;final=0
    /// </summary>
    private static (string Text, bool IsFinal, bool Clear) ParsePayload(string body, string query)
    {
        var text = string.Empty;
        var isFinal = true;
        var clear = false;

        var trimmed = body.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.TryGetProperty("text", out var t))
                    text = t.GetString() ?? "";
                if (root.TryGetProperty("final", out var f))
                {
                    if (f.ValueKind == JsonValueKind.False)
                        isFinal = false;
                    else if (f.ValueKind == JsonValueKind.Number && f.TryGetDouble(out var fn) && fn == 0)
                        isFinal = false;
                }
                if (root.TryGetProperty("clear", out var c) && c.ValueKind == JsonValueKind.True)
                    clear = true;
            }
            catch (JsonException ex)
            {
                Log.Write(ex, "HttpCaptionSource.ParsePayload");
            }
        }
        else if (trimmed.Length > 0)
        {
            text = trimmed;
        }

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0)
                continue;
            var key = pair[..idx];
            var value = Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
            switch (key.ToLowerInvariant())
            {
                case "text":
                    if (string.IsNullOrWhiteSpace(text))
                        text = value;
                    break;
                case "final":
                    isFinal = value is not ("0" or "false" or "False");
                    break;
                case "clear":
                    clear = value is "1" or "true" or "True";
                    break;
            }
        }

        return (text, isFinal, clear);
    }

    private static (string Path, string Query) SplitPath(string rawPath)
    {
        var idx = rawPath.IndexOf('?');
        return idx < 0
            ? (rawPath, string.Empty)
            : (rawPath[..idx], rawPath[(idx + 1)..]);
    }

    private static async Task<(string Method, string Path, string Body)> ReadRequestAsync(
        NetworkStream stream, CancellationToken ct)
    {
        // 逐字节读到 \r\n\r\n，避免 StreamReader 预读吃掉请求体
        var header = new List<byte>(512);
        var buffer = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n == 0)
                throw new EndOfStreamException("连接在请求头结束前关闭");
            header.Add(buffer[0]);

            var count = header.Count;
            if (count >= 4 &&
                header[count - 4] == (byte)'\r' && header[count - 3] == (byte)'\n' &&
                header[count - 2] == (byte)'\r' && header[count - 1] == (byte)'\n')
                break;

            if (count > 64 * 1024)
                throw new InvalidDataException("请求头过大");
        }

        var headerText = Encoding.ASCII.GetString(header.ToArray());
        var lines = headerText.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        var method = requestLine[0];
        var path = requestLine.Length > 1 ? requestLine[1] : "/";

        var contentLength = 0;
        foreach (var line in lines)
        {
            var idx = line.IndexOf(':');
            if (idx <= 0)
                continue;
            if (line[..idx].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line[(idx + 1)..].Trim(), out contentLength);
        }

        var body = string.Empty;
        if (contentLength > 0)
        {
            if (contentLength > 256 * 1024)
                throw new InvalidDataException("请求体过大");

            var payload = new byte[contentLength];
            var read = 0;
            while (read < contentLength)
            {
                var n = await stream.ReadAsync(payload.AsMemory(read, contentLength - read), ct)
                    .ConfigureAwait(false);
                if (n == 0)
                    break;
                read += n;
            }

            body = Encoding.UTF8.GetString(payload, 0, read);
        }

        return (method, path, body);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream, int status, string statusText, string json, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        var head =
            $"HTTP/1.1 {status} {statusText}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {payload.Length}\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Headers: *\r\n" +
            "Connection: close\r\n\r\n";

        var headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}

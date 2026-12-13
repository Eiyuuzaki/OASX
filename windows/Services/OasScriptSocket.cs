using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace OASX.Services;

/// <summary>任务队列条目（schedule.running/pending/waiting 的元素）。</summary>
public sealed class QueueItem
{
    public string Name { get; init; } = "";
    public string NextRun { get; init; } = "";
}

/// <summary>调度队列快照：running 为当前执行（空对象 = 无），pending/waiting 为队列。</summary>
public sealed class ScheduleData
{
    public QueueItem? Running { get; init; }
    public List<QueueItem> Pending { get; init; } = [];
    public List<QueueItem> Waiting { get; init; } = [];
}

public sealed record SchedulerState(string Config, string State, string? Serial);

/// <summary>
/// 调度器实时状态 WebSocket（/ws/{script}）。
/// 消息两类：{"state": "..."} 与 {"schedule": {...}}。
/// ⚠️ REST GET /{script}/state 是后端占位假实现（Hello, SSE!），真实状态只走本通道。
/// </summary>
public sealed class OasScriptSocket : IDisposable
{
    private const int MaxMessageBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public event Action<string>? StateReceived;
    public event Action<SchedulerState>? StructuredStateReceived;
    public event Action<ScheduleData>? ScheduleReceived;
    public event Action<string>? StatusChanged;

    private readonly object _lifecycleGate = new();
    private WebSocket? _ws;
    private CancellationTokenSource? _cts;
    private long _generation;

    public bool IsRunning { get; private set; }

    public void Start(string script)
    {
        Stop();
        CancellationTokenSource cts;
        long generation;
        lock (_lifecycleGate)
        {
            cts = new CancellationTokenSource();
            _cts = cts;
            generation = ++_generation;
            IsRunning = true;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(script, cts.Token, generation);
            }
            finally
            {
                cts.Dispose();
            }
        });
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        WebSocket? ws;
        lock (_lifecycleGate)
        {
            ++_generation;
            cts = _cts;
            _cts = null;
            ws = _ws;
            _ws = null;
            IsRunning = false;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (ws is not null)
        {
            try { ws.Dispose(); } catch { }
        }
    }

    private async Task RunAsync(string script, CancellationToken ct, long generation)
    {
        var backoff = TimeSpan.FromMilliseconds(500);
        try
        {
            while (IsCurrent(generation, ct))
            {
                try
                {
                    ReportStatus(generation, ct, "实时连接中…");
                    var endpoint = new UriBuilder(OasSettings.BackendAddress);
                    endpoint.Scheme = endpoint.Scheme switch
                    {
                        "http" => "ws",
                        "https" => "wss",
                        _ => throw new InvalidDataException("后端地址仅支持 HTTP/HTTPS"),
                    };
                    endpoint.Path = $"{endpoint.Path.TrimEnd('/')}/ws/{Uri.EscapeDataString(script)}";
                    using var ws = await OriginLockedWebSocket.ConnectAsync(endpoint.Uri, ct);
                    lock (_lifecycleGate)
                    {
                        if (_generation == generation) _ws = ws;
                    }
                    if (!IsCurrent(generation, ct)) break;
                    ReportStatus(generation, ct, "实时已连接");

                    backoff = TimeSpan.FromMilliseconds(500);
                    var buffer = new byte[16 * 1024];
                    while (ws.State == WebSocketState.Open && IsCurrent(generation, ct))
                    {
                        using var message = new MemoryStream();
                        WebSocketMessageType? messageType = null;
                        var tooLarge = false;
                        var complete = false;
                        while (true)
                        {
                            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                            if (result.MessageType == WebSocketMessageType.Close) break;
                            messageType ??= result.MessageType;
                            if (result.MessageType != messageType)
                            {
                                tooLarge = true;
                                while (!result.EndOfMessage && ws.State == WebSocketState.Open)
                                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                                break;
                            }
                            if (message.Length + result.Count > MaxMessageBytes)
                            {
                                tooLarge = true;
                                while (!result.EndOfMessage && ws.State == WebSocketState.Open)
                                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                                break;
                            }
                            message.Write(buffer, 0, result.Count);
                            if (result.EndOfMessage)
                            {
                                complete = true;
                                break;
                            }
                        }
                        if (messageType is null) break;
                        if (!complete || tooLarge || messageType != WebSocketMessageType.Text) continue;
                        if (!IsCurrent(generation, ct)) break;
                        try { Dispatch(StrictUtf8.GetString(message.GetBuffer(), 0, (int)message.Length)); }
                        catch (DecoderFallbackException) { }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ReportStatus(generation, ct, $"实时断开：{ex.Message}");
                }

                if (!IsCurrent(generation, ct)) break;
                ReportStatus(generation, ct, "实时重连中…");
                try { await Task.Delay(backoff, ct); }
                catch (OperationCanceledException) { break; }
                backoff = TimeSpan.FromMilliseconds(Math.Min(backoff.TotalMilliseconds * 2, 5000));
            }
        }
        finally
        {
            lock (_lifecycleGate)
            {
                if (_generation == generation)
                {
                    _ws = null;
                    IsRunning = false;
                }
            }
        }
    }

    private bool IsCurrent(long generation, CancellationToken ct) =>
        Volatile.Read(ref _generation) == generation && !ct.IsCancellationRequested;

    private void ReportStatus(long generation, CancellationToken ct, string status)
    {
        if (IsCurrent(generation, ct)) StatusChanged?.Invoke(status);
    }

    private void Dispatch(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("state", out var stateEl))
            {
                var state = stateEl.ValueKind == JsonValueKind.String
                    ? stateEl.GetString() ?? "" : stateEl.GetRawText();
                if (state.Length > 0)
                {
                    var config = root.TryGetProperty("config", out var configEl) &&
                        configEl.ValueKind == JsonValueKind.String
                        ? configEl.GetString() ?? "" : "";
                    var serial = root.TryGetProperty("serial", out var serialEl) &&
                        serialEl.ValueKind == JsonValueKind.String
                        ? serialEl.GetString() : null;
                    StateReceived?.Invoke(state);
                    StructuredStateReceived?.Invoke(new SchedulerState(config, state, serial));
                }
            }
            if (root.TryGetProperty("schedule", out var schedEl) &&
                schedEl.ValueKind == JsonValueKind.Object)
            {
                ScheduleReceived?.Invoke(ParseSchedule(schedEl));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            // Drop malformed payloads and keep the receive loop alive.
        }
    }

    internal static ScheduleData ParseSchedule(JsonElement el)
    {
        QueueItem? running = null;
        if (el.TryGetProperty("running", out var runEl) &&
            runEl.ValueKind == JsonValueKind.Object &&
            runEl.TryGetProperty("name", out var rn) && rn.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(rn.GetString()))
        {
            running = new QueueItem
            {
                Name = rn.ValueKind == JsonValueKind.String ? rn.GetString() ?? "" : "",
                NextRun = runEl.TryGetProperty("next_run", out var nr) && nr.ValueKind == JsonValueKind.String
                    ? nr.GetString() ?? "" : "",
            };
        }

        List<QueueItem> ParseList(string prop) =>
            el.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object)
                    .Select(i => new QueueItem
                    {
                        Name = i.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "",
                        NextRun = i.TryGetProperty("next_run", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "",
                    }).Where(i => i.Name.Length > 0).ToList()
                : [];

        return new ScheduleData
        {
            Running = running,
            Pending = ParseList("pending"),
            Waiting = ParseList("waiting"),
        };
    }

    public void Dispose() => Stop();
}

internal static class OriginLockedWebSocket
{
    private static readonly HttpMessageInvoker Transport = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxResponseHeadersLength = 16,
        // WS 握手凭据在 Sec-WebSocket-Protocol 头里：系统代理未绕过回环时会
        // 看到并记录它，必须直连（与 ProbeAsync、启动客户端的 UseProxy=false 一致）。
        UseProxy = false,
    });

    internal static async Task<WebSocket> ConnectAsync(Uri uri, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.CollectHttpResponseDetails = true;
            var expected = OasAuthStore.ApplyWebSocket(socket, uri);
            await socket.ConnectAsync(uri, Transport, cancellationToken).ConfigureAwait(false);
            // 框架可能忽略子协议大小写，凭据必须与响应头逐字相同。
            if (expected is not null && (socket.SubProtocol != expected ||
                socket.HttpResponseHeaders is not { } headers ||
                !headers.TryGetValue("Sec-WebSocket-Protocol", out var values) || !values.SequenceEqual([expected])))
                throw new InvalidDataException("WebSocket 子协议未被服务端确认");
            return socket;
        }
        catch (Exception ex)
        {
            var status = (int)socket.HttpStatusCode;
            socket.Dispose();
            if (ex is WebSocketException && status is >= 300 and < 400)
                throw new InvalidDataException($"拒绝 WebSocket 重定向（HTTP {status}）");
            // 框架的协议错配异常包含原始 token，不能透传给状态栏。
            if (ex is WebSocketException { WebSocketErrorCode: WebSocketError.UnsupportedProtocol })
                throw new InvalidDataException("WebSocket 子协议未被服务端确认");
            throw;
        }
    }
}

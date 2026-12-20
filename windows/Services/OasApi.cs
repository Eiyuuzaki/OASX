using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>OAS 后端 API 客户端（对应 Flutter 的 api_client_*.dart）。</summary>
public static class OasApi
{
    internal const int MaxResponseBytes = 16 * 1024 * 1024;
    // 非 readonly 是为测试注入短生命周期。
    private static TimeSpan RetiredClientLifetime = TimeSpan.FromMinutes(2);
    private static readonly object HttpGate = new();
    private static HttpClient? _http;
    private static HttpClient? _httpLong;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>共享 HttpClient；后端地址变化后调用 Reset()。</summary>
    public static HttpClient Http
    {
        get
        {
            lock (HttpGate)
            {
                return _http ??= CreateClient(TimeSpan.FromSeconds(10));
            }
        }
    }

    internal static HttpClient HuijuanHttp
    {
        get
        {
            lock (HttpGate)
            {
                return _httpLong ??= CreateClient(TimeSpan.FromSeconds(60));
            }
        }
    }

    private static HttpClient CreateClient(TimeSpan timeout, HttpMessageHandler? innerHandler = null) => new(
        new BearerAuthHandler(CreateTransportHandler(innerHandler)))
    {
        BaseAddress = new Uri(OasSettings.BackendAddress),
        Timeout = timeout,
    };

    internal static HttpClient CreateStreamingClient(HttpMessageHandler? innerHandler = null) => new(
        new BearerAuthHandler(CreateTransportHandler(innerHandler)))
    {
        BaseAddress = new Uri(OasSettings.BackendAddress),
        Timeout = Timeout.InfiniteTimeSpan,
    };

    internal static HttpMessageHandler CreateTransportHandler(HttpMessageHandler? innerHandler = null)
    {
        innerHandler ??= new HttpClientHandler();
        if (innerHandler is HttpClientHandler direct)
        {
            direct.AllowAutoRedirect = false;
            direct.UseCookies = false;
        }
        return innerHandler;
    }

    /// <summary>后端地址变更后重建全部共享客户端，旧请求在宽限期内完成。</summary>
    public static void Reset()
    {
        HttpClient? normal;
        HttpClient? longRunning;
        lock (HttpGate)
        {
            normal = _http;
            longRunning = _httpLong;
            _http = null;
            _httpLong = null;
        }
        Retire(normal);
        Retire(longRunning);
    }

    private static void Retire(HttpClient? client)
    {
        if (client is not null) _ = DisposeAfterDelayAsync(client);
    }

    private static async Task DisposeAfterDelayAsync(HttpClient client)
    {
        await Task.Delay(RetiredClientLifetime).ConfigureAwait(false);
        client.Dispose();
    }

    internal static Task<T?> GetJsonAsync<T>(HttpClient client, string url,
        JsonSerializerOptions options, CancellationToken cancellationToken = default,
        int maxBytes = MaxResponseBytes) =>
        SendJsonAsync<T>(client, new HttpRequestMessage(HttpMethod.Get, url), options,
            cancellationToken, maxBytes);

    internal static async Task<T?> SendJsonAsync<T>(HttpClient client, HttpRequestMessage request,
        JsonSerializerOptions options, CancellationToken cancellationToken = default,
        int maxBytes = MaxResponseBytes)
    {
        using (request)
        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                   cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var bytes = await ReadContentBoundedAsync(response.Content, cancellationToken, maxBytes)
                .ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(bytes, options);
        }
    }

    internal static Task<(bool Ok, string Body)> GetTextAsync(HttpClient client, string url,
        CancellationToken cancellationToken = default, int maxBytes = MaxResponseBytes) =>
        SendForTextAsync(client, new HttpRequestMessage(HttpMethod.Get, url), cancellationToken, maxBytes);

    internal static Task<(bool Ok, string Body)> PostTextAsync(HttpClient client, string url,
        CancellationToken cancellationToken = default, int maxBytes = MaxResponseBytes) =>
        SendForTextAsync(client, new HttpRequestMessage(HttpMethod.Post, url), cancellationToken, maxBytes);

    internal static async Task<(bool Ok, string Body)> SendForTextAsync(HttpClient client,
        HttpRequestMessage request, CancellationToken cancellationToken = default,
        int maxBytes = MaxResponseBytes)
    {
        using (request)
        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                   cancellationToken).ConfigureAwait(false))
        {
            var bytes = await ReadContentBoundedAsync(response.Content, cancellationToken, maxBytes)
                .ConfigureAwait(false);
            return (response.IsSuccessStatusCode, Encoding.UTF8.GetString(bytes));
        }
    }

    /// <summary>GET 二进制内容（走带凭据的客户端，有大小上限）。非 2xx 抛出带 StatusCode 的 HttpRequestException。</summary>
    internal static async Task<byte[]> GetBytesAsync(HttpClient client, string url,
        CancellationToken cancellationToken = default, int maxBytes = MaxResponseBytes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await ReadContentBoundedAsync(response.Content, cancellationToken, maxBytes)
            .ConfigureAwait(false);
    }

    internal static async Task<byte[]> ReadContentBoundedAsync(HttpContent content,
        CancellationToken cancellationToken = default, int maxBytes = MaxResponseBytes)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (content.Headers.ContentLength > maxBytes)
            throw new InvalidDataException($"响应超过允许上限（{maxBytes / 1024} KB）");

        await using var source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var remaining = maxBytes + 1 - (int)output.Length;
            var read = await source.ReadAsync(
                buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0) break;
            output.Write(buffer, 0, read);
            if (output.Length > maxBytes)
                throw new InvalidDataException($"响应超过允许上限（{maxBytes / 1024} KB）");
        }
        return output.ToArray();
    }

    /// <summary>GET /config_list → ["chess_e2e", ...]</summary>
    public static async Task<List<string>> GetConfigListAsync()
    {
        var list = await GetJsonAsync<List<string>>(Http, "/config_list", JsonOptions);
        return list ?? [];
    }

    public record ResourceItem(string Id, string Name, long Count, long Delta);

    public record ResourceDay(
        string ConfigName,
        string Date,
        string UpdatedAt,
        List<ResourceItem> Items);

    /// <summary>GET /resource/{config}?date=… → 当日资产明细</summary>
    public static async Task<ResourceDay?> GetResourceDayAsync(
        string config, string? date = null)
    {
        var url = $"/resource/{Uri.EscapeDataString(config)}";
        if (!string.IsNullOrEmpty(date)) url += $"?date={Uri.EscapeDataString(date)}";
        return await GetJsonAsync<ResourceDay>(Http, url, JsonOptions);
    }

    public record ScriptState(string State, string Time);

    /// <summary>脚本是否处于运行态（大小写不敏感，兼容 RUNNING/running）。</summary>
    public static bool IsScriptRunning(string? state) =>
        state is not null && state.Equals("running", StringComparison.OrdinalIgnoreCase);

    /// <summary>GET /{script}/state → 脚本运行状态。
    /// ⚠️ 后端在特定状态下长时间不返回（实测阻塞 120s+），
    /// 必须 5s 超时按"未知"处理，不能让调用方干等。</summary>
    public static async Task<ScriptState?> GetScriptStateAsync(string script)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            return await GetJsonAsync<ScriptState>(Http,
                $"/{Uri.EscapeDataString(script)}/state", JsonOptions, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>POST /{script}/start → 启动脚本。返回 (是否成功, 原始响应)。</summary>
    public static async Task<(bool Ok, string Body)> StartScriptAsync(string script) =>
        await PostTextAsync(Http, $"/{Uri.EscapeDataString(script)}/start");

    /// <summary>POST /{script}/stop → 停止脚本。</summary>
    public static async Task<(bool Ok, string Body)> StopScriptAsync(string script) =>
        await PostTextAsync(Http, $"/{Uri.EscapeDataString(script)}/stop");

    /// <summary>POST /home/kill_server → 停止后端。</summary>
    public static async Task<(bool Ok, string Body)> StopServerAsync(
        CancellationToken cancellationToken = default) =>
        await PostTextAsync(Http, "/home/kill_server", cancellationToken);

    /// <summary>后端单行日志（GET /logs/{script} 的 lines 元素）。</summary>
    public record LogLine(
        string FileName,
        int LineNo,
        long Offset,
        long ByteLength,
        string Text,
        bool LineTruncated);

    public record LogLines(
        string ScriptName,
        string? LiveCursor,
        List<LogLine> Lines)
    {
        /// <summary>纯文本行（供 UI 直接绑定）。</summary>
        public List<string> Texts => Lines?.Select(x => x.Text).ToList() ?? [];
    }

    /// <summary>GET /logs/{script}?limit=… → 历史日志（文本行）</summary>
    public static async Task<LogLines?> GetLogHistoryAsync(
        string script, int limit = 200)
    {
        return await GetJsonAsync<LogLines>(Http,
            $"/logs/{Uri.EscapeDataString(script)}?limit={limit}", JsonOptions);
    }
}

internal sealed class BoundedResponseHandler : DelegatingHandler
{
    private readonly int _maxBytes;

    internal BoundedResponseHandler(HttpMessageHandler innerHandler,
        int maxBytes = OasApi.MaxResponseBytes) : base(innerHandler)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _maxBytes = maxBytes;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.Content is null) return response;
        try
        {
            var bytes = await OasApi.ReadContentBoundedAsync(
                response.Content, cancellationToken, _maxBytes).ConfigureAwait(false);
            var content = new ByteArrayContent(bytes);
            foreach (var header in response.Content.Headers)
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content.Dispose();
            response.Content = content;
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}

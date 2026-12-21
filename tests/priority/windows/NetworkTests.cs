using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using OASX.Services;
using static PriorityRegression.Program;

namespace PriorityRegression;

internal static class NetworkTests
{
    internal static async Task Run()
    {
        var original = OasSettings.BackendAddress;
        try
        {
            await ClientLifecycle();
            await RestartGenerations();
            await ResponseLimits();
        }
        finally
        {
            OasSettings.BackendAddress = original;
            OasApi.Reset();
        }
    }

    private static async Task ClientLifecycle()
    {
        OasSettings.BackendAddress = "http://127.0.0.1:1";
        OasApi.Reset();
        var clients = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => OasApi.Http)));
        Check(clients.All(client => ReferenceEquals(client, clients[0])),
            "并发创建共享 HttpClient 只产生一个实例");
        var longClient = StaticProperty(typeof(OasApi), "HuijuanHttp");
        Check(longClient.Timeout == TimeSpan.FromSeconds(60),
            "绘卷独立超时客户端纳入统一管理");
        Check(ReferenceEquals(longClient, StaticProperty(typeof(OasHuijuanApi), "Http")),
            "绘卷 API 使用统一长超时客户端");

        var retiredLifetime = (TimeSpan)Field(typeof(OasApi), "RetiredClientLifetime", true).GetValue(null)!;
        var retiredField = Field(typeof(OasApi), "RetiredClientLifetime", true);
        // 500ms：足够让"立即可用"断言先完成，又远小于生产 2 分钟宽限期
        retiredField.SetValue(null, TimeSpan.FromMilliseconds(500));
        try
        {
            var oldHandler = new LoopbackHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("old-client-alive"),
            });
            var old = new HttpClient(oldHandler)
            {
                BaseAddress = new Uri("http://127.0.0.1:1"),
            };
            Field(typeof(OasApi), "_http", true).SetValue(null, old);
            Field(typeof(OasApi), "_httpLong", true).SetValue(null, longClient);
            OasSettings.BackendAddress = "http://127.0.0.1:2";
            OasApi.Reset();
            Check(Field(typeof(OasApi), "_http", true).GetValue(null) is null &&
                Field(typeof(OasApi), "_httpLong", true).GetValue(null) is null,
                "Reset 同时换出普通与长超时客户端");
            using (var response = await old.GetAsync("/still-open"))
            {
                Check(response.IsSuccessStatusCode && await response.Content.ReadAsStringAsync() == "old-client-alive",
                    "Reset 不会立即释放旧客户端及其请求");
            }
            await Until(() => oldHandler.Disposed, "退役客户端在宽限期后被释放");
            try
            {
                await old.GetAsync("/after-dispose");
                throw new InvalidOperationException("退役客户端释放后仍可请求");
            }
            catch (ObjectDisposedException)
            {
                Check(true, "退役客户端释放后不可再请求");
            }
            Check(OasApi.Http.BaseAddress == new Uri("http://127.0.0.1:2") &&
                StaticProperty(typeof(OasApi), "HuijuanHttp").BaseAddress == new Uri("http://127.0.0.1:2"),
                "后端切换后两个客户端都使用新地址");
        }
        finally
        {
            retiredField.SetValue(null, retiredLifetime);
        }
    }

    private static async Task RestartGenerations()
    {
        var stream = new OasLogStream();
        for (var i = 0; i < 16; i++) stream.Start("rapid-log");
        var streamCts = (CancellationTokenSource)Field(typeof(OasLogStream), "_cts").GetValue(stream)!;
        var streamGeneration = (long)Field(typeof(OasLogStream), "_generation").GetValue(stream)!;
        await CallAsync(stream, "RunAsync", "stale-log", CancellationToken.None, streamGeneration - 1);
        Check(stream.IsRunning, "LogStream 旧代次退出不会覆盖新任务运行态");
        stream.Stop();
        Check(!stream.IsRunning && streamCts.IsCancellationRequested,
            "LogStream 快速重启后 Stop 取消当前代次");
        await stream.DisposeAsync();

        var socket = new OasScriptSocket();
        for (var i = 0; i < 16; i++) socket.Start("rapid-socket");
        var socketCts = (CancellationTokenSource)Field(typeof(OasScriptSocket), "_cts").GetValue(socket)!;
        var socketGeneration = (long)Field(typeof(OasScriptSocket), "_generation").GetValue(socket)!;
        await CallAsync(socket, "RunAsync", "stale-socket", CancellationToken.None, socketGeneration - 1);
        Check(socket.IsRunning, "ScriptSocket 旧代次退出不会覆盖新任务运行态");
        socket.Stop();
        Check(!socket.IsRunning && socketCts.IsCancellationRequested,
            "ScriptSocket 快速重启后 Stop 取消当前代次");
        Check((int)Field(typeof(OasScriptSocket), "MaxMessageBytes", true).GetRawConstantValue()! ==
            1024 * 1024, "ScriptSocket 保留 1 MiB 帧上限");
        socket.Dispose();
    }

    private static async Task ResponseLimits()
    {
        var read = typeof(OasApi).GetMethod("ReadContentBoundedAsync", StaticPrivate)!;
        using (var declared = new StringContent(new string('x', 64), Encoding.UTF8))
        {
            await ExpectInvalidData((Task<byte[]>)read.Invoke(null,
                [declared, CancellationToken.None, 16])!, "声明长度超限在读取前被拒绝");
        }
        using (var streamed = new StreamContent(new ChunkedStream(
            Encoding.UTF8.GetBytes(new string('x', 64)), 3)))
        {
            await ExpectInvalidData((Task<byte[]>)read.Invoke(null,
                [streamed, CancellationToken.None, 16])!, "未知长度响应在流式读取中超限即拒绝");
        }

        var handlerType = typeof(OasApi).Assembly.GetType("OASX.Services.BoundedResponseHandler")!;
        using var inner = new LoopbackHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath == "/small"
                ? "[\"ok\"]" : new string('x', 64), Encoding.UTF8, "application/json"),
        });
        using var bounded = (HttpMessageHandler)Activator.CreateInstance(handlerType,
            BindingFlags.Instance | BindingFlags.NonPublic, null, [inner, 16], null)!;
        using (var client = new HttpClient(bounded) { BaseAddress = new Uri("http://127.0.0.1:1") })
        {
            using (var response = await client.GetAsync("/small"))
            {
                Check(response.Content.Headers.ContentType?.MediaType == "application/json" &&
                    await response.Content.ReadAsStringAsync() == "[\"ok\"]",
                    "有界处理器保留正常响应与 Content-Type");
            }
            await ExpectInvalidData(client.GetAsync("/large"), "共享客户端消息处理器限制所有 REST 响应");
        }

        var readerType = typeof(OasLogStream).Assembly.GetType("OASX.Services.BoundedSseLineReader")!;
        var readLine = readerType.GetMethod("ReadLineAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using (var input = new ChunkedStream(
            Encoding.UTF8.GetBytes("event: lines\r\ndata: {}\r\n\r\n"), 1))
        using (var reader = (IDisposable)Activator.CreateInstance(readerType,
            BindingFlags.Instance | BindingFlags.NonPublic, null, [input, 64], null)!)
        {
            var first = await (Task<string?>)readLine.Invoke(reader, [CancellationToken.None])!;
            var second = await (Task<string?>)readLine.Invoke(reader, [CancellationToken.None])!;
            var third = await (Task<string?>)readLine.Invoke(reader, [CancellationToken.None])!;
            Check(first == "event: lines" && second == "data: {}" && third == "",
                "SSE 有界读取支持分片与 CRLF 行边界");
        }

        var oversized = new ChunkedStream(new byte[1024 * 1024], 1024);
        using (oversized)
        using (var reader = (IDisposable)Activator.CreateInstance(readerType,
            BindingFlags.Instance | BindingFlags.NonPublic, null, [oversized, 16], null)!)
        {
            await ExpectInvalidData((Task<string?>)readLine.Invoke(reader, [CancellationToken.None])!,
                "SSE 超长行在达到字节上限时立即拒绝");
            Check(oversized.BytesRead < oversized.Length,
                "SSE 超限后不再读取剩余无界输入");
        }
    }

    private static HttpClient StaticProperty(Type type, string name) =>
        (HttpClient)type.GetProperty(name, StaticPrivate)!.GetValue(null)!;

    private static async Task ExpectInvalidData(Task task, string label)
    {
        try
        {
            await task;
        }
        catch (InvalidDataException)
        {
            Check(true, label);
            return;
        }
        throw new InvalidOperationException("预期 InvalidDataException：" + label);
    }

    private sealed class LoopbackHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        internal bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.RequestUri!.IsLoopback, "网络测试请求被限制到 loopback");
            return Task.FromResult(respond(request));
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ChunkedStream(byte[] data, int chunkSize) : MemoryStream(data)
    {
        internal int BytesRead { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer[..Math.Min(chunkSize, buffer.Length)], cancellationToken);
            BytesRead += read;
            return read;
        }
    }
}

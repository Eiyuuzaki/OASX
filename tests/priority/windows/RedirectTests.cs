using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

internal static class RedirectTests
{
    private const string Token = "redirect-boundary-token";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private static readonly Type Store = typeof(OasApi).Assembly.GetType("OASX.Services.OasAuthStore")!;

    internal static async Task Run()
    {
        var original = OasSettings.BackendAddress;
        using var first = new LoopbackServer();
        using var second = new LoopbackServer();
        try
        {
            using var handler = (HttpClientHandler)typeof(OasApi)
                .GetMethod("CreateTransportHandler", StaticPrivate)!.Invoke(null, [null])!;
            Check(!handler.AllowAutoRedirect && !handler.UseCookies, "共享 HTTP 传输禁用重定向和 Cookie");
            Select(first);
            SaveToken(first, Token);
            foreach (var status in new[] { 307, 308 })
            {
                await RestRedirect(first, second, status);
                await StreamRedirect(first, second, status, stats: false);
                await StreamRedirect(first, second, status, stats: true);
                await WebSocketRedirect(first, second, status);
                await Probe(first, second, status);
            }
            await Probe(first, second, 200);
            await NormalRequests(first);
            await SwitchBackend(first, second);
            await LogStreamGenerationAssignedBeforeFirstEvent(first);
        }
        finally
        {
            foreach (var server in new[] { first, second })
                Store.GetMethod("ClearToken", StaticPrivate)!.Invoke(null, [server.Http]);
            OasSettings.BackendAddress = original;
            OasApi.Reset();
        }
    }

    private static void Select(LoopbackServer server)
    {
        OasSettings.BackendAddress = server.Http.AbsoluteUri;
        OasApi.Reset();
    }

    private static void SaveToken(LoopbackServer server, string token) =>
        Store.GetMethod("SavePair", StaticPrivate)!.Invoke(null, [server.Http, token, Guid.NewGuid().ToString("N")]);

    private static string Stored(LoopbackServer server) =>
        (string)Store.GetMethod("GetToken", StaticPrivate)!.Invoke(null, [server.Http])!;

    // 排空中止形态白名单：仅客户端 EOF（EndOfStreamException）
    // 与令牌取消（OperationCanceledException，含子类）放行。
    // 仅判顶层异常类型，不沿 InnerException 链穿透：客户端
    // EOF 若被包装进 IOException，顶层为 IOException 即不
    // 放行（诊断串 DescribeAbort 沿链展开，判定口径刻意更窄）。
    // Abort=null 表示成功读取（或 accept 超时），不在白名单
    // 内：IsClientAbort(null)=false，成功读取不会被误判为中止
    // 通过；调用方只在中止路径（drained=null）断言形态，成功
    // 路径另断言 Abort 为 null，两形态不混同。裸
    // IOException（连接重置等形态可能以此出现）同样不放行：
    // 真出现时断言失败暴露实际类型，CI 观察 10054 类重置形态
    // 后再决定是否按 HResult 等证据扩白名单，不预先声称其为
    // 客户端中止。
    private static bool IsClientAbort(Type? abortType) =>
        abortType is not null
        && (typeof(EndOfStreamException).IsAssignableFrom(abortType)
            || typeof(OperationCanceledException).IsAssignableFrom(abortType));

    // 中止形态诊断串：异常类型全名 + HResult（十六进制）。
    // 直接接收被吞异常本体而非拆开的类型/HResult 两值：连接
    // 重置被 IOException 包装时，顶层 HResult 通常是通用的
    // COR_E_IO（0x80131620），套接字错误码（如 10054）在内层
    // SocketException 里——只打印顶层值会误导判定。故沿
    // InnerException 链逐层打印类型全名与 HResult，每个
    // SocketException 另附 SocketErrorCode 数值（如 10054）。
    // 裸 IOException 不在白名单内，断言失败时凭此串区分是
    // 客户端重置还是服务端 IO 故障，再决定是否扩白名单——
    // 预期红灯而非生产故障误判。abort 为 null（成功读取或
    // accept 超时，无被吞异常）时返回固定串，不打印
    // HResult=0x00000000 误导读数。
    private static string DescribeAbort(Exception? abort)
    {
        if (abort is null) return "null（无中止异常）";
        var parts = new List<string>();
        for (var ex = abort; ex is not null; ex = ex.InnerException)
        {
            parts.Add(ex is SocketException socket
                ? $"{ex.GetType().FullName}（HResult=0x{ex.HResult:X8}，SocketErrorCode={(int)socket.SocketErrorCode}）"
                : $"{ex.GetType().FullName}（HResult=0x{ex.HResult:X8}）");
        }
        return string.Join(" ← ", parts);
    }

    private static Task<WebSocket> Connect(LoopbackServer server, CancellationToken ct) =>
        (Task<WebSocket>)typeof(OasScriptSocket).Assembly.GetType("OASX.Services.OriginLockedWebSocket")!
            .GetMethod("ConnectAsync", StaticPrivate)!.Invoke(null, [server.Ws, ct])!;

    private static async Task RestRedirect(LoopbackServer first, LoopbackServer second, int status)
    {
        using var timeout = new CancellationTokenSource(Limit);
        using var content = new StringContent("management-body-secret");
        var pending = OasApi.Http.PostAsync("/manage", content, timeout.Token);
        using var request = await first.NextAsync();
        Check(request.Line.StartsWith("POST /manage ") && request.Authorization == "Bearer " + Token &&
            request.Body == "management-body-secret", "REST 首跳保留管理请求体与 Bearer");
        request.Redirect(status, second.Http);
        using var response = await pending;
        Check((int)response.StatusCode == status && !second.Pending,
            $"REST {status} 不向第二端口转发请求体或 Bearer");
    }

    private static async Task StreamRedirect(LoopbackServer first, LoopbackServer second, int status, bool stats)
    {
        var error = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Report(string message)
        {
            if (message.Contains("断开")) error.TrySetResult(message);
        }
        await using var logs = new OasLogStream();
        await using var statistics = new OasStatsStream();
        logs.StatusChanged += (_, message) => Report(message);
        statistics.StatusChanged += Report;
        if (stats) statistics.Start("oas1", "today");
        else logs.Start("oas1");
        var route = stats ? "stats" : "logs";
        using var request = await first.NextAsync();
        Check(request.Line.StartsWith($"GET /{route}/oas1/stream") && request.Authorization == "Bearer " + Token,
            $"{route} SSE 首跳保留 Bearer");
        request.Redirect(status, second.Http);
        var message = await error.Task.WaitAsync(Limit);
        Check(message.Contains(status.ToString()) && !second.Pending, $"{route} SSE {status} 拒绝跳转且第二端口无连接");
    }

    /// <summary>代次竞态回归（MF2）：确定性验证 onStarted 在后台任务启动前
    /// 就绪代次字段、旧写法存在字段未就绪窗口、首批日志不误丢，
    /// onStarted 抛异常时回滚且后续 Start 可用；并固化同实例
    /// Stop→Start 重启的重置语义（LogPage 单实例模式）与 onStarted
    /// 重入 Stop 的硬拦截。
    /// seam 为 internal 字段且无 InternalsVisibleTo，沿 FollowerTests
    /// 先例以反射赋值；赋值一律 try/finally 置空防残留。</summary>
    // LogPage 构造函数会立即发起 GET /config_list，与日志流共用同一
    // loopback server。等待日志流请求时按路径消化页面构造请求（回空
    // JSON [] 让其完成），避免 /config_list 被误判成日志流请求，也
    // 防止残留连接污染后续用例。
    private static async Task<LoopbackRequest> NextLogStreamRequestAsync(LoopbackServer server)
    {
        while (true)
        {
            var request = await server.NextAsync();
            if (request.Line.StartsWith("GET /config_list ", StringComparison.Ordinal))
            {
                request.Json("[]");
                request.Dispose();
                continue;
            }
            return request;
        }
    }

    private static async Task LogStreamGenerationAssignedBeforeFirstEvent(LoopbackServer server)
    {
        Select(server);
        SaveToken(server, Token);
        var seam = typeof(OasLogStream).GetField(
            "BeforeBackgroundStartForTest",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Check(seam is not null, "未找到 OasLogStream 代次就绪测试接缝");

        // ① 新写法：在 seam 中确定性验证 onStarted 已先写入代次字段。
        await using (var logs = new OasLogStream())
        {
            long field = 0;
            long seamField = -1;
            long seamGeneration = 0;
            var seamFired = false;
            var dropped = 0;
            var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            logs.LinesReceived += (id, lines) =>
            {
                if (System.Threading.Volatile.Read(ref field) == id) received.TrySetResult(lines);
                else System.Threading.Interlocked.Increment(ref dropped);
            };
            seam!.SetValue(logs, (Action<long>)(generation =>
            {
                seamField = System.Threading.Volatile.Read(ref field);
                seamGeneration = generation;
                seamFired = true;
            }));

            long gen;
            try
            {
                gen = logs.Start("oas1", id => System.Threading.Volatile.Write(ref field, id));
            }
            finally
            {
                seam!.SetValue(logs, null);
            }

            Check(seamFired && seamGeneration == gen && seamField == gen,
                "onStarted 在后台任务启动前就绪代次字段（确定性）");

            using var request = await NextLogStreamRequestAsync(server);
            Check(request.Line.StartsWith("GET /logs/oas1/stream"), "日志流请求已发出");
            request.Json("event: lines\ndata: {\"lines\":[\"首批日志\"]}\n\n");
            var lines = await received.Task.WaitAsync(Limit);
            Check(lines.SequenceEqual(["首批日志"]) && System.Threading.Volatile.Read(ref dropped) == 0,
                "Start 后立即派发的首批日志不被代次门误丢");
            logs.Stop();
        }

        // ② 旧写法：Start 返回前字段仍为旧值，确定性证明存在误丢窗口。
        await using (var logs = new OasLogStream())
        {
            long field = 0;
            long seamField = -1;
            long seamGeneration = 0;
            var seamFired = false;
            seam!.SetValue(logs, (Action<long>)(generation =>
            {
                seamField = System.Threading.Volatile.Read(ref field);
                seamGeneration = generation;
                seamFired = true;
            }));

            long gen2;
            try
            {
                gen2 = logs.Start("oas1");
            }
            finally
            {
                seam!.SetValue(logs, null);
            }

            System.Threading.Volatile.Write(ref field, gen2);
            Check(seamFired && seamField == 0 && seamGeneration == gen2 && gen2 != 0,
                "旧写法在后台任务启动前字段仍为旧值（确定性）");

            using var request = await NextLogStreamRequestAsync(server);
            Check(request.Line.StartsWith("GET /logs/oas1/stream"), "旧写法回归流请求已发出");
            logs.Stop();
        }

        // ③ onStarted 抛异常时回滚；随后正常 Start 仍可用。
        await using (var logs = new OasLogStream())
        {
            var threw = false;
            try
            {
                logs.Start("oas1", _ => throw new InvalidOperationException("模拟 onStarted 失败"));
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            Check(threw, "onStarted 异常向调用方重新抛出");
            Check(!logs.IsRunning, "onStarted 异常后流已回滚且未运行");

            logs.Start("oas1");
            Check(logs.IsRunning, "onStarted 异常后可再次正常启动");
            using var request = await NextLogStreamRequestAsync(server);
            Check(request.Line.StartsWith("GET /logs/oas1/stream"), "异常回滚后正常流请求已发出");
            logs.Stop();
            Check(!logs.IsRunning, "停止正常流后状态为未运行");
        }

        // ④ 同一实例 Stop→Start：代次写入与重置均反射调用 LogPage
        // 生产方法（WriteStreamConnectionId/ResetStreamConnectionId），
        // 不在测试内镜像生产写法，防生产改动后测试假绿；单调写拒绝
        // 旧代次、重置后新代次可写。
        {
            var page = new LogPage();
            try
            {
            var idField = typeof(LogPage).GetField("_streamConnectionId", Private)!;
            var writeMethod = typeof(LogPage).GetMethod("WriteStreamConnectionId", Private)!;
            void WriteProduction(long id) => writeMethod.Invoke(page, [id]);
            var resetMethod = typeof(LogPage).GetMethod("ResetStreamConnectionId", Private)!;
            void ResetProduction() => resetMethod.Invoke(page, null);
            long ReadId() => (long)idField.GetValue(page)!;

            WriteProduction(5);
            Check(ReadId() == 5, "生产单调写写入新代次");
            WriteProduction(3);
            Check(ReadId() == 5, "生产单调写拒绝旧代次覆盖");
            WriteProduction(5);
            Check(ReadId() == 5, "生产单调写同代次重复写无变化");
            ResetProduction();
            WriteProduction(6);
            Check(ReadId() == 6, "重置写 0 后新代次可写入");

            var logsValue = typeof(LogPage).GetField("_stream", Private)!.GetValue(page);
            Check(logsValue is not null, "LogPage._stream 反射非空");
            await using var logs = (OasLogStream)logsValue!;
            long seamField = -1;
            long seamGeneration = 0;
            var seamFired = false;
            var dropped = 0;
            var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            logs.LinesReceived += (id, lines) =>
            {
                if (id == ReadId()) received.TrySetResult(lines);
                else System.Threading.Interlocked.Increment(ref dropped);
            };

            ResetProduction();
            var gen1 = logs.Start("oas1", WriteProduction);
            Check(gen1 > 0 && ReadId() == gen1, "同实例首次启动经生产方法写入代次字段");

            using (var request = await NextLogStreamRequestAsync(server))
            {
                Check(request.Line.StartsWith("GET /logs/oas1/stream"), "同实例首次启动日志流请求已发出");
                request.Json("event: lines\ndata: {\"lines\":[\"首批日志\"]}\n\n");
            }

            var firstLines = await received.Task.WaitAsync(Limit);
            Check(firstLines.SequenceEqual(["首批日志"]) && System.Threading.Volatile.Read(ref dropped) == 0,
                "同实例首次启动首批日志未被代次门误丢");

            logs.Stop();
            ResetProduction();
            Check(!logs.IsRunning, "同实例停止后状态为未运行");

            received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            seam!.SetValue(logs, (Action<long>)(generation =>
            {
                seamField = ReadId();
                seamGeneration = generation;
                seamFired = true;
            }));

            long gen2;
            try
            {
                gen2 = logs.Start("oas1", WriteProduction);
            }
            finally
            {
                seam!.SetValue(logs, null);
            }

            Check(seamFired && seamGeneration == gen2 && seamField == gen2,
                "同实例重启时 onStarted 在后台任务启动前就绪代次字段");
            Check(gen2 > gen1 && ReadId() == gen2,
                "同实例重启写入更大的新代次");

            using (var request = await NextLogStreamRequestAsync(server))
            {
                Check(request.Line.StartsWith("GET /logs/oas1/stream"), "同实例重启日志流请求已发出");
                request.Json("event: lines\ndata: {\"lines\":[\"重启后日志\"]}\n\n");
            }

            var restartedLines = await received.Task.WaitAsync(Limit);
            Check(restartedLines.SequenceEqual(["重启后日志"]) && System.Threading.Volatile.Read(ref dropped) == 0,
                "同实例重启后新代次日志未串扰或误丢");
            logs.Stop();
            }
            finally
            {
                UnloadPage(page);
            }
        }

        // ⑤ onStarted 中重入 Stop 必须硬拦截；随后正常 Start 仍可用。
        await using (var logs = new OasLogStream())
        {
            var threw = false;
            try
            {
                logs.Start("oas1", _ => logs.Stop());
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            Check(threw, "onStarted 中重入 Stop 后 Start 抛出 InvalidOperationException");
            Check(!logs.IsRunning, "onStarted 中重入 Stop 后流未运行");

            logs.Start("oas1");
            Check(logs.IsRunning, "重入硬拦截后可再次正常启动");
            using var request = await NextLogStreamRequestAsync(server);
            Check(request.Line.StartsWith("GET /logs/oas1/stream"), "重入硬拦截后正常流请求已发出");
            logs.Stop();
        }

        // ⑥ 订阅摘除代次守卫（SF-6）：DetachLinesHandlerIfCurrent 只
        // 摘实例同一的 handler，旧代次 Start 失败的 catch 不会把新
        // 代次已挂上的订阅摘掉致日志静默丢失；含旧代次迟到摘除
        // （闸门排序）路径与 SSE 投递验证。
        {
            var page = new LogPage();
            try
            {
            var handlerField = typeof(LogPage).GetField("_linesHandler", Private)!;
            var detachMethod = typeof(LogPage).GetMethod("DetachLinesHandlerIfCurrent", Private)!;
            var streamValue = typeof(LogPage).GetField("_stream", Private)!.GetValue(page);
            Check(streamValue is not null, "LogPage._stream 反射非空");
            await using var stream = (OasLogStream)streamValue!;

            Action<long, string[]> handlerA = (id, lines) => { };
            Action<long, string[]> handlerB = (id, lines) => { };

            handlerField.SetValue(page, handlerA);
            stream.LinesReceived += handlerA;

            detachMethod.Invoke(page, [handlerB]);
            Check(ReferenceEquals(handlerField.GetValue(page), handlerA),
                "摘除非当前 handler 不影响已挂载 handler");

            detachMethod.Invoke(page, [handlerA]);
            Check(handlerField.GetValue(page) is null, "摘除当前 handler 后字段置空");

            // 迟到摘除路径（闸门排序）：旧代次 handlerA 已挂载，
            // 旧代次 Start 失败的 catch 在独立线程被闸门拦住；
            // 主线程按生产 StartStreamForSelection 口径摘旧挂新
            // （字段先指向 handlerB）后放闸，旧 catch 迟到执行
            // DetachLinesHandlerIfCurrent(handlerA)——新订阅不得被
            // 误摘，且真实 SSE 投递只到 handlerB。闸门保证的是
            // 确定性的「迟到摘除」时序，非并发交错竞态；摘除与
            // 挂载的并发窗口未被测试覆盖（上方两例为顺序实例
            // 同一性检查），守卫的并发安全性靠 ReferenceEquals
            // 单读与字段赋值原子性论证，非本用例证明。
            var idField = typeof(LogPage).GetField("_streamConnectionId", Private)!;
            var writeMethod = typeof(LogPage).GetMethod("WriteStreamConnectionId", Private)!;
            long ReadId() => (long)idField.GetValue(page)!;
            var oldReceived = 0;
            var newReceived = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<long, string[]> raceHandlerA = (id, lines) =>
            {
                if (id == ReadId()) System.Threading.Interlocked.Increment(ref oldReceived);
            };
            Action<long, string[]> raceHandlerB = (id, lines) =>
            {
                if (id == ReadId()) newReceived.TrySetResult(lines);
            };

            handlerField.SetValue(page, raceHandlerA);
            stream.LinesReceived += raceHandlerA;

            using var catchGate = new ManualResetEventSlim(false);
            var oldCatch = Task.Run(() =>
            {
                if (!catchGate.Wait(Limit)) throw new TimeoutException("旧代次 catch 闸门等待超时");
                detachMethod.Invoke(page, [raceHandlerA]);
            });

            Exception? stepError = null;
            try
            {
                // 生产口径：先摘旧订阅，再字段指向新 handler 并挂载。
                stream.LinesReceived -= raceHandlerA;
                handlerField.SetValue(page, raceHandlerB);
                stream.LinesReceived += raceHandlerB;
            }
            catch (Exception ex)
            {
                stepError = ex;
            }
            finally
            {
                // 闸门释放入 finally：主线程步骤抛错时后台线程不
                // 永久阻塞。主线程异常先捕获暂存，随后统一 await
                // oldCatch 使其异常也被观察（不被主线程异常掩盖
                // 成未观察异常），最后优先抛主线程异常。
                catchGate.Set();
            }
            Exception? catchError = null;
            try { await oldCatch; }
            catch (Exception ex) { catchError = ex; }
            // ExceptionDispatchInfo 保原始堆栈：throw stepError 会
            // 把堆栈重置到此处，失败定位丢失真正抛错点。
            if (stepError is not null) ExceptionDispatchInfo.Capture(stepError).Throw();
            if (catchError is not null) ExceptionDispatchInfo.Capture(catchError).Throw();
            Check(ReferenceEquals(handlerField.GetValue(page), raceHandlerB),
                "旧代次迟到摘除不误伤新代次 handler");

            try
            {
                var raceGen = stream.Start("oas1", id => writeMethod.Invoke(page, [id]));
                Check(raceGen > 0, "迟到摘除用例流启动代次为正");
                Check(ReadId() == raceGen, "迟到摘除用例代次字段已写入");

                using (var request = await NextLogStreamRequestAsync(server))
                {
                    Check(request.Line.StartsWith("GET /logs/oas1/stream"), "迟到摘除用例日志流请求已发出");
                    request.Json("event: lines\ndata: {\"lines\":[\"迟到摘除日志\"]}\n\n");
                }

                var raceLines = await newReceived.Task.WaitAsync(Limit);
                Check(raceLines.SequenceEqual(["迟到摘除日志"]),
                    "迟到摘除后新代次订阅仍投递");
                Check(System.Threading.Volatile.Read(ref oldReceived) == 0,
                    "迟到摘除后旧 handler 未收到投递");
            }
            finally
            {
                stream.Stop();
            }
            }
            finally
            {
                UnloadPage(page);
            }
        }

        // ⑦ 线程契约违约可观察：运行中跨线程 Start 抛
        // InvalidOperationException；停止后归属清除，可在其他
        // 线程重新 Start。首启请求先消费，重启动后的 NextAsync
        // 才无歧义对应重启动的连接（首启连接留在队列会冒充）。
        await using (var logs = new OasLogStream())
        {
            var delivered = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            logs.LinesReceived += (_, lines) => delivered.TrySetResult(lines);

            logs.Start("oas1");
            Check(logs.IsRunning, "违约用例流已启动");
            // 消费首启请求且保持套接字打开至 Stop：不回复则客户端
            // 等待响应头，不触发断线重连的第二条连接。
            using var firstRequest = await NextLogStreamRequestAsync(server);
            Check(firstRequest.Line.StartsWith("GET /logs/oas1/stream"), "违约用例首启流请求已发出");

            var crossThreadThrew = false;
            await Task.Run(() =>
            {
                try
                {
                    logs.Start("oas1");
                }
                catch (InvalidOperationException)
                {
                    crossThreadThrew = true;
                }
            });
            Check(crossThreadThrew, "运行中跨线程 Start 被契约拦截");
            Check(logs.IsRunning, "跨线程 Start 被拦截后原流仍运行");

            logs.Stop();
            await Task.Run(() => logs.Start("oas1"));
            Check(logs.IsRunning, "停止后可在其他线程重新 Start");
            using (var request = await NextLogStreamRequestAsync(server))
            {
                Check(request.Line.StartsWith("GET /logs/oas1/stream"), "跨线程重启动流请求已发出");
                request.Json("event: lines\ndata: {\"lines\":[\"重启动日志\"]}\n\n");
            }
            var deliveredLines = await delivered.Task.WaitAsync(Limit);
            Check(deliveredLines.SequenceEqual(["重启动日志"]), "跨线程重启动后 SSE 投递正常");
            logs.Stop();
        }

        // ⑧ 回调窗口期跨线程语义（契约统一）：Start 在后台线程
        // 执行 onStarted 回调并阻塞于闸门；窗口内测试线程 Stop
        // 因重入抛 InvalidOperationException（不分线程）；跨线程
        // DisposeAsync 等待窗口关闭后正常停止，不因归属抛错。
        await using (var logs = new OasLogStream())
        {
            var disposeSeam = typeof(OasLogStream).GetField(
                "DisposeWaitEnteredForTest",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            Check(disposeSeam is not null, "未找到 OasLogStream DisposeWaitEnteredForTest 测试接缝");
            using var inCallback = new ManualResetEventSlim(false);
            using var releaseCallback = new ManualResetEventSlim(false);
            using var disposeWaitEntered = new ManualResetEventSlim(false);
            disposeSeam!.SetValue(logs, disposeWaitEntered);
            Task? disposeTask = null;
            var startTask = Task.Run(() => logs.Start("oas1", _ =>
            {
                inCallback.Set();
                if (!releaseCallback.Wait(Limit)) throw new TimeoutException("回调释放闸门等待超时");
            }));
            try
            {
                // 窗口打开前置确定性成立：_inStartCallback 在
                // onStarted 调用前已于临界区内置 1，inCallback 在
                // 回调内 Set——观察到 inCallback 即窗口确已打开；
                // 回调阻塞于 releaseCallback 闸门，startTask 未完成
                // 进一步证明窗口仍开着（Stop 断言不空转）。
                Check(inCallback.Wait(Limit), "窗口期用例回调已进入");
                Check(!startTask.IsCompleted, "窗口期用例回调仍阻塞于闸门");

                var stopThrew = false;
                try { logs.Stop(); }
                catch (InvalidOperationException) { stopThrew = true; }
                Check(stopThrew, "回调窗口期另一线程 Stop 因重入被拦截");
                Check(!startTask.IsCompleted, "Stop 被拦截后回调窗口仍打开");

                disposeTask = Task.Run(async () => await logs.DisposeAsync());
                // 确定性同步点：等 DisposeAsync 进入 Wait 前的测试
                // 信号（DisposeWaitEnteredForTest），而非轮询
                // Task.Status——Task.Run(async …) 的解包代理任务
                // 挂起后状态未必经历 Running，轮询会偶发超时或在
                // Wait 尚未开始时假阳性。信号到达时 DisposeAsync
                // 正处于 Wait(1000) 入口；闸门未释放前 Wait 只能
                // 以满 1s 超时返回。此断言是有界时间依赖而非无
                // 时间依赖：成立要求信号→断言间隔 <1s（Wait
                // 上限）——信号由 DisposeAsync 在 Wait 入口同步
                // Set，测试线程被唤醒后立即断言，间隔为调度
                // 量级；若 CI 停顿超 1s 断言会假失败，失败时
                // 先怀疑此有界依赖而非生产代码。
                Check(disposeWaitEntered.Wait(Limit), "DisposeAsync 已进入回调窗口等待");
                Check(!disposeTask.IsCompleted, "跨线程 DisposeAsync 等待回调窗口关闭");

                releaseCallback.Set();
                await startTask.WaitAsync(Limit);
                await disposeTask.WaitAsync(Limit);
                Check(!logs.IsRunning, "跨线程 DisposeAsync 窗口关闭后正常停止");
            }
            finally
            {
                releaseCallback.Set();
                // 先等 disposeTask 完成再置空钩子并让 using 释放
                // 信号事件：disposeTask 可能尚未执行到 Set，提前
                // 置空/释放会让其 Set 落在已释放事件上。成功路径
                // 已在 try 内 await 观察过 disposeTask，此处 catch
                // 只兜失败路径（主异常优先传播）。
                if (disposeTask is not null)
                {
                    try { await disposeTask.WaitAsync(Limit); }
                    catch { /* 主异常优先；dispose 异常不掩盖失败信号 */ }
                }
                try { await startTask.WaitAsync(Limit); }
                catch { /* 同上：失败路径下观察 startTask 异常，避免未观察异常 */ }
                disposeSeam!.SetValue(logs, null);
            }

            // 排空本用例可能已建立的连接，避免污染后续用例的
            // NextAsync。判断在 disposeTask 完成之后：Stop 已
            // 取消 cts，RunAsync 的 SendAsync 要么在取消前已完成
            // 连接（连接已在监听队列），要么被取消中止（不会再
            // 产生新连接）。循环有界 accept 直到一个 500ms 窗口
            // 内无连接到达为止（排队中可能不止一条，只取一条会
            // 漏排）：终止条件只认 accept 超时（Accepted=false）；
            // 已接入但被中止的连接（Accepted=true、Request=null）
            // Dispose 后继续循环——两种 null 混同会在第一条被
            // 中止连接处提前终止、漏排队列后续连接。中止形态
            // 断言：被吞异常类型须为客户端 EOF
            // （EndOfStreamException）或令牌取消
            // （OperationCanceledException，含子类）；服务端
            // 自身 IO 故障以其他 IOException 类型出现时断言
            // 失败暴露，不被宽 filter 静默掩盖。500ms 是
            // 「取消前已在途的连接抵达 accept 队列」的上界假设
            // ——loopback 上连接建立为亚毫秒级，500ms 对慢 CI
            // 仍留有数量级余量；若 CI 出现排空后残留连接的偶发
            // 失败，应先怀疑此上界而非生产代码。排空计数上限
            // 10 的依据：本用例只 Start 一次、至多 1 条在途连接，
            // 上限留十倍余量只防排空循环失控，不作精确预期。
            var drainedCount = 0;
            while (true)
            {
                var (drained, accepted, abort) = await server.TryNextAsync(TimeSpan.FromMilliseconds(500));
                if (!accepted) break;
                drained?.Dispose();
                // 形态断言只在中止路径执行：成功读取（drained
                // 非空）无被吞异常，Abort 须为 null 且不计入
                // 中止形态——IsClientAbort(null)=false，成功读取
                // 不会被误判为中止通过；中止路径（drained=null）
                // Abort 须为白名单类型。失败消息打印异常链
                // （类型全名+HResult+内层 SocketErrorCode），裸
                // IOException（如 10054 重置）凭此区分预期红灯
                // 与服务端 IO 故障。
                if (drained is null)
                    Check(IsClientAbort(abort?.GetType()), $"窗口期排空中止形态须为客户端 EOF 或令牌取消，实际 {DescribeAbort(abort)}");
                else
                    Check(abort is null, "窗口期排空成功读取连接无中止异常");
                Check(++drainedCount <= 10, "窗口期用例排空连接数有界");
            }
            Check(!server.Pending, "窗口期用例排空后无残留连接");

            // 多连接排队排空：三条已接入但被中止的连接排队时，
            // 排空循环不得在第一条被中止连接处终止。A 连接后
            // 立即关闭不发数据（请求行读 EOF 中止）；B 发请求头
            // 声明 Content-Length: 10 后只发 3 字节请求体即关闭
            // （请求体读 EOF 中止）；C 发请求行与一条头部后不发
            // 空行即关闭（头部段读 EOF 中止——头部段中途 EOF
            // 须抛 EndOfStreamException，不得被当作头部结束而
            // 静默接受为有效请求）。B 的请求头带 Host 使请求头
            // 完整合法，中止确定发生在请求体读取阶段：当前
            // ReadAsync 只取 Content-Length、不校验 Host，补头
            // 为稳健性——解析器若日后加 Host 等头部校验，B 仍
            // 走请求体 EOF 排空路径，不会误走协议错误抛出分支。
            // A、B、C 读取阶段不同（请求行 vs 请求体 vs 头部段），
            // 机制同为客户端 IO 中断（本用例为 EOF；filter 实际
            // 接受任何 IOException，见 TryNextAsync 注释），不
            // 依赖 500ms 令牌触发读取消（B 若保持打开不发数据，
            // 中止将由共用令牌在 500ms 时触发
            // OperationCanceledException，虽同归 (null,true) 但
            // 时机与令牌耦合，不作本用例的中止手段）。三条都
            // 须以中止形态排空，随后 accept 超时终止循环；用例
            // 只断言计数与形态，不断言 accept 顺序。500ms 复用
            // 上一段的上界：三条连接在循环前已 ConnectAsync 完成
            // 并入队、accept 立即返回，中止由客户端断开的 EOF
            // 立即返回、不消耗令牌等待，500ms 仅作末次「无更多
            // 连接」的终止窗口，与上一段同源（loopback 连接建立
            // 为亚毫秒级）。所有权：服务端连接由 TryNextAsync
            // Dispose，本端 using 仅兜底释放 socket，重复
            // Dispose 安全。计数上限 10 的依据：本段恰建立 3
            // 条连接，上限留数倍余量只防循环失控。eofCount==3
            // 是刻意强于 IsClientAbort 的断言：白名单容忍令牌
            // 取消（OperationCanceledException）以区分服务端
            // 故障，eofCount 则要求三条全部为客户端主动断开的
            // EOF——慢 CI 下若某条读被 500ms 令牌取消而非 EOF，
            // eofCount 失败暴露时机耦合，不被白名单掩盖。
            using var abortedA = new TcpClient();
            await abortedA.ConnectAsync(IPAddress.Loopback, server.Http.Port);
            using var abortedB = new TcpClient();
            await abortedB.ConnectAsync(IPAddress.Loopback, server.Http.Port);
            using var abortedC = new TcpClient();
            await abortedC.ConnectAsync(IPAddress.Loopback, server.Http.Port);
            // 请求头段与请求体段分行赋值：声明 Content-Length
            // 10、请求体仅 "abc" 3 字节，短读 EOF 中止形态
            // 逐行可核。
            var partialHead = "GET /partial HTTP/1.1\r\n"
                + "Host: 127.0.0.1\r\n"
                + "Content-Length: 10\r\n\r\n";
            var partialBody = Encoding.ASCII.GetBytes(partialHead + "abc");
            await abortedB.GetStream().WriteAsync(partialBody, 0, partialBody.Length);
            // C：请求行 + 一条头部后不发空行即关闭，头部段读
            // 到 EOF 须中止（不得当作头部结束静默接受）。
            var partialHeaders = Encoding.ASCII.GetBytes(
                "GET /partial-headers HTTP/1.1\r\n"
                + "Host: 127.0.0.1\r\n");
            await abortedC.GetStream().WriteAsync(partialHeaders, 0, partialHeaders.Length);
            abortedC.Close();
            abortedB.Close();
            abortedA.Close();
            var abortedCount = 0;
            var eofCount = 0;
            // 每条连接的中止形态（异常链：类型全名+HResult+内层
            // SocketErrorCode）逐条记录，eofCount 失败时整表
            // 打印，定位是慢 CI 令牌取消（时机耦合）还是裸
            // IOException 重置（10054）。
            var abortForms = new List<string>();
            while (true)
            {
                var (drained, accepted, abort) = await server.TryNextAsync(TimeSpan.FromMilliseconds(500));
                if (!accepted) break;
                abortForms.Add(DescribeAbort(abort));
                Check(drained is null, "多连接排空：三条连接均已被客户端中止（请求行 EOF / 请求体 EOF / 头部段 EOF），故 Request 必为 null");
                Check(IsClientAbort(abort?.GetType()), $"多连接排空中止形态须为客户端 EOF 或令牌取消，实际 {DescribeAbort(abort)}");
                if (abort is not null && typeof(EndOfStreamException).IsAssignableFrom(abort.GetType())) eofCount++;
                Check(++abortedCount <= 10, "多连接排空连接数有界");
            }
            Check(abortedCount == 3, "三条被中止连接后仍排空至 accept 超时");
            Check(eofCount == 3, $"三条连接均以客户端 EOF 形态中止（主动断开，不依赖令牌取消），实际形态：{string.Join("；", abortForms)}");
            Check(!server.Pending, "多连接排空后无残留连接");
        }
    }

    private static async Task WebSocketRedirect(LoopbackServer first, LoopbackServer second, int status)
    {
        using var timeout = new CancellationTokenSource(Limit);
        var pending = Connect(first, timeout.Token);
        using var request = await first.NextAsync();
        Check(request.Protocol == "oas." + Token && request.Authorization is null, "WS 首跳只用 token 子协议");
        request.Redirect(status, second.Ws);
        await ExpectRejected(pending, $"HTTP {status}");
        Check(!second.Pending, $"WS {status} 不向第二端口转发 token 子协议");
    }

    private static async Task Probe(LoopbackServer first, LoopbackServer second, int status)
    {
        var pending = (Task<bool?>)typeof(OasBackendLauncher).GetMethod("PingAsync", StaticPrivate)!.Invoke(null, null)!;
        using var request = await first.NextAsync();
        Check(request.Line.StartsWith("GET /test ") && request.Authorization is null, "公开探活不发送 Bearer");
        if (status == 200) request.Json("{}");
        else request.Redirect(status, second.Http);
        Check(await pending.WaitAsync(Limit) == (status == 200) && !second.Pending,
            $"探活 {status} 不跟随重定向，不误判为需要拉起后端");
    }

    private static async Task NormalRequests(LoopbackServer server)
    {
        var configTask = OasApi.GetConfigListAsync();
        using var config = await server.NextAsync();
        config.Json("[\"oas1\"]");
        Check((await configTask.WaitAsync(Limit)).SequenceEqual(["oas1"]) && config.Authorization == "Bearer " + Token,
            "正常 REST 请求与 Bearer 不受影响");

        using var streamTimeout = new CancellationTokenSource(Limit);
        using var streaming = (HttpClient)typeof(OasApi).GetMethod("CreateStreamingClient", StaticPrivate)!
            .Invoke(null, [null])!;
        var streamTask = streaming.GetAsync("/logs/oas1/stream", HttpCompletionOption.ResponseHeadersRead, streamTimeout.Token);
        using var stream = await server.NextAsync();
        stream.Json("event: ready\n\n");
        using var response = await streamTask;
        Check(response.IsSuccessStatusCode && stream.Authorization == "Bearer " + Token, "正常 SSE 首跳携带 Bearer");

        using var socketTimeout = new CancellationTokenSource(Limit);
        var pending = Connect(server, socketTimeout.Token);
        using var request = await server.NextAsync();
        request.Upgrade("oas." + Token);
        using var socket = await pending;
        Check(socket.State == WebSocketState.Open && socket.SubProtocol == "oas." + Token, "正常 WS 101 确认子协议");

        foreach (var protocol in new[] { null, "other", "oas." + Token.ToUpperInvariant() })
        {
            using var rejectionTimeout = new CancellationTokenSource(Limit);
            var missing = Connect(server, rejectionTimeout.Token);
            using var unconfirmed = await server.NextAsync();
            unconfirmed.Upgrade(protocol);
            await ExpectRejected(missing, "子协议");
        }

        using var cancelTimeout = new CancellationTokenSource(Limit);
        var blocked = Connect(server, cancelTimeout.Token);
        using var waiting = await server.NextAsync();
        cancelTimeout.Cancel();
        try { using var unexpected = await blocked.WaitAsync(Limit); }
        catch (OperationCanceledException) { Check(true, "WS 握手等待时可取消"); return; }
        throw new InvalidOperationException("WS 未响应取消");
    }

    private static async Task SwitchBackend(LoopbackServer first, LoopbackServer second)
    {
        var page = new SettingsPage();
        try
        {
            var pair = OasAuthApi.PairAsync("12345678");
            using var previous = await first.NextAsync();
            Check(previous.Line.StartsWith("GET /auth/status ") && previous.Authorization == "Bearer " + Token,
                "重新配对前先验证现有凭据");
            previous.Unauthorized();
            using var pairing = await first.NextAsync();
            Check(pairing.Line.StartsWith("POST /auth/pair ") && pairing.Authorization is null, "重新配对不发送已有 Bearer");
            Control<Wpf.Ui.Controls.TextBox>(page, "BackendBox").Text = second.Http.AbsoluteUri;
            Call(page, "SaveBackend_Click", page, new RoutedEventArgs());
            Check(!Control<Button>(page, "RotateTokenButton").IsEnabled &&
                Control<TextBlock>(page, "PairStatusText").Text.StartsWith("未配对"), "设置页换端口刷新未配对状态");
            pairing.Json(JsonSerializer.Serialize(new { token = "updated-a", client_id = "first-client" }));
            await pair.WaitAsync(Limit);
            Check(Stored(first) == "updated-a" && Stored(second) == "", "切换期间的配对结果只存入请求来源");

            var rest = OasApi.GetConfigListAsync();
            using var actual = await second.NextAsync();
            actual.Json("[]");
            await rest.WaitAsync(Limit);
            Check(actual.Authorization is null, "切换端口不发送原后端 Bearer");
            using var timeout = new CancellationTokenSource(Limit);
            var ws = Connect(second, timeout.Token);
            using var handshake = await second.NextAsync();
            handshake.Upgrade(null);
            using var connected = await ws;
            Check(handshake.Protocol is null && connected.SubProtocol is null, "切换端口不发送原后端 WS 子协议");

            SaveToken(second, "token-b");
            Select(first);
            var rotate = OasAuthApi.RotateAsync();
            using var rotation = await first.NextAsync();
            Select(second);
            rotation.Json(JsonSerializer.Serialize(new { success = true, client_id = "first-client" }));
            var rotated = await rotate.WaitAsync(Limit);
            using var body = JsonDocument.Parse(rotation.Body);
            Check(rotation.Line.StartsWith("POST /auth/rotate/commit ") &&
                body.RootElement.GetProperty("next_hash").GetString() == Convert.ToHexString(
                    SHA256.HashData(Encoding.ASCII.GetBytes(rotated.Token))).ToLowerInvariant(), "轮换仅提交候选摘要");
            Check(rotation.Authorization == "Bearer updated-a" && Stored(first) == rotated.Token && Stored(second) == "token-b",
                "轮换跨越地址切换时不覆盖另一后端凭据");
            Select(first);
            var revoke = OasAuthApi.RevokeAsync();
            using var revocation = await first.NextAsync();
            Select(second);
            revocation.Json("{\"success\":true}");
            await revoke.WaitAsync(Limit);
            Check(revocation.Authorization == "Bearer " + rotated.Token && Stored(first) == "" && Stored(second) == "token-b",
                "撤销跨越地址切换时不清除另一后端凭据");
        }
        finally
        {
            UnloadPage(page);
        }
    }

    private static async Task ExpectRejected(Task<WebSocket> pending, string reason)
    {
        try { using var unexpected = await pending.WaitAsync(Limit); }
        catch (InvalidDataException ex) when (ex.Message.Contains(reason))
        {
            Check(!ex.ToString().Contains(Token, StringComparison.OrdinalIgnoreCase), $"WS 明确拒绝且错误不带凭据：{reason}");
            return;
        }
        throw new InvalidOperationException($"WS 未拒绝：{reason}");
    }

    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        internal Uri Http { get; }
        internal Uri Ws { get; }
        // 第二端口不 accept；即使客户端已断开，意外连接也会留在队列里。
        internal bool Pending => _listener.Pending();

        internal LoopbackServer()
        {
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Http = new Uri($"http://127.0.0.1:{port}/");
            Ws = new Uri($"ws://127.0.0.1:{port}/ws/test");
        }

        internal async Task<LoopbackRequest> NextAsync()
        {
            using var timeout = new CancellationTokenSource(Limit);
            var client = await _listener.AcceptTcpClientAsync(timeout.Token);
            try { return await LoopbackRequest.ReadAsync(client, timeout.Token); }
            catch { client.Dispose(); throw; }
        }

        // 有界 accept：返回 (Request, Accepted, Abort) 区分两种
        // 「无请求」并记录中止形态：Accepted=false 表示超时内
        // 无连接排队（排空终止条件，Abort=null）；
        // Accepted=true 且 Request=null 表示已 accept 但读取失败
        // ——只在「客户端取消后中止连接」两类异常下归入此形态：
        // OperationCanceledException（本方法超时令牌触发）与
        // 任何客户端 IO 中断的 IOException（含
        // EndOfStreamException——连接被中止/未发请求即断开；
        // 裸 IOException 如连接重置形态亦被 filter 归入排空，
        // 但不进 IsClientAbort 白名单，见下），连接已 Dispose，排空须
        // 继续（把两种 null 混同会在第一条被中止连接处提前
        // 终止排空循环，队列中后续连接漏排、残留连接污染后续
        // 用例）。被吞异常本体经 Abort 返回（不拆类型/HResult
        // 两值：连接重置被 IOException 包装时套接字错误码在内层
        // SocketException 里，DescribeAbort 沿内层链取），排空
        // 调用方断言中止形态为客户端 EOF（EndOfStreamException）或
        // 令牌取消（OperationCanceledException）：服务端自身
        // IO 故障以其他 IOException 类型出现时断言失败暴露，
        // 不被宽 filter 静默掩盖——覆盖声明由断言守住，不靠
        // 注释承诺。filter 取宽范围（任何 IOException）的理由：
        // 排空只发生在用例收尾清理阶段，目的是取走 accept
        // 队列中的残留连接；收窄 filter 可能漏排未知形态的
        // 残留连接，故 filter 宽、形态由调用方断言收口。
        // ReadAsync 异常类型（回源核实）：请求行 EOF、头部段
        // 中途 EOF 与请求体短读抛 EndOfStreamException
        // （IOException 子类）；取消抛
        // OperationCanceledException；协议错误均非
        // IOException——头部无冒号抛 ArgumentOutOfRangeException、
        // Content-Length 解析失败抛 FormatException/
        // OverflowException、长度越界抛 InvalidDataException
        // （非 IOException 子类）——走 catch-all 继续抛出，不被
        // 排空判定吞掉。裸 IOException（如连接重置以
        // IOException 形态出现）不声称为客户端中止：filter 为
        // 排空完整性仍吞之，但 IsClientAbort 白名单不含裸
        // IOException，断言失败暴露实际类型与 HResult；CI 若
        // 出现 10054 类重置形态，凭失败输出的内层 SocketErrorCode
        // 决定是否扩白名单，不预先放行。accept 与读取共用同一超时令牌：已接入
        // 但始终无数据的连接，读取会在令牌触发时以
        // OperationCanceledException 中止并归入
        // (null, true)——排空场景的两种中止形态（客户端 IO
        // 中断 / 令牌触发的读取消中止）都走此路径。
        internal async Task<(LoopbackRequest? Request, bool Accepted, Exception? Abort)> TryNextAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(cts.Token); }
            catch (OperationCanceledException) { return (null, false, null); }
            try { return (await LoopbackRequest.ReadAsync(client, cts.Token), true, null); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                client.Dispose();
                return (null, true, ex);
            }
            catch { client.Dispose(); throw; }
        }

        public void Dispose() => _listener.Stop();
    }

    private sealed class LoopbackRequest(TcpClient client, string line, Dictionary<string, string> headers, string body)
        : IDisposable
    {
        internal string Line => line;
        internal string? Authorization => headers.GetValueOrDefault("Authorization");
        internal string? Protocol => headers.GetValueOrDefault("Sec-WebSocket-Protocol");
        internal string Body => body;

        internal static async Task<LoopbackRequest> ReadAsync(TcpClient client, CancellationToken ct)
        {
            client.SendTimeout = (int)Limit.TotalMilliseconds;
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII, leaveOpen: true);
            var line = await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException();
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                // 头部段中途 EOF（ReadLineAsync 返回 null）是中止
                // 形态，须抛 EndOfStreamException；只有空行才是
                // 头部结束。把 null 当循环结束会把半截头部静默
                // 接受为有效请求（Content-Length 缺省 0）。
                var header = await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException();
                if (header.Length == 0) break;
                var separator = header.IndexOf(':');
                headers[header[..separator]] = header[(separator + 1)..].Trim();
            }
            var length = int.Parse(headers.GetValueOrDefault("Content-Length", "0"));
            if (length is < 0 or > 1024 * 1024) throw new InvalidDataException("测试请求体超过上限");
            var body = new char[length];
            if (length > 0 && await reader.ReadBlockAsync(body, ct) != length) throw new EndOfStreamException();
            return new LoopbackRequest(client, line, headers, new string(body));
        }

        internal void Unauthorized() => Reply("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        internal void Redirect(int status, Uri location) => Reply(
            $"HTTP/1.1 {status} Redirect\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        internal void Json(string text) => Reply("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" +
            $"Content-Length: {Encoding.UTF8.GetByteCount(text)}\r\nConnection: close\r\n\r\n{text}");

        internal void Upgrade(string? protocol)
        {
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(
                headers["Sec-WebSocket-Key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            var selected = protocol is null ? "" : $"Sec-WebSocket-Protocol: {protocol}\r\n";
            Reply("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n{selected}\r\n");
        }

        private void Reply(string text) => client.GetStream().Write(Encoding.UTF8.GetBytes(text));
        public void Dispose() => client.Dispose();
    }
}

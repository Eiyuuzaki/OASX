using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace OASX.Services;

/// <summary>
/// SSE 日志流客户端（GET /logs/{script}/stream）。
///
/// 对应 Flutter 的 sse_client.dart。事件格式：
///   event: ready / heartbeat / lines / closed
///   data:  {json}
/// lines 事件携带 text/event-stream 的日志增量（每行一条 log 记录）。
/// 事件携带连接代次：订阅方以 Start 返回值过滤旧连接迟到事件
/// （IsCurrent 门控与 Invoke 之间仍有竞态窗口，代次须订阅方复验）。
/// </summary>
public sealed class OasLogStream : IAsyncDisposable
{
    internal const int MaxLineBytes = 64 * 1024;
    internal const int MaxEventBytes = 1024 * 1024;

    private readonly object _lifecycleGate = new();
    private CancellationTokenSource? _cts;
    private long _generation;
    // onStarted/测试 seam 回调执行期间置 1，重入 Start/Stop 时硬拦截。
    // 读写全部在 _lifecycleGate 临界区内完成（入口检查亦入锁），
    // 不混用 Volatile 读与锁内普通写。
    private int _inStartCallback;
    // 运行期归属线程：Start 成功启动时记录调用线程。运行中从
    // 其他线程 Start 为契约违约，抛 InvalidOperationException
    // 使违约可观察；回调窗口期 Stop 因重入抛（不分线程，见
    // Stop）；跨线程 DisposeAsync 等待窗口关闭后正常停止（见
    // DisposeAsync）。流停止后清除，下次 Start 重新记录（异步
    // 清理路径的 Stop 不受限）。
    private int _ownerThreadId;
    // 回调窗口完成事件：DisposeAsync 以事件等待替代忙等。事件与流
    // 实例同生命周期（Dispose 后仍可能 Start），不 Dispose；未访问
    // WaitHandle 时不分配内核句柄。
    private readonly ManualResetEventSlim _callbackDone = new(true);
    /// <summary>测试 seam：onStarted 成功后、Task.Run 前同步调用，传入本次代次，
    /// 供回归测试确定性证明代次字段就绪时序；生产路径恒为 null。
    /// 仅测试赋值，用完须置 null 防串扰；测试须以 try/finally 置 null。
    /// 此为实例字段，实例释放即失效，但同实例多段测试间须置空防串扰。</summary>
    internal Action<long>? BeforeBackgroundStartForTest;

    /// <summary>测试 seam：DisposeAsync 进入回调窗口等待（Wait 调用
    /// 前）时 Set，供回归测试确定性证明「已进入等待」而非轮询
    /// Task.Status（解包代理任务未必经历 Running 状态，轮询会
    /// 偶发超时或假阳性）；生产路径恒为 null。仅测试赋值，用完
    /// 须置 null 防串扰；测试须以 try/finally 置 null。</summary>
    internal ManualResetEventSlim? DisposeWaitEnteredForTest;

    /// <summary>收到一批日志行（增量）。参数：连接代次、日志行。</summary>
    public event Action<long, string[]>? LinesReceived;

    /// <summary>连接状态变化（用于 UI 指示）。参数：连接代次、状态文本。</summary>
    public event Action<long, string>? StatusChanged;

    public bool IsRunning { get; private set; }

    /// <summary>启动流订阅；内部自动重连（指数退避上限 5s）。
    /// 代次在锁内确定后、后台任务启动前，于调用方线程同步调用
    /// onStarted：订阅方在回调中就绪代次字段，任何事件派发前
    /// 字段已设置，不丢首批事件。返回本次连接代次，订阅方据此
    /// 过滤旧连接迟到事件。
    /// 线程模型契约：生产调用点（LogPage）在 UI 线程串行调用
    /// Start/Stop；类语义上窗口外跨线程 Stop 合法、DisposeAsync
    /// 跨线程等待窗口关闭，唯运行中跨线程 Start 为违约（见下）。
    /// onStarted 在 Start 调用方线程同步执行，回调只应做代次
    /// 字段单调写入（订阅方以 Interlocked.CompareExchange 实现，
    /// 如 LogPage.WriteStreamConnectionId），不得投递或等待 UI
    /// 线程、不得阻塞——DisposeAsync 的事件等待不构成死锁环的
    /// 前提即在于此。onStarted/测试 seam 回调执行期间重入
    /// Start/Stop 会被标志硬拦截，抛出 InvalidOperationException
    /// 并触发本次 Start 回滚；回调窗口外的并发调用不在契约内，
    /// _lifecycleGate 仅保证 cts/代次状态一致，回调标志与完成
    /// 事件的转换在同一临界区内完成。契约违约由代码强制：运行
    /// 中跨线程 Start 抛 InvalidOperationException；回调窗口期
    /// Stop 因重入抛 InvalidOperationException（不分线程，窗口
    /// 内任何 Stop 均为重入，见 Stop）；跨线程 DisposeAsync
    /// 等待窗口关闭后正常停止（见 DisposeAsync）。归属线程绑定
    /// 为运行期严格语义，仅约束 Start：流运行中在另一线程再次
    /// Start（含 await 后续行换线程）会抛，调用点须保证 Start
    /// 在归属线程串行调用；Stop 窗口外跨线程合法，停止后归属
    /// 清除，异步清理路径的 Stop 不受限。onStarted 抛出异常时
    /// Start 回滚并重新抛出，流保持未运行。</summary>
    public long Start(string script, Action<long>? onStarted = null)
    {
        lock (_lifecycleGate)
        {
            if (_inStartCallback != 0) throw new InvalidOperationException("onStarted 回调内不得重入 Start/Stop");
            if (IsRunning && _ownerThreadId != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("OasLogStream 运行中不得跨线程 Start（须在归属线程串行调用）");
        }
        Stop();
        CancellationTokenSource cts;
        long generation;
        lock (_lifecycleGate)
        {
            cts = new CancellationTokenSource();
            _cts = cts;
            generation = ++_generation;
            IsRunning = true;
            _ownerThreadId = Environment.CurrentManagedThreadId;
        }
        // 锁外同步回调：后台任务尚未启动，无事件可派发；
        // 回调只应就绪订阅方字段。回调窗口的开启（Reset+置位）
        // 在同一临界区内完成：Reset 必先于置 1，DisposeAsync 的
        // Wait 返回必在 finally 的 Set 之后，不会读到「标志已置
        // 位但事件仍为完成态」的中间状态。入口检查同在临界区内，
        // 状态一致性由临界区保证。回调期间
        // _inStartCallback 置 1，重入 Start/Stop 被硬拦截抛
        // InvalidOperationException，传播至此触发回滚（Start
        // 自身首行 Stop 发生在置位前，不受影响）。seam 同样在
        // 后台任务启动前同步执行；任一回调抛出异常均回滚，
        // 避免留下 IsRunning=true 但没有后台任务的僵尸流。
        lock (_lifecycleGate)
        {
            _callbackDone.Reset();
            _inStartCallback = 1;
        }
        try
        {
            onStarted?.Invoke(generation);
            BeforeBackgroundStartForTest?.Invoke(generation);
        }
        catch
        {
            // 回滚只做状态复位与 cts 取消/释放，不调用 Stop：回调标志
            // 仍置 1，Stop 会被重入守卫拦截；标志在 finally 复位。
            lock (_lifecycleGate)
            {
                if (_generation == generation)
                {
                    _cts = null;
                    IsRunning = false;
                    _ownerThreadId = 0;
                }
            }
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
            throw;
        }
        finally
        {
            // 窗口关闭与开启同临界区：清 0 与 Set 在同一临界区内
            // 完成，DisposeAsync 的 Wait 不会在标志仍置位时提前返回。
            lock (_lifecycleGate)
            {
                _inStartCallback = 0;
                _callbackDone.Set();
            }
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
        return generation;
    }

    /// <summary>停止流订阅并取消后台任务。onStarted 回调窗口期
    /// 内调用（任何线程）因重入抛 InvalidOperationException——
    /// 窗口内 Stop 一律按重入处理，不区分归属线程；窗口外跨
    /// 线程 Stop 正常执行（状态转换在临界区内完成）。停止后
    /// 清除归属线程记录。</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_lifecycleGate)
        {
            if (_inStartCallback != 0) throw new InvalidOperationException("onStarted 回调内不得重入 Start/Stop");
            ++_generation;
            cts = _cts;
            _cts = null;
            IsRunning = false;
            _ownerThreadId = 0;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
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
                    ReportStatus(generation, ct, "连接中…");
                    using var http = OasApi.CreateStreamingClient();
                    using var req = new HttpRequestMessage(HttpMethod.Get,
                        $"/logs/{Uri.EscapeDataString(script)}/stream");
                    req.Headers.Accept.ParseAdd("text/event-stream");
                    using var res = await http.SendAsync(req,
                        HttpCompletionOption.ResponseHeadersRead, ct);
                    res.EnsureSuccessStatusCode();

                    await using var stream = await res.Content.ReadAsStreamAsync(ct);
                    using var reader = new BoundedSseLineReader(stream);
                    ReportStatus(generation, ct, "已连接");

                    backoff = TimeSpan.FromMilliseconds(500);
                    var eventName = "";
                    var eventBytes = 0;
                    var dataLines = new List<string>();
                    while (IsCurrent(generation, ct) &&
                        await reader.ReadLineAsync(ct) is { } line)
                    {
                        if (line.Length == 0)
                        {
                            Dispatch(eventName, dataLines, generation, ct);
                            eventName = "";
                            eventBytes = 0;
                            dataLines.Clear();
                            continue;
                        }
                        eventBytes += Encoding.UTF8.GetByteCount(line) + 1;
                        if (eventBytes > MaxEventBytes)
                        throw new InvalidDataException("SSE 事件超过允许上限");
                        if (line.StartsWith("event:", StringComparison.Ordinal))
                        {
                            eventName = line["event:".Length..].Trim();
                        }
                        else if (line.StartsWith("data:", StringComparison.Ordinal))
                        {
                            dataLines.Add(line["data:".Length..].TrimStart());
                        }
                    }
                    // EOF 时丢弃未以空行终止的未完成事件。
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ReportStatus(generation, ct, $"断开：{ex.Message}");
                }

                if (!IsCurrent(generation, ct)) break;
                ReportStatus(generation, ct, "重连中…");
                try
                {
                    await Task.Delay(backoff, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                backoff = TimeSpan.FromMilliseconds(
                    Math.Min(backoff.TotalMilliseconds * 2, 5000));
            }
        }
        finally
        {
            lock (_lifecycleGate)
            {
                if (_generation == generation) IsRunning = false;
            }
        }
    }

    private bool IsCurrent(long generation, CancellationToken ct) =>
        Volatile.Read(ref _generation) == generation && !ct.IsCancellationRequested;

    private void ReportStatus(long generation, CancellationToken ct, string status)
    {
        if (IsCurrent(generation, ct)) StatusChanged?.Invoke(generation, status);
    }

    private void Dispatch(string eventName, List<string> dataLines,
        long generation, CancellationToken ct)
    {
        if (!IsCurrent(generation, ct) || dataLines.Count == 0) return;
        var data = string.Join("\n", dataLines);
        switch (eventName)
        {
            case "append":
            case "lines":
                try
                {
                    var lines = ExtractLines(data);
                    if (lines.Length > 0 && IsCurrent(generation, ct))
                        LinesReceived?.Invoke(generation, lines);
                }
                catch (JsonException)
                {
                    // 单条坏行丢弃，不影响流
                }
                break;
            case "ready":
            case "rotate":
                ReportStatus(generation, ct, "已连接");
                break;
            case "closed":
                ReportStatus(generation, ct, "脚本已停止");
                break;
            case "error":
                try
                {
                    using var doc = JsonDocument.Parse(data);
                    var msg = doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                        ? m.GetString() : "日志流错误";
                    ReportStatus(generation, ct, $"错误：{msg}");
                }
                catch (JsonException)
                {
                    ReportStatus(generation, ct, "日志流错误");
                }
                break;
            case "heartbeat":
            default:
                break;
        }
    }

    internal static string[] ExtractLines(string jsonData)
    {
        using var doc = JsonDocument.Parse(jsonData);
        if (!doc.RootElement.TryGetProperty("lines", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            string? text = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Object when item.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
                    => t.GetString(),
                _ => null,
            };
            if (!string.IsNullOrEmpty(text)) result.Add(text);
        }
        return [.. result];
    }

    /// <summary>释放流：回调窗口期等待窗口关闭（上限 1s）后
    /// 正常停止，跨线程调用同样等待、不因归属线程抛错；等待
    /// 超时后 Stop 抛错暴露病理回调。窗口外等价于 Stop。
    /// 调用侧注意：本方法同步等待，UI 线程 await 调用时回调
    /// 窗口期会阻塞 UI 最长 1s；UI 调用侧应优先 Stop（窗口外
    /// 等价且不等待），或在后台线程调用 DisposeAsync。生产
    /// LogPage 仅用 Stop、无 DisposeAsync 调用点。</summary>
    public ValueTask DisposeAsync()
    {
        // 回调窗口期 Dispose 不得被重入守卫抛错打断：以事件等待窗口
        // 结束（上限 1s）后正常停止，替代 Thread.Yield 忙等。
        // 冻结评估：onStarted 在 Start 调用方线程同步执行且契约
        // 只做代次字段单调写入（订阅方以 Interlocked.CompareExchange
        // 实现，如 LogPage.WriteStreamConnectionId）、不投递/等待
        // UI 线程，故 UI 线程 Wait(1000) 不构成死锁环——回调完成
        // 不依赖 UI 线程放行；串行契约下同线程的回调与 Dispose
        // 不可能并发（回调在 Start 内同步跑完才返回）。同步等待
        // 风险前提：回调不通过同步上下文回投调用线程（契约禁止
        // 回调投递/等待 UI 线程）；若订阅方回调违反契约阻塞等待
        // 调用线程，1s 超时后 Stop 抛错暴露。等待必在回调返回后
        // 解除，超时只发生在回调异常阻塞路径。窗口开闭与标志
        // 转换在同一临界区（见 Start），Wait 返回时标志必已复位。
        // 1s 上限依据：契约回调只做代次字段单调写、不阻塞，正常
        // 微秒级返回，1s 为异常阻塞回调的暴露上限——超时后 Stop
        // 抛错使病理回调可观察，而非让 Dispose 无限挂起。
        // 跨线程 Dispose 在回调窗口期同样走此等待：等待解除后
        // Stop 在临界区内完成，不依赖归属线程放行。
        DisposeWaitEnteredForTest?.Set();
        _callbackDone.Wait(1000);
        Stop();
        return ValueTask.CompletedTask;
    }
}

internal sealed class BoundedSseLineReader : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly Stream _stream;
    private readonly int _maxLineBytes;
    private readonly byte[] _buffer = new byte[8192];
    private readonly MemoryStream _line = new();
    private int _start;
    private int _end;
    private bool _eof;

    internal BoundedSseLineReader(Stream stream, int maxLineBytes = OasLogStream.MaxLineBytes)
    {
        if (maxLineBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));
        _stream = stream;
        _maxLineBytes = maxLineBytes;
    }

    internal async Task<string?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        _line.SetLength(0);
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            if (newline >= 0)
            {
                var count = newline - _start;
                if (_line.Length + count > _maxLineBytes) throw LimitExceeded();
                _line.Write(_buffer, _start, count);
                _start = newline + 1;
                return DecodeLine();
            }

            var buffered = _end - _start;
            if (_line.Length + buffered > _maxLineBytes) throw LimitExceeded();
            _line.Write(_buffer, _start, buffered);
            _start = _end = 0;
            if (_eof) return _line.Length == 0 ? null : DecodeLine();

            _end = await _stream.ReadAsync(_buffer.AsMemory(0, _buffer.Length), cancellationToken);
            if (_end == 0) _eof = true;
        }
    }

    private string DecodeLine()
    {
        var length = (int)_line.Length;
        if (length > 0 && _line.GetBuffer()[length - 1] == (byte)'\r') --length;
        return StrictUtf8.GetString(_line.GetBuffer(), 0, length);
    }

    private InvalidDataException LimitExceeded() =>
        new($"SSE 单行超过允许上限（{_maxLineBytes / 1024} KB）");

    public void Dispose() => _line.Dispose();
}

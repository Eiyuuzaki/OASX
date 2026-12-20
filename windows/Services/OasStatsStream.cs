using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using OASX.Services;

namespace OASX.Services;

/// <summary>当日统计更新载荷：totals 为全量，changed_tasks 为变化任务的
/// 全量数据，removed_tasks 为消失的任务名（后端 log_stats._build_update_payload）。</summary>
public sealed class StatsUpdate
{
    public string ScriptName { get; init; } = "";
    public double TotalRuntimeSeconds { get; init; }
    public int TotalTaskRunCount { get; init; }
    public int TotalBattleCount { get; init; }
    public Dictionary<string, OasStatsApi.TaskStat> ChangedTasks { get; init; } = [];
    public List<string> RemovedTasks { get; init; } = [];
}

/// <summary>
/// 当日统计 SSE 流（/stats/{script}/stream?date=today）。
/// 事件：snapshot（全天数据）/ update（增量）/ heartbeat。
/// 与 OasLogStream 同款纪律：Task.Run 启动（不占 UI 线程同步上下文）、
/// 只用 await ReadLineAsync（EndOfStream 会同步阻塞挂死 UI）、
/// 断线指数退避重连 ≤5s、generation 防过期回调、有界行/事件读取。
/// </summary>
public sealed class OasStatsStream : IAsyncDisposable
{
    internal const int MaxEventBytes = 1024 * 1024;

    public event Action<OasStatsApi.StatsDay>? SnapshotReceived;
    public event Action<StatsUpdate>? UpdateReceived;
    public event Action<string>? StatusChanged;

    public bool IsRunning { get; private set; }

    private readonly object _lifecycleGate = new();
    private CancellationTokenSource? _cts;
    private long _generation;
    private string _script = "";
    private string _date = "";

    public void Start(string script, string date)
    {
        Stop();
        CancellationTokenSource cts;
        long generation;
        lock (_lifecycleGate)
        {
            _script = script;
            _date = date;
            cts = new CancellationTokenSource();
            _cts = cts;
            generation = ++_generation;
            IsRunning = true;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(script, date, cts.Token, generation);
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
        lock (_lifecycleGate)
        {
            ++_generation;
            cts = _cts;
            _cts = null;
            IsRunning = false;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task RunAsync(string script, string date, CancellationToken ct, long generation)
    {
        var backoff = TimeSpan.FromMilliseconds(500);
        try
        {
            while (IsCurrent(generation, ct))
            {
                try
                {
                    ReportStatus(generation, ct, "实时连接中…");
                    using var http = OasApi.CreateStreamingClient();
                    using var req = new HttpRequestMessage(HttpMethod.Get,
                        $"/stats/{Uri.EscapeDataString(script)}/stream?date={Uri.EscapeDataString(date)}");
                    req.Headers.Accept.ParseAdd("text/event-stream");
                    using var res = await http.SendAsync(req,
                        HttpCompletionOption.ResponseHeadersRead, ct);
                    res.EnsureSuccessStatusCode();

                    await using var stream = await res.Content.ReadAsStreamAsync(ct);
                    using var reader = new BoundedSseLineReader(stream);
                    ReportStatus(generation, ct, "实时已连接");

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
                    if (dataLines.Count > 0) Dispatch(eventName, dataLines, generation, ct);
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
        ReportStatus(generation, ct, "实时已停止");
    }

    private bool IsCurrent(long generation, CancellationToken ct) =>
        Volatile.Read(ref _generation) == generation && !ct.IsCancellationRequested;

    private void ReportStatus(long generation, CancellationToken ct, string status)
    {
        if (IsCurrent(generation, ct)) StatusChanged?.Invoke(status);
    }

    private void Dispatch(string eventName, List<string> dataLines,
        long generation, CancellationToken ct)
    {
        if (!IsCurrent(generation, ct) || dataLines.Count == 0) return;
        var data = string.Join("\n", dataLines);
        try
        {
            switch (eventName)
            {
                case "snapshot":
                {
                    var day = JsonSerializer.Deserialize<OasStatsApi.StatsDay>(
                        data, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true,
                            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                        });
                    if (day is not null && IsCurrent(generation, ct))
                        SnapshotReceived?.Invoke(day);
                    break;
                }
                case "update":
                {
                    var upd = JsonSerializer.Deserialize<StatsUpdate>(
                        data, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true,
                            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                        });
                    if (upd is not null && IsCurrent(generation, ct))
                        UpdateReceived?.Invoke(upd);
                    break;
                }
                case "heartbeat":
                default:
                    break;
            }
        }
        catch (JsonException)
        {
            // 坏帧丢弃，不影响流
        }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }
}

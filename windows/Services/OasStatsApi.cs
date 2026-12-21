using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>运行统计 API（/stats/*）。</summary>
public static class OasStatsApi
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public record DatesResponse(string ScriptName, List<string> Dates);

    public record TaskRun(string StartTime, string EndTime, double DurationSeconds);

    public record TaskStat(
        int RunCount, double TotalDurationSeconds,
        JsonElement? Battle, List<TaskRun> Runs);

    public record StatsDay(
        string ScriptName, double TotalRuntimeSeconds,
        int TotalTaskRunCount, int TotalBattleCount,
        Dictionary<string, TaskStat> Tasks);

    /// <summary>GET /stats/{script}/dates → 可用日期（倒序，最新在前）。</summary>
    public static async Task<List<string>> GetDatesAsync(string script)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var res = await OasApi.GetJsonAsync<DatesResponse>(
            OasApi.Http, $"/stats/{Uri.EscapeDataString(script)}/dates", JsonOptions, cts.Token);
        return res?.Dates ?? [];
    }

    /// <summary>GET /stats/{script}?date= → 某日运行统计。</summary>
    public static async Task<StatsDay?> GetDayAsync(string script, string date,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        return await OasApi.GetJsonAsync<StatsDay>(
            OasApi.Http,
            $"/stats/{Uri.EscapeDataString(script)}?date={Uri.EscapeDataString(date)}",
            JsonOptions, cts.Token);
    }

    // ==================== 按账号聚合（跨调度器合并） ====================
    // 统计按调度器存储（log/{日期}_{脚本}.txt 实时解析），账号的"今日"
    // 应该是它全部调度器之和。合并为纯函数便于直测。

    /// <summary>日志文件名截断键：后端 _resolve_log_script_name 取首个
    /// `_` 前缀（chess_e2e → chess）——同前缀的调度器共享同一日志文件，
    /// 聚合请求前必须去重，否则重复计数。</summary>
    public static string StatsKey(string script) =>
        script.Split('_', 2)[0];

    /// <summary>把多天的统计合并为一份（totals 相加；tasks 同名合并；
    /// runs 合并按开始时间排序）。</summary>
    public static StatsDay? MergeDays(IEnumerable<StatsDay?> days)
    {
        var valid = days.Where(d => d is not null).Cast<StatsDay>().ToList();
        if (valid.Count == 0) return null;

        var tasks = new Dictionary<string, TaskStat>();
        foreach (var day in valid)
        {
            foreach (var (name, stat) in day.Tasks)
            {
                if (!tasks.TryGetValue(name, out var acc))
                {
                    tasks[name] = stat;
                    continue;
                }
                tasks[name] = MergeTaskStat(acc, stat);
            }
        }

        return new StatsDay(
            ScriptName: string.Join("+", valid.Select(d => d.ScriptName).Distinct()),
            TotalRuntimeSeconds: valid.Sum(d => d.TotalRuntimeSeconds),
            TotalTaskRunCount: valid.Sum(d => d.TotalTaskRunCount),
            TotalBattleCount: valid.Sum(d => d.TotalBattleCount),
            Tasks: tasks);
    }

    /// <summary>同名任务合并：计数/时长相加；battle 平均时长按次数加权重算。</summary>
    private static TaskStat MergeTaskStat(TaskStat a, TaskStat b)
    {
        return new TaskStat(
            RunCount: a.RunCount + b.RunCount,
            TotalDurationSeconds: a.TotalDurationSeconds + b.TotalDurationSeconds,
            Battle: MergeBattle(a.Battle, b.Battle),
            Runs: a.Runs.Concat(b.Runs)
                .OrderBy(r => r.StartTime, StringComparer.Ordinal)
                .ToList());
    }

    /// <summary>合并 battle：count 相加；avg = Σ(count×avg) / Σcount。
    /// Battle 是 JsonElement?（{count, avg_duration_seconds}），缺失/null
    /// 视为该次无战斗数据，另一边有值时直接沿用（avg 仍成立）。</summary>
    private static JsonElement? MergeBattle(JsonElement? a, JsonElement? b)
    {
        if (a is null && b is null) return null;
        if (a is null) return b;
        if (b is null) return a;

        double? GetAvg(JsonElement e) =>
            e.ValueKind == JsonValueKind.Object &&
            e.TryGetProperty("avg_duration_seconds", out var avg) &&
            avg.ValueKind == JsonValueKind.Number
                ? avg.GetDouble() : null;
        int? GetCount(JsonElement e) =>
            e.ValueKind == JsonValueKind.Object &&
            e.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number
                ? c.GetInt32() : null;

        var (aCount, bCount) = (GetCount(a.Value) ?? 0, GetCount(b.Value) ?? 0);
        var (aAvg, bAvg) = (GetAvg(a.Value), GetAvg(b.Value));
        var totalCount = aCount + bCount;
        if (totalCount <= 0) return null;
        var weighted = (aCount * aAvg ?? 0) + (bCount * bAvg ?? 0);
        var avg = weighted / totalCount;

        var merged = new Dictionary<string, JsonElement>
        {
            ["count"] = JsonSerializer.SerializeToElement(totalCount),
            ["avg_duration_seconds"] = JsonSerializer.SerializeToElement(avg),
        };
        var json = JsonSerializer.Serialize(merged);
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}

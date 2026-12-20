using System.Text.Json;
using OASX.Services;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>统计按账号聚合：跨调度器合并函数（totals 相加、同名任务合并、
/// 截断去重键）。</summary>
internal static class MergeStatsTests
{
    internal static Task Run()
    {
        StatsKeyTruncation();
        MergeTotalsAndRuns();
        MergeBattleWeightedAvg();
        MergeEmptyAndSingle();
        return Task.CompletedTask;
    }

    private static void StatsKeyTruncation()
    {
        // 与后端 _resolve_log_script_name 同规则：首个 `_` 前缀
        Check(OasStatsApi.StatsKey("chess_e2e") == "chess", "截断键 chess_e2e → chess");
        Check(OasStatsApi.StatsKey("chess_x") == "chess", "截断键 chess_x → chess（同文件）");
        Check(OasStatsApi.StatsKey("御灵") == "御灵", "中文名无下划线不截断");
        Check(OasStatsApi.StatsKey("oas1") == "oas1", "oas1 不截断");
        // 同键去重后只剩一个代表请求
        var schedulers = new[] { "chess_e2e", "chess_x", "御灵", "oas1" };
        var distinct = schedulers.DistinctBy(OasStatsApi.StatsKey).ToList();
        Check(distinct.Count == 3 && distinct.Contains("御灵") && distinct.Contains("oas1"),
            "同截断键的调度器只保留一个代表");
    }

    private static OasStatsApi.TaskRun Run(string start, double seconds) =>
        new(StartTime: start, EndTime: "", DurationSeconds: seconds);

    private static OasStatsApi.TaskStat Stat(int runs, double seconds, string start) =>
        new(RunCount: runs, TotalDurationSeconds: seconds,
            Battle: null, Runs: [Run(start, seconds)]);

    private static void MergeTotalsAndRuns()
    {
        var dayA = new OasStatsApi.StatsDay(
            "oas1", TotalRuntimeSeconds: 9692.3, TotalTaskRunCount: 38, TotalBattleCount: 567,
            Tasks: new Dictionary<string, OasStatsApi.TaskStat>
            {
                ["结界利用"] = Stat(1, 112.4, "2026-12-13 08:00:00"),
                ["结界突破"] = new(RunCount: 18, TotalDurationSeconds: 2159.1, Battle: null,
                    Runs: [Run("2026-12-13 09:00:00", 120), Run("2026-12-13 11:00:00", 60)]),
            });
        var dayB = new OasStatsApi.StatsDay(
            "御灵", TotalRuntimeSeconds: 5418.9, TotalTaskRunCount: 8, TotalBattleCount: 337,
            Tasks: new Dictionary<string, OasStatsApi.TaskStat>
            {
                ["御灵秘境"] = Stat(8, 5418.9, "2026-12-13 20:10:00"),
                ["结界突破"] = Stat(2, 200.0, "2026-12-13 10:00:00"),
            });

        var merged = OasStatsApi.MergeDays([dayA, dayB])!;
        Check(merged.TotalTaskRunCount == 46 && Math.Abs(merged.TotalRuntimeSeconds - 15111.2) < 0.1,
            "今日次数与时长为两调度器之和");
        Check(merged.TotalBattleCount == 904, "战斗次数相加");
        Check(merged.ScriptName == "oas1+御灵", "合并来源标注");

        var kekkai = merged.Tasks["结界突破"];
        Check(kekkai.RunCount == 20 && kekkai.Runs.Count == 3 &&
            kekkai.Runs[0].StartTime == "2026-12-13 09:00:00" &&
            kekkai.Runs[2].StartTime == "2026-12-13 11:00:00",
            "同名任务跨调度器合并且 runs 按时间排序");
        Check(merged.Tasks.ContainsKey("御灵秘境") && merged.Tasks["御灵秘境"].RunCount == 8,
            "单调度器独有任务保留");
    }

    private static void MergeBattleWeightedAvg()
    {
        static JsonElement? Battle(int count, double avg) =>
            JsonSerializer.SerializeToElement(new { count, avg_duration_seconds = avg });

        var a = new OasStatsApi.TaskStat(RunCount: 18, TotalDurationSeconds: 1,
            Battle: Battle(74, 25.0), Runs: []);
        var b = new OasStatsApi.TaskStat(RunCount: 8, TotalDurationSeconds: 1,
            Battle: Battle(337, 50.0), Runs: []);
        var merged = OasStatsApi.MergeDays(
        [
            new OasStatsApi.StatsDay("oas1", 1, 18, 74, new Dictionary<string, OasStatsApi.TaskStat> { ["t"] = a }),
            new OasStatsApi.StatsDay("御灵", 1, 8, 337, new Dictionary<string, OasStatsApi.TaskStat> { ["t"] = b }),
        ]);
        var battle = merged!.Tasks["t"].Battle;
        var avg = battle is { } el && el.TryGetProperty("avg_duration_seconds", out var av)
            ? av.GetDouble() : -1;
        var count = battle is { } e2 && e2.TryGetProperty("count", out var c) ? c.GetInt32() : -1;
        // 加权：(74×25 + 337×50) / 411 = 18700/411 ≈ 45.50
        Check(count == 411 && Math.Abs(avg - (74 * 25.0 + 337 * 50.0) / 411) < 0.01,
            $"battle 平均时长按次数加权（count={count} avg={avg:0.00}）");

        // 单边有 battle：直接沿用（avg 仍成立）
        var oneSided = OasStatsApi.MergeDays(
        [
            new OasStatsApi.StatsDay("oas1", 1, 1, 0, new Dictionary<string, OasStatsApi.TaskStat>
            {
                ["t"] = new(RunCount: 1, TotalDurationSeconds: 1, Battle: null, Runs: []),
            }),
            new OasStatsApi.StatsDay("御灵", 1, 1, 5, new Dictionary<string, OasStatsApi.TaskStat>
            {
                ["t"] = new(RunCount: 1, TotalDurationSeconds: 1, Battle: Battle(5, 13.0), Runs: []),
            }),
        ]);
        Check(oneSided!.Tasks["t"].Battle is not null, "单边 battle 直接沿用");
    }

    private static void MergeEmptyAndSingle()
    {
        Check(OasStatsApi.MergeDays([null, null]) is null, "全部为空返回 null");
        Check(OasStatsApi.MergeDays([]) is null, "空序列返回 null");

        var single = new OasStatsApi.StatsDay("oas1", 100, 5, 10,
            new Dictionary<string, OasStatsApi.TaskStat> { ["t"] = Stat(5, 100, "2026-12-13 08:00:00") });
        var only = OasStatsApi.MergeDays([null, single])!;
        Check(only.TotalTaskRunCount == 5 && only.ScriptName == "oas1", "null 与单源混合取单源");
    }
}

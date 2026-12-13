using System.Net.Http.Json;
using System.Text.Json;

namespace OASX.Services;

/// <summary>活动/每日任务 API（数据由游戏客户端内存读取，完成状态自动判定）。</summary>
public static class OasActivityApi
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public record DailyTask(
        int Id, string Name, string Title, int Cur, int Max, int Score,
        bool Done, string ProgressText);

    public record MonsterTask(string Id, int Process, int Need, bool Fin, int? Type);

    public record CurrentActivity(string Id, string Name, string Begin, string End);

    public record LiveWindow(string Key, long End, string EndText);

    /// <summary>周常反推信号（客户端字段，用于在清单上显示依据）。</summary>
    public record WeeklySignals(
        int PvpScore, int PvpRank, int LastWeekPvpStage, int SeasonDailyWin,
        int CoopPlayTimes, int CoopJoinTimes, int CoopTotalWin,
        int DojoWin, int DojoLose, int DojoScore,
        Dictionary<string, int>? BattlepassLv, int JiejieCards);

    /// <summary>游戏内当前登录角色（活动数据的真实归属者）。</summary>
    public record LiveRole(
        string AvatarId, string ServerId, string Name, int Level,
        string ServerShowName, string RoleKey);

    public record ActivityBoard(
        bool Success, string ConfigName,
        List<DailyTask> Daily, int DailyDone, int DailyTotal,
        List<MonsterTask> Monster, int MonsterDone,
        List<string> Activity, bool ActivityAvailable,
        List<CurrentActivity> CurrentActivities,
        List<LiveWindow> LiveWindows, WeeklySignals? WeeklySignals,
        LiveRole? LiveRole,
        int ServerWeekDay, string ServerTimeText,
        string? Error, string? Hint);

    /// <summary>GET /activity/{config}?force= → 任务进度（后端 30s 缓存）。</summary>
    public static async Task<ActivityBoard?> GetBoardAsync(string config, bool force = false)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var url = $"/activity/{Uri.EscapeDataString(config)}" + (force ? "?force=true" : "");
        return await OasApi.GetJsonAsync<ActivityBoard>(OasApi.Http, url, JsonOptions, cts.Token);
    }
}
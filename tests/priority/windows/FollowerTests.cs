using OASX.Services;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>SchedulerFollower 状态机：多调度器下仪表盘跟随正在运行的那个。</summary>
internal static class FollowerTests
{
    internal static async Task Run()
    {
        var follower = new SchedulerFollower();
        try
        {
            RunningFollowAndSticky(follower);
            ConflictDoesNotOscillateOnDispatch();
            RebindBetweenOnStateSegmentsDoesNotRepushStaleConflicts();
            RebindReusingSocketsRestoresConflictNotification();
            await RebindResetsRunningKeepsSticky(follower);
            UnbindClearsAll(follower);
            OnStateSingleLockSourceGuard();
        }
        finally
        {
            follower.Dispose();
        }
    }

    /// <summary>RUNNING 跟随 + 记粘性；停止后粘性保持、显示空闲；另一调度器启动则切换。</summary>
    private static void RunningFollowAndSticky(SchedulerFollower follower)
    {
        follower.Rebind(["oas1", "御灵"], canonical: "oas1");
        Check(follower.ActiveConfig == "oas1", "无历史时回退 canonical");
        follower.Rebind(["oas1", "御灵"], canonical: "oas1");
        Check(follower.BoundSchedulers.Count == 2 && follower.ActiveConfig == "oas1",
            "相同绑定幂等（不重建）");

        // 御灵 RUNNING → active 切到御灵
        var changed = false;
        follower.EffectiveConfigChanged += () => changed = true;
        FeedState(follower, "御灵", "RUNNING");
        Check(follower.ActiveConfig == "御灵", "运行中的调度器被跟随");
        Check(follower.StickyConfig == "御灵", "运行目标记为粘性");
        Check(changed, "active 变化发出通知");

        // 御灵停止 → 全部空闲 → 粘性仍是御灵（显示空闲）
        FeedState(follower, "御灵", "IDLE");
        Check(follower.ActiveConfig == "御灵" && follower.StickyConfig == "御灵",
            "停止后粘性保持，空闲时仍显示粘性目标");

        // oas1 启动 → 切回 oas1 并更新粘性
        FeedState(follower, "oas1", "RUNNING");
        Check(follower.ActiveConfig == "oas1", "另一调度器启动则跟随它");
        Check(follower.StickyConfig == "oas1", "粘性随之更新");

        // 状态转发只来自 active，且携带来源 config
        string? forwardedConfig = null;
        string? forwarded = null;
        follower.StateReceived += (config, s) =>
        {
            forwardedConfig = config;
            forwarded = s;
        };
        FeedState(follower, "御灵", "RUNNING");
        Check(forwarded is null && forwardedConfig is null, "非 active 调度器的状态不转发");
        FeedState(follower, "oas1", "RUNNING");
        Check(forwarded == "RUNNING", "active 调度器的状态转发");
        Check(forwardedConfig == "oas1", "转发状态携带来源 config");
    }

    /// <summary>Rebind（账号变化）清运行态与粘性；不同列表会真重建。</summary>
    private static async Task RebindResetsRunningKeepsSticky(SchedulerFollower follower)
    {
        FeedState(follower, "oas1", "RUNNING");
        Check(follower.ActiveConfig == "oas1", "重建前 oas1 运行中");

        var sockets = follower.GetType()
            .GetField("_sockets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(follower) as Dictionary<string, OasScriptSocket>
            ?? throw new InvalidOperationException("follower 未绑定");
        var oldSockets = sockets.Values.ToList();
        Check(oldSockets.Count > 0 && oldSockets.All(s => s.IsRunning),
            "Rebind 前所有旧 socket 均已启动");

        follower.Rebind(["契灵", "英杰"], canonical: "契灵");
        Check(oldSockets.All(s => !s.IsRunning), "Rebind 同步停止全部旧 socket");
        // Rebind 整组替换 _sockets 字典，必须重新取字段（旧引用仍指向旧字典）
        var newSockets = (follower.GetType()
            .GetField("_sockets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(follower) as Dictionary<string, OasScriptSocket>)!.Values.ToList();
        Check(newSockets.All(s => oldSockets.All(old => !ReferenceEquals(old, s))),
            "Rebind 为新绑定重建 socket");
        await Until(() => follower.ActiveConfig == "契灵", "Rebind 后回退新 canonical");
        Check(follower.BoundSchedulers.SequenceEqual(["契灵", "英杰"]),
            "绑定列表更新为新账号的调度器");
    }

    /// <summary>Unbind 清空一切；Dispose 幂等。</summary>
    private static void UnbindClearsAll(SchedulerFollower follower)
    {
        follower.Unbind();
        Check(!follower.IsBound && follower.ActiveConfig == "" && follower.StickyConfig is null,
            "Unbind 清空绑定、粘性与 active");
        follower.Dispose();
        follower.Dispose();   // 幂等不抛
        Check(true, "Dispose 幂等");
    }

    /// <summary>Rebind 落在 OnState 两段锁之间：第一段捕获的过期冲突
    /// 不得在 Rebind 的清空通知之后再推给订阅方（S1 竞态回归）。</summary>
    private static void RebindBetweenOnStateSegmentsDoesNotRepushStaleConflicts()
    {
        var follower = new SchedulerFollower();
        var history = new List<string>();
        try
        {
            follower.Rebind(["oas1", "御灵"], canonical: "oas1");
            follower.ConflictChanged += c => history.Add(string.Join(",", c));
            FeedState(follower, "oas1", "running", "127.0.0.1:16384");
            FeedState(follower, "御灵", "running", "127.0.0.1:16384");
            Check(history.Count(x => x == "oas1,御灵") == 1, "初始冲突只通知一次");

            var field = typeof(SchedulerFollower).GetField(
                "OnStateBetweenSegmentsForTest",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Check(field is not null, "未找到 OnState 两段锁测试接缝");
            field!.SetValue(null, (Action)(() =>
            {
                field.SetValue(null, null);
                follower.Rebind(["契灵"], canonical: "契灵");
            }));

            // oas1 停止：第一段锁算出冲突解除（changed），接缝处
            // Rebind 清空并发清空通知；第二段锁复验 sender 已非
            // 当前 socket，不得再推任何冲突事件。
            FeedState(follower, "oas1", "stopped", "127.0.0.1:16384");
            Check(history.Count(x => x == "oas1,御灵") == 1, "过期冲突不得再次通知");
            Check(history.Count > 0 && history[^1] == "", "Rebind 应通知冲突已清空");
            var lastEmpty = history.LastIndexOf("");
            Check(!history.Skip(lastEmpty + 1).Contains("oas1,御灵"), "清空后不得回推旧冲突");
        }
        finally
        {
            typeof(SchedulerFollower).GetField(
                "OnStateBetweenSegmentsForTest",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                ?.SetValue(null, null);
            follower.Dispose();
        }
    }

    /// <summary>Rebind 同集合换序（orderOnly）复用 socket 时 stillCurrent
    /// 仍为真：冲突清空后恢复成相同内容，恢复通知不得被误抑制（S1）。</summary>
    private static void RebindReusingSocketsRestoresConflictNotification()
    {
        var follower = new SchedulerFollower();
        var history = new List<string>();
        var seam = typeof(SchedulerFollower).GetField(
            "OnStateBetweenSegmentsForTest",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Check(seam is not null, "未找到 OnState 两段锁测试接缝");
        try
        {
            follower.Rebind(["oas1", "御灵"], canonical: "oas1");
            follower.ConflictChanged += c => history.Add(string.Join(",", c));
            const string serial = "127.0.0.1:16384";
            FeedState(follower, "oas1", "running", serial);
            FeedState(follower, "御灵", "running", serial);
            Check(history.Count == 1 && history[0] == "oas1,御灵", "初始冲突只通知一次");

            var socketsField = typeof(SchedulerFollower).GetField(
                "_sockets",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Check(socketsField is not null, "未找到 _sockets 字段");
            var sockets = socketsField!.GetValue(follower) as Dictionary<string, OasScriptSocket>
                ?? throw new InvalidOperationException("follower 未绑定");
            var oas1Socket = sockets["oas1"];

            // 冲突清空并通知
            FeedState(follower, "御灵", "stopped", serial);
            Check(history.Count == 2 && history[^1] == "", "冲突清空发出通知");

            // 恢复 OnState 的两段锁间隙注入 orderOnly Rebind（同集合换序+
            // 换 canonical，socket 复用）：第二段锁 stillCurrent 为真，
            // 恢复成相同内容的冲突必须通知一次。
            seam!.SetValue(null, (Action)(() =>
            {
                seam.SetValue(null, null);
                follower.Rebind(["御灵", "oas1"], canonical: "御灵");
            }));
            FeedState(follower, "御灵", "running", serial);

            var reboundSockets = socketsField.GetValue(follower) as Dictionary<string, OasScriptSocket>
                ?? throw new InvalidOperationException("follower 未绑定");
            Check(ReferenceEquals(oas1Socket, reboundSockets["oas1"]),
                "orderOnly Rebind 复用 oas1 socket（stillCurrent 路径成立）");
            Check(history.Count(x => x == "oas1,御灵") == 2,
                "清空后恢复成相同内容的冲突仍通知一次（不被误抑制）");
            Check(follower.Conflicts.SequenceEqual(["oas1", "御灵"]),
                "恢复后冲突集合与通知一致");
        }
        finally
        {
            seam?.SetValue(null, null);
            follower.Dispose();
        }
    }

    /// <summary>驱动某 config 的状态回调（绕过真实 WS——FakeBackend 无端点）。
    /// 直接驱动真实 OasScriptSocket.Dispatch(json)，与生产路径一致。</summary>
    private static void FeedState(SchedulerFollower follower, string config, string state, string? serial = null)
    {
        var sockets = follower.GetType()
            .GetField("_sockets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(follower) as Dictionary<string, OasScriptSocket>
            ?? throw new InvalidOperationException("follower 未绑定");
        if (!sockets.TryGetValue(config, out var socket))
            throw new InvalidOperationException($"{config} 未绑定");
        var payload = serial is null
            ? System.Text.Json.JsonSerializer.Serialize(new { config, state })
            : System.Text.Json.JsonSerializer.Serialize(new { config, state, serial });
        Call(socket, "Dispatch", payload);
    }

    /// <summary>真实 Dispatch 路径下，同设备两个调度器运行应只触发一次冲突且不抖动、不重复转发状态。</summary>
    private static void ConflictDoesNotOscillateOnDispatch()
    {
        using var follower = new SchedulerFollower();
        follower.Rebind(["oas1", "御灵"], canonical: "oas1");
        var stateEvents = 0;
        var conflictHistory = new List<string>();
        follower.StateReceived += (_, _) => stateEvents++;
        follower.ConflictChanged += c => conflictHistory.Add(string.Join(",", c));

        FeedState(follower, "oas1", "running", "127.0.0.1:16384");
        Check(stateEvents == 1, "单条 WS 状态只转发一次 StateReceived（无重复订阅）");
        Check(follower.Conflicts.Count == 0, "单调度器运行无冲突");

        FeedState(follower, "御灵", "running", "127.0.0.1:16384");
        Check(follower.Conflicts.SequenceEqual(["oas1", "御灵"]), "同 serial 双运行检测到冲突");
        Check(conflictHistory.Count == 1 && conflictHistory[0] == "oas1,御灵",
            "冲突事件只触发一次，不会先清空再重燃抖动");

        // 再次收到心跳/状态更新时冲突保持稳定
        FeedState(follower, "oas1", "running", "127.0.0.1:16384");
        Check(follower.Conflicts.SequenceEqual(["oas1", "御灵"]) && conflictHistory.Count == 1,
            "重复状态推送不引起冲突抖动");
    }

    /// <summary>OnState 竞态守卫：sender 复验、冲突计算与赋值必须同一把锁内完成，
    /// 否则 Rebind 落在两段锁之间会把旧冲突写回（源级断言锁顺序）。</summary>
    private static void OnStateSingleLockSourceGuard()
    {
        var src = SourceFiles.Read("windows/Services/SchedulerFollower.cs");
        var onState = SourceFiles.Slice(src, "private void OnState(",
            "private IReadOnlyList<string> ComputeConflictsLocked");
        var senderGuard = onState.IndexOf("ReferenceEquals(current, sender)",
            StringComparison.Ordinal);
        var assignment = onState.IndexOf("_conflicts = conflicts;", StringComparison.Ordinal);
        var computeActive = onState.IndexOf("ComputeActive();", StringComparison.Ordinal);
        Check(senderGuard >= 0 && assignment > senderGuard,
            "OnState 先复验 sender 再写冲突状态");
        Check(assignment >= 0 && computeActive > assignment,
            "OnState 冲突赋值在 ComputeActive 之前（同一把锁内完成）");
        Check(onState.Split("lock (_gate)", StringSplitOptions.None).Length - 1 >= 2,
            "OnState 含主锁与 forward 复验锁");
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Net.Http;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>仪表盘跟随接入：启停目标 = 跟随对象（粘性目标/正在运行的调度器），
/// 而非账号 canonical；调度器卡亮出跟随对象。</summary>
internal static class DashboardFollowTests
{
    private static readonly List<string> StartStopPaths = [];
    private static readonly List<string> UnknownPaths = [];

    internal static async Task Run()
    {
        var ctx = GlobalAccountContext.Instance;
        // 账号乙的同一身份挂两个调度器：config-a（canonical）与"御灵"
        var entry = AccountTests.B with { Config = "config-a" };
        AccountTests.SetAccounts(ctx, [entry, AccountTests.B with { Config = "御灵" }]);
        ctx.SetCurrent(entry);
        Inject(new AcceptingBackend());

        DashboardPage page = new();
        // 挂到 Window 但不 Show（多测试串联时 Show 会卡 Dispatcher）；
        // 页面内部 Window.GetWindow(this) 需要挂载后才有值。
        var window = new Window { Content = page };
        // 手动触发 Loaded 走同一初始化链（订阅 + RefreshAllAsync + 绑定跟随器）。
        page.RaiseEvent(new System.Windows.RoutedEventArgs(UserControl.LoadedEvent));
        try
        {
            await Until(FollowerBound(page), "跟随器绑定该身份的调度器组");
            var follower = FollowerOf(page);
            Check(follower.BoundSchedulers.Contains("config-a"), "绑定列表包含 canonical");

            // 模拟"御灵"调度器 RUNNING：喂状态到对应 socket → active 切到御灵
            FeedState(follower, "御灵", "RUNNING");
            await Until(() => follower.ActiveConfig == "御灵", "运行中的御灵被跟随");
            // 状态经 Dispatcher.InvokeAsync 排队，断言前排空队列
            await System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() => { });
            var stateText = Control<TextBlock>(page, "SchedulerStateText").Text;
            Check(stateText.Contains("御灵"), $"调度器卡亮出跟随对象（实际：{stateText}）");

            // 停止后粘性保持御灵；启停目标 = 跟随对象（御灵）而非 canonical
            FeedState(follower, "御灵", "IDLE");
            await Until(() => Control<Button>(page, "StartBtn").IsEnabled, "空闲后启动按钮可用");
            Check(follower.ActiveConfig == "御灵", "停止后粘性仍是御灵");
            Check(CallTarget(page, entry) == "御灵", "启动目标 = 粘性调度器御灵");

            // canonical 运行 → 跟随切回 config-a，停止目标也是它
            FeedState(follower, "config-a", "RUNNING");
            await Until(() => follower.ActiveConfig == "config-a", "canonical 启动后被跟随");
            Check(CallTarget(page, entry) == "config-a", "停止目标 = 正在运行的调度器");

            // 真实端点路径验证（URL 编码后的中文调度器名）：
            // 先切回御灵（粘性语境），再验证实际发出的路径
            FeedState(follower, "config-a", "IDLE");
            FeedState(follower, "御灵", "RUNNING");
            await Until(() => follower.ActiveConfig == "御灵", "切回御灵");
            StartStopPaths.Clear();
            var target = CallTarget(page, entry);
            var (ok, _) = await OasApi.StartScriptAsync(target);
            await Until(() => StartStopPaths.Count > 0, "启动请求发出");
            Check(ok && Uri.UnescapeDataString(StartStopPaths[^1]).EndsWith("/御灵/start"),
                $"启动端点路径正确（实际：{StartStopPaths[^1]}）");
        }
        finally
        {
            var refreshField = typeof(DashboardPage)
                .GetField("_refresh", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            refreshField.SetValue(page, (int)refreshField.GetValue(page)! + 1);
            UnloadPage(page);
            window.Close();
        }
    }

    /// <summary>反射调 StartStopTarget（private static）。</summary>
    private static string CallTarget(DashboardPage page, AccountEntry entry)
    {
        var follower = FollowerOf(page);
        var method = typeof(DashboardPage).GetMethod("StartStopTarget",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        return (string)method.Invoke(null, [follower, entry])!;
    }

    private static SchedulerFollower FollowerOf(DashboardPage page) =>
        (SchedulerFollower)typeof(DashboardPage)
            .GetField("_follower", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(page)!;

    private static Func<bool> FollowerBound(DashboardPage page) => () => FollowerOf(page).BoundSchedulers.Count > 0;

    /// <summary>驱动跟随器内某 config 的状态回调（假后端无 WS 端点）。</summary>
    private static void FeedState(SchedulerFollower follower, string config, string state)
    {
        var sockets = follower.GetType()
            .GetField("_sockets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(follower) as Dictionary<string, OasScriptSocket>
            ?? throw new InvalidOperationException("follower 未绑定");
        if (!sockets.TryGetValue(config, out var socket))
            throw new InvalidOperationException($"{config} 未绑定（当前：{string.Join(",", sockets.Keys)}）");
        var payload = System.Text.Json.JsonSerializer.Serialize(new { config, state });
        Call(socket, "Dispatch", payload);
    }

    /// <summary>允许 POST 的假后端：FakeBackend 拒绝全部写端点（ResourceTests
    /// 靠它断言零写操作），启停测试需要放行 start/stop 并记录路径。
    /// roles 返回与 SetAccounts 一致的角色，避免加载覆盖后清空 Current。</summary>
    private sealed class AcceptingBackend : HttpMessageHandler
    {
        private static OasResourceApi.AggregatedRole Aggregated(string config)
        {
            var entry = AccountTests.B with { Config = config };
            var role = new OasResourceApi.RoleInfo(entry.RoleKey, entry.Name, entry.Level,
                "test", entry.ServerName, entry.ShortId, "0", "2026-12-11", entry.Dates);
            return new OasResourceApi.AggregatedRole(config, entry.RoleKey, role, entry.Dates,
                ["config-a", "御灵"], "2026-12-11");
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/start") || path.EndsWith("/stop"))
            {
                StartStopPaths.Add(path);
                return Task.FromResult(FakeBackend.Json(new { ok = true }));
            }
            if (path == "/config_list")
                return Task.FromResult(FakeBackend.Json(new[] { "config-a", "御灵" }));
            if (path == "/resource/accounts")
                return Task.FromResult(FakeBackend.Json(new[] { Aggregated("config-a"), Aggregated("御灵") }));
            if (path.EndsWith("/roles"))
            {
                // 聚合账号成功后不再调用此兼容端点。
                var config = Uri.UnescapeDataString(path.Split('/')[2]);
                var entry = config == "御灵"
                    ? AccountTests.B with { Config = "御灵" }
                    : AccountTests.B with { Config = "config-a" };
                return Task.FromResult(FakeBackend.Json(new OasResourceApi.RolesResponse(config,
                    [new OasResourceApi.RoleInfo(entry.RoleKey, entry.Name, entry.Level,
                        "test", entry.ServerName, entry.ShortId, "0", "2026-12-11", entry.Dates)])));
            }
            if (path.EndsWith("/state"))
                return Task.FromResult(FakeBackend.Json(new { state = "IDLE" }));
            // 页面附带刷新端点不是本测试断言对象，保留空响应并记录未知路径供排查。
            UnknownPaths.Add(path);
            return Task.FromResult(FakeBackend.Json(new { }));
        }
    }
}

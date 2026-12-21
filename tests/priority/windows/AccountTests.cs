using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

internal static class AccountTests
{
    internal static readonly AccountEntry A = new("config-z", "role-a", "测试甲", 60,
        "测试服", "1001", ["2026-12-11", "2026-12-10"]);
    internal static readonly AccountEntry B = new("config-a", "role-b", "测试乙", 55,
        "测试服", "1002", ["2026-12-11", "2026-12-10"]);

    internal static async Task Run()
    {
        await SingleFlight();
        await EmptyAndFailure();
        await Reconciliation();
        await AuthReset();
        await AuthFailures();
        await RealPageCallbacks();
    }

    private static async Task AuthReset()
    {
        var ctx = new GlobalAccountContext();
        SetAccounts(ctx, [A]);
        ctx.SetCurrent(A);
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new FakeBackend((r, _) => r.RequestUri!.AbsolutePath == "/config_list"
            ? Task.FromResult(FakeBackend.Json(new[] { A.Config })) : release.Task);
        Inject(old);
        var notifications = 0;
        var changes = new List<AccountEntry?>();
        ctx.AccountsLoaded += () => notifications++;
        ctx.CurrentChanged += changes.Add;
        var first = ctx.LoadAccountsAsync();
        // 聚合探测（501 回退）→ config_list → roles：等 roles 在途（第 3 个请求 = 聚合+config_list+roles）
        await Until(() => old.Requests >= 3, "旧角色请求在途");
        ctx.ResetForAuthChange();
        Check(!ctx.IsLoading && !ctx.HasLoaded && ctx.Accounts.Count == 0 && ctx.Current is null &&
            changes is [null] && OasSettings.Get("currentAccount", "missing") == "", "重置同步清空选择及持久键");
        Inject(new FakeBackend((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath == "/config_list"
            ? FakeBackend.Json(new[] { B.Config }) : Roles(B))));
        var second = ctx.LoadAccountsAsync();
        Check(!ReferenceEquals(first, second), "重置后不共享旧任务");
        await second;
        release.SetResult(Roles(A));
        await first;
        Check(ctx.Current?.Config == B.Config && ctx.Accounts.Single().Config == B.Config &&
            notifications == 1 && changes.Count == 2 && OasSettings.Get("currentAccount", "") == $"{B.Config}|{B.RoleKey}",
            "迟到的旧角色响应不覆盖新账号、不通知");
        Inject(new FakeBackend((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath == "/config_list"
            ? FakeBackend.Json(new[] { B.Config }) : FakeBackend.Error())));
        await ctx.LoadAccountsAsync();
        Check(ctx.Current?.Config == B.Config && ctx.Error is not null, "角色刷新失败保留已知账号");
        ctx.ResetForAuthChange();
        var stale = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fresh = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Inject(new FakeBackend((_, _) => stale.Task));
        var pending = ctx.LoadAccountsAsync();
        ctx.ResetForAuthChange();
        var next = new FakeBackend((_, _) => fresh.Task);
        Inject(next);
        var active = ctx.LoadAccountsAsync();
        stale.SetResult(FakeBackend.Json(new[] { A.Config }));
        await pending.WaitAsync(TimeSpan.FromSeconds(2));
        var activeSame = ReferenceEquals(active, ctx.LoadAccountsAsync());
        // 语义：新一轮只发了聚合账号请求、没有跨后端查角色（/roles）。
        // 残留页面的 30s 定时器可能打到 fresh 上（stats 等噪音），
        // 所以只断言"没有 roles 请求"，不锁总数。
        var nextPaths = next.Paths;
        Check(ctx.IsLoading && !ctx.HasLoaded && activeSame &&
            notifications == 2 && nextPaths.All(p => !p.Contains("/roles")),
            $"旧配置返回不跨后端查角色、不结束新一轮加载 " +
            $"(IsLoading={ctx.IsLoading} HasLoaded={ctx.HasLoaded} same={activeSame} " +
            $"notifications={notifications} nextPaths={string.Join(",", nextPaths)})");
        fresh.SetResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        await active;
        ctx.ResetForAuthChange();
    }

    private static async Task AuthFailures()
    {
        var ctx = GlobalAccountContext.Instance;
        foreach (var (status, label) in new[] { (HttpStatusCode.Unauthorized, "未配对"), (HttpStatusCode.Forbidden, "无权限") })
        {
            ctx.ResetForAuthChange();
            var backend = new FakeBackend((_, _) => Task.FromResult(new HttpResponseMessage(status)));
            backend.AggregatedOverride = _ => Task.FromResult(new HttpResponseMessage(status));
            Inject(backend);
            var page = new DashboardPage();
            try
            {
                await CallAsync(page, "RefreshAllAsync");
                Check(backend.Paths.SequenceEqual(["/resource/accounts"]) &&
                    ctx.Error?.Contains(label) == true && ctx.HasLoaded && !ctx.IsLoading,
                    $"{status} 聚合请求鉴权失败立即结束、不回退");
                await CallAsync(page, "RefreshEnvironmentAsync");
                Check(Control<TextBlock>(page, "OasServiceText").Text == label &&
                    Control<TextBlock>(page, "AccountDetailText").Text.Contains(label) &&
                    Control<TextBlock>(page, "ReminderText").Text.Contains(label) &&
                    !Control<Button>(page, "StartBtn").IsEnabled && !Control<Button>(page, "StopBtn").IsEnabled &&
                    backend.Writes == 0, $"首页和刷新显示{label}，禁用启停");
            }
            finally
            {
                UnloadPage(page);
            }
        }
        ctx.ResetForAuthChange();
        var store = typeof(OasApi).Assembly.GetType("OASX.Services.OasAuthStore")!;
        var uri = new Uri(OasSettings.BackendAddress);
        try
        {
            var clientId = store.GetMethod("GetClientId", StaticPrivate)!.Invoke(null, [uri]);
            store.GetMethod("SavePair", StaticPrivate)!.Invoke(null, [uri, Guid.NewGuid().ToString("N"), clientId]);
            var backend = new FakeBackend((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath == "/config_list"
                ? FakeBackend.Json(new[] { A.Config }) : new HttpResponseMessage(HttpStatusCode.Unauthorized)));
            backend.AggregatedOverride = _ =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            Inject(backend);
            var page = new DashboardPage();
            try
            {
                await CallAsync(page, "RefreshAllAsync");
                Check(Control<TextBlock>(page, "OasServiceText").Text == "凭据失效" &&
                    ctx.Error?.Contains("重新配对") == true &&
                    backend.Paths.SequenceEqual(["/resource/accounts"]),
                    "聚合请求 401 且已有凭据时提示重新配对，不回退 roles");
            }
            finally
            {
                UnloadPage(page);
            }
        }
        finally
        {
            store.GetMethod("ClearToken", StaticPrivate)!.Invoke(null, [uri]);
            ctx.ResetForAuthChange();
        }
    }

    private static async Task SingleFlight()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/config_list")
            {
                await release.Task;
                return FakeBackend.Json(new[] { A.Config });
            }
            return Roles(A);
        });
        Inject(backend);
        var ctx = new GlobalAccountContext();
        Task? reentered = null;
        var notifications = 0;
        ctx.AccountsLoaded += () =>
        {
            notifications++;
            Check(!ctx.IsLoading && ctx.HasLoaded, "通知前加载状态已提交");
            reentered = ctx.LoadAccountsAsync();
        };
        var first = ctx.LoadAccountsAsync();
        var concurrent = Enumerable.Range(0, 12).Select(_ => ctx.LoadAccountsAsync()).ToArray();
        Check(concurrent.All(t => ReferenceEquals(t, first)), "并发调用共享单轮任务");
        release.SetResult();
        await first;
        // 每轮由聚合 501、config_list、roles 三个请求组成。
        Check(ReferenceEquals(reentered, first) && notifications == 1 &&
            backend.CountPath("/resource/accounts") == 1 && backend.Requests == 3,
            "完成事件重入不启动下一轮加载");
        await ctx.LoadAccountsAsync();
        Check(notifications == 2 && backend.CountPath("/resource/accounts") == 2 &&
            backend.Requests == 6, "显式刷新仍发起新一轮加载");
    }

    private static async Task EmptyAndFailure()
    {
        foreach (var failure in new[] { false, true })
        {
            var backend = new FakeBackend((_, _) => Task.FromResult(
                failure ? FakeBackend.Error() : FakeBackend.Json(Array.Empty<string>())));
            Inject(backend);
            var ctx = new GlobalAccountContext();
            var notifications = 0;
            Task? reentered = null;
            ctx.AccountsLoaded += () =>
            {
                notifications++;
                reentered = ctx.LoadAccountsAsync();
            };
            var first = ctx.LoadAccountsAsync();
            await first;
            // 4 = 聚合 501×1 + config_list 重试×3（LoadConfigsWithRetry 三次有界重试）。
            Check(ctx.HasLoaded && !ctx.IsLoading && ctx.Accounts.Count == 0 &&
                notifications == 1 && ReferenceEquals(first, reentered) &&
                backend.CountPath("/resource/accounts") == 1 &&
                backend.CountPath("/config_list") == 3 && backend.Requests == 4,
                $"{(failure ? "失败" : "空成功")}聚合探测 1 次 + 既有三次有界重试");
            Check((ctx.Error is not null) == failure, "空成功与网络失败状态可区分");
            await Task.Delay(60);
            Check(notifications == 1 && backend.CountPath("/resource/accounts") == 1 &&
                backend.CountPath("/config_list") == 3 && backend.Requests == 4,
                "空账号不会由完成事件形成循环");
            await ctx.LoadAccountsAsync();
            Check(notifications == 2 && backend.CountPath("/resource/accounts") == 2 &&
                backend.CountPath("/config_list") == 6 && backend.Requests == 8,
                "手动重试只增加一轮");
        }
    }

    private static async Task Reconciliation()
    {
        var older = A with { Config = "config-old", Dates = ["2026-12-09"] };
        var backend = new FakeBackend((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/config_list"
                ? FakeBackend.Json(new[] { B.Config, older.Config, A.Config })
                : request.RequestUri.AbsolutePath.Contains(older.Config) ? Roles(older)
                : request.RequestUri.AbsolutePath.Contains(B.Config) ? Roles(B) : Roles(A)));
        Inject(backend);
        var ctx = new GlobalAccountContext();
        ctx.SetCurrent(older);
        await ctx.LoadAccountsAsync();
        var options = ctx.BuildOptions();
        Check(ctx.Current?.Config == A.Config && options.Count == 2,
            "去重代表项变化时保留角色身份并采用最新数据");
        Check(options.Select(o => o.Label).SequenceEqual(options.Select(o => o.Label)
            .OrderBy(x => x, StringComparer.Ordinal)), "选项按实际展示顺序排序");
        ctx.SetCurrent(ctx.Find(B.Config, B.RoleKey));
        await ctx.LoadAccountsAsync();
        Check(ctx.Current?.Config == B.Config && ctx.Current.RoleKey == B.RoleKey,
            "重新排序与刷新不改变已有账号二元键");
    }

    private static async Task RealPageCallbacks()
    {
        var ctx = GlobalAccountContext.Instance;
        SetAccounts(ctx, []);
        ctx.SetCurrent(null);
        var backend = new FakeBackend((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/config_list"
                ? FakeBackend.Json(new[] { "empty" })
                : request.RequestUri.AbsolutePath.EndsWith("/roles")
                    ? FakeBackend.Json(new OasResourceApi.RolesResponse("empty", []))
                    : FakeBackend.Error()));
        Inject(backend);
        var pages = new FrameworkElement[] { new DashboardPage(), new ActivityPage(), new HuijuanPage() };
        var names = new[] { "OnAccountsReady", "OnAccountsLoaded", "OnAccountsLoaded" };
        var callbacks = pages.Select((page, i) => (Action)Delegate.CreateDelegate(typeof(Action), page,
            page.GetType().GetMethod(names[i], Private)!)).ToArray();
        var notifications = 0;
        Action countNotifications = () => notifications++;
        foreach (var callback in callbacks) ctx.AccountsLoaded += callback;
        ctx.AccountsLoaded += countNotifications;
        try
        {
            await ctx.LoadAccountsAsync();
            await Until(() => backend.Paths.Contains("/config_list") &&
                backend.Paths.Any(p => p.EndsWith("/roles")), "实际页面完成回调");
            await Task.Delay(80);
            // 一轮加载 = 1 次聚合探测 + 1 次完成通知；页面回调重入不产生第二轮。
            Check(notifications == 1 && backend.CountPath("/resource/accounts") == 1 && ctx.HasLoaded,
                "Dashboard、Activity、Huijuan 真实回调重入未产生第二轮账号加载");
            Check(backend.Writes == 0, "其他页面回调未触发采集写操作");
        }
        finally
        {
            foreach (var callback in callbacks) ctx.AccountsLoaded -= callback;
            ctx.AccountsLoaded -= countNotifications;
            foreach (var page in pages) UnloadPage(page);
        }
    }

    internal static void SetAccounts(GlobalAccountContext ctx, List<AccountEntry> entries)
    {
        Field(typeof(GlobalAccountContext), "_accounts").SetValue(ctx, entries);
        Field(typeof(GlobalAccountContext), "<HasLoaded>k__BackingField").SetValue(ctx, true);
    }

    private static HttpResponseMessage Roles(AccountEntry entry) => FakeBackend.Json(
        new OasResourceApi.RolesResponse(entry.Config,
        [new(entry.RoleKey, entry.Name, entry.Level, "test", entry.ServerName, entry.ShortId,
            "0", "2026-12-11", entry.Dates)]));
}

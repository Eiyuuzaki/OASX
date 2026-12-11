using System.Net.Http;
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
        await RealPageCallbacks();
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
        Check(ReferenceEquals(reentered, first) && notifications == 1 && backend.Requests == 2,
            "完成事件重入不启动下一轮加载");
        await ctx.LoadAccountsAsync();
        Check(notifications == 2 && backend.Requests == 4, "显式刷新仍发起新一轮加载");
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
            Check(ctx.HasLoaded && !ctx.IsLoading && ctx.Accounts.Count == 0 &&
                notifications == 1 && ReferenceEquals(first, reentered) && backend.Requests == 3,
                $"{(failure ? "失败" : "空成功")}只运行既有三次有界重试");
            Check((ctx.Error is not null) == failure, "空成功与网络失败状态可区分");
            await Task.Delay(60);
            Check(notifications == 1 && backend.Requests == 3, "空账号不会由完成事件形成循环");
            await ctx.LoadAccountsAsync();
            Check(notifications == 2 && backend.Requests == 6, "手动重试只增加一轮");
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
        var pages = new object[] { new DashboardPage(), new ActivityPage(), new HuijuanPage() };
        var names = new[] { "OnAccountsReady", "OnAccountsLoaded", "OnAccountsLoaded" };
        var callbacks = pages.Select((page, i) => (Action)Delegate.CreateDelegate(typeof(Action), page,
            page.GetType().GetMethod(names[i], Private)!)).ToArray();
        foreach (var callback in callbacks) ctx.AccountsLoaded += callback;
        try
        {
            await ctx.LoadAccountsAsync();
            await Until(() => backend.Paths.Contains("/config_list") &&
                backend.Paths.Any(p => p.EndsWith("/roles")), "实际页面完成回调");
            await Task.Delay(80);
            Check(backend.Paths.Count(p => p == "/config_list") == 2 && ctx.HasLoaded,
                "Dashboard、Activity、Huijuan 真实回调重入未产生第二轮账号加载");
            Check(backend.Writes == 0, "其他页面回调未触发采集写操作");
        }
        finally
        {
            foreach (var callback in callbacks) ctx.AccountsLoaded -= callback;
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

using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

internal static class ResourceTests
{
    private static ResourcePage _page = null!;
    private static Window _window = null!;
    private static readonly List<Pending> PendingRequests = [];
    private static readonly object PendingGate = new();
    private static FakeBackend _backend = null!;
    private static bool _holdStatus;
    private static ComboBox Accounts => Control<ComboBox>(_page, "AccountSelector");
    private static ComboBox Dates => Control<ComboBox>(_page, "DateSelector");
    private static ComboBox Modes => Control<ComboBox>(_page, "ViewSelector");
    private static ItemsControl Cards => Control<ItemsControl>(_page, "AssetCards");
    private static TextBlock Status => Control<TextBlock>(_page, "StatusText");
    private static bool ShareEnabled => Control<System.Windows.Controls.Button>(_page, "ShareButton").IsEnabled;

    internal static async Task Run()
    {
        await InitialLoadLifecycle();
        var ctx = GlobalAccountContext.Instance;
        AccountTests.SetAccounts(ctx, [AccountTests.B, AccountTests.A]);
        ctx.SetCurrent(AccountTests.A);
        _backend = new FakeBackend(Respond);
        Inject(_backend);
        _page = new ResourcePage();
        _window = new Window
        {
            Title = "OASX 隔离回归 · 仅假后端",
            Width = 1360,
            Height = 820,
            Content = _page,
            Background = (Brush)Application.Current.FindResource("OasSurfaceBrush"),
        };
        _window.Show();
        await Until(() => PendingCount() == 1, "页面首次请求");
        await RaceAccounts();
        await DelayedReadResults();
        await RaceDatesAndModes();
        await NullPinAndErrors();
        await LifecycleAndScreenshots();
        _window.Close();
        Check(_backend.Writes == 0, "资产测试全程没有调用采集写端点");
    }

    private static async Task InitialLoadLifecycle()
    {
        var ctx = GlobalAccountContext.Instance;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/config_list")
            {
                await release.Task;
                return FakeBackend.Json(new[] { "empty" });
            }
            return FakeBackend.Json(new OasResourceApi.RolesResponse("empty", []));
        });
        Inject(backend);
        var initial = ctx.LoadAccountsAsync();
        var page = new ResourcePage();
        var host = new Window { Width = 1000, Height = 600, Content = page };
        var baselineLoaded = InvocationCount(ctx, "AccountsLoaded");
        var baselineChanged = InvocationCount(ctx, "CurrentChanged");
        host.Show();
        await Until(() => (bool)Field(typeof(ResourcePage), "_pageActive").GetValue(page)!, "初始化进入页");
        Check(InvocationCount(ctx, "AccountsLoaded") == baselineLoaded + 1 &&
            InvocationCount(ctx, "CurrentChanged") == baselineChanged + 1,
            "资源页进入后确实订阅账号完成与当前账号事件");
        host.Content = null;
        await Until(() => !(bool)Field(typeof(ResourcePage), "_pageActive").GetValue(page)!, "初始化离页");
        Check(InvocationCount(ctx, "AccountsLoaded") == baselineLoaded &&
            InvocationCount(ctx, "CurrentChanged") == baselineChanged,
            "离页后账号完成与当前账号事件订阅数回到基线");
        release.SetResult();
        await initial;
        await Task.Delay(40);
        // 聚合端点被 FakeBackend 模拟为 501（旧后端）→ 回退：accounts +
        // config_list + roles = 3 个请求
        var combo = Control<ComboBox>(page, "AccountSelector");
        Check(combo.ItemsSource is null && backend.Requests == 3,
            $"初始化未完成就离页不会重新绑定或渲染 (ItemsSource={combo.ItemsSource?.GetType().Name ?? "null"} Requests={backend.Requests} Paths={string.Join(",", backend.Paths)})");
        var callbacks = (Delegate?)Field(typeof(GlobalAccountContext), "AccountsLoaded").GetValue(ctx);
        Check(callbacks is null || callbacks.GetInvocationList().All(d => !ReferenceEquals(d.Target, page)),
            "离页已解除全局账号完成事件订阅");
        host.Content = page;
        await Until(() => Control<System.Windows.Controls.Button>(page, "ReloadAccountsButton").Visibility ==
            Visibility.Visible, "空初始化后重新入页");
        await Task.Delay(40);
        Check(backend.Requests == 3, "已完成的空加载不会因重新入页自动再请求");
        Call(page, "ReloadAccounts_Click", page, new RoutedEventArgs());
        await Until(() => backend.Requests == 6, "空态手动重新加载");
        Check(backend.Requests == 6, "空态按钮只发起一轮显式重试");
        host.Close();
        await Task.Delay(40);
    }

    private static int InvocationCount(GlobalAccountContext ctx, string name)
    {
        var callbacks = (Delegate?)Field(typeof(GlobalAccountContext), name).GetValue(ctx);
        return callbacks?.GetInvocationList().Length ?? 0;
    }

    private static int PendingCount()
    {
        lock (PendingGate)
            return PendingRequests.Count;
    }

    private static Pending LastPending()
    {
        lock (PendingGate)
            return PendingRequests[^1];
    }

    private static Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/status") && !_holdStatus)
            return Task.FromResult(FakeBackend.Json(new OasResourceApi.CollectorStatus(
                path.Split('/')[2], false)));
        if (!path.StartsWith("/resource/")) throw new InvalidOperationException(path);
        var pending = new Pending(request.RequestUri, token);
        lock (PendingGate)
            PendingRequests.Add(pending);
        return pending.Completion.Task;
    }

    private static void Select(AccountEntry entry) => GlobalAccountContext.Instance.SetCurrent(entry);

    private static void VerifySnapshot(AccountEntry expected, string date, string count)
    {
        Check(Cards.Items.Cast<AssetCardVm>().Single().CountText == count && ShareEnabled,
            "当前卡片数量和分享可用状态正确");
        var rendered = Field(typeof(ResourcePage), "_rendered").GetValue(_page)!;
        var request = rendered.GetType().GetProperty("Request")!.GetValue(rendered)!;
        var account = (AccountEntry)request.GetType().GetProperty("Account")!.GetValue(request)!;
        var label = (string)rendered.GetType().GetProperty("DateLabel")!.GetValue(rendered)!;
        var cards = rendered.GetType().GetProperty("Cards")!.GetValue(rendered);
        Check(account.Config == expected.Config && account.RoleKey == expected.RoleKey && label == date &&
            ReferenceEquals(cards, Cards.ItemsSource), "卡片与分享快照的账号二元键和日期一起提交");
    }

    private static async Task RaceAccounts()
    {
        var slowA = LastPending();
        var options = (IEnumerable<GlobalAccountContext.AccountOption>)Accounts.ItemsSource;
        Check(Accounts.SelectedItem == options.Single(o => o.Entry.Config == AccountTests.A.Config),
            "资源页按实际选项匹配当前账号而非原始列表索引");
        Select(AccountTests.B);
        var fastB = LastPending();
        Check(!ShareEnabled && Cards.ItemsSource is null && slowA.Token.IsCancellationRequested,
            "切换账号立即清卡、禁分享并取消旧请求");
        fastB.Success(222);
        await Until(() => ShareEnabled, "快账号 B 渲染");
        slowA.Success(111);
        await Task.Delay(50);
        VerifySnapshot(AccountTests.B, "2026-12-11", "222");
        Select(AccountTests.A);
        var failedA = LastPending();
        Select(AccountTests.B);
        LastPending().Success(223);
        await Until(() => ShareEnabled, "第二轮 B 渲染");
        failedA.Completion.SetException(new HttpRequestException("旧账号错误"));
        await Task.Delay(40);
        Check(!Status.Text.Contains("旧账号错误"), "旧账号失败不覆盖新账号状态");
        VerifySnapshot(AccountTests.B, "2026-12-11", "223");
    }

    private static async Task DelayedReadResults()
    {
        _holdStatus = true;
        var statusTask = CallAsync(_page, "RefreshCollectStatusAsync");
        var oldStatus = LastPending();
        _holdStatus = false;
        Call(_page, "AssetCard_Click", new Border { Tag = "金币" },
            new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                0, System.Windows.Input.MouseButton.Left));
        var history = LastPending();
        Check(history.Uri.AbsolutePath.EndsWith("/history"), "历史读取使用已渲染快照的账号");
        Select(AccountTests.A);
        LastPending().Success(225);
        await Until(() => ShareEnabled, "采集状态竞态的新账号");
        oldStatus.Completion.SetResult(FakeBackend.Json(
            new OasResourceApi.CollectorStatus(AccountTests.B.Config, true)));
        await statusTask;
        history.Completion.SetException(new HttpRequestException("旧历史错误"));
        await Task.Delay(40);
        Check(Control<TextBlock>(_page, "CollectStatusText").Text == "○ 未采集" &&
            !Status.Text.Contains("旧历史错误"), "旧采集状态和历史错误不覆盖新账号");
        Select(AccountTests.B);
        LastPending().Success(226);
        await Until(() => ShareEnabled, "状态竞态后恢复 B");
    }

    private static async Task RaceDatesAndModes()
    {
        Dates.SelectedIndex = 1;
        var oldDate = LastPending();
        Dates.SelectedIndex = 0;
        LastPending().Success(330);
        await Until(() => ShareEnabled, "新日期渲染");
        oldDate.Success(331);
        await Task.Delay(40);
        VerifySnapshot(AccountTests.B, "2026-12-11", "330");
        Dates.SelectedIndex = 1;
        var oldDay = LastPending();
        Modes.SelectedIndex = 1;
        var oldLedger = LastPending();
        Modes.SelectedIndex = 2;
        var ledger30 = LastPending();
        Check(ledger30.Uri.Query.Contains("days=30") && !Dates.IsEnabled,
            "账本请求保留选定区间且禁止单日日期编辑");
        ledger30.Success(430);
        await Until(() => ShareEnabled, "30 天账本渲染");
        oldDay.Success(431);
        oldLedger.Success(432);
        await Task.Delay(40);
        VerifySnapshot(AccountTests.B, "2026-12-01~2026-12-11", "430");
        Check(Cards.Items.Cast<AssetCardVm>().Single().BaselineVisibility == Visibility.Visible,
            "账本卡片保留期初值");
    }

    private static async Task NullPinAndErrors()
    {
        var pin = new System.Windows.Controls.Button { Tag = "icon_jinbi" };
        var requestsBeforePin = PendingCount();
        Call(_page, "PinButton_Click", pin, new RoutedEventArgs());
        // 置顶只是展示排序：用 _rendered 缓存重跑聚合管线，不发新请求、不闪空白
        Check(PendingCount() == requestsBeforePin,
            "Pin 用缓存重排且不重新请求后端");
        Check(Cards.Items.Cast<AssetCardVm>().Single().IsPinned, "置顶状态立即进入卡片");
        Check(ShareEnabled, "缓存重排保持可分享");
        Select(AccountTests.A);
        var oldA = LastPending();
        GlobalAccountContext.Instance.SetCurrent(null);
        oldA.Success(501);
        await Task.Delay(40);
        Check(Cards.ItemsSource is null && !ShareEnabled && Accounts.SelectedItem is null,
            "切换 null 账号清屏且拒绝迟到响应");
        Select(AccountTests.B);
        LastPending().Completion.SetResult(FakeBackend.Error());
        await Until(() => Status.Text.StartsWith("加载失败"), "当前请求真实错误");
        Check(!ShareEnabled && Cards.ItemsSource is null, "当前请求失败显示错误并保持不可分享");
        var retry = CallAsync(_page, "ReloadCurrentViewAsync");
        LastPending().Completion.SetException(new TaskCanceledException("模拟传输超时"));
        await retry;
        Check(Status.Text.StartsWith("加载失败"), "非主动取消的超时不会静默吞掉");
        var mismatch = CallAsync(_page, "ReloadCurrentViewAsync");
        // 按角色模型下归属 = RoleKey（ConfigName 是数据来源不算归属），
        // 串号用错误 RoleKey 模拟
        LastPending().Success(502, roleOverride: "wrong-role");
        await mismatch;
        Check(Status.Text.Contains("不一致") && !ShareEnabled, "拒绝归属不匹配的资产响应");
    }

    private static async Task LifecycleAndScreenshots()
    {
        var oldTask = CallAsync(_page, "ReloadCurrentViewAsync");
        var oldRequest = LastPending();
        _window.Content = null;
        await Until(() => !(bool)Field(typeof(ResourcePage), "_pageActive").GetValue(_page)!, "离页解绑");
        Check(oldRequest.Token.IsCancellationRequested && !ShareEnabled, "离页使当前请求与快照失效");
        Select(AccountTests.A);
        var count = PendingCount();
        _window.Content = _page;
        await Until(() => PendingCount() == count + 1, "重新入页发起新请求");
        LastPending().Success(602);
        await Until(() => ShareEnabled, "重新入页渲染");
        oldRequest.Success(601);
        await oldTask;
        VerifySnapshot(AccountTests.A, "2026-12-01~2026-12-11", "602");
        var rendered = Field(typeof(ResourcePage), "_rendered").GetValue(_page)!;
        OasSettings.BackendAddress = "http://127.0.0.1:2";
        var request = rendered.GetType().GetProperty("Request")!.GetValue(rendered);
        Check(!(bool)Call(_page, "IsCurrent", request)!, "后端地址变化使既有分享快照失效");
        OasSettings.BackendAddress = "http://127.0.0.1:1";
        await Task.Delay(80);
        SaveVisual(_page, "resource-ledger.png");
        await SharePreview(rendered);
        Modes.SelectedIndex = 0;
        LastPending().Success(603);
        await Until(() => ShareEnabled, "单日截图准备");
        await Task.Delay(60);
        SaveVisual(_page, "resource-day.png");
        GlobalAccountContext.Instance.SetCurrent(null);
        AccountTests.SetAccounts(GlobalAccountContext.Instance, []);
        await CallAsync(_page, "SynchronizeAccountsAsync");
        await Task.Delay(60);
        SaveVisual(_page, "resource-empty.png");
        Check(Control<System.Windows.Controls.Button>(_page, "ReloadAccountsButton").Visibility ==
            Visibility.Visible, "空账号有明确可达的重新加载入口");
    }

    private static async Task SharePreview(object rendered)
    {
        var request = rendered.GetType().GetProperty("Request")!.GetValue(rendered)!;
        var entry = (AccountEntry)request.GetType().GetProperty("Account")!.GetValue(request)!;
        var cards = (IReadOnlyList<AssetCardVm>)rendered.GetType().GetProperty("Cards")!.GetValue(rendered)!;
        var date = (string)rendered.GetType().GetProperty("DateLabel")!.GetValue(rendered)!;
        var items = cards.Select(c => (c.Name, c.CountText, c.DeltaText.TrimStart('+'),
            c.DeltaText.StartsWith('+'))).ToList();
        var visual = (FrameworkElement)typeof(ShareImageRenderer).GetMethod("BuildVisual", StaticPrivate)!
            .Invoke(null, [entry.Name, $"Lv{entry.Level} · {entry.ServerName}", date, items])!;
        // 只复用正式渲染树，落盘固定到隔离目录，不调用会写入用户图片目录的 SavePng。
        SaveVisual(visual, "share-ledger.png", 1080);
        var previewDone = CapturePreview();
        SharePreviewDialog.Show(_window, Path.Combine(Output, "share-ledger.png"));
        await previewDone;
        Check(File.Exists(Path.Combine(Output, "share-preview.png")), "正式分享预览窗口已实际展示并截图");
    }

    private static async Task CapturePreview()
    {
        Window? preview = null;
        try
        {
            await Until(() => (preview = Application.Current.Windows.Cast<Window>()
                .FirstOrDefault(w => w.Title == "分享图已生成")) is not null, "等待正式预览窗口");
            await Task.Delay(80);
            SaveVisual((FrameworkElement)preview!.Content, "share-preview.png");
            preview.Close();
        }
        catch (TimeoutException)
        {
            // 模态窗不关闭会挂住测试进程；全局看门狗是最后兜底。
            foreach (Window window in Application.Current.Windows.Cast<Window>()
                .Where(w => w.Title == "分享图已生成").ToArray())
                {
                    window.Close();
                }
            throw;
        }
        finally
        {
            if (preview is not null && preview.IsVisible)
                preview.Close();
        }
    }

    private sealed class Pending(Uri uri, CancellationToken token)
    {
        internal Uri Uri = uri;
        internal CancellationToken Token = token;
        internal TaskCompletionSource<HttpResponseMessage> Completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Success(long count, string? configOverride = null, string? roleOverride = null)
        {
            // 按角色路径 /resource/role/{roleKey}：roleKey 取路径第 3 段；
            // 旧按 config 路径 /resource/{config}：第 2 段是 config。
            var segments = Uri.AbsolutePath.Split('/');
            var isRoleScoped = segments.Length > 2 && segments[2] == "role";
            var config = configOverride ?? (isRoleScoped ? "role-merged" : segments[2]);
            var role = roleOverride ?? (isRoleScoped
                ? Uri.UnescapeDataString(segments[3])
                : Uri.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2))
                    .ToDictionary(x => x[0], x => System.Uri.UnescapeDataString(x[1]))["role_key"]);
            var date = Uri.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2))
                .Where(x => x[0] == "date").Select(x => System.Uri.UnescapeDataString(x[1]))
                .FirstOrDefault() ?? "2026-12-11";
            Completion.SetResult(Uri.AbsolutePath.EndsWith("/ledger")
                ? FakeBackend.Json(new OasResourceApi.LedgerResponse(config, role,
                    "2026-12-01", "2026-12-11", "2026-11-30", 11,
                    [new("100", "金币", "icon_jinbi", count, 100, count - 100)]))
                : FakeBackend.Json(new OasResourceApi.ResourceDay(config, role, date, "",
                    [new("100", "金币", "icon_jinbi", count, 10)])));
        }
    }
}

using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OASX.Services;

namespace OASX.Views;

/// <summary>任务队列行。</summary>
public sealed class QueueVm
{
    public string Name { get; init; } = "";
    public string NextRunLabel { get; init; } = "";
}

/// <summary>最近执行记录行。</summary>
public sealed class RunRecordVm
{
    public string Label { get; init; } = "";
    public string DurationLabel { get; init; } = "";
}

/// <summary>
/// Dashboard（规范：OAS 自动化运行控制中心）。
/// 数据全部来自真实接口：全局账号上下文、/ws 调度器实时状态与队列、
/// /device/current 模拟器连接、/stats 今日统计。
/// 无 pause/resume 端点——不提供假按钮；失败计数无数据源——不展示。
/// </summary>
public partial class DashboardPage : UserControl
{
    /// <summary>调度器跟随器：该角色全部调度器各一条 WS，跟随正在运行的那个。</summary>
    private readonly SchedulerFollower _follower = new();

    private static string TodayKey => DateTime.Today.ToString("yyyy-MM-dd");
    private bool _schedulerRunning;
    private DeviceCurrent? _lastDevice;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private int _refresh;
    private bool _serviceOk;
    private string? _authMessage;

    /// <summary>设备冲突态：冲突期间启停按钮恒禁用，WS 消息不得重新启用。</summary>
    private bool _inConflict;

    /// <summary>启停操作处理中：处理期间 WS 消息不得重新启用按钮。</summary>
    private bool _opInFlight;

    /// <summary>最近一次 WS {"state":...} 的权威状态（schedule 消息复用），
    /// 只对产生它的调度器（_lastStateConfig）有效，切换来源即失效。</summary>
    private string? _lastState;
    private string? _lastStateConfig;

    public DashboardPage()
    {
        InitializeComponent();
        StartBtn.IsEnabled = StopBtn.IsEnabled = false;
        _follower.EffectiveConfigChanged += OnEffectiveConfigChanged;
        _follower.StateReceived += (config, state) => OnStateReceived(config, state);
        _follower.ConflictChanged += conflicts => Dispatcher.InvokeAsync(() => SetConflictState(conflicts));
        _follower.ScheduleReceived += (config, sched) => OnScheduleReceived(config, sched);
        // ⚠️ InvokeAsync 而非 Invoke：WS 重连失败会在线程池上同步回调 StatusChanged，
        // 而 Loaded/RaiseEvent 的同步初始化链可能尚未让出 UI 线程——
        // Invoke 会在这里与 awaiting continuation 互相等待（死锁实测踩过）。
        _follower.StatusChanged += (config, status) => Dispatcher.InvokeAsync(() =>
        {
            if (config == _follower.ActiveConfig && !_schedulerRunning)
                SchedulerStateText.Text = status;
        });
        Loaded += (_, _) =>
        {
            var ctx = GlobalAccountContext.Instance;
            ctx.CurrentChanged -= OnAccountSwitched;
            ctx.CurrentChanged += OnAccountSwitched;
            ctx.AccountsLoaded -= OnAccountsReady;
            ctx.AccountsLoaded += OnAccountsReady;
            _ = RefreshAllAsync();
            _timer.Start();
        };
        _timer.Tick += async (_, _) =>
        {
            try
            {
                if (_authMessage is not null)
                {
                    await GlobalAccountContext.Instance.LoadAccountsAsync();
                    return;
                }
                if (!await RefreshEnvironmentAsync()) return;
                _ = LoadFosterDashAsync();
                await LoadScrollBadgeAsync(GlobalAccountContext.Instance.Current);
            }
            catch
            {
                // 定时刷新失败等待下轮重试
            }
        };
    }

    // ==================== 生命周期 ====================

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        GlobalAccountContext.Instance.CurrentChanged -= OnAccountSwitched;
        GlobalAccountContext.Instance.AccountsLoaded -= OnAccountsReady;
        _timer.Stop();
        ++_refresh;
        DisconnectScheduler();
    }

    /// <summary>active 调度器变化（跟随切换 / 空闲粘性变化）→ 重载按 config 的数据。
    /// ⚠️ 跟随器在线程池线程上触发本事件（ComputeActive 的锁外通知），
    /// 必须 InvokeAsync 切回 UI 线程——直接读 IsLoaded 等 UI 属性会跨线程
    /// 崩溃（async void 的异常直冲 AppDomain，实测闪退）。</summary>
    private void OnEffectiveConfigChanged()
    {
        Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (!IsLoaded) return;

                // 切换来源后丢弃旧调度器的权威状态。
                _lastState = null;
                _lastStateConfig = null;
                SetScheduler(null, null);

                var entry = GlobalAccountContext.Instance.Current;
                if (entry is null) return;
                await RefreshTodayStatsAsync(StatsSchedulers(entry));
                SetDevice(await TryGetDeviceAsync());
            }
            catch
            {
                // 跟随切换期间网络异常不崩溃
            }
        });
    }

    private void DisconnectScheduler()
    {
        _follower.Unbind();
        _lastState = null;
        _lastStateConfig = null;
        _serviceOk = false;
        SetScheduler(null, null);
    }

    // ==================== 刷新主流程 ====================

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_authMessage is not null || GlobalAccountContext.Instance.Accounts.Count == 0)
                await GlobalAccountContext.Instance.LoadAccountsAsync();
            else await RefreshAllAsync();
        }
        catch
        {
            // 刷新失败由页面状态文案反馈
        }
    }

    /// <summary>账号切换 → 立即刷新本页（无需切 tab）。</summary>
    private async void OnAccountSwitched(AccountEntry? entry)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(() => OnAccountSwitched(entry));
            return;
        }
        try
        {
            await RefreshAllAsync();
        }
        catch
        {
            // 游戏未运行等情况静默
        }
    }

    /// <summary>账号列表首次加载完成 → 补刷新一次。</summary>
    private async void OnAccountsReady()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(OnAccountsReady);
            return;
        }
        try
        {
            await RefreshAllAsync();
        }
        catch
        {
            // 加载回调异常不崩溃
        }
    }

    // ==================== 结界寄养（自结界卡 + 寄养 双卡，圆环进度） ====================

    private async Task LoadFosterDashAsync()
    {
        var refresh = _refresh;
        try
        {
            var state = await OasNotifyApi.GetFosterAsync();
            if (refresh != _refresh) return;
            if (state is null || !state.Success)
            {
                // 如实显示后端给的原因（模拟器离线/游戏未开），不要笼统写"未寄养"
                var why = ShortReason(state?.Error);
                FillDashCard(FosterCardName, FosterCountdown, FosterEnd, FosterRemain,
                    FosterIcon, FosterRing, FosterPlaceholder, why, "", null, 0, null, false);
                FillDashCard(OwnCardName, OwnCountdown, OwnEnd, OwnRemain,
                    OwnIcon, OwnRing, OwnPlaceholder, why, "", null, 0, null, false);
                return;
            }

            // ---- 寄养 ----
            var foster = state.Foster;
            if (foster is null || foster.Active == false || foster.Remaining is null)
            {
                FillDashCard(FosterCardName, FosterCountdown, FosterEnd, FosterRemain,
                    FosterIcon, FosterRing, FosterPlaceholder, "当前未寄养", "", null, 0, null, false);
            }
            else
            {
                var remain = foster.Remaining ?? 0;
                var total = Math.Max(1, foster.Hours ?? 6) * 3600.0;
                var name = (foster.CardName ?? "").Replace("/", " · ");
                var matured = remain <= 0;
                var ts = TimeSpan.FromSeconds(remain);
                FillDashCard(FosterCardName, FosterCountdown, FosterEnd, FosterRemain,
                    FosterIcon, FosterRing, FosterPlaceholder,
                    name,
                    matured ? "去收取" : $"{ts.Hours}小时{ts.Minutes:00}分",
                    matured ? null : $"{foster.EndText} 收取",
                    Math.Clamp(1 - remain / total, 0, 1),
                    IconKeyOf(foster.CardName), !matured);
            }

            // ---- 自结界卡 ----
            var own = state.Own;
            if (own is null || own.Unknown == true)
            {
                FillDashCard(OwnCardName, OwnCountdown, OwnEnd, OwnRemain,
                    OwnIcon, OwnRing, OwnPlaceholder, "未读取", "", "打开一次结界页后显示", 0, null, false);
            }
            else if (own.Error is not null)
            {
                FillDashCard(OwnCardName, OwnCountdown, OwnEnd, OwnRemain,
                    OwnIcon, OwnRing, OwnPlaceholder, "读取失败", "", null, 0, null, false);
            }
            else if (own.Empty == true)
            {
                FillDashCard(OwnCardName, OwnCountdown, OwnEnd, OwnRemain,
                    OwnIcon, OwnRing, OwnPlaceholder, "空", "", "自己放卡后会显示倒计时", 0, null, false);
            }
            else
            {
                // 后端 own 只给 itemid，名字在顶层 card_names 映射里
                var itemId = own.ItemId ?? "";
                var rawName = state.CardNames?.GetValueOrDefault(itemId) ?? "";
                var nameO = (rawName.Length > 0 ? rawName : itemId).Replace("/", " · ");
                var maturedO = (own.Remaining ?? 0) <= 0;
                var tsO = TimeSpan.FromSeconds(own.Remaining ?? 0);
                FillDashCard(OwnCardName, OwnCountdown, OwnEnd, OwnRemain,
                    OwnIcon, OwnRing, OwnPlaceholder,
                    nameO,
                    maturedO ? "去收取" : $"{tsO.Hours}小时{tsO.Minutes:00}分",
                    maturedO ? null : $"{own.EndText} 收取",
                    Math.Clamp(1 - (own.Remaining ?? 0) / (Math.Max(1, own.Hours ?? 6) * 3600.0), 0, 1),
                    IconKeyOf(rawName), !maturedO);
            }
        }
        catch (Exception ex)
        {
            if (refresh != _refresh) return;
            // 模拟器离线/游戏未开：如实显示原因，占位加号 + 空轨道
            var reason = ex is TaskCanceledException or OperationCanceledException
                ? "读取超时（模拟器离线？）"
                : "需要游戏运行";
            FillDashCard(FosterCardName, FosterCountdown, FosterEnd, FosterRemain,
                FosterIcon, FosterRing, FosterPlaceholder, reason, "", null, 0, null, false);
            FillDashCard(OwnCardName, OwnCountdown, OwnEnd, OwnRemain,
                OwnIcon, OwnRing, OwnPlaceholder, reason, "", null, 0, null, false);
        }
    }

    /// <summary>把后端错误压成一行短原因（卡片空间有限）。</summary>
    private static string ShortReason(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "需要游戏运行";
        }
        var e = error.Trim();
        if (e.Contains("离线"))
        {
            return "模拟器离线";
        }
        if (e.Contains("超时"))
        {
            return "读取超时";
        }
        if (e.Length > 12)
        {
            e = e[..12] + "…";
        }
        return e;
    }

    /// <summary>填充双卡之一；fraction 驱动圆环，iconKey 为空时隐藏卡图。</summary>
    private void FillDashCard(System.Windows.Controls.TextBlock nameTb,
        System.Windows.Controls.TextBlock cdTb, System.Windows.Controls.TextBlock endTb,
        System.Windows.Controls.TextBlock remainTb, System.Windows.Controls.Image icon,
        System.Windows.Shapes.Ellipse ring, System.Windows.UIElement? placeholder,
        string name, string countdown, string? endText, double fraction,
        string? iconKey, bool running)
    {
        nameTb.Text = name;
        cdTb.Text = countdown;
        endTb.Text = endText ?? "";
        remainTb.Text = "";
        SetRing(ring, fraction);
        if (iconKey is not null && iconKey.Length > 0)
        {
            icon.Source = new System.Windows.Media.Imaging.BitmapImage(
                new Uri($"pack://application:,,,/Assets/Icons/{iconKey}.png"));
            icon.Visibility = Visibility.Visible;
            if (placeholder is not null) placeholder.Visibility = Visibility.Collapsed;
        }
        else
        {
            icon.Source = null;
            icon.Visibility = Visibility.Collapsed;
            // 空槽：圆环里显示加号占位——"来这里放卡"的视觉暗示
            if (placeholder is not null) placeholder.Visibility = Visibility.Visible;
        }
        cdTb.Foreground = new System.Windows.Media.SolidColorBrush(running
            ? System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB)
            : System.Windows.Media.Color.FromRgb(0x16, 0xA3, 0x4A));
    }

    /// <summary>卡名 → 内置图标 key（无对应图标返回 null）。</summary>
    private static string? IconKeyOf(string? cardName)
    {
        if (string.IsNullOrEmpty(cardName))
        {
            return null;
        }
        if (cardName.Contains("斗鱼"))
        {
            return "realm_douyu";
        }
        if (cardName.Contains("太鼓"))
        {
            return "realm_taiko";
        }
        if (cardName.Contains("太阴"))
        {
            return "realm_taiyin";
        }
        if (cardName.Contains("伞室内"))
        {
            return "realm_sanshinei";
        }
        return null;
    }

    /// <summary>圆环进度：fraction 0..1，从 12 点方向顺时针（Ellipse + DashArray）。</summary>
    private static void SetRing(System.Windows.Shapes.Ellipse ring, double fraction)
    {
        var t = ring.StrokeThickness;
        var c = 2 * Math.PI * (ring.Width - t) / 2;
        var dash = c / t;
        var f = Math.Clamp(fraction, 0, 1);
        // 满环时略超出以闭合圆周（Round 端帽下不露缺口）
        ring.StrokeDashArray = new System.Windows.Media.DoubleCollection
        {
            f <= 0.001 ? 0 : dash * (f >= 0.999 ? 1.02 : f),
            dash
        };
        ring.Opacity = f <= 0.001 ? 0 : 1;
    }

    /// <summary>点击寄养卡 → 跳转活动页。</summary>
    private void FosterDash_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        ((MainWindow)Window.GetWindow(this)).RootNav.Navigate(typeof(ActivityPage));
    }

    private void ShowEmpty(string label, string detail)
    {
        DisconnectScheduler();
        AccountNameText.Text = label;
        AccountDetailText.Text = detail;
        SetDevice(null);
        TodayDoneText.Text = TodayPendingText.Text = TodayRuntimeText.Text = "—";
        QueueList.ItemsSource = RunsList.ItemsSource = null;
        QueueEmptyText.Visibility = RunsEmptyText.Visibility = Visibility.Visible;
        ScrollBadge.Visibility = Visibility.Collapsed;
        _lastScrollBoardOk = DateTime.MinValue;
        _lastScrollBoard = null;
        CurrentTaskDetail.Text = detail;
    }

    private void ShowAuthFailure((string Label, string Message) failure)
    {
        ++_refresh;
        _authMessage = failure.Message;
        ShowEmpty(failure.Label, failure.Message);
        SetOasService(false, failure.Label);
        SchedulerStateText.Text = "—";
        FillDashCard(FosterCardName, FosterCountdown, FosterEnd, FosterRemain,
            FosterIcon, FosterRing, FosterPlaceholder, failure.Label, "", null, 0, null, false);
        FillDashCard(OwnCardName, OwnCountdown, OwnEnd, OwnRemain,
            OwnIcon, OwnRing, OwnPlaceholder, failure.Label, "", null, 0, null, false);
    }

    private async Task RefreshAllAsync()
    {
        var ctx = GlobalAccountContext.Instance;
        var version = ctx.AuthVersion;
        var refresh = ++_refresh;
        if (!ctx.HasLoaded || ctx.IsLoading)
        {
            ShowEmpty("未选择账号", "账号加载中…");
            await ctx.LoadAccountsAsync();
            if (version != ctx.AuthVersion || refresh != _refresh || !ctx.HasLoaded) return;
        }
        if (ctx.AuthFailure is { } failure)
        {
            ShowAuthFailure(failure);
            return;
        }
        var entry = ctx.Current;
        if (entry is null)
        {
            ShowEmpty("未选择账号", ctx.Error ?? (ctx.Accounts.Count > 0
                ? "在资产页选择账号后展示概况" : "正在探测后端…"));
        }
        else
        {
            // 绘卷宽限缓存绑定账号：归属变化即失效，不展示上一账号数值。
            var owner = $"{entry.Config}\n{entry.RoleKey}";
            if (_lastScrollBoardOwner != owner)
            {
                _lastScrollBoardOwner = null;
                _lastScrollBoard = null;
                _lastScrollBoardOk = DateTime.MinValue;
            }
        }
        if (!await RefreshEnvironmentAsync() || refresh != _refresh || version != ctx.AuthVersion) return;
        if (IsLoaded) _ = LoadFosterDashAsync();
        if (entry is null) return;
        await LoadScrollBadgeAsync(entry);
        if (refresh == _refresh && version == ctx.AuthVersion) await RefreshTodayStatsAsync(StatsSchedulers(entry));
    }

    /// <summary>绘卷碎片贡献分值：大=100 / 中=20 / 小=10，其余 1:1。
    /// 上交后按此折算成分，用于"剩余"的估算展示。</summary>
    private static int ScrollWeight(string name)
    {
        if (string.IsNullOrEmpty(name)) return 1;
        if (name.Contains("·大", StringComparison.Ordinal) || name.EndsWith("大", StringComparison.Ordinal))
            return 100;
        if (name.Contains("·中", StringComparison.Ordinal) || name.EndsWith("中", StringComparison.Ordinal))
            return 20;
        if (name.Contains("·小", StringComparison.Ordinal) || name.EndsWith("小", StringComparison.Ordinal))
            return 10;
        return 1;
    }

    /// <summary>绘卷分项行：图标优先（小/中/大有本地图标），无图标回退短文本。</summary>
    public sealed class ScrollPartVm
    {
        public ImageSource? IconImage { get; init; }
        public Visibility IconVisibility { get; init; } = Visibility.Collapsed;
        public string Label { get; init; } = "";
        public Visibility LabelVisibility { get; init; } = Visibility.Visible;
        public string CountText { get; init; } = "";
        public string DeltaText { get; init; } = "";
        public Brush DeltaBrush { get; init; } = Brushes.Transparent;
    }

    /// <summary>绘卷积分徽标：仅当日采样含绘卷数据时显示（活动期标记）。
    /// 非活动期（最新采样非今日 / 无绘卷项）自动隐藏。</summary>
    /// <remarks>
    /// /huijuan 是游戏内存实时读：战斗/读条/游戏未开时读不到，后端刚启动时
    /// 没有旧缓存还会同步读、容易超时。读不到不等于活动结束——直接隐藏会让
    /// 徽标「闪没」，30s 后下个 tick 才恢复。这里给 10 分钟宽限：宽限期内
    /// 沿用上次成功棋盘的展示（数值冻结但不消失），超时才真正隐藏。
    /// </remarks>
    private static readonly TimeSpan ScrollGracePeriod = TimeSpan.FromMinutes(10);
    private DateTime _lastScrollBoardOk = DateTime.MinValue;
    /// <summary>上次成功读取的棋盘缓存：宽限期内整体沿用（数值冻结），
    /// 保证总分/剩余与碎片库存来自同一时点——一半新一半旧比全部旧更误导。</summary>
    private OasHuijuanApi.HuijuanBoard? _lastScrollBoard;

    /// <summary>_lastScrollBoard 的账号归属（Config+RoleKey）；切换账号即失效。</summary>
    private string? _lastScrollBoardOwner;

    private async Task LoadScrollBadgeAsync(AccountEntry? entry)
    {
        if (entry is null)
        {
            _lastScrollBoardOwner = null;
            _lastScrollBoard = null;
            _lastScrollBoardOk = DateTime.MinValue;
            ScrollBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var owner = $"{entry.Config}\n{entry.RoleKey}";
        if (_lastScrollBoardOwner != owner)
        {
            _lastScrollBoardOwner = owner;
            _lastScrollBoard = null;
            _lastScrollBoardOk = DateTime.MinValue;
        }

        // 今天还没采样：没有数值来源，如实隐藏
        if (entry.Dates.Count == 0 || entry.Dates[0] != TodayKey)
        {
            ScrollBadge.Visibility = Visibility.Collapsed;
            return;
        }
        var refresh = _refresh;
        var date = entry.Dates[0];

        // 活动期判定：优先用后端算好的 active（活动窗口 + 是否仍有未满卷），
        // 客户端解析 end_text 仅作兜底。不能用「今天有采样」当判据——
        // 绘卷结束后今天照样会有采样，上期遗留数值会被误当"当前活动分数"。
        OasHuijuanApi.HuijuanBoard? boardMaybe = null;
        try
        {
            boardMaybe = await OasHuijuanApi.GetBoardAsync(entry.PrimaryScheduler);
        }
        catch (HttpRequestException ex) when (GlobalAccountContext.IsAuthFailure(ex))
        {
            // 凭据失效不该静默冻结 10 分钟：直接展示失败并隐藏徽标。
            if (refresh != _refresh) return;
            ShowAuthFailure(GlobalAccountContext.DescribeAuthFailure(ex));
            ScrollBadge.Visibility = Visibility.Collapsed;
            return;
        }
        catch
        {
            // 网络失败/超时：走宽限期逻辑，不当场隐藏
        }
        if (refresh != _refresh) return;
        var board = boardMaybe is { Success: true } && boardMaybe.Scrolls.Count > 0 ? boardMaybe : null;
        var boardOk = board is not null;
        if (boardOk)
        {
            _lastScrollBoardOk = DateTime.Now;
            _lastScrollBoardOwner = owner;
            _lastScrollBoard = board;
        }
        else
        {
            // 宽限期仅沿用当前账号的成功棋盘；账号切换后缓存已在入口失效。
            board = _lastScrollBoardOwner == owner ? _lastScrollBoard : null;
        }
        var anyActive = boardOk && (
            board!.Active ||
            board.Scrolls.Any(sc => TryParseDate(sc.EndText) is { } end && end > DateTime.Now));
        if (!anyActive)
        {
            if (boardOk || board is null || DateTime.Now - _lastScrollBoardOk >= ScrollGracePeriod)
            {
                // 活动确实结束、无缓存，或超过宽限期仍读不到 → 隐藏
                ScrollBadge.Visibility = Visibility.Collapsed;
                return;
            }
            // 读不到棋盘（游戏战斗/读条/后端冷启动）：宽限期内沿用上次展示
        }

        try
        {
            // 已投总分：本期五卷已贡献积分合计（/huijuan self_scores）
            // 剩余：未上交碎片按 大100/中20/小10 折算（上交即变分）
            if (board is not null)
            {
                var myScore = board.Scrolls.Sum(x => x.SelfScore);
                var remainScore = board.Fragments
                    .Where(f => f.Name.Contains("绘卷碎片", StringComparison.Ordinal))
                    .Sum(f => f.Count * ScrollWeight(f.Name));
                ScrollScorePanel.Visibility = Visibility.Visible;
                ScrollScoreText.Text = FormatCount(myScore);
                ScrollRemainPanel.Visibility = Visibility.Visible;
                ScrollRemainText.Text = FormatCount(remainScore);
            }

            // 宽限期（棋盘来自缓存）：当日明细一并沿用旧口径，
            // 不再刷新——避免顶部旧分 + 底部新碎片的混合时点展示。
            if (!boardOk)
            {
                ScrollBadge.Visibility = Visibility.Visible;
                return;
            }

            var day = await OasResourceApi.GetRoleDayAsync(
                entry.RoleKey, date);
            if (refresh != _refresh) return;
            // ★ 只统计碎片：『绘卷积分』（5 条 10/10/12/10/10）是跨期不变的
            //   陈旧 currency 遗留（实测 10-19 → 11-11 数值恒定，跨 84→85 期），
            //   与本期无关；碎片才是可上交的库存
            var scrollItems = (day?.Items ?? [])
                .Where(i => i.Name.Contains("绘卷碎片", StringComparison.Ordinal) && i.Count > 0)
                .ToList();
            if (scrollItems.Count == 0)
            {
                // 碎片清零（已全部上交）→ 没有可展示的库存，隐藏
                ScrollBadge.Visibility = Visibility.Collapsed;
                return;
            }
            var total = scrollItems.Sum(i => i.Count);
            var delta = scrollItems.Sum(i => i.Delta ?? 0);
            ScrollTotalText.Text = FormatCount(total);
            ScrollDeltaText.Text = delta == 0 ? "" : FormatDelta(delta);
            ScrollDeltaText.Foreground = new SolidColorBrush(delta >= 0
                ? Color.FromRgb(0x16, 0xA3, 0x4A)
                : Color.FromRgb(0xDC, 0x45, 0x45));

            // 分项行：按名称聚合（绘卷碎片·小/中/大 或 绘卷积分），
            // 短标签取 · 后缀（无 · 用原名），每行 数量 + 今日增量
            var groups = scrollItems
                .GroupBy(i => i.Name)
                .Select(g => new
                {
                    Name = g.Key,
                    Icon = LoadIcon(g.First().Icon),
                    Count = g.Sum(x => x.Count),
                    Delta = g.Sum(x => x.Delta ?? 0),
                })
                .OrderByDescending(x => x.Count)
                .ToList();

            ScrollParts.ItemsSource = groups.Select(g =>
            {
                var hasIcon = g.Icon is not null;
                return new ScrollPartVm
                {
                    IconImage = g.Icon,
                    IconVisibility = hasIcon ? Visibility.Visible : Visibility.Collapsed,
                    Label = ShortLabel(g.Name),
                    LabelVisibility = hasIcon ? Visibility.Collapsed : Visibility.Visible,
                    CountText = FormatCount(g.Count),
                    DeltaText = g.Delta == 0 ? "" : FormatDelta(g.Delta),
                    DeltaBrush = new SolidColorBrush(g.Delta >= 0
                        ? Color.FromRgb(0x16, 0xA3, 0x4A)
                        : Color.FromRgb(0xDC, 0x45, 0x45)),
                };
            }).ToList();

            // 仅一个分项时总分与分项重复——隐藏分项区
            ScrollParts.Visibility = groups.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
            ScrollBadge.Visibility = Visibility.Visible;
        }
        catch
        {
            if (refresh != _refresh) return;
            ScrollBadge.Visibility = Visibility.Collapsed;
        }
    }

    // ==================== 环境（OAS/模拟器） ====================

    private async Task<bool> RefreshEnvironmentAsync()
    {
        var ctx = GlobalAccountContext.Instance;
        var version = ctx.AuthVersion;
        var refresh = _refresh;
        bool Stale() => refresh != _refresh || version != ctx.AuthVersion;
        try
        {
            await OasApi.GetConfigListAsync();
            if (Stale()) return false;
            _authMessage = null;
            var entry = ctx.Current;
            if (entry is null)
            {
                ShowEmpty("未选择账号", ctx.Error ?? (ctx.Accounts.Count > 0
                    ? "在资产页选择账号后展示概况" : "未发现任何账号（后端无角色数据）"));
                SetOasService(true, "正常");
                return true;
            }
            AccountNameText.Text = entry.Name;
            // 小字描述资产归属（聚合语义），与右侧"调度器 X · 运行中"（执行
            // 跟随对象）区分——两者常不同，同用"调度器"字样会让人以为是矛盾。
            AccountDetailText.Text = $"Lv{entry.Level} · {entry.ServerName}";
            RebindFollower(entry);
            SetOasService(true, "正常");
            DeviceCurrent? device = await TryGetDeviceAsync();
            if (Stale()) return false;
            SetDevice(device);
            return true;
        }
        catch (HttpRequestException ex) when (GlobalAccountContext.IsAuthFailure(ex))
        {
            if (!Stale()) ShowAuthFailure(GlobalAccountContext.DescribeAuthFailure(ex));
        }
        catch
        {
            if (Stale()) return false;
            _authMessage = null;
            if (ctx.Current is null) ShowEmpty("未选择账号", "无法连接后端，请检查服务和地址");
            SetOasService(false, "不可达");
        }
        return false;
    }

    /// <summary>按当前账号身份取回它所属的调度器组并绑定跟随器。
    /// 列表未变化时 Rebind 幂等（不重建 socket）。</summary>
    private void RebindFollower(AccountEntry entry)
    {
        var ctx = GlobalAccountContext.Instance;
        var canonical = entry.Config;
        List<string> schedulers;
        try
        {
            var identity = GlobalAccountContext.IdentityKey(entry);
            var option = ctx.BuildOptions().FirstOrDefault(o =>
                GlobalAccountContext.IdentityKey(o.Entry) == identity);
            // 身份组里按绑定顺序排列：canonical 优先，其余按名字序（选择状态机按序取第一个 RUNNING）
            var others = (option?.Schedulers ?? [])
                .Where(c => c != canonical)
                .OrderBy(c => c, StringComparer.Ordinal);
            schedulers = [canonical, .. others];
        }
        catch
        {
            schedulers = [canonical];
        }
        _follower.Rebind(schedulers, canonical);
    }

    /// <summary>执行统计的调度器集合：跟随器绑定的全部真实调度器
    /// （账号 SourceConfigs 排除 device，截断去重在请求前做），
    /// 未绑定时回退 canonical。</summary>
    private IReadOnlyList<string> StatsSchedulers(AccountEntry entry) =>
        _follower.BoundSchedulers.Count > 0
            ? _follower.BoundSchedulers
            : [entry.PrimaryScheduler];

    /// <summary>设备状态（跟随器所在后端、当前账号的 canonical）。</summary>
    private async Task<DeviceCurrent?> TryGetDeviceAsync()
    {
        var entry = GlobalAccountContext.Instance.Current;
        if (entry is null) return null;
        try { return await OasDeviceApi.GetCurrentAsync(entry.Config); }
        catch (Exception ex) when (!GlobalAccountContext.IsAuthFailure(ex)) { return null; }
    }

    private void SetOasService(bool ok, string label)
    {
        OasServiceDot.Fill = new SolidColorBrush(ok
            ? Color.FromRgb(0x16, 0xA3, 0x4A) : Color.FromRgb(0xDC, 0x45, 0x45));
        OasServiceText.Text = label;
        _serviceOk = ok && GlobalAccountContext.Instance.Current is not null;
        RefreshStartStopButtons();
        RecomputeReminders();
    }

    /// <summary>启停按钮可用性统一重算：服务正常、无设备冲突、无操作处理中，
    /// 且符合当前运行态。所有状态变化路径都经此收口，WS 消息不得绕过冲突/处理中禁用。</summary>
    private void RefreshStartStopButtons()
    {
        var canOperate = _serviceOk && !_inConflict && !_opInFlight;
        StartBtn.IsEnabled = canOperate && !_schedulerRunning;
        StopBtn.IsEnabled = canOperate && _schedulerRunning;
    }

    private void SetDevice(DeviceCurrent? dev)
    {
        _lastDevice = dev;
        RecomputeReminders();
        if (dev is null)
        {
            DeviceDot.Fill = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
            DeviceText.Text = "未知";
            return;
        }
        DeviceDot.Fill = new SolidColorBrush(dev.Online
            ? Color.FromRgb(0x16, 0xA3, 0x4A) : Color.FromRgb(0xD9, 0x77, 0x06));
        DeviceText.Text = dev.Online
            ? $"已连接 · {dev.EmulatorName ?? dev.Serial}"
            : "离线";
    }

    // ==================== 调度器（WS 实时） ====================

    private void OnStateReceived(string config, string state)
    {
        Dispatcher.InvokeAsync(() =>
        {
            // 来源随事件传出并在 UI 线程复核：排队期间来源已切换的旧状态直接丢弃。
            if (config != _follower.ActiveConfig) return;
            _lastState = state;
            _lastStateConfig = config;
            SetScheduler(state, null);
        });
    }

    private void SetConflictState(IReadOnlyList<string> conflicts)
    {
        _inConflict = conflicts.Count > 0;
        if (conflicts.Count == 0)
        {
            // 清除冲突标志后按当前来源的权威状态重算。
            SetScheduler(_lastStateConfig == _follower.ActiveConfig ? _lastState : null, null);
            return;
        }

        _schedulerRunning = false;
        SchedulerDot.Fill = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
        SchedulerStateText.Text = $"设备冲突：{string.Join("、", conflicts)}";
        RefreshStartStopButtons();
        CurrentTaskName.Text = "检测到多个调度器运行";
        CurrentTaskDetail.Text = "同一模拟器只允许一个调度器执行";
    }

    private void OnScheduleReceived(string config, ScheduleData sched)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (config != _follower.ActiveConfig) return;
            SetScheduler(_lastStateConfig == config ? _lastState : null, sched);

            // 今日待执行 = pending + waiting
            TodayPendingText.Text = (sched.Pending.Count + sched.Waiting.Count).ToString("N0");

            // 任务队列：当前任务（首行标状态）+ pending + waiting，取前 5
            // 后端语义 running=pending_task[0]、pending=[1:]——单任务时
            // pending+waiting 恒空，只显示它们会造成"队列永远空"的误解
            var items = new List<QueueVm>();
            if (sched.Running is { } cur && cur.Name.Length > 0)
            {
                items.Add(new QueueVm
                {
                    Name = I18nMenu.Tr(cur.Name),
                    NextRunLabel = _schedulerRunning
                        ? (cur.NextRun.Length > 0 ? $"计划 {cur.NextRun[Min(10, cur.NextRun.Length)..]}" : "执行中")
                        : (cur.NextRun.Length > 0 ? $"待执行 {cur.NextRun[Min(10, cur.NextRun.Length)..]}" : ""),
                });
            }
            items.AddRange(sched.Pending.Concat(sched.Waiting).Select(q => new QueueVm
            {
                Name = I18nMenu.Tr(q.Name),
                NextRunLabel = q.NextRun.Length > 0 ? $"下次 {q.NextRun[Min(10, q.NextRun.Length)..]}" : "",
            }));
            QueueList.ItemsSource = items.Take(5);
            QueueEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // 当前执行任务（running 语义 = 下一个要跑的；显示与否看调度器状态）
            if (_schedulerRunning && sched.Running is { } run && run.Name.Length > 0)
            {
                CurrentTaskName.Text = I18nMenu.Tr(run.Name);
                CurrentTaskDetail.Text = run.NextRun.Length > 0 ? $"计划 {run.NextRun}" : "执行中";
            }
            else if (!_schedulerRunning)
            {
                CurrentTaskName.Text = "当前没有执行任务";
                CurrentTaskDetail.Text = "调度器未运行——在工作台启动后开始执行";
            }
        });
    }

    private static int Min(int a, int b) => a < b ? a : b;

    /// <summary>调度器状态（state 优先，其次从队列推断）。</summary>
    private void SetScheduler(string? state, ScheduleData? sched)
    {
        // ★ state 为 null（schedule 消息）时用缓存的上次权威状态；
        //   绝不能从 sched.Running 推断——后端 running 槽位语义是
        //   「下一个要跑的任务」，停止时也有值，会导致停止后仍显示运行中。
        //   权威缓存只对产生它的 config 有效，切换来源后不得复用旧状态。
        var active = _follower.ActiveConfig;
        var effectiveState = state ?? (_lastStateConfig == active ? _lastState : null);
        var running = effectiveState is not null
            ? effectiveState.Contains("RUNNING", StringComparison.OrdinalIgnoreCase)
            : sched?.Running is not null && sched.Running.Name.Length > 0
              && _follower.ActiveSocket?.IsRunning == true;
        _schedulerRunning = running;

        SchedulerDot.Fill = new SolidColorBrush(running
            ? Color.FromRgb(0x16, 0xA3, 0x4A) : Color.FromRgb(0x8A, 0x8A, 0x8A));
        // 把跟随对象亮出来：显示的是"当前在跑的调度器"，
        // 空闲时是粘性目标（本次会话最后在跑的）或 canonical。
        SchedulerStateText.Text = active.Length > 0
            ? $"{active} · {(running ? "运行中" : "空闲")}"
            : (state ?? "空闲/停止");
        RefreshStartStopButtons();

        // ⚠️ schedule.running 语义 = "调度器下一个要跑的任务"（停止时也有值），
        // 不是"正在执行"。当前任务卡必须结合调度器运行态：
        if (!running)
        {
            CurrentTaskName.Text = "当前没有执行任务";
            CurrentTaskDetail.Text = active.Length > 0
                ? $"调度器 {active} 未运行——在工作台启动后开始执行"
                : "调度器未运行——在工作台启动后开始执行";
        }
        RecomputeReminders();
    }

    // ==================== 今日统计 + 执行记录 ====================

    private async Task RefreshTodayStatsAsync(IReadOnlyList<string> schedulers)
    {
        var refresh = _refresh;
        try
        {
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            // 按账号聚合：截断去重后并行请求全部调度器，合并为一份
            // （跑御灵 8 次 + oas1 38 次 = 今日 46 次，单查 canonical 只得子集）
            var distinct = schedulers
                .DistinctBy(OasStatsApi.StatsKey)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var days = await Task.WhenAll(distinct.Select(config =>
                OasStatsApi.GetDayAsync(config, today)));
            if (refresh != _refresh) return;
            var day = OasStatsApi.MergeDays(days);
            if (day is null || day.TotalTaskRunCount == 0)
            {
                TodayDoneText.Text = "0";
                TodayRuntimeText.Text = "0秒";
                RunsList.ItemsSource = null;
                RunsEmptyText.Visibility = Visibility.Visible;
                return;
            }

            TodayDoneText.Text = day.TotalTaskRunCount.ToString("N0");
            TodayRuntimeText.Text = FormatDuration(day.TotalRuntimeSeconds);

            // 最近执行记录：全部任务的 runs 按开始时间倒序取 5
            var runs = day.Tasks
                .SelectMany(kv => kv.Value.Runs.Select(r => new { Task = kv.Key, Run = r }))
                .OrderByDescending(x => x.Run.StartTime)
                .Take(5)
                .Select(x => new RunRecordVm
                {
                    Label = $"{ShortTime(x.Run.StartTime)} → {ShortTime(x.Run.EndTime)}　{I18nMenu.Tr(x.Task)}",
                    DurationLabel = FormatDuration(x.Run.DurationSeconds),
                }).ToList();
            RunsList.ItemsSource = runs;
            RunsEmptyText.Visibility = runs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (refresh != _refresh) return;
            if (ex is HttpRequestException http && GlobalAccountContext.IsAuthFailure(http))
            {
                ShowAuthFailure(GlobalAccountContext.DescribeAuthFailure(http));
                return;
            }
            TodayDoneText.Text = "—";
            TodayRuntimeText.Text = "—";
            StatusHint(ex.Message);
        }
    }

    private void StatusHint(string msg) => ReminderText.Text = $"统计数据暂不可获取：{msg}";

    // ==================== 提醒（真实异常才展示） ====================

    /// <summary>提醒：完全由当前已知状态推导（服务/调度器/模拟器），
    /// 状态每次更新都重算——消除"绿点运行中却提醒未运行"的错位。</summary>
    private void RecomputeReminders()
    {
        if (_authMessage is not null)
        {
            ReminderText.Text = _authMessage;
            return;
        }
        var reminders = new List<string>();
        if (OasServiceText.Text == "不可达")
        {
            reminders.Add("OAS 服务不可达——检查后端是否运行");
        }
        else if (GlobalAccountContext.Instance.Current is null)
        {
            reminders.Add(AccountDetailText.Text);
        }
        else if (!_schedulerRunning)
        {
            var config = _follower.ActiveConfig;
            config = config.Length > 0 ? config : GlobalAccountContext.Instance.Current?.Config ?? "";
            reminders.Add($"调度器 {config} 未运行——在工作台启动后开始执行任务");
        }
        if (_lastDevice is { Online: false } dev)
        {
            reminders.Add($"模拟器 {dev.EmulatorName ?? dev.Serial} 离线——任务将无法执行");
        }
        ReminderText.Text = reminders.Count > 0
            ? string.Join("\n", reminders)
            : "一切正常";
    }

    // ==================== 操作（仅真实端点） ====================

    /// <summary>启停按钮的目标调度器：跟随对象（粘性目标或正在运行的），
    /// 未绑定时回退账号的第一个真实调度器（排除 "device" 这类采集目录——
    /// 对它 POST start 会让后端创建一个假调度器）。抽出以便直接单测。</summary>
    private static string StartStopTarget(SchedulerFollower follower, AccountEntry entry) =>
        follower.ActiveConfig.Length > 0 ? follower.ActiveConfig : entry.PrimaryScheduler;

    private async void StartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_inConflict || _opInFlight
            || !_serviceOk || GlobalAccountContext.Instance.Current is not { } entry) return;

        _opInFlight = true;
        RefreshStartStopButtons();
        var target = StartStopTarget(_follower, entry);
        var refresh = _refresh;
        try
        {
            var (ok, body) = await OasApi.StartScriptAsync(target);
            if (refresh != _refresh) return;
            StateTextFromOp(ok, ok ? $"已发送启动（{target}）" : $"启动失败：{body}");
            await Task.Delay(1200);   // 等后端状态传播
            if (refresh == _refresh) await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            if (refresh == _refresh) StateTextFromOp(false, $"启动失败：{GlobalAccountContext.DescribeOpFailure(ex)}");
        }
        finally
        {
            _opInFlight = false;
            RefreshStartStopButtons();
        }
    }

    private async void StopBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_inConflict || _opInFlight
            || !_serviceOk || GlobalAccountContext.Instance.Current is not { } entry) return;

        _opInFlight = true;
        RefreshStartStopButtons();
        // 与启动同目标：停止的是当前跟随（正在运行）的调度器
        var target = StartStopTarget(_follower, entry);
        var refresh = _refresh;
        try
        {
            var (ok, body) = await OasApi.StopScriptAsync(target);
            if (refresh != _refresh) return;
            StateTextFromOp(ok, ok ? $"已发送停止（{target}）" : $"停止失败：{body}");
            await Task.Delay(1200);
            if (refresh == _refresh) await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            if (refresh == _refresh) StateTextFromOp(false, $"停止失败：{GlobalAccountContext.DescribeOpFailure(ex)}");
        }
        finally
        {
            _opInFlight = false;
            RefreshStartStopButtons();
        }
    }

    private void StateTextFromOp(bool ok, string msg) =>
        CurrentTaskDetail.Text = msg;

    // ==================== 导航 ====================

    private void GoWorkbench_Click(object sender, RoutedEventArgs e) =>
        ((MainWindow)Window.GetWindow(this)).RootNav.Navigate(typeof(WorkbenchPage));

    private void GoLog_Click(object sender, RoutedEventArgs e) =>
        ((MainWindow)Window.GetWindow(this)).RootNav.Navigate(typeof(LogPage));

    // ==================== 工具 ====================

    /// <summary>资源图标名 → 本地图标（Assets/currency）。</summary>
    private static ImageSource? LoadIcon(string icon)
    {
        var baseName = CurrencyIconRegistry.BaseName(icon);
        if (baseName.Length == 0) return null;
        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/currency/{baseName}.png");
            return new System.Windows.Media.Imaging.BitmapImage(uri);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按键取主题画刷（语义色）。</summary>
    private static Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;

    private static string FormatCount(long n) => n switch
    {
        >= 100_000_000 => $"{n / 100_000_000.0:0.0}亿",
        >= 10_000 => $"{n / 10_000.0:0.0}万",
        _ => n.ToString("N0"),
    };

    private static string FormatDelta(long d)
    {
        var sign = d > 0 ? "+" : "";
        var v = Math.Abs(d) switch
        {
            >= 100_000_000 => $"{Math.Abs(d) / 100_000_000.0:0.0}亿",
            >= 10_000 => $"{Math.Abs(d) / 10_000.0:0.0}万",
            _ => Math.Abs(d).ToString("N0"),
        };
        return $"{sign}{v}";
    }

    /// <summary>绘卷项短标签：'绘卷碎片·小' → '小'，'绘卷积分' → '积分'。</summary>
    private static string ShortLabel(string name)
    {
        if (name.Contains('·', StringComparison.Ordinal))
        {
            return name[(name.LastIndexOf('·') + 1)..];
        }
        if (name.StartsWith("绘卷", StringComparison.Ordinal) && name.Length > 2)
        {
            return name[2..];
        }
        return name;
    }

    private static string ShortTime(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var separator = raw.IndexOf(' ');
        if (separator < 0 || separator == raw.Length - 1) return raw;

        // 短格式（如 9:00）原样保留；带毫秒的长格式截到 HH:mm:ss。
        var time = raw[(separator + 1)..];
        return time.Length > 8 ? time[..8] : time;
    }

    private static string FormatDuration(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}时{ts.Minutes}分";
        if (ts.TotalMinutes >= 1) return $"{ts.Minutes}分{ts.Seconds}秒";
        return $"{seconds:0.#}秒";
    }

    /// <summary>"2026-10-30 23:59" → DateTime；解析失败返回 null。</summary>
    private static DateTime? TryParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var fmt in new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd" })
        {
            try
            {
                return DateTime.ParseExact(text.Trim(), fmt,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { /* 换下一个格式 */ }
        }
        return null;
    }
}

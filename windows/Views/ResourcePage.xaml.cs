using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OASX.Services;

namespace OASX.Views;

public partial class ResourcePage : UserControl
{
    private List<string> _dates = [];
    private int _dateIndex = -1;
    private bool _suppressDateEvent;
    private bool _suppressAccountEvent;
    private bool _pageActive;
    private long _lifecycle;
    private long _requestVersion;
    private CancellationTokenSource? _viewCancellation;
    private RenderedAssets? _rendered;
    private HashSet<string> _pinned = [];
    private const string PinnedKey = "pinnedResources";

    private sealed record ViewRequest(long Version, long Lifecycle, string Backend,
        AccountEntry Account, string Mode, string? Date, CancellationToken Token);

    private string ViewMode =>
        (ViewSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? "day";

    private string? CurrentDate =>
        _dateIndex >= 0 && _dateIndex < _dates.Count ? _dates[_dateIndex] : null;

    private AccountEntry? SelectedAccount =>
        (AccountSelector.SelectedItem as GlobalAccountContext.AccountOption)?.Entry;

    public static readonly DependencyProperty CardWidthProperty =
        DependencyProperty.Register(nameof(CardWidth), typeof(double),
            typeof(ResourcePage), new PropertyMetadata(225.0));

    public double CardWidth
    {
        get => (double)GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    public ResourcePage()
    {
        InitializeComponent();
        var raw = OasSettings.Get(PinnedKey, "");
        _pinned = new(raw.Split(';', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.OrdinalIgnoreCase);
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
        AssetCards.SizeChanged += (_, e) => RecomputeCardWidth(e.NewSize.Width);
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_pageActive) return;
        _pageActive = true;
        var lifecycle = ++_lifecycle;
        RecomputeCardWidth(AssetCards.ActualWidth);
        var ctx = GlobalAccountContext.Instance;
        ctx.AccountsLoaded += OnAccountsLoaded;
        ctx.CurrentChanged += OnGlobalAccountChanged;
        try
        {
            if (!ctx.HasLoaded || ctx.IsLoading)
                await ctx.LoadAccountsAsync();
            else
                await SynchronizeAccountsAsync();
        }
        catch (Exception ex)
        {
            if (_pageActive && lifecycle == _lifecycle)
                StatusText.Text = $"账号加载失败：{ex.Message}";
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _pageActive = false;
        ++_lifecycle;
        var ctx = GlobalAccountContext.Instance;
        ctx.AccountsLoaded -= OnAccountsLoaded;
        ctx.CurrentChanged -= OnGlobalAccountChanged;
        InvalidateView();
    }

    private async void OnAccountsLoaded()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(OnAccountsLoaded);
            return;
        }
        try
        {
            await SynchronizeAccountsAsync();
        }
        catch (Exception ex)
        {
            if (_pageActive) StatusText.Text = $"账号同步失败：{ex.Message}";
        }
    }

    private async void OnGlobalAccountChanged(AccountEntry? entry)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(() => OnGlobalAccountChanged(entry));
            return;
        }
        try
        {
            await SynchronizeAccountsAsync();
        }
        catch (Exception ex)
        {
            if (_pageActive) StatusText.Text = $"账号切换失败：{ex.Message}";
        }
    }

    private async Task SynchronizeAccountsAsync()
    {
        if (!_pageActive) return;
        var ctx = GlobalAccountContext.Instance;
        var options = ctx.BuildOptions();
        var current = ctx.Current;
        _suppressAccountEvent = true;
        try
        {
            AccountSelector.ItemsSource = options;
            AccountSelector.DisplayMemberPath = "Label";
            AccountSelector.SelectedItem = options.FirstOrDefault(o =>
                o.Entry.Config == current?.Config && o.Entry.RoleKey == current?.RoleKey);
        }
        finally
        {
            _suppressAccountEvent = false;
        }
        ReloadAccountsButton.Visibility = ctx.Error is not null || options.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;
        ReloadAccountsButton.IsEnabled = !ctx.IsLoading;
        var update = ApplySelectedAccountAsync();
        var version = _requestVersion;
        var lifecycle = _lifecycle;
        var backend = OasSettings.BackendAddress;
        await update;
        if (version == _requestVersion && MatchesAccount(backend, current, lifecycle) &&
            ctx.Error is not null)
            StatusText.Text = ctx.Error;
    }

    private async void ReloadAccounts_Click(object sender, RoutedEventArgs e)
    {
        ReloadAccountsButton.IsEnabled = false;
        var lifecycle = _lifecycle;
        try
        {
            await GlobalAccountContext.Instance.LoadAccountsAsync();
        }
        catch (Exception ex)
        {
            if (_pageActive && lifecycle == _lifecycle)
                StatusText.Text = $"账号加载失败：{ex.Message}";
        }
        finally
        {
            if (_pageActive && lifecycle == _lifecycle)
                ReloadAccountsButton.IsEnabled = true;
        }
    }

    private async void AccountSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAccountEvent || !_pageActive) return;
        var entry = SelectedAccount;
        var ctx = GlobalAccountContext.Instance;
        if (!ReferenceEquals(ctx.Current, entry)) ctx.SetCurrent(entry);
        else await ApplySelectedAccountAsync();
    }

    private async Task ApplySelectedAccountAsync()
    {
        _dates = SelectedAccount?.Dates ?? [];
        _suppressDateEvent = true;
        try
        {
            DateSelector.ItemsSource = _dates;
            _dateIndex = _dates.Count > 0 ? 0 : -1;
            DateSelector.SelectedIndex = _dateIndex;
        }
        finally
        {
            _suppressDateEvent = false;
        }
        var lifecycle = _lifecycle;
        var backend = OasSettings.BackendAddress;
        var entry = SelectedAccount;
        await ReloadCurrentViewAsync();
        if (MatchesAccount(backend, entry, lifecycle)) await RefreshCollectStatusAsync();
    }

    private async void ViewSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_pageActive) return;
        DateSelector.IsEnabled = ViewMode == "day";
        await ReloadCurrentViewAsync();
    }

    private async void DateSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressDateEvent || !_pageActive) return;
        _dateIndex = DateSelector.SelectedIndex;
        await ReloadCurrentViewAsync();
    }

    private void PrevDate_Click(object sender, RoutedEventArgs e)
    {
        if (_dateIndex > 0) DateSelector.SelectedIndex = _dateIndex - 1;
    }

    private void NextDate_Click(object sender, RoutedEventArgs e)
    {
        if (_dateIndex < _dates.Count - 1) DateSelector.SelectedIndex = _dateIndex + 1;
    }

    private void InvalidateView()
    {
        ++_requestVersion;
        _viewCancellation?.Cancel();
        _viewCancellation?.Dispose();
        _viewCancellation = null;
        _rendered = null;
        AssetCards.ItemsSource = null;
        ShareButton.IsEnabled = false;
    }

    private bool MatchesAccount(string backend, AccountEntry? account, long lifecycle) =>
        _pageActive && lifecycle == _lifecycle && backend == OasSettings.BackendAddress &&
        account?.Config == SelectedAccount?.Config && account?.RoleKey == SelectedAccount?.RoleKey;

    private bool IsCurrent(ViewRequest request) =>
        request.Version == _requestVersion && !request.Token.IsCancellationRequested &&
        MatchesAccount(request.Backend, request.Account, request.Lifecycle) &&
        request.Mode == ViewMode && (request.Mode != "day" || request.Date == CurrentDate);

    private async Task ReloadCurrentViewAsync()
    {
        InvalidateView();
        if (!_pageActive) return;
        var entry = SelectedAccount;
        if (entry is null || (ViewMode == "day" && CurrentDate is null))
        {
            EmptyText.Text = entry is null ? "未选择账号" : "该账号没有采集记录";
            EmptyText.Visibility = Visibility.Visible;
            StatusText.Text = GlobalAccountContext.Instance.Error ?? "暂无资产数据";
            return;
        }
        _viewCancellation = new();
        var request = new ViewRequest(_requestVersion, _lifecycle, OasSettings.BackendAddress,
            entry, ViewMode, CurrentDate, _viewCancellation.Token);
        EmptyText.Visibility = Visibility.Collapsed;
        StatusText.Text = "加载中…";
        try
        {
            if (request.Mode == "day")
                await LoadDayAsync(request);
            else
                await LoadLedgerAsync(request);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            // 本页切换或离开取消的请求不再报告错误。
        }
        catch (Exception ex)
        {
            if (IsCurrent(request)) StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private async Task LoadDayAsync(ViewRequest request)
    {
        var day = await OasResourceApi.GetRoleDayAsync(
            request.Account.RoleKey, request.Date, request.Token);
        if (!IsCurrent(request)) return;
        if (day is null || day.Items.Count == 0)
        {
            ShowEmpty($"{request.Date} 无数据");
            return;
        }
        if (day.RoleKey != request.Account.RoleKey || day.Date != request.Date)
            throw new InvalidDataException("资产响应与请求账号或日期不一致");
        var cards = BuildCards(AggregateCards(day.Items));
        CommitCards(request, cards, request.Date!, day.Items, null,
            $"{request.Date} · {cards.Count} 项资产");
    }

    private async Task LoadLedgerAsync(ViewRequest request)
    {
        if (!int.TryParse(request.Mode, out var days))
        {
            ShowEmpty("未知视图模式");
            return;
        }
        var ledger = await OasResourceApi.GetRoleLedgerAsync(
            request.Account.RoleKey, days, request.Token);
        if (!IsCurrent(request)) return;
        if (ledger is null || ledger.Items.Count == 0)
        {
            ShowEmpty("账本：区间内无数据");
            return;
        }
        if (ledger.RoleKey != request.Account.RoleKey)
            throw new InvalidDataException("账本响应与请求账号不一致");
        var raw = ledger.Items.Select(i =>
            new OasResourceApi.ResourceItem(i.Id, i.Name, i.Icon, i.Count, i.Delta)).ToList();
        var visible = AggregateCards(raw);
        var first = ledger.Items.GroupBy(i => i.Name)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.FirstCount ?? 0));
        var cards = BuildCards(visible, first);
        var baseline = ledger.BaseDate.Length > 0 ? $"基线 {ledger.BaseDate}" : "基线缺失";
        var up = visible.Count(x => (x.Delta ?? 0) > 0);
        var down = visible.Count(x => (x.Delta ?? 0) < 0);
        CommitCards(request, cards, $"{ledger.FirstDate}~{ledger.LastDate}", raw, first,
            $"账本 {ledger.FirstDate} → {ledger.LastDate}（{baseline}）· " +
            $"涨 {up} 项 / 跌 {down} 项 · 共 {cards.Count} 项");
    }

    private void CommitCards(ViewRequest request, IReadOnlyList<AssetCardVm> cards,
        string dateLabel,
        IReadOnlyList<OasResourceApi.ResourceItem> rawItems,
        IReadOnlyDictionary<string, long>? firstByName,
        string status)
    {
        if (!IsCurrent(request)) return;
        AssetCards.ItemsSource = cards;
        _rendered = new(request, cards, dateLabel, rawItems, firstByName);
        EmptyText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = "没有可展示的资产";
        StatusText.Text = status;
        ShareButton.IsEnabled = cards.Count > 0;
    }

    private void ShowEmpty(string status)
    {
        EmptyText.Text = status;
        EmptyText.Visibility = Visibility.Visible;
        StatusText.Text = status;
    }

    private async void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string pinKey }) return;
        if (!_pinned.Remove(pinKey)) _pinned.Add(pinKey);
        if (!OasSettings.Set(PinnedKey, string.Join(';', _pinned)))
            StatusText.Text = "置顶保存失败：请检查当前用户的目录写入权限";
        // 缓存重排：置顶只是展示排序，原始数据就在 _rendered 里，
        // 重新跑聚合管线即可——重新请求后端既慢又会在弱网下闪空白。
        if (_rendered is not { } rendered || !IsCurrent(rendered.Request))
        {
            await ReloadCurrentViewAsync();
            return;
        }
        var visible = AggregateCards(rendered.RawItems);
        var cards = BuildCards(visible, rendered.FirstByName);
        CommitCards(rendered.Request, cards, rendered.DateLabel,
            rendered.RawItems, rendered.FirstByName, StatusText.Text);
    }

    private async void AssetCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: string itemName } || _rendered is not { } rendered ||
            !IsCurrent(rendered.Request)) return;
        try
        {
            var entry = rendered.Request.Account;
            var points = await OasResourceApi.GetRoleHistoryAsync(entry.RoleKey, itemName);
            if (IsCurrent(rendered.Request))
                ResourceHistoryDialog.Show(Window.GetWindow(this), itemName, points);
        }
        catch (Exception ex)
        {
            if (IsCurrent(rendered.Request)) StatusText.Text = $"历史数据加载失败：{ex.Message}";
        }
    }

    private async Task RefreshCollectStatusAsync()
    {
        var entry = SelectedAccount;
        var backend = OasSettings.BackendAddress;
        var lifecycle = _lifecycle;
        CollectStartButton.IsEnabled = false;
        CollectStopButton.IsEnabled = false;
        CollectNowButton.IsEnabled = entry is not null;
        CollectStatusText.Text = "采集状态未知";
        if (entry is null) return;
        string? failure = null;
        OasResourceApi.CollectorStatus? status = null;
        try
        {
            status = await OasResourceApi.GetStatusAsync(entry.Config);
        }
        catch (Exception ex)
        {
            // async void 调用链（OnAccountsLoaded 等）没有兜底 catch，
            // 异常必须就地转成文案，不能直冲 Dispatcher。
            failure = GlobalAccountContext.DescribeOpFailure(ex);
        }
        if (!MatchesAccount(backend, entry, lifecycle)) return;
        if (status is null)
        {
            CollectStatusText.Text = failure is not null ? $"○ 状态未知：{failure}" : "采集状态未知";
            CollectNowButton.IsEnabled = true;
            return;
        }
        CollectStatusText.Text = status.Running ? "● 采集中" : "○ 未采集";
        CollectStatusText.Foreground = status.Running
            ? new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)) : FindBrush("OasTextSecondaryBrush");
        CollectStartButton.IsEnabled = !status.Running;
        CollectStopButton.IsEnabled = status.Running;
    }

    private async Task RunCollectAsync(Func<string, Task<(bool Ok, string Body)>> action,
        string success)
    {
        var entry = SelectedAccount;
        if (entry is null) return;
        var backend = OasSettings.BackendAddress;
        var lifecycle = _lifecycle;
        CollectNowButton.IsEnabled = CollectStartButton.IsEnabled = CollectStopButton.IsEnabled = false;
        try
        {
            var (ok, body) = await action(entry.Config);
            if (MatchesAccount(backend, entry, lifecycle))
                StatusText.Text = ok ? success : $"采集操作失败：{body}";
        }
        catch (Exception ex)
        {
            if (MatchesAccount(backend, entry, lifecycle))
                StatusText.Text = $"采集操作失败：{ex.Message}";
        }
        if (MatchesAccount(backend, entry, lifecycle)) await RefreshCollectStatusAsync();
    }

    private async void CollectNow_Click(object sender, RoutedEventArgs e) =>
        await RunCollectAsync(OasResourceApi.CollectNowAsync, "已触发采集（采样完成后刷新查看）");

    private async void CollectStart_Click(object sender, RoutedEventArgs e) =>
        await RunCollectAsync(OasResourceApi.StartCollectAsync, "已启动周期采集");

    private async void CollectStop_Click(object sender, RoutedEventArgs e) =>
        await RunCollectAsync(OasResourceApi.StopCollectAsync, "已停止周期采集");
}

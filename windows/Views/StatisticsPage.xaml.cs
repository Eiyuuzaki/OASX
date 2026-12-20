using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using OASX.Services;

namespace OASX.Views;

/// <summary>任务明细行。</summary>
public sealed class TaskStatVm
{
    public string DisplayName { get; init; } = "";
    public string Summary { get; init; } = "";
    public List<RunVm> Runs { get; init; } = [];
}

public sealed class RunVm
{
    public string Text { get; init; } = "";
}

/// <summary>
/// 统计页：汇总磁贴（总时长/任务次数/战斗场次）+ 日期导航 +
/// 任务明细（每次运行的起止与时长）。任务名经 I18nMenu 本地化。
/// 历史趋势图与当日 SSE 实时流为后续增量。
/// </summary>
public partial class StatisticsPage : UserControl
{
    private List<string> _configs = [];
    private List<string> _dates = [];
    private int _dateIndex = -1;
    private bool _suppressDateEvent;
    private OasStatsStream? _stream;
    private int _loadGen;
    private int _dayGen;
    private CancellationTokenSource? _trendCts;

    private static string TodayKey => DateTime.Today.ToString("yyyy-MM-dd");

    public StatisticsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            GlobalAccountContext.Instance.CurrentChanged -= OnAccountSwitched;
            GlobalAccountContext.Instance.CurrentChanged += OnAccountSwitched;
        };
        Unloaded += (_, _) =>
            GlobalAccountContext.Instance.CurrentChanged -= OnAccountSwitched;
        _ = LoadAsync();
    }

    /// <summary>账号切换 → 立即重载统计（此前需切 tab 才刷新）。</summary>
    private async void OnAccountSwitched(AccountEntry? entry)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(() => OnAccountSwitched(entry));
            return;
        }
        try
        {
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"统计刷新失败：{ex.Message}";
        }
    }

    private async Task LoadAsync()
    {
        try
        {
            _configs = await OasApi.GetConfigListAsync();
            ConfigSelector.ItemsSource = _configs;
            // 优先跟随全局选中账号的调度器，其次工作台，最后才回退第一个
            var wanted = GlobalAccountContext.Instance.Current?.Config
                         ?? WorkbenchState.ActiveScript;
            var idx = wanted is not null ? _configs.IndexOf(wanted) : -1;
            ConfigSelector.SelectedIndex = idx >= 0 ? idx : (_configs.Count > 0 ? 0 : -1);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"后端连接失败：{ex.Message}";
        }
    }

    /// <summary>配置切换 → 加载可用日期 → 加载最新一天。</summary>
    private async void ConfigSelector_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        var gen = ++_loadGen;
        if (ConfigSelector.SelectedItem is not string config) return;
        try
        {
            var dates = await OasStatsApi.GetDatesAsync(config);
            if (gen != _loadGen || ConfigSelector.SelectedItem as string != config) return;

            _dates = dates;
            _suppressDateEvent = true;
            DateSelector.ItemsSource = _dates;
            _dateIndex = _dates.Count > 0 ? 0 : -1;
            DateSelector.SelectedIndex = _dateIndex;
            _suppressDateEvent = false;

            _ = LoadTrendAsync(config, gen);

            if (CurrentDate is string date)
            {
                await LoadDayAsync(config, date);
            }
            else
            {
                ClearTiles();
                TaskList.ItemsSource = null;
                EmptyText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            _suppressDateEvent = false;
            if (gen == _loadGen)
            {
                StatusText.Text = $"加载日期失败：{ex.Message}";
            }
        }
    }

    private string? CurrentDate =>
        _dateIndex >= 0 && _dateIndex < _dates.Count ? _dates[_dateIndex] : null;

    /// <summary>日期切换 → 加载该日统计。</summary>
    private async void DateSelector_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        if (_suppressDateEvent) return;
        if (ConfigSelector.SelectedItem is string config && CurrentDate is string date)
        {
            await LoadDayAsync(config, date);
        }
    }

    /// <summary>← = 更新的一天（日期倒序）。</summary>
    private async void PrevDate_Click(object sender, RoutedEventArgs e)
    {
        if (_dateIndex > 0)
        {
            _dateIndex--;
            _suppressDateEvent = true;
            DateSelector.SelectedIndex = _dateIndex;
            _suppressDateEvent = false;
            await LoadCurrentDayAsync();
        }
    }

    /// <summary>→ = 更旧的一天。</summary>
    private async void NextDate_Click(object sender, RoutedEventArgs e)
    {
        if (_dateIndex < _dates.Count - 1)
        {
            _dateIndex++;
            _suppressDateEvent = true;
            DateSelector.SelectedIndex = _dateIndex;
            _suppressDateEvent = false;
            await LoadCurrentDayAsync();
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (ConfigSelector.SelectedItem is string config && CurrentDate is string date)
        {
            await LoadDayAsync(config, date);
        }
    }

    private async Task LoadCurrentDayAsync()
    {
        if (ConfigSelector.SelectedItem is string config && CurrentDate is string date)
        {
            await LoadDayAsync(config, date);
        }
    }

    /// <summary>加载某天的运行统计并渲染。当日自动订阅 SSE 实时流。</summary>
    private async Task LoadDayAsync(string config, string date)
    {
        // 日加载用独立代次：与趋势共用 _loadGen 会让同轮趋势结果被误判过期
        var gen = ++_dayGen;
        try
        {
            EmptyText.Visibility = Visibility.Collapsed;

            // 流切换：先停旧流
            _stream?.Stop();

            if (date == TodayKey)
            {
                _stream = new OasStatsStream();
                // ★ SSE 回调在后台线程：必须封送回 UI 线程，否则控件更新不生效
                _stream.SnapshotReceived += day =>
                    Dispatcher.Invoke(() =>
                    {
                        if (gen != _dayGen
                        || ConfigSelector.SelectedItem as string != config
                        || CurrentDate != date)
                        {
                            return;
                        }
                        ApplyDay(day);
                    });
                _stream.UpdateReceived += upd =>
                    Dispatcher.Invoke(() =>
                    {
                        if (gen != _dayGen
                        || ConfigSelector.SelectedItem as string != config
                        || CurrentDate != date)
                        {
                            return;
                        }
                        ApplyUpdate(upd);
                    });
                _stream.StatusChanged += msg =>
                    Dispatcher.Invoke(() =>
                    {
                        if (gen != _dayGen
                        || ConfigSelector.SelectedItem as string != config
                        || CurrentDate != date)
                        {
                            return;
                        }
                        StatusText.Text = msg;
                    });
                _stream.Start(config, date);
                return;
            }

            var day = await OasStatsApi.GetDayAsync(config, date);
            if (gen != _dayGen
            || ConfigSelector.SelectedItem as string != config
            || CurrentDate != date)
            {
                return;
            }

            if (day is null || day.TotalTaskRunCount == 0)
            {
                ClearTiles();
                TaskList.ItemsSource = null;
                EmptyText.Visibility = Visibility.Visible;
                StatusText.Text = $"{date} 无统计";
                return;
            }
            ApplyDay(day);
            StatusText.Text = $"{date} · {day.Tasks.Count} 个任务";
        }
        catch (Exception ex)
        {
            if (gen == _dayGen)
            {
                StatusText.Text = $"加载失败：{ex.Message}";
            }
        }
    }

    /// <summary>渲染全天统计（SSE snapshot 与历史 GET 共用）。</summary>
    private void ApplyDay(OasStatsApi.StatsDay day)
    {
        EmptyText.Visibility = Visibility.Collapsed;

        RuntimeTile.Text = FormatDuration(day.TotalRuntimeSeconds);
        TaskCountTile.Text = day.TotalTaskRunCount.ToString("N0");
        BattleCountTile.Text = day.TotalBattleCount.ToString("N0");

        TaskList.ItemsSource = day.Tasks.Select(kv =>
        {
            var (taskName, stat) = (kv.Key, kv.Value);
            return new TaskStatVm
            {
                DisplayName = I18nMenu.Tr(taskName),
                Summary = $"{stat.RunCount} 次 · {FormatDuration(stat.TotalDurationSeconds)}",
                Runs = stat.Runs.Select(r => new RunVm
                {
                    Text = $"{ShortTime(r.StartTime)} → {ShortTime(r.EndTime)}　{FormatDuration(r.DurationSeconds)}",
                }).ToList(),
            };
        }).ToList();
    }

    /// <summary>应用实时增量：totals 全量 + changed_tasks 合并 + removed 移除。</summary>
    private void ApplyUpdate(StatsUpdate upd)
    {
        RuntimeTile.Text = FormatDuration(upd.TotalRuntimeSeconds);
        TaskCountTile.Text = upd.TotalTaskRunCount.ToString("N0");
        BattleCountTile.Text = upd.TotalBattleCount.ToString("N0");

        if (TaskList.ItemsSource is not IEnumerable<TaskStatVm> current)
        {
            return;
        }
        var byName = current.ToDictionary(vm => vm.DisplayName, vm => vm);
        foreach (var (name, stat) in upd.ChangedTasks)
        {
            byName[I18nMenu.Tr(name)] = new TaskStatVm
            {
                DisplayName = I18nMenu.Tr(name),
                Summary = $"{stat.RunCount} 次 · {FormatDuration(stat.TotalDurationSeconds)}",
                Runs = stat.Runs.Select(r => new RunVm
                {
                    Text = $"{ShortTime(r.StartTime)} → {ShortTime(r.EndTime)}　{FormatDuration(r.DurationSeconds)}",
                }).ToList(),
            };
        }
        foreach (var removed in upd.RemovedTasks)
        {
            byName.Remove(I18nMenu.Tr(removed));
        }
        TaskList.ItemsSource = byName.Values
            .OrderByDescending(vm => vm.Summary)
            .ToList();
    }

    /// <summary>离开页面停流（UserControl 无 OnNavigatedFrom，用 Unloaded）。</summary>
    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _loadGen++;
        _dayGen++;
        _trendCts?.Cancel();
        // Dispose 由在途 LoadTrendAsync 的 finally 负责。
        _stream?.Stop();
    }

    // ==================== 历史趋势 ====================

    /// <summary>趋势行（public：DataTemplate 反射绑定需要可访问）。</summary>
    public sealed record TrendVm(
        string DateLabel,
        double BarWidth,
        string ValueLabel,
        bool HasValue);

    /// <summary>趋势条形图最大像素宽（BarWidth 按占比换算）。</summary>
    private const double TrendBarMaxWidth = 420;

    /// <summary>加载全部日期的统计并渲染趋势（客户端逐日聚合，
    /// 与 Flutter 端同构——后端无 history 端点）。</summary>
    private async Task LoadTrendAsync(string config, int gen)
    {
        _trendCts?.Cancel();
        var cts = new CancellationTokenSource();
        _trendCts = cts;

        try
        {
            if (gen == _loadGen)
            {
                StatusText.Text = "趋势加载中…";
            }

            var rows = new List<(string Date, double Runtime, int Tasks, int Battles)>();
            foreach (var date in _dates)
            {
                cts.Token.ThrowIfCancellationRequested();
                var day = await OasStatsApi.GetDayAsync(config, date, cts.Token);
                if (day is null) continue;
                rows.Add((date, day.TotalRuntimeSeconds, day.TotalTaskRunCount, day.TotalBattleCount));
            }

            if (gen != _loadGen || ConfigSelector.SelectedItem as string != config) return;
            RenderTrend(rows);
            StatusText.Text = "";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (gen == _loadGen)
            {
                StatusText.Text = $"趋势加载失败：{ex.Message}";
                EmptyText.Visibility = Visibility.Visible;
                EmptyText.Text = $"趋势加载失败：{ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_trendCts, cts))
            {
                _trendCts = null;
            }

            cts.Dispose();
        }
    }

    private void RenderTrend(List<(string Date, double Runtime, int Tasks, int Battles)> rows)
    {
        var metric = (MetricSelector.SelectedItem as ComboBoxItem)?.Content as string ?? "运行时长";
        double max;
        Func<(string Date, double Runtime, int Tasks, int Battles), (double v, string label)> pick = metric switch
        {
            "任务次数" => (r => ((double)r.Tasks, $"{r.Tasks} 次")),
            "战斗场次" => (r => ((double)r.Battles, $"{r.Battles} 场")),
            _ => (r => (r.Runtime, FormatDuration(r.Runtime))),
        };
        var values = rows.Select(pick).ToList();
        max = values.Count == 0 ? 0 : values.Max(x => x.v);

        if (values.Count == 0)
        {
            TrendList.ItemsSource = null;
            EmptyText.Visibility = Visibility.Visible;
            EmptyText.Text = "暂无历史数据（后端还没有该脚本的统计）";
            return;
        }
        EmptyText.Visibility = Visibility.Collapsed;

        // 最小值 3px：避免 0 值时条完全不可见，看起来像没渲染
        TrendList.ItemsSource = rows.Zip(values, (r, v) => new TrendVm(
            DateLabel: r.Date,
            BarWidth: max > 0 ? Math.Max(3, v.v / max * TrendBarMaxWidth) : 3,
            ValueLabel: v.label,
            HasValue: v.v > 0)).ToList();
    }

    private async void MetricSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ConfigSelector.SelectedItem is string config && _dates.Count > 0)
        {
            await LoadTrendAsync(config, _loadGen);
        }
    }

    private void ClearTiles()
    {
        RuntimeTile.Text = "—";
        TaskCountTile.Text = "—";
        BattleCountTile.Text = "—";
    }

    /// <summary>"2026-10-23 01:40:40.259" → "01:40:40"。</summary>
    private static string ShortTime(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return raw;
        raw = raw.Trim();

        var spaceIndex = raw.LastIndexOf(' ');
        var timePart = spaceIndex >= 0 ? raw[(spaceIndex + 1)..] : raw;
        if (timePart.Length >= 8) return timePart[..8];

        if (DateTime.TryParseExact(
            timePart,
            ["H:mm:ss", "HH:mm:ss", "H:mm", "HH:mm"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var t))
        {
            return t.ToString("HH:mm:ss");
        }

        return timePart;
    }

    /// <summary>秒数 → "49分53秒" / "2时7分" / "49.9分"。</summary>
    private static string FormatDuration(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalHours >= 1)
        {
            return $"{(int)ts.TotalHours}时{ts.Minutes}分";
        }
        if (ts.TotalMinutes >= 1)
        {
            return $"{ts.Minutes}分{ts.Seconds}秒";
        }
        return $"{seconds:0.#}秒";
    }
}

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Text.RegularExpressions;
using System.Windows.Media;
using OASX.Services;

namespace OASX.Views;

/// <summary>实时日志页：SSE 流 + 启停控制。
/// 排版约定：页头（标题+连接状态）+ 工具条卡片 + 日志卡片（等宽字体、空态、自动滚动）。</summary>
public partial class LogPage : UserControl
{
    /// <summary>一行日志的着色分段（对齐 Flutter log_widget_content 配色）。</summary>
    public sealed class LogRow
    {
        public string Time { get; init; } = "";
        public string Level { get; init; } = "";
        public string Rest { get; init; } = "";
        public Brush LevelBrush { get; init; } = Brushes.Gray;
        /// <summary>级别权重：0=其他 1=INFO 2=WARNING 3=ERROR+CRITICAL</summary>
        public int Rank { get; init; }
        public string Raw { get; init; } = "";
    }

    /// <summary>解析一行日志为着色分段；解析失败整行进 Rest（不丢内容）。</summary>
    private static LogRow ParseLine(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return new LogRow { Rest = "", Raw = raw };

        var text = raw.TrimEnd();
        // 级别关键字定位（避免依赖列宽，日志格式会变）
        var m = Regex.Match(text,
            @"^(.*?)(INFO|WARNING|ERROR|CRITICAL|DEBUG)(.*)$");
        if (!m.Success)
        {
            return new LogRow { Rest = text, Raw = text, LevelBrush = Brushes.Gray, Rank = 0 };
        }

        // 原样保留前后缀：Run 拼回去必须与原始文本一字不差，否则字会黏在一起
        var prefix = m.Groups[1].Value;   // 日期 + 时间 + 文件行号 + 竖线 + 空格
        var level = m.Groups[2].Value;
        var suffix = m.Groups[3].Value;   // " | " + 正文

        var (brush, rank) = level switch
        {
            "INFO" => (new SolidColorBrush(Color.FromRgb(0x37, 0x6D, 0x88)), 1),
            "DEBUG" => (new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)), 0),
            "WARNING" => (new SolidColorBrush(Color.FromRgb(0xE6, 0xA7, 0x00)), 2),
            "ERROR" => (new SolidColorBrush(Color.FromRgb(0xD9, 0x3A, 0x3A)), 3),
            "CRITICAL" => (new SolidColorBrush(Color.FromRgb(0xD9, 0x3A, 0x3A)), 3),
            _ => (Brushes.Gray, 0),
        };

        return new LogRow
        {
            Time = prefix,
            Level = level,
            Rest = suffix,
            LevelBrush = brush,
            Rank = rank,
            Raw = raw,
        };
    }

    private readonly OasLogStream _stream = new();
    /// <summary>当前展示行（筛选后）。</summary>
    private readonly ObservableCollection<LogRow> _lines = [];
    /// <summary>全量行缓存（筛选切换时重建 _lines，不丢数据）。</summary>
    private readonly List<LogRow> _allRows = [];
    private int _historyGen;
    /// <summary>当前流连接代次；onStarted 经 WriteStreamConnectionId 单调递增写入，
    /// 重置时显式写 0。旧连接迟到事件按此过滤，卸载时置 0 全丢。
    /// UI 线程写、SSE 线程池读，读走 Volatile。</summary>
    private long _streamConnectionId;
    // volatile 只保证可见性、不保证读改写原子性：_linesHandler
    // 是普通委托字段（非事件），-= 展开为非原子的读-合并-写，
    // 不能靠原子性论证安全。安全来自线程约束：生产写入全在
    // UI 线程串行（Page_Unloaded、StartStreamForSelection 及其
    // catch→DetachLinesHandlerIfCurrent，await 续行回 UI 线程），
    // 订阅/摘除/赋值不并发；跨线程只有 DetachLinesHandlerIfCurrent
    // 的 ReferenceEquals 单读比对，volatile 保证该读即使被跨
    // 线程调用（回归测试 ⑥ 在后台线程执行迟到摘除）也看到
    // 最新写，不依赖调用方线程的 happens-before 巧合。
    private volatile Action<long, string[]>? _linesHandler;
    private Action<long, string>? _statusHandler;

    /// <summary>用户手动向上滚动时暂停自动跟随（滚回底部自动恢复）。</summary>
    private bool _followTail = true;

    public LogPage()
    {
        InitializeComponent();
        LogList.ItemsSource = _lines;
        _lines.CollectionChanged += (_, _) => UpdateLogMeta();
        EnsureStatusHandler();
        _ = LoadAsync();

        // 账号切换 → 日志页跟着换脚本
        var ctx = GlobalAccountContext.Instance;
        ctx.CurrentChanged += OnAccountChanged;
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
    }

    /// <summary>订阅状态事件（幂等）：构造与重 Loaded 共用，
    /// 页面缓存重显时 handler 已在 Unloaded 摘除，须在此恢复。</summary>
    private void EnsureStatusHandler()
    {
        if (_statusHandler is not null) return;
        _statusHandler = (connectionId, s) =>
        {
            // 连接代次门：旧连接迟到状态不回写新连接的状态文本；
            // _historyGen 门再挡切脚本后排队中的回调。
            if (connectionId != Volatile.Read(ref _streamConnectionId)) return;
            var gen = _historyGen;
            Dispatcher.BeginInvoke(() =>
            {
                if (gen == _historyGen && connectionId == Volatile.Read(ref _streamConnectionId)) SetStatus(s);
            });
        };
        _stream.StatusChanged += _statusHandler;
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureStatusHandler();
        // 与 ActivityPage/StatisticsPage 同口径：Loaded 内以 -=/+=
        // 幂等重订阅账号切换（Unloaded 已摘除，缓存页重显须恢复）。
        var ctx = GlobalAccountContext.Instance;
        ctx.CurrentChanged -= OnAccountChanged;
        ctx.CurrentChanged += OnAccountChanged;
        // 首次 Loaded 时 LoadAsync 可能尚未选出脚本（SelectedItem
        // 为 null），由 SelectionChanged 启动流，此处不动作；
        // 缓存页重显时流已在 Unloaded 停止，按当前选中重启。
        // 重显整表重拉历史：Unloaded 期间增量已错过，历史是
        // 唯一补齐途径，清空重拉为预期行为。
        if (ScriptSelector.SelectedItem is string && !_stream.IsRunning)
        {
            StartStreamForSelection();
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        GlobalAccountContext.Instance.CurrentChanged -= OnAccountChanged;
        if (_linesHandler is not null)
        {
            _stream.LinesReceived -= _linesHandler;
            _linesHandler = null;
        }
        if (_statusHandler is not null)
        {
            _stream.StatusChanged -= _statusHandler;
            _statusHandler = null;
        }
        _historyGen++;
        ResetStreamConnectionId();
        _stream.Stop();
    }

    private async Task LoadAsync()
    {
        try
        {
            var configs = await OasApi.GetConfigListAsync();
            ScriptSelector.ItemsSource = configs;
            if (configs.Count == 0) return;

            // 优先跟随全局选中账号的调度器，而不是永远取列表第一个
            // （否则用户在仪表盘选了 oas1，这里却显示"契灵"的日志）
            var wanted = GlobalAccountContext.Instance.Current?.Config;
            var idx = wanted is null ? -1 : configs.IndexOf(wanted);
            ScriptSelector.SelectedIndex = idx >= 0 ? idx : 0;
        }
        catch (Exception ex)
        {
            SetStatus($"后端连接失败：{ex.Message}");
            SetConn(false);
        }
    }

    /// <summary>全局账号切换时同步切换日志页的脚本选择。</summary>
    private void OnAccountChanged(AccountEntry? entry)
    {
        if (entry is null) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => OnAccountChanged(entry));
            return;
        }
        if (ScriptSelector.ItemsSource is not IEnumerable<string> items) return;
        var list = items.ToList();
        var idx = list.IndexOf(entry.Config);
        if (idx >= 0 && ScriptSelector.SelectedIndex != idx)
        {
            ScriptSelector.SelectedIndex = idx;
        }
    }

    private void ScriptSelector_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        StartStreamForSelection();
    }

    /// <summary>重置流连接代次为 0（显式失效，非代次回退）：卸载与
    /// 重启动前调用，旧连接迟到事件按 0 全丢。生产重置路径与回归
    /// 测试共用此法，防测试镜像生产写法漂移。</summary>
    private void ResetStreamConnectionId() => Volatile.Write(ref _streamConnectionId, 0);

    /// <summary>单调递增写入流连接代次，避免迟到的旧代次回调覆盖新代次。</summary>
    private void WriteStreamConnectionId(long id)
    {
        // onStarted 回调与重置写 0 均在 UI 线程，但 SSE 线程池只读；
        // 单调写防快速切换脚本时旧 Start 的迟到回调把新代次覆盖回旧值。
        // 重置写 0 走 Volatile.Write，不经此法；0 是显式失效，不是代次回退。
        while (true)
        {
            var current = Volatile.Read(ref _streamConnectionId);
            if (id <= current) return;
            if (Interlocked.CompareExchange(ref _streamConnectionId, id, current) == current) return;
        }
    }

    /// <summary>摘除 LinesReceived 订阅（代次守卫）：仅当字段仍指向
    /// 入参 handler 时才摘除。旧代次 Start 失败的 catch 若无条件
    /// 摘除，会把新代次已挂上的 handler 一并摘掉致日志静默丢失；
    /// 实例同一性比对保证只摘自己挂的那份。</summary>
    private void DetachLinesHandlerIfCurrent(Action<long, string[]> handler)
    {
        if (!ReferenceEquals(_linesHandler, handler)) return;
        _stream.LinesReceived -= handler;
        _linesHandler = null;
    }

    /// <summary>按当前选中脚本（重）启动日志流：停旧流、清列表、
    /// 拉历史、订阅增量。SelectionChanged 与缓存页重 Loaded 共用。
    /// 线程归属：入口均为 UI 线程事件；方法内 await 未用
    /// ConfigureAwait(false)，续行回 UI 线程，故 Stop/Start 全部
    /// 在 UI 线程串行执行，满足 OasLogStream 的归属线程契约
    /// （运行中跨线程 Start 会抛）。新增 await 时须保持此口径。</summary>
    private async void StartStreamForSelection()
    {
        if (ScriptSelector.SelectedItem is not string script) return;
        var gen = ++_historyGen;
        _stream.Stop();
        ResetStreamConnectionId();
        if (_linesHandler is not null)
        {
            _stream.LinesReceived -= _linesHandler;
            _linesHandler = null;
        }
        _lines.Clear();
        _allRows.Clear();
        UpdateLogMeta();
        try
        {
            var history = await OasApi.GetLogHistoryAsync(script);
            if (gen != _historyGen) return;
            if (history?.Lines is { Count: > 0 } lines)
            {
                foreach (var line in lines)
                {
                    var row = ParseLine(line.Text);
                    _allRows.Add(row);
                    if (PassesFilter(row)) _lines.Add(row);
                }
            }
            SetConn(true);
        }
        catch (Exception ex)
        {
            if (gen != _historyGen) return;
            SetStatus($"历史日志加载失败：{ex.Message}");
            SetConn(false);
        }

        if (gen != _historyGen) return;
        // 本次订阅先存局部变量：Start 失败的 catch 只摘这一份，
        // 不误摘新代次已挂上的 handler（见 DetachLinesHandlerIfCurrent）。
        Action<long, string[]> linesHandler = (connectionId, lines) =>
        {
            if (connectionId == Volatile.Read(ref _streamConnectionId)) OnLinesReceived(lines, gen);
        };
        _linesHandler = linesHandler;
        _stream.LinesReceived += linesHandler;
        // 代次经 onStarted 在后台任务启动前同步单调写入：首批事件
        // 派发时字段已就绪，且旧代次回调不会覆盖新代次。
        try
        {
            _stream.Start(script, WriteStreamConnectionId);
        }
        catch (Exception ex)
        {
            // async void 中 Start 重抛的异常若不捕获会成为未观察异常；
            // onStarted 回滚后流保持未运行，记录并提示即可。
            // 启动失败即摘除本次订阅：失败后到下次启动之间 handler 不挂在
            // 未运行流上，失败重试不会重复订阅/重复处理；代次守卫防误删
            // 新代次 handler。
            DetachLinesHandlerIfCurrent(linesHandler);
            if (gen == _historyGen)
            {
                SetStatus($"日志流启动失败：{ex.Message}");
                SetConn(false);
            }
            return;
        }
        try
        {
            await RefreshStateAsync(script, gen);
        }
        catch (Exception ex)
        {
            // 状态刷新失败不成为 async void 未观察异常；流本身已启动，
            // 仅提示状态可能过期。
            if (gen == _historyGen) SetStatus($"状态刷新失败：{ex.Message}");
        }
        if (gen == _historyGen) ScrollToEnd();
    }

    private void OnLinesReceived(string[] lines, int gen)
    {
        // SSE 循环跑在线程池（OasLogStream.Start 用 Task.Run 启动），
        // 这里必须封送回 UI 线程——WPF 的 Dispatcher。
        Dispatcher.BeginInvoke(() =>
        {
            if (gen != _historyGen) return;
            foreach (var raw in lines)
            {
                var row = ParseLine(raw);
                _allRows.Add(row);
                if (PassesFilter(row)) _lines.Add(row);
            }
            // 上限保护：全量与展示同步裁剪
            while (_allRows.Count > 3000) _allRows.RemoveAt(0);
            while (_lines.Count > 2000) _lines.RemoveAt(0);
            if (_followTail)
            {
                ScrollToEnd();
            }
        });
    }

    private async Task RefreshStateAsync(string script, int gen)
    {
        try
        {
            var state = await OasApi.GetScriptStateAsync(script);
            if (gen != _historyGen) return;
            StartButton.IsEnabled = !IsRunningState(state?.State);
            StopButton.IsEnabled = IsRunningState(state?.State);
            if (state is not null) SetStatus($"状态：{state.State}");
        }
        catch
        {
            // 状态查询失败不阻塞页面
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (ScriptSelector.SelectedItem is not string script) return;
        var gen = _historyGen;
        StartButton.IsEnabled = false;
        try
        {
            var (ok, body) = await OasApi.StartScriptAsync(script);
            if (gen == _historyGen) SetStatus(ok ? "已发送启动" : $"启动失败：{body}");
            await RefreshStateAsync(script, gen);
        }
        catch (Exception ex)
        {
            if (gen == _historyGen)
            {
                SetStatus($"启动失败：{ex.Message}");
                StartButton.IsEnabled = true;
            }
        }
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (ScriptSelector.SelectedItem is not string script) return;
        var gen = _historyGen;
        StopButton.IsEnabled = false;
        try
        {
            var (ok, body) = await OasApi.StopScriptAsync(script);
            if (gen == _historyGen) SetStatus(ok ? "已发送停止" : $"停止失败：{body}");
            await RefreshStateAsync(script, gen);
        }
        catch (Exception ex)
        {
            if (gen == _historyGen)
            {
                SetStatus($"停止失败：{ex.Message}");
                StopButton.IsEnabled = true;
            }
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _lines.Clear();
        _followTail = true;
    }

    /// <summary>滚动到末尾（等待布局完成后执行，否则 ScrollIntoView 可能无效）。</summary>
    private void ScrollToEnd()
    {
        if (_lines.Count == 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            var last = _lines[^1];
            LogList.ScrollIntoView(last);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>用户滚动：离开底部就暂停跟随，回到底部恢复。</summary>
    private void LogList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeight <= 0)
        {
            return;
        }
        var atBottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 8;
        _followTail = atBottom || AutoScrollSwitch.IsChecked == true;
    }

    /// <summary>日志数量与空态。</summary>
    /// <summary>当前筛选所需的最低级别（0=全部 2=警告+ 3=仅错误）。</summary>
    private int _minRank;

    private bool PassesFilter(LogRow row) => row.Rank >= _minRank;

    private void LevelFilter_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        // 全部=0 / 警告+错误=2 / 仅错误=3
        _minRank = LevelFilter?.SelectedIndex switch
        {
            1 => 2,
            2 => 3,
            _ => 0,
        };
        ApplyFilter();
    }

    /// <summary>按当前筛选重建展示集合（保留滚动位置语义：跟到底部）。</summary>
    private void ApplyFilter()
    {
        if (_allRows.Count == 0) return;
        var filtered = _minRank == 0 ? _allRows : _allRows.Where(PassesFilter).ToList();
        _lines.Clear();
        foreach (var row in filtered) _lines.Add(row);
        if (_followTail) ScrollToEnd();
        UpdateLogMeta();
    }

    private void UpdateLogMeta()
    {
        EmptyText.Visibility = _lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_lines.Count == 0)
        {
            LineCountText.Text = "";
            EmptyText.Text = _minRank == 0
                ? "暂无日志输出——启动任务后在此实时显示"
                : "当前筛选条件下没有匹配的日志";
            return;
        }
        EmptyText.Text = "暂无日志输出——启动任务后在此实时显示";
        LineCountText.Text = _minRank == 0
            ? $"{_lines.Count:N0} 行"
            : $"{_lines.Count:N0} / {_allRows.Count:N0} 行（已筛选）";
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void SetConn(bool ok)
    {
        ConnDot.Fill = new SolidColorBrush(ok
            ? Color.FromRgb(0x16, 0xA3, 0x4A)
            : Color.FromRgb(0xDC, 0x45, 0x45));
    }

    /// <summary>脚本是否处于运行态（大小写不敏感，兼容 RUNNING/running）。</summary>
    private static bool IsRunningState(string? state) =>
        state is not null && state.Equals("running", StringComparison.OrdinalIgnoreCase);
}

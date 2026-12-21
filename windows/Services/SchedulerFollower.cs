using System.IO;
using System.Text;

namespace OASX.Services;

/// <summary>
/// 调度器跟随器：同一角色的多个调度器（config）各持一条 WebSocket，
/// 仪表盘只显示"正在运行的那个"。
///
/// 背景：同一角色在 oas1/御灵/契灵… 下各有一份配置（同一模拟器的不同
/// 任务组合，同时只跑一个）。此前仪表盘只连 canonical（资产数据最新的
/// config），用户启动其它调度器后仪表盘纹丝不动——数据新旧与运行状态
/// 无关。规则：
/// - 任一调度器 RUNNING → 跟随它（按绑定顺序取第一个），并记住为粘性目标；
/// - 全部空闲 → 跟随粘性目标（本次会话最后在跑的），从没跑过回退 canonical；
/// - 只转发 active 调度器的状态/队列，切换时通知页面重载按 config 的数据
///   （今日统计、设备、绘卷徽标）。
/// 纯逻辑类，不碰 UI；粘性只在会话内有效（不持久化——重启后"上次在跑"
/// 已无从考证，canonical 是合理的默认）。
/// </summary>
public sealed class SchedulerFollower : IDisposable
{
    private readonly object _gate = new();

    /// <summary>仅供回归测试在 OnState 两段锁之间注入 Rebind，
    /// 验证过期冲突不回推；生产恒为 null。</summary>
    private static Action? OnStateBetweenSegmentsForTest;
    private Dictionary<string, OasScriptSocket> _sockets = [];
    private List<string> _bindOrder = [];
    private readonly HashSet<string> _running = [];
    private readonly Dictionary<string, string?> _serials = [];
    private IReadOnlyList<string> _conflicts = [];
    // 订阅方最后一次实际收到的冲突集合。OnState 第一段锁可能已把 _conflicts
    // 算出为 [] 但通知要等第二段锁复验后才发出；若期间 Rebind 按 _conflicts
    // 判定，会误以为订阅方已收到清空而漏发 ConflictChanged([])。故统一以
    // 本字段跟踪已通知态：Rebind/Unbind 清空时据此决定是否需要补发清空通知。
    private IReadOnlyList<string> _notifiedConflicts = [];
    private string? _sticky;
    private string _canonical = "";
    private string _active = "";
    private bool _disposed;

    /// <summary>当前跟随的调度器（全部空闲时为粘性目标或 canonical）。</summary>
    public string ActiveConfig
    {
        get { lock (_gate) return _active; }
    }

    /// <summary>ActiveConfig 对应的 socket（未绑定或已释放时为 null）。</summary>
    public OasScriptSocket? ActiveSocket
    {
        get
        {
            lock (_gate)
            {
                return _active.Length > 0 ? _sockets.GetValueOrDefault(_active) : null;
            }
        }
    }

    /// <summary>当前是否绑定了任何调度器。</summary>
    public bool IsBound
    {
        get { lock (_gate) return _sockets.Count > 0; }
    }

    /// <summary>绑定列表或 canonical 变化时通知（页面重取 Schedulers 比对）。</summary>
    public event Action? EffectiveConfigChanged;

    /// <summary>active 调度器的 {"state":…} 消息，附带来源 config——
    /// 状态归属在锁内判定并随事件传出，订阅方不得事后用 ActiveSocket 猜来源。</summary>
    public event Action<string, string>? StateReceived;
    public event Action<IReadOnlyList<string>>? ConflictChanged;

    /// <summary>当前同设备冲突的调度器。</summary>
    public IReadOnlyList<string> Conflicts
    {
        get { lock (_gate) return _conflicts; }
    }

    /// <summary>active 调度器的 {"schedule":…} 消息，附带来源 config。</summary>
    public event Action<string, ScheduleData>? ScheduleReceived;

    /// <summary>active 调度器的连接状态文案（诊断用），附带来源 config。</summary>
    public event Action<string, string>? StatusChanged;

    /// <summary>绑定该角色的全部调度器。列表内容与已绑定一致时为幂等。
    /// 变化时整组重建（旧 socket 全部 Stop），运行态清零；粘性仅在
    /// 新列表仍包含它时保留——换账号后粘性指向旧账号独有的调度器
    /// 没有意义（canonical 才是该账号的合理默认）。</summary>
    public void Rebind(IReadOnlyList<string> schedulers, string canonical)
    {
        List<OasScriptSocket> retire = [];
        List<string> ordered;
        var orderOnly = false;
        var conflictsCleared = false;
        lock (_gate)
        {
            if (_disposed) return;
            ordered = schedulers.Distinct().ToList();
            var sameSet = new HashSet<string>(_bindOrder).SetEquals(ordered);
            if (sameSet && _canonical == canonical && _bindOrder.SequenceEqual(ordered)) return;
            if (sameSet)
            {
                // 集合未变（仅顺序或 canonical 变化）：socket 按 config 持有，
                // 不重建，只更新绑定顺序与 canonical 后重算 active。
                _bindOrder = ordered;
                _canonical = canonical;
                orderOnly = true;
            }
            else
            {
                Log($"Rebind: {string.Join(",", ordered)} canonical={canonical} (旧 sticky={_sticky})");
                conflictsCleared = _notifiedConflicts.Count > 0;
                retire = _sockets.Values.ToList();
                _sockets = [];
                _bindOrder = ordered;
                _running.Clear();
                _serials.Clear();
                _conflicts = [];
                _notifiedConflicts = [];
                _canonical = canonical;
                _active = "";
                if (_sticky is not { Length: > 0 } || !ordered.Contains(_sticky)) _sticky = null;
                foreach (var config in ordered)
                {
                    var socket = new OasScriptSocket();
                    var captured = config;
                    socket.StructuredStateReceived += state => OnState(captured, socket, state);
                    socket.ScheduleReceived += sched => OnSchedule(captured, socket, sched);
                    socket.StatusChanged += status => OnStatus(captured, socket, status);
                    _sockets[config] = socket;
                }
            }
        }
        if (orderOnly)
        {
            ComputeActive();
            return;
        }
        foreach (var socket in retire) socket.Stop();
        foreach (var config in ordered)
        {
            lock (_gate)
            {
                if (_sockets.TryGetValue(config, out var socket)) socket.Start(config);
            }
        }
        ComputeActive();
        // 重建清空了冲突集合：通知订阅方解除冲突标志（否则换账号后启停按钮持续禁用）。
        if (conflictsCleared) ConflictChanged?.Invoke([]);
    }

    /// <summary>解除全部绑定（页面卸载/清空账号）。</summary>
    public void Unbind()
    {
        List<OasScriptSocket> retire;
        lock (_gate)
        {
            if (_sockets.Count == 0 && _active.Length == 0) return;
            retire = _sockets.Values.ToList();
            _sockets = [];
            _bindOrder = [];
            _running.Clear();
            _serials.Clear();
            _conflicts = [];
            _notifiedConflicts = [];
            _sticky = null;
            _canonical = "";
            _active = "";
        }
        foreach (var socket in retire) socket.Stop();
        ConflictChanged?.Invoke([]);
        EffectiveConfigChanged?.Invoke();
    }

    /// <summary>粘性目标（诊断与测试用）：本次会话最后在跑的调度器，可能为 null。</summary>
    public string? StickyConfig
    {
        get { lock (_gate) return _sticky; }
    }

    /// <summary>当前绑定的全部调度器（排序后快照，诊断与测试用）。</summary>
    public IReadOnlyList<string> BoundSchedulers
    {
        get { lock (_gate) return _sockets.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(); }
    }

    private void OnState(string config, OasScriptSocket sender, SchedulerState state)
    {
        var isRunning = state.State.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<string> conflicts;
        bool changed;
        lock (_gate)
        {
            if (!_sockets.TryGetValue(config, out var current) || !ReferenceEquals(current, sender)) return;
            _serials[config] = state.Serial;
            if (isRunning) _running.Add(config); else _running.Remove(config);
            conflicts = ComputeConflictsLocked();
            // 复验、计算与赋值同一把锁内完成：Rebind 落在锁外间隙时旧冲突不会写回。
            changed = !_conflicts.SequenceEqual(conflicts);
            _conflicts = conflicts;
        }
        Log($"OnState {config} state={state.State} serial={state.Serial ?? "?"} isRunning={isRunning}");
        OnStateBetweenSegmentsForTest?.Invoke();
        ComputeActive();
        bool forward;
        bool notifyConflict;
        IReadOnlyList<string> currentConflicts;
        lock (_gate)
        {
            var stillCurrent = _sockets.TryGetValue(config, out var current)
                && ReferenceEquals(current, sender);
            forward = stillCurrent && _active == config;
            currentConflicts = _conflicts;
            // 第二段锁复验：Rebind 已在间隙清空冲突并发出清空通知时，
            // 本次捕获的过期 conflicts 不得再推给订阅方；状态未被
            // 改动（仍与捕获值相等）才按当前快照通知。
            notifyConflict = stillCurrent && changed && _conflicts.SequenceEqual(conflicts);
            if (notifyConflict) _notifiedConflicts = currentConflicts;
        }
        if (forward) StateReceived?.Invoke(config, state.State);
        if (notifyConflict) ConflictChanged?.Invoke(currentConflicts);
    }

    private IReadOnlyList<string> ComputeConflictsLocked() =>
        _running
            .Where(config => _serials.TryGetValue(config, out var serial) && !string.IsNullOrWhiteSpace(serial))
            .GroupBy(config => _serials[config]!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group.OrderBy(config => config, StringComparer.OrdinalIgnoreCase))
            .OrderBy(config => config, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>跟随器诊断日志（account_follower.log，LogPaths 同目录）。</summary>
    private static void Log(string msg)
    {
        if (OasSettings.Get("diagLog", "false") != "true") return;
        try
        {
            File.AppendAllText(
                Path.Combine(LogPaths.Dir, "account_follower.log"),
                $"{DateTime.Now:HH:mm:ss} {msg}\n");
        }
        catch
        {
            // 日志失败不影响功能
        }
    }

    private void OnSchedule(string config, OasScriptSocket sender, ScheduleData sched)
    {
        bool forward;
        lock (_gate)
        {
            forward = _sockets.TryGetValue(config, out var current)
                && ReferenceEquals(current, sender)
                && _active == config;
        }
        if (forward) ScheduleReceived?.Invoke(config, sched);
    }

    private void OnStatus(string config, OasScriptSocket sender, string status)
    {
        bool forward;
        lock (_gate)
        {
            forward = _sockets.TryGetValue(config, out var current)
                && ReferenceEquals(current, sender)
                && _active == config;
        }
        if (forward) StatusChanged?.Invoke(config, status);
    }

    /// <summary>选择状态机：任一 RUNNING → 按绑定顺序第一个（记粘性）；
    /// 全部空闲 → 粘性 ?? canonical；什么都没有 → 空串。active 变化才发通知。</summary>
    private void ComputeActive()
    {
        string next;
        string runningSnapshot;
        string? stickySnapshot;
        string canonicalSnapshot;
        lock (_gate)
        {
            next = _running.Count > 0
            ? _bindOrder.FirstOrDefault(_running.Contains) ?? _sticky ?? _canonical
            : _sticky ?? _canonical;
            if (next == _active) return;
            _active = next;
            if (_running.Count > 0) _sticky = next;
            runningSnapshot = string.Join(",", _running);
            stickySnapshot = _sticky;
            canonicalSnapshot = _canonical;
        }
        Log($"ComputeActive -> {next} (running=[{runningSnapshot}] sticky={stickySnapshot} canonical={canonicalSnapshot})");
        EffectiveConfigChanged?.Invoke();
    }

    public void Dispose()
    {
        List<OasScriptSocket> retire;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            retire = _sockets.Values.ToList();
            _sockets = [];
        }
        foreach (var socket in retire) socket.Stop();
    }
}

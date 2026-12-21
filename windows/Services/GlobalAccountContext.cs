using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>账号条目：资源数据的归属地址 = (调度器, role_key) 对。
/// ⚠️ 数据模型实测（probe/account_model_audit.py）：同一 role_key 可出现在
/// 多个调度器下，一个调度器可有多个角色——多对多。因此账号的全局标识
/// 是 (Config, RoleKey) 二元组，role_key 单独不构成数据地址。</summary>
public sealed record AccountEntry(
    string Config, string RoleKey, string Name, int Level,
    string ServerName, string ShortId, List<string> Dates,
    string LatestDate = "", List<string>? Configs = null)
{
    /// <summary>展示名：角色 Lv 等级 · 区服（调度器作次要信息由 UI 决定是否带出）。</summary>
    public string DisplayName => $"{Name} Lv{Level} · {ServerName}";

    /// <summary>该角色数据出现过的全部目录（含采集器的 "device"）。</summary>
    public IReadOnlyList<string> SourceConfigs => Configs ?? [Config];

    /// <summary>第一个真实调度器（排除 "device" 这类非 config 目录）——
    /// 启停/棋盘等按调度器操作的场景用。</summary>
    public string PrimaryScheduler =>
        SourceConfigs.FirstOrDefault(c => c != "device") ?? Config;
}

/// <summary>
/// 全局账号上下文（规范 3.1）：统一枚举所有调度器下的账号、持有当前选中、
/// 切换事件、加载/错误状态。各账号数据页面订阅本上下文，不再各自维护选择状态。
/// </summary>
public sealed class GlobalAccountContext
{
    public static GlobalAccountContext Instance { get; } = new();

    /// <summary>当前账号持久化键：'config|roleKey'。</summary>
    private const string CurrentAccountKey = "currentAccount";

    /// <summary>全部账号（跨调度器扁平化）。</summary>
    public IReadOnlyList<AccountEntry> Accounts => _accounts;
    private List<AccountEntry> _accounts = [];

    /// <summary>当前账号。</summary>
    public AccountEntry? Current { get; private set; }

    public bool IsLoading { get; private set; }
    public bool HasLoaded { get; private set; }
    public string? Error { get; private set; }

    internal int AuthVersion { get; private set; }
    internal (string Label, string Message)? AuthFailure { get; private set; }
    private readonly object _loadGate = new();
    private volatile Task? _loadTask;

    public void ResetForAuthChange()
    {
        bool clearSelection;
        lock (_loadGate)
        {
            AuthVersion++;
            // 清空选择时，部分页面的同步回调会尝试重新加载，不能由它们启动新一轮。
            _loadTask = Task.CompletedTask;
            _accounts = [];
            IsLoading = HasLoaded = false;
            Error = null;
            AuthFailure = null;
            try
            {
                if (Current is null && !OasSettings.Set(CurrentAccountKey, ""))
                    Diag("ResetForAuthChange: 清除账号键落盘失败，重启后可能恢复旧账号");
            }
            finally
            {
                _loadTask = null;
            }
            clearSelection = Current is not null;
        }
        // SetCurrent 会触发 CurrentChanged 订阅者（页面同步回调），
        // 必须在锁外执行——回调可能重入 LoadAccountsAsync。
        if (clearSelection) SetCurrent(null);
    }

    internal static bool IsAuthFailure(Exception ex) => ex is HttpRequestException
        { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };

    internal static (string Label, string Message) DescribeAuthFailure(HttpRequestException ex) =>
        ex.StatusCode == HttpStatusCode.Forbidden
            ? ("无权限", "无权限访问此后端，请检查账号权限")
            : OasAuthStore.HasToken
                ? ("凭据失效", "配对凭据失效，请在设置中重新配对")
                : ("未配对", "尚未配对，请在设置中与后端配对");

    /// <summary>把请求异常翻译成单行可读原因（鉴权失败与网络错误分开）。</summary>
    internal static string DescribeOpFailure(Exception ex) => ex switch
    {
        HttpRequestException http when IsAuthFailure(http) => DescribeAuthFailure(http).Message,
        HttpRequestException { StatusCode: { } code } => $"后端返回 HTTP {(int)code}",
        InvalidDataException => "响应超过大小上限",
        OperationCanceledException => "请求超时",
        _ => $"后端未响应：{ex.Message}",
    };

    /// <summary>账号列表加载完成（成功或失败后触发一次）。</summary>
    public event Action? AccountsLoaded;

    /// <summary>当前账号变化（含切到 null）。</summary>
    public event Action<AccountEntry?>? CurrentChanged;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>后端启动期间保留有界重试，最终失败交给页面显示。</summary>
    private async Task<List<string>> LoadConfigsWithRetryAsync(Task flight)
    {
        await App.BackendStartup;
        for (var i = 0; _loadTask == flight; i++)
        {
            try
            {
                var configs = await OasApi.GetConfigListAsync();
                if (configs.Count > 0 || i == 2) return configs;
            }
            catch (Exception ex) when (i < 2 && !IsAuthFailure(ex))
            {
                // 后端可能仍在启动；认证失败则交由调用方立即提示。
            }
            if (_loadTask == flight) await Task.Delay(2000);
        }
        return [];
    }

    /// <summary>显式刷新；正在加载或通知完成事件时，所有调用共享同一轮任务。</summary>
    public Task LoadAccountsAsync()
    {
        TaskCompletionSource completion;
        lock (_loadGate)
        {
            if (_loadTask is not null) return _loadTask;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _loadTask = completion.Task;
            IsLoading = true;
            Error = null;
        }
        _ = CompleteLoadAsync(completion);
        return completion.Task;
    }

    private async Task CompleteLoadAsync(TaskCompletionSource completion)
    {
        var flight = completion.Task;
        List<AccountEntry>? accounts = null;
        string? error;
        (string Label, string Message)? auth = null;
        try
        {
            (accounts, error) = await LoadAccountsCoreAsync(flight);
        }
        catch (HttpRequestException ex) when (IsAuthFailure(ex))
        {
            auth = DescribeAuthFailure(ex);
            error = auth.Value.Message;
        }
        catch (Exception ex)
        {
            error = $"账号加载失败：{ex.Message}";
        }

        // 锁内只做状态提交，回调一律收集后在锁外发——
        // AccountsLoaded/CurrentChanged 的订阅者（页面）会重入
        // LoadAccountsAsync/ResetForAuthChange，在锁内执行会自锁或半更新。
        // ⚠️ _loadTask 在通知全部发完前保持占位：回调里的
        // LoadAccountsAsync 看到 _loadTask 非空就共享本轮而不是开新一轮，
        // 否则通知 → 回调 → 重载 → 再通知会无限递归（旧版锁内执行的
        // 隐式保护，移出锁后必须显式保留）。
        List<Action>? notifications = null;
        AccountEntry? reconcileTarget = null;
        Exception? commitFailure = null;
        lock (_loadGate)
        {
            try
            {
                if (_loadTask != flight) return;
                Error = error;
                AuthFailure = auth;
                IsLoading = false;
                HasLoaded = true;
                if (accounts is not null)
                {
                    _accounts = accounts;
                    // 锁内只算出目标；SetCurrent（触发 CurrentChanged 订阅者）
                    // 在锁外执行。
                    reconcileTarget = ComputeReconcileTarget();
                }
                notifications = [.. AccountsLoaded?.GetInvocationList().Cast<Action>() ?? []];
            }
            catch (Exception ex)
            {
                commitFailure = ex;
                completion.TrySetException(ex);
            }
            finally
            {
                completion.TrySetResult();
            }
        }
        if (commitFailure is not null)
        {
            lock (_loadGate)
            {
                if (_loadTask == flight) _loadTask = null;
            }
            return;
        }
        var versionAtNotify = AuthVersion;
        // 先提交账号选择（若目标与当前不同会触发一次 CurrentChanged），
        // 再发完成通知；AuthVersion 变化说明期间发生了重置，全部作废。
        if (reconcileTarget is not null && AuthVersion == versionAtNotify)
            SetCurrent(reconcileTarget);
        try
        {
            foreach (var notify in notifications)
            {
                if (AuthVersion != versionAtNotify) break;
                InvokeOnUi(notify);
            }
        }
        finally
        {
            // 通知链结束才释放占位；期间 ResetForAuthChange 已把
            // _loadTask 换成 CompletedTask，此处不得覆盖新一轮的占位。
            lock (_loadGate)
            {
                if (_loadTask == flight) _loadTask = null;
            }
        }
    }

    /// <summary>确保事件订阅者回到 WPF UI 线程执行；已在 UI 线程或无 Dispatcher 时同步执行。</summary>
    private static void InvokeOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(action);
        }
        else
        {
            action();
        }
    }

    private async Task<(List<AccountEntry>? Accounts, string? Error)> LoadAccountsCoreAsync(Task flight)
    {
        // 冷启动纪律：后端就绪前不发任何请求（StartupOrdering 断言）。
        await App.BackendStartup;
        if (_loadTask != flight) return (null, null);

        // 账号枚举走聚合端点（含采集器的 device 目录）：采集按设备挂载后
        // 采样可能落在非 config 目录，按调度器枚举会漏掉今天的数据
        // （绘卷徽标消失的最后一环）。旧端点仍按调度器枚举，作为聚合
        // 端点不可用（旧后端）时的回退。
        List<OasResourceApi.AggregatedRole>? aggregated = null;
        try
        {
            aggregated = await OasResourceApi.GetAccountsAsync();
        }
        catch (Exception ex) when (!IsAuthFailure(ex))
        {
            // 聚合端点不可用（旧后端）：走逐调度器回退
        }
        if (_loadTask != flight) return (null, null);

        if (aggregated is not null)
        {
            // 跳过后端异常数据，避免生成幽灵账号。
            var aggregatedAccounts = aggregated
                .Where(a => a is not null && a.Role is not null &&
                    !string.IsNullOrWhiteSpace(a.RoleKey) &&
                    !string.IsNullOrWhiteSpace(a.ConfigName))
                .Select(a => new AccountEntry(
                    a.ConfigName, a.RoleKey, a.Role?.Name ?? "", a.Role?.Level ?? 0,
                    a.Role?.ServerName ?? "", a.Role?.ShortId ?? "", a.Dates ?? [],
                    (a.Dates ?? []).FirstOrDefault() ?? "",
                    a.Configs is { Count: > 0 } ? a.Configs : [a.ConfigName])).ToList();
            var aggregatedFiltered = aggregated.Count - aggregatedAccounts.Count;
            if (aggregatedFiltered > 0)
            {
                Diag($"聚合账号数据过滤 {aggregatedFiltered} 条异常条目");
            }
            if (aggregatedAccounts.Count > 0 || aggregated.Count == 0)
            {
                return (aggregatedAccounts, null);
            }
            // 聚合端点返回了数据却全被过滤：视为端点异常，落到逐调度器回退。
            Diag("聚合账号数据全部被过滤，回退逐调度器枚举");
        }

        // 回退：逐调度器枚举 + 按身份合并 Dates
        var configs = await LoadConfigsWithRetryAsync(flight);
        if (_loadTask != flight) return (null, null);
        var results = await Task.WhenAll(configs.Select(async config =>
        {
            try
            {
                var roles = await OasResourceApi.GetRolesAsync(config);
                return (Config: config, Roles: roles, Error: (string?)null);
            }
            catch (Exception ex) when (!IsAuthFailure(ex))
            {
                return (Config: config, Roles: new List<OasResourceApi.RoleInfo>(),
                    Error: (string?)$"{config}: {ex.Message}");
            }
        }));
        var errors = results.Where(r => r.Error is not null).Select(r => r.Error!);
        var error = string.Join("; ", errors);
        if (results.Length > 0 && results.All(r => r.Error is not null)) return (null, error);

        // 跳过后端异常数据，避免生成幽灵账号。
        var rawRoleCount = results.Sum(r => r.Roles?.Count ?? 0);
        var accounts = results
            .Where(r => !string.IsNullOrWhiteSpace(r.Config))
            .SelectMany(r => (r.Roles ?? [])
                .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.RoleKey))
                .Select(x => new AccountEntry(
                    r.Config, x.RoleKey, x.Name ?? "", x.Level,
                    x.ServerName ?? "", x.ShortId ?? "", x.Dates ?? [],
                    (x.Dates ?? []).FirstOrDefault() ?? ""))).ToList();
        var filteredRoles = rawRoleCount - accounts.Count;
        if (filteredRoles > 0)
        {
            Diag($"逐调度器账号数据过滤 {filteredRoles} 条异常条目");
        }

        // Dates 合并为跨 config 并集（资产属于角色而非调度器）：游戏跑御灵时
        // 今天的采样在御灵下，只看 canonical 的 Dates 会误判"今天没采样"
        // （绘卷徽标消失的根因）。按角色身份键分组（role_key 跨 config 格式
        // 可能不同）；LatestDate 保留各 config 自己的最新日期，
        // canonical 判定用它——并集后的 Dates 在同身份各条目间无差异。
        var mergedDates = accounts
            .GroupBy(IdentityKey)
            .Select(g =>
            {
                var dates = g.SelectMany(a => a.Dates).Distinct()
                    .OrderByDescending(d => d).ToList();
                return (Key: g.Key, Dates: dates);
            })
            .ToDictionary(x => x.Key, x => x.Dates);
        accounts = accounts
            .Select(a => a with { Dates = mergedDates[IdentityKey(a)] })
            .ToList();
        return (accounts, error.Length == 0 ? null : error);
    }

    /// <summary>锁内调用：只计算应恢复/保持的账号目标，不触发事件。</summary>
    private AccountEntry? ComputeReconcileTarget()
    {
        var options = BuildOptions();
        var previous = Current;
        AccountEntry? target = null;
        if (previous is not null)
        {
            target = options.FirstOrDefault(o =>
                o.Entry.Config == previous.Config && o.Entry.RoleKey == previous.RoleKey)?.Entry;
            target ??= options.FirstOrDefault(o =>
                IdentityKey(o.Entry) == IdentityKey(previous))?.Entry;
        }
        else
        {
            var saved = OasSettings.Get(CurrentAccountKey, "").Split('|');
            var restored = saved.Length == 2 ? Find(saved[0], saved[1]) : null;
            target = restored is null ? options.FirstOrDefault()?.Entry
                : options.FirstOrDefault(o => IdentityKey(o.Entry) == IdentityKey(restored))?.Entry;
        }
        return target;
    }

    /// <summary>账号上下文诊断（exe 目录 account_restore.log）。</summary>
    private static void Diag(string msg)
    {
        if (OasSettings.Get("diagLog", "false") != "true") return;
        try
        {
            File.AppendAllText(
                LogPaths.File("account_restore.log"),
                $"{DateTime.Now:HH:mm:ss} {msg}\n");
        }
        catch
        {
            // 日志失败不影响功能
        }
    }

    /// <summary>切换当前账号（同账号不重复触发事件）。</summary>
    /// <summary>账号选择项（按角色身份去重；附带该角色可用的调度器）。</summary>
    public sealed class AccountOption
    {
        public required AccountEntry Entry { get; init; }
        public required string Label { get; init; }

        /// <summary>同一角色出现的所有调度器（配置名）。</summary>
        public required IReadOnlyList<string> Schedulers { get; init; }

        public string SchedulerText => Schedulers.Count > 1
            ? $"{Schedulers[0]} 等 {Schedulers.Count} 个"
            : Schedulers.FirstOrDefault() ?? "";
    }

    /// <summary>角色身份键：优先 short_id + 区服，退回 名称 + 区服。
    /// 同一个号在不同配置下的 role_key 格式可能不同（{{id@server}} vs 其他），
    /// 不能用 role_key 去重。internal：仪表盘按当前身份从 BuildOptions
    /// 找回自己那组调度器。</summary>
    internal static string IdentityKey(AccountEntry a) =>
        !string.IsNullOrEmpty(a.ShortId)
            ? $"{a.ShortId}@{a.ServerName}"
            : $"{a.Name}@{a.ServerName}";

    /// <summary>构造选项：**按角色身份去重**——同一个号跨多个调度器只出现一次，
    /// 取数据最新的一份作为当前条目（执行用该调度器）。</summary>
    public IReadOnlyList<AccountOption> BuildOptions()
    {
        var options = _accounts
            .GroupBy(IdentityKey)
            .Select(g =>
            {
                // canonical = 该身份下数据最新的**真实调度器**条目（排除
                // "device" 采集目录——对它查 stats/发 start 会在后端建出
                // 假调度器）。LatestDate 是各 config 自己的最新日期；
                // 并集 Dates 在同身份条目间无差异，不能用于判定。
                var canonical = g
                    .OrderBy(a => a.Config == "device" ? 1 : 0)
                    .ThenByDescending(a => a.LatestDate)
                    .First();
                // Schedulers = 该角色全部真实调度器（SourceConfigs 含聚合端点
                // 下发的多目录 + 各条目 Config），排除 "device"（采集目录，
                // 不是调度器——跟随器和启停都不能对它建 WS/POST start）。
                var schedulers = g.SelectMany(a => a.SourceConfigs)
                    .Concat(g.Select(a => a.Config))
                    .Where(c => c != "device")
                    .Distinct()
                    .OrderBy(c => c, StringComparer.Ordinal)
                    .ToList();
                return new AccountOption
                {
                    Entry = canonical,
                    Label = canonical.DisplayName,
                    Schedulers = schedulers,
                };
            })
            .OrderBy(o => o.Label, StringComparer.Ordinal)
            .ToList();
        DumpOptions(options);
        return options;
    }

    /// <summary>诊断：把去重结果打进 account_restore.log（排障用）。</summary>
    private void DumpOptions(IReadOnlyList<AccountOption> options)
    {
        if (OasSettings.Get("diagLog", "false") != "true") return;
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(DateTime.Now.ToString("HH:mm:ss"))
              .Append(" options raw=").Append(_accounts.Count)
              .Append(" deduped=").Append(options.Count)
              .AppendLine();
            foreach (var o in options)
            {
                sb.Append("    ").Append(o.Label)
                  .Append(" | schedulers ").Append(string.Join(",", o.Schedulers))
                  .Append(" | use ").Append(o.Entry.Config).Append("/")
                  .AppendLine(o.Entry.RoleKey);
            }
            File.AppendAllText(
                LogPaths.File("account_restore.log"),
                sb.ToString());
        }
        catch
        {
            // 日志失败不影响功能
        }
    }

    public void SetCurrent(AccountEntry? entry)
    {
        int version;
        Action<AccountEntry?>[] listeners;
        lock (_loadGate)
        {
            if (ReferenceEquals(Current, entry)) return;
            Current = entry;
            version = AuthVersion;
            listeners = CurrentChanged?.GetInvocationList().Cast<Action<AccountEntry?>>().ToArray() ?? [];
        }
        if (!OasSettings.Set(CurrentAccountKey,
                entry is null ? "" : $"{entry.Config}|{entry.RoleKey}"))
            Diag("SetCurrent: 账号键落盘失败，重启后将恢复不上当前账号");
        Diag($"SetCurrent -> {(entry is null ? "null" : entry.Config + "|" + entry.RoleKey)}");
        if (entry is not null && OasSettings.Get("diagLog", "false") == "true")
        {
            try
            {
                File.AppendAllText(
                    LogPaths.File("account_persist.log"),
                    $"{DateTime.Now:HH:mm:ss} save {entry.Config}|{entry.RoleKey}\n");
            }
            catch { }
        }
        foreach (var notify in listeners)
        {
            if (version != AuthVersion || !ReferenceEquals(Current, entry)) break;
            InvokeOnUi(() =>
            {
                if (version == AuthVersion && ReferenceEquals(Current, entry))
                    notify(entry);
            });
        }
    }

    /// <summary>按 (config, roleKey) 定位账号条目。</summary>
    public AccountEntry? Find(string config, string roleKey)
    {
        var exact = _accounts.FirstOrDefault(
            a => a.Config == config && a.RoleKey == roleKey);
        if (exact is not null)
        {
            return exact;
        }
        // 回退：同一角色在不同配置下 role_key 格式可能不同——
        // 按身份键找到该账号，取数据最新的一份
        return _accounts
            .Where(a => IdentityKey(a) == roleKey || a.RoleKey == roleKey)
            .OrderByDescending(a => a.Dates.FirstOrDefault() ?? "")
            .FirstOrDefault();
    }
}

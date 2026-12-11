using System.IO;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>账号条目：资源数据的归属地址 = (调度器, role_key) 对。
/// ⚠️ 数据模型实测（probe/account_model_audit.py）：同一 role_key 可出现在
/// 多个调度器下，一个调度器可有多个角色——多对多。因此账号的全局标识
/// 是 (Config, RoleKey) 二元组，role_key 单独不构成数据地址。</summary>
public sealed record AccountEntry(
    string Config, string RoleKey, string Name, int Level,
    string ServerName, string ShortId, List<string> Dates)
{
    /// <summary>展示名：角色 Lv 等级 · 区服（调度器作次要信息由 UI 决定是否带出）。</summary>
    public string DisplayName => $"{Name} Lv{Level} · {ServerName}";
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

    private readonly object _loadGate = new();
    private Task? _loadTask;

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
    private static async Task<List<string>> LoadConfigsWithRetryAsync()
    {
        Exception? error = null;
        for (var i = 0; i < 3; i++)
        {
            try
            {
                var configs = await OasApi.GetConfigListAsync();
                error = null;
                if (configs.Count > 0 || i == 2) return configs;
            }
            catch (Exception ex)
            {
                error = ex;
            }
            if (i < 2) await Task.Delay(2000);
        }
        throw error!;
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
        try
        {
            await LoadAccountsCoreAsync();
        }
        catch (Exception ex)
        {
            Error = $"账号加载失败：{ex.Message}";
        }
        IsLoading = false;
        HasLoaded = true;
        Exception? notificationError = null;
        try
        {
            AccountsLoaded?.Invoke();
        }
        catch (Exception ex)
        {
            notificationError = ex;
        }
        lock (_loadGate)
        {
            _loadTask = null;
            if (notificationError is null) completion.TrySetResult();
            else completion.TrySetException(notificationError);
        }
    }

    private async Task LoadAccountsCoreAsync()
    {
        var configs = await LoadConfigsWithRetryAsync();
        var results = await Task.WhenAll(configs.Select(async config =>
        {
            try
            {
                var roles = await OasResourceApi.GetRolesAsync(config);
                return (Config: config, Roles: roles, Error: (string?)null);
            }
            catch (Exception ex)
            {
                return (Config: config, Roles: new List<OasResourceApi.RoleInfo>(),
                    Error: (string?)$"{config}: {ex.Message}");
            }
        }));
        var errors = results.Where(r => r.Error is not null).Select(r => r.Error!);
        Error = string.Join("; ", errors);
        if (Error.Length == 0) Error = null;
        if (results.Length > 0 && results.All(r => r.Error is not null)) return;

        _accounts = results.SelectMany(r => r.Roles.Select(x => new AccountEntry(
            r.Config, x.RoleKey, x.Name, x.Level,
            x.ServerName, x.ShortId, x.Dates ?? []))).ToList();
        ReconcileCurrent();
    }

    private void ReconcileCurrent()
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
        SetCurrent(target);
    }

    /// <summary>账号上下文诊断（exe 目录 account_restore.log）。</summary>
    private static void Diag(string msg)
    {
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
    /// 不能用 role_key 去重。</summary>
    private static string IdentityKey(AccountEntry a) =>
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
                // 数据最新的那份（Dates 已按倒序，取首日最大者）
                var canonical = g
                    .OrderByDescending(a => a.Dates.FirstOrDefault() ?? "")
                    .First();
                var schedulers = g.Select(a => a.Config)
                    .Distinct()
                    .OrderBy(c => c)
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
        if (ReferenceEquals(Current, entry)) return;
        Current = entry;
        OasSettings.Set(CurrentAccountKey,
            entry is null ? "" : $"{entry.Config}|{entry.RoleKey}");
        Diag($"SetCurrent -> {(entry is null ? "null" : entry.Config + "|" + entry.RoleKey)}");
        if (entry is not null)
        {
            try
            {
                File.AppendAllText(
                    LogPaths.File("account_persist.log"),
                    $"{DateTime.Now:HH:mm:ss} save {entry.Config}|{entry.RoleKey}\n");
            }
            catch { }
        }
        CurrentChanged?.Invoke(entry);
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

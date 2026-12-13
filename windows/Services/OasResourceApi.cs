using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>资产统计 API（/resource/*：角色、日期、每日明细）。</summary>
public static class OasResourceApi
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public record RoleInfo(
        string RoleKey, string Name, int Level,
        string ServerId, string ServerName, string ShortId,
        string AvatarId, string LastUpdated, List<string> Dates);

    public record RolesResponse(string ConfigName, List<RoleInfo> Roles);

    /// <summary>GET /resource/accounts → 跨目录聚合的角色列表（含 device 目录）。
    /// role 字段结构与 RoleInfo 一致（name/level/server_name/short_id/…）。</summary>
    public record AggregatedRole(
        string ConfigName, string RoleKey, RoleInfo Role,
        List<string> Dates, List<string> Configs, string LastUpdated);

    public record AccountsResponse(List<AggregatedRole> Accounts);

    public static async Task<AccountsResponse?> GetAccountsAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var res = await OasApi.GetJsonAsync<AccountsResponse>(
            OasApi.Http, "/resource/accounts", JsonOptions, cts.Token);
        return res;
    }

    /// <summary>GET /resource/{config}/roles → 角色列表（含可用日期）。</summary>
    public static async Task<List<RoleInfo>> GetRolesAsync(string config)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var res = await OasApi.GetJsonAsync<RolesResponse>(
            OasApi.Http, $"/resource/{Uri.EscapeDataString(config)}/roles", JsonOptions, cts.Token);
        return res?.Roles ?? [];
    }

    public record ResourceItem(string Id, string Name, string Icon, long Count, long? Delta);

    public record ResourceDay(
        string ConfigName, string RoleKey, string Date,
        string UpdatedAt, List<ResourceItem> Items);

    /// <summary>GET /resource/{config}?date=&amp;role_key= → 某日资产明细
    /// （4000+ 项原始数据，展示层负责过滤聚合）。</summary>
    public static async Task<ResourceDay?> GetResourceDayAsync(
        string config, string? date = null, string? roleKey = null,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var q = new List<string>();
        if (!string.IsNullOrEmpty(date)) q.Add($"date={Uri.EscapeDataString(date)}");
        if (!string.IsNullOrEmpty(roleKey)) q.Add($"role_key={Uri.EscapeDataString(roleKey)}");
        var url = $"/resource/{Uri.EscapeDataString(config)}" +
                  (q.Count > 0 ? "?" + string.Join("&", q) : "");
        return await OasApi.GetJsonAsync<ResourceDay>(OasApi.Http, url, JsonOptions, cts.Token);
    }
    public record LedgerItem(
        string Id, string Name, string Icon, long Count,
        long? FirstCount, long? Delta);

    public record LedgerResponse(
        string ConfigName, string RoleKey,
        string FirstDate, string LastDate, string BaseDate,
        int Days, List<LedgerItem> Items);

    /// <summary>GET /resource/{config}/ledger?days=&amp;role_key=
    /// 区间账本：最近 N 天首尾对比，每资产净增量（|delta| 降序）。</summary>
    public static async Task<LedgerResponse?> GetLedgerAsync(
        string config, string roleKey, int days = 7,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var url = $"/resource/{Uri.EscapeDataString(config)}/ledger" +
                  $"?days={days}&role_key={Uri.EscapeDataString(roleKey)}";
        return await OasApi.GetJsonAsync<LedgerResponse>(
            OasApi.Http, url, JsonOptions, cts.Token);
    }

    public record HistoryPoint(string Date, long Count);

    public record HistoryResponse(
        string ConfigName, string RoleKey, string ItemId,
        List<HistoryPoint> Points);

    /// <summary>GET /resource/{config}/history?item_name=&amp;role_key=&amp;days=
    /// 单项资源历史（按名称跨期聚合，绘卷碎片这类每期换 ID 的项必需）。</summary>
    public static async Task<List<HistoryPoint>> GetHistoryAsync(
        string config, string roleKey, string itemName, int days = 60)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var url = $"/resource/{Uri.EscapeDataString(config)}/history" +
                  $"?item_name={Uri.EscapeDataString(itemName)}" +
                  $"&role_key={Uri.EscapeDataString(roleKey)}&days={days}";
        var res = await OasApi.GetJsonAsync<HistoryResponse>(
            OasApi.Http, url, JsonOptions, cts.Token);
        return res?.Points ?? [];
    }

    // ==================== 按角色端点（跨调度器聚合读） ====================
    // 资产属于角色而非调度器：同一角色在多个 config 下各有采样
    // （同一设备不同任务组合），这些方法按 roleKey 读合并视图。

    /// <summary>GET /resource/role/{role_key}?date= → 跨配置的单日资产明细。
    /// date 缺省时后端返回最新有数据的一天；ConfigName 为实际数据来源。</summary>
    public static async Task<ResourceDay?> GetRoleDayAsync(
        string roleKey, string? date = null,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var url = $"/resource/role/{Uri.EscapeDataString(roleKey)}" +
                  (string.IsNullOrEmpty(date) ? "" : $"?date={Uri.EscapeDataString(date)}");
        return await OasApi.GetJsonAsync<ResourceDay>(OasApi.Http, url, JsonOptions, cts.Token);
    }

    /// <summary>GET /resource/role/{role_key}/ledger?days= → 跨配置的区间账本。</summary>
    public static async Task<LedgerResponse?> GetRoleLedgerAsync(
        string roleKey, int days = 7,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var url = $"/resource/role/{Uri.EscapeDataString(roleKey)}/ledger?days={days}";
        return await OasApi.GetJsonAsync<LedgerResponse>(
            OasApi.Http, url, JsonOptions, cts.Token);
    }

    /// <summary>GET /resource/role/{role_key}/history?item_name= → 跨配置的历史序列。</summary>
    public static async Task<List<HistoryPoint>> GetRoleHistoryAsync(
        string roleKey, string itemName, int days = 60)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var url = $"/resource/role/{Uri.EscapeDataString(roleKey)}/history" +
                  $"?item_name={Uri.EscapeDataString(itemName)}&days={days}";
        var res = await OasApi.GetJsonAsync<HistoryResponse>(
            OasApi.Http, url, JsonOptions, cts.Token);
        return res?.Points ?? [];
    }

    /// <summary>GET /resource/role/{role_key}/dates → 跨配置的日期并集（倒序）。</summary>
    public record RoleDatesResponse(string RoleKey, List<string> Configs, List<string> Dates);

    public static async Task<List<string>> GetRoleDatesAsync(string roleKey)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var res = await OasApi.GetJsonAsync<RoleDatesResponse>(
            OasApi.Http, $"/resource/role/{Uri.EscapeDataString(roleKey)}/dates",
            JsonOptions, cts.Token);
        return res?.Dates ?? [];
    }
    // ==================== 采集控制（对齐 Flutter resource_controller） ====================

    /// <summary>采集器状态：{config_name, running}</summary>
    public record CollectorStatus(string ConfigName, bool Running);

    /// <summary>GET /resource/{config}/status → 采集器是否在周期运行。</summary>
    public static async Task<CollectorStatus?> GetStatusAsync(string config)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            return await OasApi.GetJsonAsync<CollectorStatus>(
                OasApi.Http, $"/resource/{Uri.EscapeDataString(config)}/status",
                JsonOptions, cts.Token);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>POST /resource/{config}/collect → 立即采集一次。</summary>
    public static Task<(bool Ok, string Body)> CollectNowAsync(string config) =>
        CollectPostAsync($"/resource/{Uri.EscapeDataString(config)}/collect");

    /// <summary>POST /resource/{config}/start → 启动周期采集。</summary>
    public static Task<(bool Ok, string Body)> StartCollectAsync(string config) =>
        CollectPostAsync($"/resource/{Uri.EscapeDataString(config)}/start");

    /// <summary>POST /resource/{config}/stop → 停止周期采集。</summary>
    public static Task<(bool Ok, string Body)> StopCollectAsync(string config) =>
        CollectPostAsync($"/resource/{Uri.EscapeDataString(config)}/stop");

    private static async Task<(bool Ok, string Body)> CollectPostAsync(string url)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await OasApi.PostTextAsync(OasApi.Http, url, cts.Token);
    }
}


/// <summary>图标白名单：Assets/currency/ 下的 basename（与 Flutter 版
/// IconRegistry 同源——只展示本地有图标的资源，190+ 项 → 十几项）。</summary>
public static class CurrencyIconRegistry
{
    private static HashSet<string>? _cache;

    public static HashSet<string> Get() =>
        _cache ??= Build();

    private static HashSet<string> Build()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "currency");
        if (Directory.Exists(dir))
        {
            foreach (var f in Directory.GetFiles(dir, "*.png"))
            {
                var baseName = Path.GetFileNameWithoutExtension(f);
                if (baseName.Length > 0 && baseName.ToLowerInvariant() != "readme")
                {
                    set.Add(baseName);
                }
            }
        }
        return set;
    }

    /// <summary>后端 icon 可能是 icon_jinbi 或 icon_jinbi.png → 统一 basename。</summary>
    public static string BaseName(string icon)
    {
        var name = icon.Trim();
        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }
        return name;
    }

    public static bool Has(string icon) => Get().Contains(BaseName(icon));
}

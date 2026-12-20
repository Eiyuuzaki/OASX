using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>通知（复用 OAS 本家 onepush）+ 寄养状态 API。</summary>
public static class OasNotifyApi
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public record FosterSlot(
        bool? Active, long? T, string? StartText, string? EndText,
        int? Hours, string? CardItem, string? CardName,
        int? Remaining, bool? Empty, bool? Unknown, string? Error);

    /// <summary>自结界卡：后端只返回 itemid，卡片名要经 CardNames 映射。
    /// ★ ItemId 必须显式绑定 "itemid"——SnakeCaseLower 会把它写成 item_id，
    ///   与后端字段（无下划线）不匹配，导致读不到卡片名。</summary>
    public record OwnSlot(
        [property: JsonPropertyName("itemid")] string? ItemId,
        int? Hours, string? StartText, string? EndText,
        int? Remaining, bool? Empty, bool? Unknown, string? Error);

    public record FosterState(
        bool Success, string ConfigName,
        FosterSlot? Foster, OwnSlot? Own,
        Dictionary<string, string>? CardNames,
        bool NotifyEnabled, string? CardType,
        string? CardTypeSource, OasActivityApi.LiveRole? LiveRole, string? Error);

    public record ProviderParam(string Name);

    public record ProviderInfo(List<string> Required, List<string> Optional);

    public record NotifyConfigState(
        bool Success, bool NotifyEnable, string NotifyConfig, int CycleHours,
        string? ManualCardType, string? AutoCardType);

    private record ConfigBody(
        bool NotifyEnable, string Provider,
        Dictionary<string, string>? Params, int CycleHours,
        string? ManualCardType);

    /// <summary>POST /notify/foster/refresh → 当前寄养倒计时。</summary>
    public static async Task<FosterState?> GetFosterAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return await OasApi.SendJsonAsync<FosterState>(OasApi.Http,
            new HttpRequestMessage(HttpMethod.Post, "/notify/foster/refresh"), JsonOptions, cts.Token);
    }

    /// <summary>GET /notify/config → 当前通知配置（解析 YAML 为 provider+params）。</summary>
    public record ConfigSnapshot(bool Enable, string Provider,
        Dictionary<string, string> Params, int CycleHours,
        string ManualCardType, string AutoCardType);

    public static async Task<ConfigSnapshot?> GetConfigAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var state = await OasApi.GetJsonAsync<NotifyConfigState>(
            OasApi.Http, "/notify/config", JsonOptions, cts.Token);
        if (state is null || !state.Success)
        {
            return null;
        }
        var (provider, kv) = ParseYaml(state.NotifyConfig);
        return new ConfigSnapshot(state.NotifyEnable, provider, kv,
            state.CycleHours, state.ManualCardType ?? "",
            state.AutoCardType ?? "");
    }

    /// <summary>极简 YAML 解析：顶层 key: value 行。</summary>
    public static (string Provider, Dictionary<string, string> Params) ParseYaml(string yaml)
    {
        var result = new Dictionary<string, string>();
        var provider = "null";
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return (provider, result);
        }
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.Trim();
            var idx = line.IndexOf(':');
            if (idx <= 0)
            {
                continue;
            }
            var key = line[..idx].Trim();
            var val = line[(idx + 1)..].Trim();
            // yaml.safe_dump 会给数字串加引号（appid: '1906157229'），显示时去掉
            // 用字符码比较，避免引号字面量的转义噪音
            if (val.Length >= 2 && val[0] == val[^1] && (val[0] == 0x27 || val[0] == 0x22))
            {
                val = val[1..^1];
            }
            if (key == "provider")
            {
                provider = val;
            }
            else if (val.Length > 0)
            {
                result[key] = val;
            }
        }
        return (provider, result);
    }

    /// <summary>保存通知配置（后端生成 YAML 并写入 OAS 配置）。</summary>
    public static async Task<bool> SaveConfigAsync(
        bool enable, string provider, Dictionary<string, string> @params,
        int cycleHours, string? manualCardType = null)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var body = new ConfigBody(enable, provider,
            @params.Count > 0 ? @params : null, cycleHours, manualCardType);
        var request = new HttpRequestMessage(HttpMethod.Put, "/notify/config")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json"),
        };
        await OasApi.SendJsonAsync<JsonElement>(OasApi.Http, request, JsonOptions, cts.Token);
        return true;
    }

    /// <summary>GET /notify/providers → 渠道参数表。</summary>
    public static async Task<Dictionary<string, ProviderInfo>?> GetProvidersAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var wrap = await OasApi.GetJsonAsync<ProvidersWrap>(
            OasApi.Http, "/notify/providers", JsonOptions, cts.Token);
        return wrap?.Providers;
    }

    private record ProvidersWrap(bool Success,
        Dictionary<string, ProviderInfo> Providers);

    /// <summary>发送测试通知。</summary>
    public static async Task<string> TestAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var (ok, text) = await OasApi.PostTextAsync(OasApi.Http, "/notify/test",
            cts.Token);
        return ExtractResult(ok, text);
    }

    // ==================== 绘卷进度提醒 ====================

    public record AlertConfigState(
        bool Success, string Script, bool Enabled, int Threshold,
        int IntervalSeconds, Dictionary<string, System.Text.Json.JsonElement>? Notified,
        long? LastPoll, string? LastAlert);

    public record AlertConfigBody(
        bool Enabled, int Threshold, int IntervalSeconds, string Script);

    /// <summary>GET /huijuan/alert/config → 绘卷进度提醒配置。</summary>
    public static async Task<AlertConfigState?> GetAlertConfigAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        return await OasApi.GetJsonAsync<AlertConfigState>(
            OasApi.Http, "/huijuan/alert/config", JsonOptions, cts.Token);
    }

    /// <summary>PUT /huijuan/alert/config → 保存提醒配置。
    /// 返回后端钳制后的实际状态（阈值/间隔/目标脚本），UI 应据此回填。
    /// script 回读现有配置原样传回——这里不决定监控哪个调度器，
    /// 硬编码 "oas1" 会把多调度器用户的配置悄悄改错对象。</summary>
    public static async Task<AlertConfigState> SaveAlertConfigAsync(
        bool enabled, int threshold, int intervalSeconds)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var current = await GetAlertConfigAsync()
            ?? throw new InvalidOperationException("无法读取当前提醒配置");
        var body = new AlertConfigBody(enabled, threshold, intervalSeconds,
            string.IsNullOrWhiteSpace(current.Script) ? "oas1" : current.Script);
        var request = new HttpRequestMessage(HttpMethod.Put, "/huijuan/alert/config")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json"),
        };
        return await OasApi.SendJsonAsync<AlertConfigState>(
            OasApi.Http, request, JsonOptions, cts.Token)
            ?? throw new InvalidOperationException("保存响应为空");
    }

    /// <summary>POST /huijuan/alert/test → 与真实提醒同链路的测试消息。
    /// 非 2xx 抛出（EnsureSuccessStatusCode），错误体不再被当成测试结果展示。</summary>
    public static async Task<string> TestAlertAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var (ok, text) = await OasApi.PostTextAsync(OasApi.Http, "/huijuan/alert/test",
            cts.Token);
        return ExtractResult(ok, text);
    }

    /// <summary>从测试响应提取 result 字段；失败响应原文返回（调用方带状态提示）。</summary>
    private static string ExtractResult(bool ok, string text)
    {
        var prefix = ok ? "" : "失败：";
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("result", out var r))
            {
                return prefix + (r.ValueKind switch
                {
                    JsonValueKind.String => r.GetString() ?? "",
                        JsonValueKind.Null or JsonValueKind.Undefined => "",
                        _ => r.GetRawText(),
                });
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // 非 JSON 原样返回
        }
        return prefix + text;
    }
}
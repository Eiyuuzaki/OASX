using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>错误记录 API（后端 log/error 目录归档）。
///
/// GET /logs/errors                        → 列表（date / script_name 过滤）
/// GET /logs/errors/{id}                   → 详情（log.txt 全文 + PNG 截图元信息）
/// GET /logs/errors/{id}/images/{name}     → 单张截图
///
/// 对齐 Flutter error_records_repository。
/// </summary>
public static class OasErrorApi
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public record ErrorItem(
        string Id, string Directory, string? ScriptName,
        long TimestampMs, string Time, bool Legacy,
        long LogSize, int ImageCount);

    public record ErrorListResponse(
        string? Date, string? ScriptName,
        List<ErrorItem> Items, string? NextCursor, bool HasMore);

    public record ErrorLogText(string FileName, string Content);

    public record ErrorImageInfo(string Name, long ByteSize, int Width, int Height);

    public record ErrorDetail(
        string Id, string Directory, string? ScriptName,
        long TimestampMs, string Time, bool Legacy,
        ErrorLogText? Log, List<ErrorImageInfo> Images);

    /// <summary>GET /logs/errors → 错误记录列表。</summary>
    public static async Task<List<ErrorItem>> ListAsync(
        string? scriptName = null, int limit = 30)
    {
        var q = $"?limit={limit}";
        if (!string.IsNullOrWhiteSpace(scriptName))
            q += $"&script_name={Uri.EscapeDataString(scriptName)}";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var res = await OasApi.GetJsonAsync<ErrorListResponse>(
                OasApi.Http, $"/logs/errors{q}", JsonOptions, cts.Token);
            return res?.Items ?? [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>统计后端全部错误记录（不带脚本/日期过滤，按 cursor 翻完所有页）。
    /// 返回 (数量, 是否完整)；达到页数上限时 Complete=false；后端失败返回 null。</summary>
    public static async Task<(int Count, bool Complete)?> CountAllAsync(int maxPages = 200)
    {
        var count = 0;
        string? cursor = null;
        try
        {
            for (var page = 0; page < maxPages; page++)
            {
                var q = "?limit=500";
                if (cursor is not null) q += $"&cursor={Uri.EscapeDataString(cursor)}";
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var res = await OasApi.GetJsonAsync<ErrorListResponse>(
                    OasApi.Http, $"/logs/errors{q}", JsonOptions, cts.Token);
                if (res is null) return null;
                count += res.Items.Count;
                if (!res.HasMore || string.IsNullOrEmpty(res.NextCursor)) return (count, true);
                cursor = res.NextCursor;
            }
            return (count, false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>GET /logs/errors/{id} → 错误详情。</summary>
    public static async Task<ErrorDetail?> DetailAsync(string id)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return await OasApi.GetJsonAsync<ErrorDetail>(
                OasApi.Http, $"/logs/errors/{Uri.EscapeDataString(id)}", JsonOptions, cts.Token);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>截图相对路径（必须经 OasApi.Http 请求，才能带上 Bearer 凭据）。</summary>
    public static string ImagePath(string id, string name) =>
        $"/logs/errors/{Uri.EscapeDataString(id)}/images/{Uri.EscapeDataString(name)}";

    /// <summary>下载单张截图字节。失败时抛异常，由调用方展示原因。</summary>
    public static async Task<byte[]> ImageBytesAsync(string id, string name)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return await OasApi.GetBytesAsync(OasApi.Http, ImagePath(id, name), cts.Token);
    }

    /// <summary>把截图下载异常翻译成用户可读的原因（鉴权失败与网络错误分开）。</summary>
    public static string DescribeImageError(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } =>
            "需要重新配对（401）",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } =>
            "无权访问截图（403）",
        HttpRequestException { StatusCode: { } code } => $"后端返回 HTTP {(int)code}",
        InvalidDataException => "截图超过大小上限",
        OperationCanceledException => "请求超时",
        _ => $"后端未响应：{ex.Message}",
    };

    /// <summary>把请求异常翻译成用户可读的原因（鉴权失败与网络错误分开）。</summary>
    public static string DescribeError(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } =>
            "需要重新配对（401）",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } =>
            "无权执行此操作（403）",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            "记录不存在或已被删除（404）",
        HttpRequestException { StatusCode: { } code } => $"后端返回 HTTP {(int)code}",
        InvalidDataException => "响应超过大小上限",
        OperationCanceledException => "请求超时",
        _ => $"后端未响应：{ex.Message}",
    };

    public record DeleteResult(int Deleted, List<string> Ids, bool Truncated);

    /// <summary>DELETE /logs/errors/{id} → 删除单条错误记录。
    /// 失败时抛异常（401/403/404 带状态码），由调用方展示——不可逆操作必须如实报告失败原因。</summary>
    public static async Task<DeleteResult> DeleteAsync(string id)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return await OasApi.SendJsonAsync<DeleteResult>(OasApi.Http,
            new HttpRequestMessage(HttpMethod.Delete,
                $"/logs/errors/{Uri.EscapeDataString(id)}"), JsonOptions, cts.Token)
            ?? throw new InvalidOperationException("删除响应为空");
    }

    /// <summary>DELETE /logs/errors → 按条件批量删除。
    ///
    /// 后端要求至少一个过滤条件，否则须显式 confirmAll=true；
    /// 无过滤时由调用方先做 UI 确认再传 confirmAll。
    /// 失败时抛异常（401/403 带状态码），由调用方展示。</summary>
    public static async Task<DeleteResult> DeleteManyAsync(
        string? date = null, string? scriptName = null,
        int? olderThanDays = null, bool confirmAll = false)
    {
        var parts = new List<string>();
        if (date is not null) parts.Add($"date={Uri.EscapeDataString(date)}");
        if (scriptName is not null) parts.Add($"script_name={Uri.EscapeDataString(scriptName)}");
        if (olderThanDays is not null) parts.Add($"older_than_days={olderThanDays.Value}");
        if (confirmAll) parts.Add("confirm_all=true");
        var q = parts.Count > 0 ? "?" + string.Join("&", parts) : "";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        return await OasApi.SendJsonAsync<DeleteResult>(OasApi.Http,
            new HttpRequestMessage(HttpMethod.Delete, $"/logs/errors{q}"), JsonOptions, cts.Token)
            ?? throw new InvalidOperationException("删除响应为空");
    }
}

using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OASX.Services;

/// <summary>绘卷棋盘 API（区服维度；数据由运行中的游戏客户端内存读取）。</summary>
public static class OasHuijuanApi
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public record ScrollEntry(
        string Id, long Score, double Percent, bool Finished,
        string FinishTimeText, string Name, int? HeroId, string Img,
        string BeginText, string EndText, long SelfScore, int? SelfRank,
        long Remain);

    public record FragmentEntry(string Name, long Count, string Icon);

    public record HuijuanBoard(
        bool Success, string ConfigName, int Issue, long Threshold, bool Active,
        List<ScrollEntry> Scrolls, long SelfTotal, long? BestRank,
        string BestRankScroll, int? BestRankIndex, List<FragmentEntry> Fragments,
        JsonElement? Self, List<JsonElement> Rank,
        string? Error, string? Hint);

    /// <summary>棋盘专用 HttpClient。不能复用 OasApi.Http：它全局 10s 超时，
    /// 而棋盘首读（后端无缓存时同步走内存桥，多段脚本 3.5s+）经常超过 10s，
    /// 前端会把「读得慢」当成「读失败」，徽标随之闪没。</summary>
    private static HttpClient? _http;

    private static HttpClient Http =>
        _http ??= new HttpClient
        {
            BaseAddress = new Uri(OasSettings.BackendAddress),
            Timeout = TimeSpan.FromSeconds(60),
        };

    /// <summary>GET /huijuan/{config}?force= → 棋盘（后端 20s 缓存）。</summary>
    public static async Task<HuijuanBoard?> GetBoardAsync(
        string config, bool force = false)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var url = $"/huijuan/{Uri.EscapeDataString(config)}" +
                  (force ? "?force=true" : "");
        return await Http.GetFromJsonAsync<HuijuanBoard>(
            url, JsonOptions, cts.Token);
    }
}
using System.Net;
using System.Net.Http;
using System.Text;
using OASX.Services;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>全部清空的确认数量必须统计后端全部记录，而非当前范围的一页。</summary>
internal static class ErrorCleanupTests
{
    private static HttpResponseMessage Page(int n, string? next) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            "{\"items\":[" + string.Join(",", Enumerable.Range(0, n).Select(i => $"{{\"id\":\"e{i}\"}}")) + "],"
            + (next is null ? "\"next_cursor\":null,\"has_more\":false}" : $"\"next_cursor\":\"{next}\",\"has_more\":true}}"),
            Encoding.UTF8, "application/json"),
    };

    internal static async Task Run()
    {
        try
        {
            var paged = new FakeBackend((r, _) => Task.FromResult(
                r.RequestUri!.Query.Contains("cursor=c1") ? Page(1, null) : Page(2, "c1")));
            Inject(paged);
            var all = await OasErrorApi.CountAllAsync();
            Check(all is { Count: 3, Complete: true }, "跨页累计全部错误记录");
            Check(paged.Paths.All(p => !p.Contains("script_name") && !p.Contains("date=")),
                "统计不带脚本/日期过滤");

            Inject(new FakeBackend((_, _) => Task.FromResult(Page(2, "c1"))));
            var capped = await OasErrorApi.CountAllAsync(maxPages: 1);
            Check(capped is { Count: 2, Complete: false }, "达到页数上限标记为不完整");

            Inject(new FakeBackend((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))));
            Check(await OasErrorApi.CountAllAsync() is null, "后端失败返回 null");
        }
        finally
        {
            OasApi.Reset();
        }
    }
}

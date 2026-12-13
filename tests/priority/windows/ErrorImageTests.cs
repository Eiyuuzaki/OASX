using System.IO;
using System.Net;
using System.Net.Http;
using OASX.Services;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>错误截图必须经带凭据的 OasApi.Http 下载，且失败原因可区分。</summary>
internal static class ErrorImageTests
{
    internal static async Task Run()
    {
        try
        {
            Check(OasErrorApi.ImagePath("a b/c", "x#1.png") == "/logs/errors/a%20b%2Fc/images/x%231.png",
                "截图路径对 id 与文件名转义");

            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
            var ok = new FakeBackend((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(png),
            }));
            Inject(ok);
            var bytes = await OasErrorApi.ImageBytesAsync("e1", "s.png");
            Check(bytes.SequenceEqual(png), "截图字节完整返回");
            Check(ok.Paths.SingleOrDefault() == "/logs/errors/e1/images/s.png", "截图经 OasApi.Http 请求相对路径");

            foreach (var (code, expect) in new[]
                     {
                         (HttpStatusCode.Unauthorized, "401"),
                         (HttpStatusCode.Forbidden, "403"),
                         (HttpStatusCode.InternalServerError, "HTTP 500"),
                     })
            {
                Inject(new FakeBackend((_, _) => Task.FromResult(new HttpResponseMessage(code))));
                Exception? caught = null;
                try { await OasErrorApi.ImageBytesAsync("e1", "s.png"); }
                catch (Exception ex) { caught = ex; }
                Check(caught is HttpRequestException h && h.StatusCode == code, $"非 2xx（{(int)code}）抛带状态码异常");
                Check(OasErrorApi.DescribeImageError(caught!).Contains(expect), $"{(int)code} 文案可区分");
            }

            Inject(new FakeBackend((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[64]),
            })));
            Exception? big = null;
            var getBytes = typeof(OasApi).GetMethod("GetBytesAsync", StaticPrivate)!;
            try
            {
                await (Task<byte[]>)getBytes.Invoke(null,
                    [OasApi.Http, "/logs/errors/e1/images/s.png", CancellationToken.None, 16])!;
            }
            catch (Exception ex) { big = ex; }
            Check(big is InvalidDataException, "超过上限的截图被拒绝");
            Check(OasErrorApi.DescribeImageError(big!).Contains("大小上限"), "超限文案");

            Check(OasErrorApi.DescribeImageError(new TaskCanceledException()) == "请求超时", "超时文案");
        }
        finally
        {
            OasApi.Reset();
        }
    }
}

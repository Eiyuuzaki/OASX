using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

internal static class RotationRecoveryTests
{
    private static readonly Type Store = typeof(OasApi).Assembly.GetType("OASX.Services.OasAuthStore")!;
    private static readonly Uri Origin = new("http://127.0.0.1:63210");
    private static readonly string Id = Guid.NewGuid().ToString("N");
    private static string Settings => Path.Combine(Output, "settings.json");
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token))).ToLowerInvariant();
    private static string Read(string method) => (string)Store.GetMethod(method, StaticPrivate)!.Invoke(null, [Origin])!;
    private static void Save(string token) => Store.GetMethod("SavePair", StaticPrivate)!.Invoke(null, [Origin, token, Id]);
    private static Task Recover() => (Task)typeof(OasAuthApi).GetMethod("RecoverPendingRotationAsync", StaticPrivate)!.Invoke(null, null)!;

    internal static async Task Run()
    {
        var original = OasSettings.BackendAddress;
        try
        {
            OasSettings.BackendAddress = Origin.GetLeftPart(UriPartial.Authority);
            await BeforeWrite();
            foreach (var failure in new[] { Fault.BeforeCommit, Fault.LostResponse, Fault.AfterCommit })
                await Interrupted(failure);
            await StatusAndDuplicates();
        }
        finally
        {
            Store.GetMethod("ClearToken", StaticPrivate)!.Invoke(null, [Origin]);
            OasSettings.BackendAddress = original;
            OasApi.Reset();
        }
    }

    private static async Task BeforeWrite()
    {
        var original = Guid.NewGuid().ToString("N");
        Save(original);
        var server = new Server(original);
        Inject(server);
        using var held = File.Open(Settings, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { await OasAuthApi.RotateAsync(); throw new InvalidOperationException("预存失败仍提交"); }
        catch (IOException) { }
        Check(server.Writes == 0 && Read("GetToken") == original && Read("PendingToken").Length == 0,
            "设置文件无法替换时不提交轮换，保留原凭据");
    }

    private static async Task Interrupted(Fault fault)
    {
        var original = Guid.NewGuid().ToString("N");
        Save(original);
        var server = new Server(original) { Failure = fault };
        Inject(server);
        try { await OasAuthApi.RotateAsync(); throw new InvalidOperationException("故障没有中断轮换"); }
        catch (IOException) when (fault == Fault.AfterCommit) { }
        catch (HttpRequestException) when (fault != Fault.AfterCommit) { }
        finally { server.Held?.Dispose(); }
        Field(typeof(OasSettings), "_cache", true).SetValue(null, null);
        var pending = Read("PendingToken");
        var raw = File.ReadAllText(Settings);
        Check(pending.Length == 64 && Hash(pending) == server.Submitted && Read("GetToken") == original &&
            !raw.Contains(pending) && !raw.Contains(original), $"{fault}：重读磁盘确认候选与旧凭据均已受保护");
        server.Failure = Fault.Offline;
        await Recover();
        Check(Read("GetToken") == original && Read("PendingToken") == pending, "离线恢复不丢弃任一凭据");
        if (fault != Fault.BeforeCommit)
        {
            foreach (var denied in new[] { Fault.WrongIdentity, Fault.Unconfirmed })
            {
                server.Failure = denied;
                await Recover();
                Check(Read("GetToken") == original && Read("PendingToken") == pending && server.Writes == 1,
                    $"{denied}：缺少当前客户端认证证明，候选不生效、不重发轮换");
            }
        }
        server.Failure = Fault.None;
        await Recover();
        var committed = fault != Fault.BeforeCommit;
        Check(Read("GetToken") == (committed ? pending : original) &&
            Read("PendingToken") == (committed ? "" : pending) && server.Writes == 1,
            $"{fault}：仅凭状态查询恢复，不重发写请求");
        await OasApi.GetConfigListAsync();
        Check(server.Accepted == 1, "恢复后受保护的账号请求使用有效凭据");
    }

    private static async Task StatusAndDuplicates()
    {
        var original = Guid.NewGuid().ToString("N");
        Save(original);
        var server = new Server(original);
        Inject(server);
        var page = new SettingsPage();
        string Label() => Control<TextBlock>(page, "BackendStatusText").Text;
        bool Shown(string name) => Control<Button>(page, name).Visibility == Visibility.Visible;
        Check(!Shown("ManageAuthButton") && !Shown("LocalPairButton") &&
              Control<TextBlock>(page, "PairStatusText").Text.Contains("未验证"), "本地有 token 不等于已验证");
        foreach (var (fault, label) in new[] { (Fault.Offline, "未连接"), (Fault.WrongIdentity, "未验证"),
                     (Fault.Forbidden, "无权限"), (Fault.Expired, "凭据失效"), (Fault.None, "连接正常") })
        {
            server.Failure = fault;
            await CallAsync(page, "VerifyConnectionAsync", true);
            Check(Label() == label && Shown("ManageAuthButton") == (fault == Fault.None) &&
                Shown("LocalPairButton") == (fault == Fault.Expired) && Read("GetToken") == original,
                $"{label}：认证状态和可用操作相符，核验不抹除凭据");
        }
        Call(page, "ManageAuth_Click", page, new RoutedEventArgs());
        Check(Control<TextBlock>(page, "AuthDetailsText").Text.Contains("2 枚"), "管理区显示服务端当前客户端凭据数量");
        try { await OasAuthApi.PairAsync("12345678"); throw new Exception("重复配对未拒绝"); }
        catch (InvalidOperationException) { }
        Check(server.Writes == 0 && Read("GetToken") == original, "已验证的客户端重复配对在取码和换发前拦截");
    }

    private enum Fault { None, BeforeCommit, LostResponse, AfterCommit, Offline, WrongIdentity, Unconfirmed, Forbidden, Expired }

    private sealed class Server(string original) : HttpMessageHandler
    {
        private string _active = Hash(original);
        internal string? Submitted;
        internal FileStream? Held;
        internal int Writes, Accepted;
        internal Fault Failure;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.GetLeftPart(UriPartial.Authority) != Origin.GetLeftPart(UriPartial.Authority))
                throw new InvalidOperationException("测试来源越界");
            if (Failure == Fault.Offline) throw new HttpRequestException();
            if (Failure == Fault.Forbidden) return new(HttpStatusCode.Forbidden);
            if (Failure == Fault.Expired || Hash(request.Headers.Authorization?.Parameter ?? "") != _active)
                return new(HttpStatusCode.Unauthorized);
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/auth/status")
                return FakeBackend.Json(new { auth_required = true, paired = true, authenticated = Failure == Fault.Unconfirmed ? (bool?)null : true,
                    client_id = Failure == Fault.WrongIdentity ? "different" : Id, client_token_count = 2, created_at = DateTimeOffset.UtcNow });
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/config_list")
            {
                Accepted++;
                return FakeBackend.Json(new[] { "config-qa" });
            }
            Writes++;
            if (request.Method != HttpMethod.Post || request.RequestUri.AbsolutePath != "/auth/rotate/commit")
                throw new InvalidOperationException("意外写请求");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Submitted = body.RootElement.GetProperty("next_hash").GetString()!;
            if (Failure == Fault.BeforeCommit) throw new HttpRequestException();
            _active = Submitted;
            if (Failure == Fault.LostResponse) throw new HttpRequestException();
            if (Failure == Fault.AfterCommit) Held = File.Open(Settings, FileMode.Open, FileAccess.Read, FileShare.Read);
            return FakeBackend.Json(new { success = true, client_id = Id });
        }
    }
}

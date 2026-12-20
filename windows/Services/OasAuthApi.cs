using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OASX.Services;

public sealed record OasPairResponse(string Token, string ClientId);
public sealed record OasRevokeResponse(bool Success);

public static class OasAuthApi
{
    private sealed record Challenge(string Code, DateTimeOffset ExpiresAt);

    internal static bool IsLocalBackend(Uri uri) =>
        uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 &&
        uri.IdnHost is "127.0.0.1" or "::1" or "localhost";

    internal static async Task<(string Code, DateTimeOffset ExpiresAt)> StartPairAsync(HttpClient http)
    {
        if (!IsLocalBackend(http.BaseAddress!))
            throw new InvalidOperationException("请在后端所在电脑生成配对码");
        var challenge = await OasApi.SendJsonAsync<Challenge>(http,
            new HttpRequestMessage(HttpMethod.Post, "/auth/pair/start"), OasApi.JsonOptions)
            ?? throw new InvalidDataException("后端未返回配对码");
        if (!ValidCode(challenge.Code) || challenge.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new InvalidDataException("配对码无效或已过期");
        return (challenge.Code, challenge.ExpiresAt);
    }

    private static bool ValidCode(string? code) => code is { Length: 8 } && code.All(char.IsAsciiDigit);

    public static Task<OasPairResponse> PairAsync(string code) => PairManualAsync(code);

    internal static Task PairLocalAsync() => PairManualAsync(null);

    private static async Task<OasPairResponse> PairManualAsync(string? code)
    {
        var http = OasApi.Http;
        if (!CredentialGate.Wait(0)) throw new InvalidOperationException("凭据正在更新");
        try
        {
            if (OasAuthStore.GetToken(http.BaseAddress!).Length > 0)
            {
                try
                {
                    _ = await RecoverAsync(http) ?? await CheckStatusAsync(http, false);
                    throw new InvalidOperationException("已配对，请使用轮换凭据");
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    // 只有明确的凭据失效才能覆盖本地配对，断线时不换发。
                }
            }
            if (ReferenceEquals(http, OasApi.Http) && code == null) code = (await StartPairAsync(http)).Code;
            if (!ReferenceEquals(http, OasApi.Http)) throw new InvalidOperationException("后端已切换，请重新配对");
            return await ExchangeAsync(http, code!);
        }
        finally { CredentialGate.Release(); }
    }

    private sealed record LaunchStatus(bool AuthRequired, bool Loopback, bool? Paired, bool? AdminConfigured, string? LaunchProof);

    internal static async Task<bool> PairLaunchedAsync(HttpClient http, byte[] key, Func<bool> current)
    {
        // 与手动配对/轮换/撤销同门：最多等待 10 秒；超时则放弃本次自动配对，
        // 避免启动流程被持门操作挂起。
        if (!await CredentialGate.WaitAsync(TimeSpan.FromSeconds(10)))
        {
            return false;
        }

        try
        {
            var uri = http.BaseAddress!;
            if (!IsLocalBackend(uri) || !current() || OasAuthStore.HasPairingHistory(uri)) return false;
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var request = new HttpRequestMessage(HttpMethod.Get, "/auth/status");
            request.Headers.Add("X-OASX-Launch-Probe", "1");
            request.Headers.Add("X-OASX-Challenge", nonce);
            var status = await OasApi.SendJsonAsync<LaunchStatus>(http, request, OasApi.JsonOptions, maxBytes: 4096);
            if (status is not { AuthRequired: true, Loopback: true, Paired: false, AdminConfigured: false,
                    LaunchProof.Length: 64 }) return false;
            var expected = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(nonce));
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(status.LaunchProof),
                Encoding.ASCII.GetBytes(Convert.ToHexString(expected).ToLowerInvariant()))) return false;
            if (!current() || OasAuthStore.HasPairingHistory(uri)) return false;
            var code = await StartPairAsync(http);
            if (!current() || OasAuthStore.HasPairingHistory(uri)) return false;
            await ExchangeAsync(http, code.Code);
            return true;
        }
        finally
        {
            CredentialGate.Release();
        }
    }

    private static async Task<OasPairResponse> ExchangeAsync(HttpClient http, string code)
    {
        if (!ValidCode(code))
            throw new ArgumentException("配对码必须为 8 位数字");
        var uri = new Uri(http.BaseAddress!, "/auth/pair");
        var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                code,
                client_id = OasAuthStore.GetClientId(uri),
            }), Encoding.UTF8, "application/json"),
        };
        var response = await OasApi.SendJsonAsync<OasPairResponse>(http, request, OasApi.JsonOptions)
            ?? throw new InvalidDataException("配对响应为空");
        OasAuthStore.SavePair(uri, response.Token, response.ClientId);
        OasApi.Reset();
        return response;
    }

    internal sealed record AuthStatus(bool AuthRequired, bool Paired, bool? Authenticated,
        string? ClientId, int? ClientTokenCount, DateTimeOffset? CreatedAt);
    private sealed record RotationResult(bool Success, string? ClientId);
    private static readonly SemaphoreSlim CredentialGate = new(1, 1);

    private static async Task<AuthStatus> CheckStatusAsync(HttpClient http, bool candidate)
    {
        var uri = http.BaseAddress!;
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(uri, "/auth/status"));
        if (candidate) request.Options.Set(OasAuthStore.CheckCandidate, true);
        var status = await OasApi.SendJsonAsync<AuthStatus>(http, request, OasApi.JsonOptions, maxBytes: 4096);
        if (status is not { AuthRequired: true, Paired: true, ClientId.Length: > 0 } ||
            status.Authenticated == false || (candidate && status.Authenticated != true) ||
            status.ClientId != OasAuthStore.StoredClientId(uri))
            throw new InvalidDataException("后端未确认本机身份");
        return status;
    }

    private static async Task<AuthStatus?> RecoverAsync(HttpClient http)
    {
        var uri = http.BaseAddress!;
        var pending = OasAuthStore.PendingToken(uri);
        if (pending.Length == 0) return null;
        AuthStatus status;
        try { status = await CheckStatusAsync(http, true); }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            // 旧凭据仍可用时也不丢弃候选：超时的提交可能尚在服务端排队。
            return null;
        }
        OasAuthStore.FinishRotation(uri, pending);
        return status;
    }

    internal static async Task RecoverPendingRotationAsync()
    {
        if (!Uri.TryCreate(OasSettings.BackendAddress, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || OasAuthStore.PendingToken(uri).Length == 0) return;
        var http = OasApi.Http;
        await CredentialGate.WaitAsync();
        try { await RecoverAsync(http); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
                                    or IOException or InvalidDataException or CryptographicException)
        {
            LogPaths.Append("startup.log", $"轮换待核验：{ex.GetType().Name}");
        }
        finally { CredentialGate.Release(); }
    }

    internal static async Task<AuthStatus> VerifyCurrentAsync()
    {
        var http = OasApi.Http;
        await CredentialGate.WaitAsync();
        try { return await RecoverAsync(http) ?? await CheckStatusAsync(http, false); }
        finally { CredentialGate.Release(); }
    }

    public static async Task<OasPairResponse> RotateAsync()
    {
        var http = OasApi.Http;
        var uri = http.BaseAddress!;
        if (!CredentialGate.Wait(0)) throw new InvalidOperationException("凭据正在更新");
        try
        {
            var id = OasAuthStore.StoredClientId(uri);
            if (id.Length == 0 || OasAuthStore.GetToken(uri).Length == 0)
                throw new InvalidOperationException("请先配对");
            if (await RecoverAsync(http) != null) return new(OasAuthStore.GetToken(uri), id);
            var candidate = OasAuthStore.StageRotation(uri);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(candidate))).ToLowerInvariant();
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri(uri, "/auth/rotate/commit"))
            {
                Content = new StringContent(JsonSerializer.Serialize(new { next_hash = digest }), Encoding.UTF8, "application/json"),
            };
            var result = await OasApi.SendJsonAsync<RotationResult>(http, request, OasApi.JsonOptions, maxBytes: 4096);
            if (result is not { Success: true } || result.ClientId != id)
                throw new InvalidDataException("轮换结果待核验");
            OasAuthStore.FinishRotation(uri, candidate);
            OasApi.Reset();
            return new(candidate, id);
        }
        finally { CredentialGate.Release(); }
    }

    public static async Task RevokeAsync()
    {
        var http = OasApi.Http;
        if (!CredentialGate.Wait(0)) throw new InvalidOperationException("凭据正在更新");
        try
        {
            await RecoverAsync(http);
            var uri = new Uri(http.BaseAddress!, "/auth/revoke");
            var response = await OasApi.SendJsonAsync<OasRevokeResponse>(http,
                new HttpRequestMessage(HttpMethod.Post, uri), OasApi.JsonOptions)
                ?? throw new InvalidDataException("撤销响应为空");
            if (!response.Success) throw new InvalidDataException("后端拒绝撤销配对");
            OasAuthStore.ClearToken(uri);
            OasApi.Reset();
        }
        finally { CredentialGate.Release(); }
    }
}

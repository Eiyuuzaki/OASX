using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace OASX.Services;

internal static class OasAuthStore
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly object Gate = new();

    // 旧版全局凭据无法确认所属后端，不做迁移。
    private static string Origin(Uri uri)
    {
        var scheme = uri.Scheme switch
        {
            "ws" or "http" => "http",
            "wss" or "https" => "https",
            _ => throw new ArgumentException("不支持的后端协议", nameof(uri)),
        };
        return $"{scheme}://{uri.IdnHost}:{uri.Port}";
    }

    internal static string GetClientId(Uri uri)
    {
        var key = "authClientId:" + Origin(uri);
        lock (Gate)
        {
            var existing = OasSettings.Get(key, "");
            if (existing.Length > 0) return existing;
            var created = Guid.NewGuid().ToString("N");
            if (!OasSettings.TrySet((key, created))) throw new System.IO.IOException("无法保存客户端标识");
            return created;
        }
    }

    internal static bool HasToken => Uri.TryCreate(OasSettings.BackendAddress, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && GetToken(uri).Length > 0;

    internal static bool HasPairingHistory(Uri uri)
    {
        var origin = Origin(uri);
        // 撤销保留 client_id 与空凭据，不能把它们当作首次使用。
        return OasSettings.Contains("authClientId:" + origin) || OasSettings.Contains("authTokenProtected:" + origin)
            || OasSettings.Contains("authTokenProtected");
    }

    internal static string StoredClientId(Uri uri) => OasSettings.Get("authClientId:" + Origin(uri), "");
    internal static string GetToken(Uri uri) => ReadProtected(uri, "authTokenProtected:");
    internal static string PendingToken(Uri uri) => ReadProtected(uri, "authRotationProtected:");

    private static string ReadProtected(Uri uri, string prefix)
    {
        var origin = Origin(uri);
        lock (Gate)
        {
            try
            {
                var protectedToken = OasSettings.Get(prefix + origin, "");
                if (protectedToken.Length == 0) return "";
                var encrypted = Convert.FromBase64String(protectedToken);
                var plain = ProtectedData.Unprotect(encrypted, StrictUtf8.GetBytes(origin), DataProtectionScope.CurrentUser);
                return StrictUtf8.GetString(plain);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException or DecoderFallbackException)
            {
                return "";
            }
        }
    }

    internal static string StageRotation(Uri uri)
    {
        lock (Gate)
        {
            var pending = PendingToken(uri);
            if (pending.Length > 0) return pending;
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace('+', '-').Replace('/', '_');
            var origin = Origin(uri);
            var encrypted = ProtectedData.Protect(StrictUtf8.GetBytes(token), StrictUtf8.GetBytes(origin),
                DataProtectionScope.CurrentUser);
            if (!OasSettings.TrySet(("authRotationProtected:" + origin, Convert.ToBase64String(encrypted))))
                throw new System.IO.IOException("无法预存新凭据，未发起轮换");
            return token;
        }
    }

    internal static void FinishRotation(Uri uri, string candidate)
    {
        lock (Gate)
        {
            if (candidate.Length == 0 || PendingToken(uri) != candidate)
                throw new InvalidOperationException("轮换状态已改变");
            var origin = Origin(uri);
            var pending = "authRotationProtected:" + origin;
            if (!OasSettings.TrySet(("authTokenProtected:" + origin, OasSettings.Get(pending, "")), (pending, "")))
                throw new System.IO.IOException("请在设置可写后重新验证凭据");
        }
    }

    internal static void SavePair(Uri uri, string token, string clientId)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("配对响应缺少 token", nameof(token));
        if (string.IsNullOrWhiteSpace(clientId)) throw new ArgumentException("配对响应缺少 client_id", nameof(clientId));
        var origin = Origin(uri);
        var encrypted = ProtectedData.Protect(StrictUtf8.GetBytes(token), StrictUtf8.GetBytes(origin),
            DataProtectionScope.CurrentUser);
        lock (Gate)
        {
            if (!OasSettings.TrySet(("authClientId:" + origin, clientId), ("authRotationProtected:" + origin, ""),
                    ("authTokenProtected:" + origin, Convert.ToBase64String(encrypted))))
                throw new System.IO.IOException("无法保存配对凭据");
        }
    }

    internal static void ClearToken(Uri uri)
    {
        var origin = Origin(uri);
        lock (Gate)
        {
            if (!OasSettings.TrySet(("authTokenProtected:" + origin, ""), ("authRotationProtected:" + origin, "")))
                throw new System.IO.IOException("无法清除本地凭据");
        }
    }

    internal static readonly HttpRequestOptionsKey<bool> CheckCandidate = new("OASX.CheckRotation");

    internal static void ApplyAuthorization(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        var token = uri.AbsolutePath switch
        {
            "/auth/pair" or "/auth/pair/start" => "",
            "/auth/status" when request.Method == HttpMethod.Get &&
                request.Options.TryGetValue(CheckCandidate, out var pending) && pending => PendingToken(uri),
            _ => GetToken(uri),
        };
        request.Headers.Authorization = token.Length == 0 ? null : new AuthenticationHeaderValue("Bearer", token);
    }

    internal static string? ApplyWebSocket(ClientWebSocket socket, Uri uri)
    {
        var token = GetToken(uri);
        if (token.Length == 0) return null;
        var protocol = "oas." + token;
        socket.Options.AddSubProtocol(protocol);
        return protocol;
    }
}

internal sealed class BearerAuthHandler : DelegatingHandler
{
    internal BearerAuthHandler(HttpMessageHandler innerHandler) : base(innerHandler) { }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        OasAuthStore.ApplyAuthorization(request);
        return base.SendAsync(request, cancellationToken);
    }
}

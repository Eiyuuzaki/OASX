using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

internal static class AuthTests
{
    private const string StoredToken = "auth-storage-roundtrip-token";
    private const string FirstToken = "auth-pair-token-one";
    private const string SecondToken = "auth-pair-token-two";

    internal static async Task Run()
    {
        ClearStoredToken();
        try
        {
            await FirstLinkGuard();
            StorageRoundtrip();
            OriginIsolation();
            await StartupOrdering();
            await LocalPairUi();
            await PairRotateRevokeUi();
            await PostWriteEndpoints();
            WebSocketProtocol();
        }
        finally
        {
            ClearStoredToken();
            OasApi.Reset();
        }
    }

    private static async Task FirstLinkGuard()
    {
        var validate = typeof(OasBackendLauncher).GetMethod("TryAddress", StaticPrivate)!;
        bool Accepts(string url, bool local) => (bool)validate.Invoke(null, [url, local, null])!;
        Check(Accepts("localhost:22288", true) && Accepts("http://[::1]:22288", true) &&
              !Accepts("http://remote.invalid", true) && !Accepts("https://localhost", true),
              "本机联动仅接受本机 HTTP 后端");
        Check(Accepts("https://remote.invalid", false) && Accepts("http://192.168.1.1:22288", false) &&
              !Accepts("http://user@localhost", false) && !Accepts("http://localhost:0", true) &&
              !Accepts("http://localhost/path", true), "已有服务接受内网 HTTP 或 HTTPS，拒绝非法来源");
        var pair = typeof(OasAuthApi).GetMethod("PairLaunchedAsync", StaticPrivate)!;
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        Task<bool> Attempt(HttpClient http, Func<bool> current) =>
            (Task<bool>)pair.Invoke(null, [http, key, current])!;
        var uri = new Uri("http://127.0.0.1:63119");
        foreach (var mode in new[] { "old", "wrong", "admin", "used", "not-local", "exited", "remote" })
        {
            var responder = new FakeBackend((req, _) =>
            {
                var nonce = req.Headers.GetValues("X-OASX-Challenge").Single();
                var correct = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(key,
                    Encoding.ASCII.GetBytes(nonce))).ToLowerInvariant();
                return Task.FromResult(FakeBackend.Json(new
                {
                    auth_required = true, loopback = mode != "not-local", paired = mode == "used",
                    admin_configured = mode == "admin",
                    launch_proof = mode switch { "old" => null, "wrong" => new string('0', 64), _ => correct },
                }));
            });
            using var client = new HttpClient(responder)
            {
                BaseAddress = mode == "remote" ? new Uri("https://remote.invalid") : uri,
            };
            var calls = 0;
            var ok = await Attempt(client, () => ++calls == 1 || mode != "exited");
            Check(!ok && responder.Writes == 0 && responder.Requests == (mode == "remote" ? 0 : 1),
                $"联动校验不通过时不取码、不授权：{mode}");
        }
        var reject = new FakeBackend((_, _) => throw new InvalidOperationException("不应发出请求"));
        using var local = new HttpClient(reject) { BaseAddress = uri };
        InvokeStatic("SavePair", uri, StoredToken, Guid.NewGuid().ToString("N"));
        Check(!await Attempt(local, () => true) && reject.Requests == 0, "已有凭据不发起首次配对");
        InvokeStatic("ClearToken", uri);
        Check(!await Attempt(local, () => true) && reject.Requests == 0, "撤销之后仍保留本机配对历史");
    }

    private static void StorageRoundtrip()
    {
        ClearStoredToken();
        var legacy = System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(StoredToken),
            null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
        OasSettings.Set("authTokenProtected", Convert.ToBase64String(legacy));
        Check(GetStoredToken() == "" && !(bool)StaticProperty("HasToken"), "旧全局 DPAPI 凭据不自动归属任何后端");
        OasSettings.Set("authTokenProtected", "");
        var clientId = GetClientId();
        Check(Guid.TryParseExact(clientId, "N", out _), "client_id 是稳定的 32 位随机标识");
        InvokeStatic("SavePair", Backend, StoredToken, clientId);
        Check(GetStoredToken() == StoredToken && (bool)StaticProperty("HasToken")!,
            "DPAPI CurrentUser 加密后可解密当前 token");
        var settings = File.ReadAllText(Path.Combine(Output, "settings.json"));
        Check(settings.Contains("authTokenProtected") && !settings.Contains(StoredToken),
            "设置文件不落 token 明文");
        var needle = Encoding.UTF8.GetBytes(StoredToken);
        var leakFiles = Directory.EnumerateFiles(Output, "*", SearchOption.AllDirectories)
            .Select(File.ReadAllBytes)
            .Where(bytes => bytes.AsSpan().IndexOf(needle) >= 0).ToList();
        Check(leakFiles.Count == 0, "隔离证据目录不泄露 token");
        ClearStoredToken();
        Check(GetStoredToken().Length == 0 && !(bool)StaticProperty("HasToken")!,
            "清除后回到未配对状态");
    }

    private static async Task StartupOrdering()
    {
        var startup = typeof(OASX.App).GetProperty("BackendStartup", StaticPrivate)!;
        var saved = startup.GetValue(null);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        Inject(backend);
        var page = new SettingsPage();
        var host = new Window { Content = page, Width = 1000, Height = 620, ShowActivated = false };
        try
        {
            startup.SetValue(null, ready.Task);
            var accounts = new GlobalAccountContext().LoadAccountsAsync();
            host.Show();
            await Until(() => Control<TextBlock>(page, "NotifyStatusText").Text == "等待后端启动…", "设置页等待后端启动");
            Call(page, "TestBackend_Click", page, new RoutedEventArgs());
            Check(!accounts.IsCompleted && backend.Requests == 0, "冷启动就绪前，账号、通知、提醒和连接测试均不抢发请求");
            ready.SetResult();
            await accounts.WaitAsync(TimeSpan.FromSeconds(4));
            await Until(() => Control<TextBlock>(page, "BackendStatusText").Text == "未配对" &&
                Control<TextBlock>(page, "NotifyStatusText").Text.Contains("配对") &&
                Control<TextBlock>(page, "AlertStatusText").Text.Contains("配对"), "就绪后显示未配对");
            Check(backend.Paths.Count(p => p == "/config_list") == 2 &&
                backend.Paths.All(p => p == "/config_list" || p == "/resource/accounts") &&
                !Control<Border>(page, "NotifySection").IsEnabled &&
                !Control<Border>(page, "AlertSection").IsEnabled && backend.Writes == 0,
                "启动完成后先核验（聚合账号探测 401 即停），未配对不加载受保护配置、不自动申请配对码");
        }
        finally
        {
            host.Close();
            startup.SetValue(null, saved);
            ready.TrySetResult();
        }
    }

    private static async Task LocalPairUi()
    {
        var original = OasSettings.BackendAddress;
        var backend = new AuthBackend(FirstToken);
        try
        {
            InvokeStatic("SavePair", Backend, StoredToken, GetClientId());
            backend.ExpectedToken = StoredToken;
            Inject(backend);
            var page = new SettingsPage();
            await CallAsync(page, "VerifyConnectionAsync", false);
            Check(backend.Requests.Single() is { Path: "/auth/status", Authorization: StoredToken } &&
                Control<Button>(page, "GenerateCodeButton").IsEnabled, "核验当前凭据后允许添加其他设备");
            backend.Requests.Clear();
            Call(page, "GenerateCode_Click", page, new RoutedEventArgs());
            var display = Control<TextBlock>(page, "GeneratedCodeText");
            await Until(() => display.Text.StartsWith("01234567"), "本机生成八位配对码，保留前导零");
            Check(backend.Requests.Single() is { Path: "/auth/pair/start", Authorization: null } &&
                GetStoredToken() == StoredToken, "仅取码不更换本机凭据，不发送已有 Bearer");
            ClearStoredToken();
            Call(page, "RefreshAuthState");
            Check(Control<Button>(page, "LocalPairButton").IsEnabled, "清除并刷新后重新开放本机配对");
            Call(page, "LocalPair_Click", page, new RoutedEventArgs());
            await Until(() => GetStoredToken() == FirstToken && display.Text.Length == 0, "本机配对成功并隐藏旧码");
            Check(backend.Requests.Select(r => r.Path).SequenceEqual(["/auth/pair/start", "/auth/pair/start", "/auth/pair"]) &&
                backend.Requests.All(r => r.Method == HttpMethod.Post && r.Authorization is null) &&
                backend.Requests.Last().Body.Contains("01234567"), "本机一键配对不需输入码，直接兑换新码");
            ClearStoredToken();
            var isLocal = typeof(OasAuthApi).GetMethod("IsLocalBackend", StaticPrivate)!;
            bool Local(string url) => (bool)isLocal.Invoke(null, [new Uri(url)])!;
            Check(Local("http://localhost") && Local("https://[::1]") && Local("http://127.0.0.1") &&
                !Local("http://localhost.example") && !Local("http://user@localhost") && !Local("http://192.168.1.1"),
                "仅精确回环来源可使用本机入口");
            OasSettings.BackendAddress = "https://remote.invalid";
            Inject(backend);
            var remote = new SettingsPage();
            Check(Control<Button>(remote, "LocalPairButton").Visibility == Visibility.Collapsed &&
                Control<Button>(remote, "GenerateCodeButton").Visibility == Visibility.Collapsed &&
                Control<Button>(remote, "PairButton").IsEnabled, "远端仅允许手动配对");
            Call(remote, "LocalPair_Click", remote, new RoutedEventArgs());
            await Until(() => Control<TextBlock>(remote, "PairStatusText").Text.Contains("失败"), "拒绝远端取码");
            Check(backend.Requests.Count == 3, "远端取码在发送前拒绝");
        }
        finally
        {
            OasSettings.BackendAddress = original;
            OasApi.Reset();
            ClearStoredToken();
        }
    }

    private static async Task PairRotateRevokeUi()
    {
        ClearStoredToken();
        var backend = new AuthBackend(FirstToken);
        Inject(backend);
        var page = new SettingsPage();
        Check((bool)StaticProperty("HasToken")! == false,
            "配对前页面处于未配对状态");
        Check(Control<System.Windows.Controls.Button>(page, "RotateTokenButton").IsEnabled == false &&
            Control<System.Windows.Controls.Button>(page, "RevokeTokenButton").IsEnabled == false,
            "未配对时轮换与撤销按钮不可用");

        Control<Wpf.Ui.Controls.TextBox>(page, "PairCodeBox").Text = "12345678";
        Call(page, "Pair_Click", page, new RoutedEventArgs());
        await Until(() => GetStoredToken() == FirstToken &&
            Control<TextBlock>(page, "PairStatusText").Text == "配对成功", "设置页完成配对");
        Check(Control<Wpf.Ui.Controls.TextBox>(page, "PairCodeBox").Text.Length == 0,
            "配对完成后不保留一次性配对码");
        var pair = backend.Requests.Single(r => r.Path == "/auth/pair");
        Check(pair.Method == HttpMethod.Post &&
            pair.Authorization is null &&
            pair.Body == JsonSerializer.Serialize(new { code = "12345678", client_id = backend.ClientId }),
            "配对请求携带 JSON code 和稳定 client_id");
        Check(Control<System.Windows.Controls.Button>(page, "RotateTokenButton").IsEnabled &&
            Control<System.Windows.Controls.Button>(page, "RevokeTokenButton").IsEnabled,
            "配对成功后轮换与撤销可用");

        backend.ExpectedToken = FirstToken;
        Inject(backend);
        Check(Control<Button>(page, "LocalPairButton").Visibility == Visibility.Collapsed &&
              Control<Button>(page, "PairButton").Visibility == Visibility.Collapsed &&
              Control<Border>(page, "ManageAuthPanel").Visibility == Visibility.Collapsed,
              "已配对隐藏重复配对入口，授权操作默认收起");
        Call(page, "ManageAuth_Click", page, new RoutedEventArgs());
        Call(page, "RotateToken_Click", page, new RoutedEventArgs());
        await Until(() => GetStoredToken() != FirstToken &&
            Control<TextBlock>(page, "PairStatusText").Text == "已轮换凭据", "设置页完成轮换");
        var rotated = GetStoredToken();
        var rotate = backend.Requests.Single(r => r.Path == "/auth/rotate/commit");
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(rotated))).ToLowerInvariant();
        Check(rotated.Length == 64 && rotate.Method == HttpMethod.Post &&
            rotate.Body == JsonSerializer.Serialize(new { next_hash = expected }) &&
            rotate.Scheme == "Bearer" && rotate.Authorization == FirstToken,
            "轮换只提交候选摘要和当前 Bearer");

        backend.ExpectedToken = rotated;
        await AuthorizedTransports(backend);
        Inject(backend);
        Control<TextBlock>(page, "BackendStatusText").Text = "连接正常";
        Call(page, "RevokeToken_Click", page, new RoutedEventArgs());
        Call(page, "CancelRevoke_Click", page, new RoutedEventArgs());
        Check(GetStoredToken() == rotated && backend.Requests.All(r => r.Path != "/auth/revoke"), "取消撤销不发送请求");
        Call(page, "RevokeToken_Click", page, new RoutedEventArgs());
        Call(page, "ConfirmRevoke_Click", page, new RoutedEventArgs());
        await Until(() => GetStoredToken().Length == 0 &&
            Control<TextBlock>(page, "PairStatusText").Text == "已撤销配对", "设置页完成撤销");
        Check(Control<TextBlock>(page, "BackendStatusText").Text != "连接正常" &&
            !Control<Border>(page, "NotifySection").IsEnabled && !Control<Border>(page, "AlertSection").IsEnabled,
            "撤销后不再显示已连接，不允许继续编辑旧通知配置");
        var revoke = backend.Requests.Single(r => r.Path == "/auth/revoke");
        Check(revoke.Method == HttpMethod.Post && revoke.Body.Length == 0 &&
            revoke.Scheme == "Bearer" && revoke.Authorization == rotated,
            "撤销使用空 POST 和当前 Bearer");
        Check(GetClientId() == backend.ClientId &&
            Control<System.Windows.Controls.Button>(page, "RotateTokenButton").IsEnabled == false &&
            Control<System.Windows.Controls.Button>(page, "RevokeTokenButton").IsEnabled == false,
            "撤销保留 client_id 并回到未配对状态");
    }

    private static async Task AuthorizedTransports(AuthBackend backend)
    {
        var current = backend.ExpectedToken;
        Inject(backend);
        Field(typeof(OasApi), "_httpLong", true).SetValue(null, CreateClient(backend));
        _ = await OasApi.GetConfigListAsync();
        var config = backend.Requests.Last(r => r.Path == "/config_list");
        Check(config.Scheme == "Bearer" && config.Authorization == current,
            "共享 REST 客户端自动携带当前 Bearer");

        using (var client = CreateClient(backend))
        using (var response = await client.GetAsync("/long-request"))
        {
            var request = backend.Requests.Last(r => r.Path == "/long-request");
            Check(response.IsSuccessStatusCode && request.Authorization == current,
                "独立长超时客户端自动携带当前 Bearer");
        }

        var factory = typeof(OasApi).GetMethod("CreateStreamingClient", StaticPrivate)!;
        using (var streaming = (HttpClient)factory.Invoke(null, [backend])!)
        using (var response = await streaming.GetAsync("/logs/oas1/stream",
            HttpCompletionOption.ResponseHeadersRead))
        {
            var request = backend.Requests.Last(r => r.Path == "/logs/oas1/stream");
            Check(response.IsSuccessStatusCode && request.Authorization == current,
                "LogStream 流式客户端自动携带当前 Bearer");
        }
    }

    private static async Task PostWriteEndpoints()
    {
        ClearStoredToken();
        var backend = new AuthBackend(FirstToken);
        InvokeStatic("SavePair", Backend, SecondToken, GetClientId());
        backend.ExpectedToken = SecondToken;
        Inject(backend);
        _ = await OasApi.StartScriptAsync("oas1");
        _ = await OasApi.StopScriptAsync("oas1");
        await OasApi.StopServerAsync();
        var start = backend.Requests.Single(r => r.Path == "/oas1/start");
        var stop = backend.Requests.Single(r => r.Path == "/oas1/stop");
        var kill = backend.Requests.Single(r => r.Path == "/home/kill_server");
        Check(start.Method == HttpMethod.Post && stop.Method == HttpMethod.Post &&
            kill.Method == HttpMethod.Post, "脚本启停与停止后端统一使用 POST");
        Check(new[] { start, stop, kill }.All(r => r.Authorization == SecondToken),
            "写操作自动携带当前 Bearer");

        var page = new SettingsPage();
        Call(page, "StopBackend_Click", page, new RoutedEventArgs());
        await Until(() => backend.Requests.Count(r => r.Path == "/home/kill_server") == 2,
            "设置页停止后端改走共享 POST 助手");
        var pageKill = backend.Requests.Last(r => r.Path == "/home/kill_server");
        Check(pageKill.Method == HttpMethod.Post && pageKill.Authorization == SecondToken,
            "设置页 kill_server 保留 Bearer 并使用 POST");
    }

    private static void OriginIsolation()
    {
        var clientId = GetClientId();
        InvokeStatic("SavePair", Backend, StoredToken, clientId);
        foreach (var other in new[]
        {
            new UriBuilder(Backend) { Host = "localhost" }.Uri,
            new UriBuilder(Backend) { Port = Backend.Port + 1 }.Uri,
            new UriBuilder(Backend) { Scheme = "https" }.Uri,
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, other);
            InvokeStatic("ApplyAuthorization", request);
            using var socket = new ClientWebSocket();
            var ws = new UriBuilder(other) { Scheme = other.Scheme == "https" ? "wss" : "ws" }.Uri;
            Check(request.Headers.Authorization is null && InvokeStatic("ApplyWebSocket", socket, ws) is null &&
                (string)InvokeStatic("GetClientId", other) != clientId,
                $"不同来源 {other.Authority} ({other.Scheme}) 不复用 Bearer、WS 子协议或 client_id");
        }
        ClearStoredToken();
        var secure = new Uri("https://LOCALHOST:443/auth/pair");
        InvokeStatic("SavePair", secure, FirstToken, clientId);
        Check((string)InvokeStatic("GetToken", new Uri("wss://localhost/ws/test")) == FirstToken &&
            (string)InvokeStatic("GetToken", new Uri("ws://localhost:443/ws/test")) == "",
            "HTTPS 与 WSS 共享规范化来源，但拒绝同端口 WS 降级复用");
        InvokeStatic("ClearToken", secure);
    }

    private static void WebSocketProtocol()
    {
        InvokeStatic("SavePair", Backend, SecondToken, GetClientId());
        var socket = new ClientWebSocket();
        try
        {
            InvokeStatic("ApplyWebSocket", socket, new UriBuilder(Backend) { Scheme = "ws" }.Uri);
            var options = socket.Options.GetType().GetProperty("RequestedSubProtocols",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(socket.Options)!;
            Check(options.ToString() == "System.Collections.Generic.List`1[System.String]" &&
                ((List<string>)options).Single() == "oas." + SecondToken,
                "ScriptSocket 握手子协议为 oas 加当前 token");
        }
        finally
        {
            socket.Dispose();
            ClearStoredToken();
        }
    }

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var factory = typeof(OasApi).GetMethod("CreateClient", StaticPrivate)!;
        return (HttpClient)factory.Invoke(null, [TimeSpan.FromSeconds(5), handler])!;
    }

    private static readonly Type StoreType = typeof(OasApi).Assembly
        .GetType("OASX.Services.OasAuthStore")!;

    private static object InvokeStatic(string name, params object?[] args) =>
        StoreType.GetMethod(name, StaticPrivate)!.Invoke(null, args)!;

    private static Uri Backend => new(OasSettings.BackendAddress);

    private static string GetClientId() => (string)InvokeStatic("GetClientId", Backend);

    private static string GetStoredToken() => (string)InvokeStatic("GetToken", Backend);

    private static void ClearStoredToken() => InvokeStatic("ClearToken", Backend);

    private static object StaticProperty(string name) =>
        StoreType.GetProperty(name, StaticPrivate)!.GetValue(null)!;

    internal sealed record AuthRequest(
        HttpMethod Method,
        string Path,
        string Body,
        string? Scheme,
        string? Authorization);

    internal sealed class AuthBackend(string firstToken) : HttpMessageHandler
    {
        internal string ClientId { get; } = GetClientId();
        internal string ExpectedToken { get; set; } = "";
        internal readonly List<AuthRequest> Requests = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.RequestUri!.IsLoopback, "认证测试请求被限制到 loopback");
            var body = request.Content is null ? "" :
                await request.Content.ReadAsStringAsync(cancellationToken);
            var path = request.RequestUri.AbsolutePath;
            var authorization = request.Headers.Authorization;
            var record = new AuthRequest(request.Method, path, body,
                authorization?.Scheme, authorization?.Parameter);
            Requests.Add(record);
            if (path is not ("/auth/pair" or "/auth/pair/start") && authorization?.Parameter != ExpectedToken)
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("token mismatch"),
                };
            return path switch
            {
                "/auth/pair/start" => Json(new { code = "01234567", expires_at = DateTimeOffset.UtcNow.AddMinutes(10) }),
                "/auth/pair" => Json(new { token = firstToken, client_id = ClientId }),
                "/auth/rotate/commit" => Json(new { success = true, client_id = ClientId }),
                "/auth/status" => Json(new { auth_required = true, paired = true, authenticated = true,
                    client_id = ClientId, client_token_count = 1, created_at = DateTimeOffset.UtcNow }),
                "/auth/revoke" => Json(new { success = true }),
                "/config_list" => Json(new[] { "oas1" }),
                "/home/kill_server" or "/oas1/start" or "/oas1/stop" =>
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("success"),
                    },
                _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("event: ready\n\n"),
                },
            };
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, OasApi.JsonOptions),
                Encoding.UTF8, "application/json"),
        };
    }
}

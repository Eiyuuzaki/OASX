using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace OASX.Services;

public static class OasBackendLauncher
{
    private static string ResolveDefaultWorkDir()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "OAS"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "OAS")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "OAS")),
        ];
        foreach (var candidate in candidates)
        {
            if (IsInstallation(candidate)) return candidate;
        }
        return "";
    }

    public static bool Enabled => OasSettings.Get("autoStartBackend", "true") == "true";
    public static string WorkDir => OasSettings.Get("oasWorkDir", ResolveDefaultWorkDir());

    internal static bool IsInstallation(string dir) => Path.IsPathFullyQualified(dir) &&
        dir.Length >= 3 && char.IsAsciiLetter(dir[0]) && dir[1] == ':' &&
        File.Exists(Path.Combine(dir, "toolkit", "python.exe")) && File.Exists(Path.Combine(dir, "server.py"));

    internal static bool TryAddress(string input, bool local, out string address)
    {
        address = "";
        var value = input.Trim();
        if (value.Length == 0 || value.Contains('\\')) return false;
        if (!value.Contains("://", StringComparison.Ordinal)) value = "http://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Port <= 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            string.IsNullOrEmpty(uri.Host) || uri.AbsolutePath != "/") return false;
        if (local && (uri.Scheme != "http" || !OasAuthApi.IsLocalBackend(uri))) return false;
        address = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }

    internal sealed record LaunchResult(string? Error = null, bool Paired = false);

    private static readonly SemaphoreSlim LaunchGate = new(1, 1);
    private static readonly Dictionary<int, Process> Children = [];

    internal static void DisposeChildren()
    {
        lock (Children)
        {
            foreach (var proc in Children.Values)
            {
                try { proc.Dispose(); } catch { }
            }
            Children.Clear();
        }
    }

    public static async Task<bool> EnsureRunningAsync()
    {
        var address = OasSettings.BackendAddress;
        var directory = WorkDir;
        bool Current() => Enabled && !OasSettings.SetupDeferred && address == OasSettings.BackendAddress && directory == WorkDir;
        if (!Current() || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || !OasAuthApi.IsLocalBackend(uri))
            return false;
        var result = await StartAsync(uri, directory, Current);
        if (result.Error != null) LogPaths.Append("startup.log", result.Error);
        return result.Error == null;
    }

    internal static async Task<LaunchResult> StartAsync(Uri uri, string directory, Func<bool> current,
                                                         Func<bool>? saveFirstLink = null)
    {
        if (!OasAuthApi.IsLocalBackend(uri) || (saveFirstLink != null && uri.Scheme != "http"))
            return new("本机联动只能启动本机 HTTP 后端。");
        if (!LaunchGate.Wait(0)) return new("后端正在启动，请稍后重试。");
        byte[]? key = null;
        try
        {
            var probe = await ProbeAsync(uri);
            if (probe.Error != null) return new(probe.Error);
            Process? child = null;
            if (probe.Ready is null)
            {
                if (!current()) return new("后端设置已更改，请重新确认。");
                if (!IsInstallation(directory)) return new(@"后端目录无效，请检查 server.py 和 toolkit\python.exe。");
                foreach (var (port, exited) in Children.Where(p => p.Value.HasExited).ToArray())
                {
                    Children.Remove(port);
                    exited.Dispose();
                }
                // 超时不会终止用户的进程；重试只等待原进程，不延续上一次的配对授权。
                if (!Children.TryGetValue(uri.Port, out child))
                {
                    if (saveFirstLink != null && !OasAuthStore.HasPairingHistory(uri))
                        key = RandomNumberGenerator.GetBytes(32);
                    child = Launch(directory, uri.Port, saveFirstLink != null, key);
                    if (child == null) return new("无法启动后端，请检查所选目录和 Python 运行环境。");
                    Children.Add(uri.Port, child);
                }
                var error = await WaitForReadyAsync(uri, child, current);
                if (error != null) return new(error);
            }
            if (!current()) return new("后端设置已更改，请重新确认。");
            if (saveFirstLink == null) return new();
            if (!saveFirstLink()) return new("后端已响应，但无法保存设置，请检查当前用户的目录写入权限。");
            if (child == null || key == null) return new();
            bool StillOurs() => current() && !child.HasExited && Enabled && directory == WorkDir &&
                                uri.GetLeftPart(UriPartial.Authority) == OasSettings.BackendAddress;
            return new(Paired: await TryPairAsync(uri, key, StillOurs));
        }
        catch (Exception ex)
        {
            LogPaths.Append("startup.log", $"启动失败：{ex.GetType().Name}");
            return new("无法启动后端，请检查 Python 运行环境、目录权限和后端日志。");
        }
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            LaunchGate.Release();
        }
    }

    private static Process? Launch(string directory, int port, bool firstLink, byte[]? key)
    {
        var psi = new ProcessStartInfo(Path.Combine(directory, "toolkit", "python.exe"))
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
        };
        psi.ArgumentList.Add(Path.Combine(directory, "server.py"));
        if (firstLink || OasSettings.Get("onboarding", "") == "linked")
        {
            psi.ArgumentList.Add("--port");
            psi.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        }
        psi.Environment.Remove("OASX_LAUNCH_ID");
        if (key != null) psi.Environment["OASX_LAUNCH_ID"] = Convert.ToHexString(key).ToLowerInvariant();
        var child = Process.Start(psi);
        // 保留进程句柄用于防重，不让 StartInfo 长期持有启动凭据。
        psi.Environment.Remove("OASX_LAUNCH_ID");
        return child;
    }

    private static async Task<string?> WaitForReadyAsync(Uri uri, Process child, Func<bool> current)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            while (true)
            {
                await Task.Delay(500, deadline.Token);
                if (!current()) return "后端设置已更改，请重新确认。";
                if (child.HasExited) break;
                var probe = await ProbeAsync(uri, deadline.Token);
                if (child.HasExited) break;
                if (probe.Ready != null) return probe.Error;
            }
            return $"后端启动时进程已退出（退出码 {child.ExitCode}），请检查运行环境和后端日志。";
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return "后端启动超时，请检查服务状态和端口后重试。";
        }
    }

    private static async Task<bool> TryPairAsync(Uri uri, byte[] key, Func<bool> current)
    {
        try
        {
            using var http = CreateLaunchClient(uri);
            var paired = await OasAuthApi.PairLaunchedAsync(http, key, current);
            if (paired) return true;
            // false = 未自动配对（含凭据门超时）：转手动配对，不弹错、不清本地凭据。
            LogPaths.Append("startup.log", "自动配对未完成，转手动配对；本地凭据不清除");
            return false;
        }
        catch (Exception ex)
        {
            // 服务已经响应，旧版接口、身份不符或兑换异常都交给用户手动配对。
            LogPaths.Append("startup.log", $"首次配对未确认：{ex.GetType().Name}");
            return false;
        }
    }

    private static HttpClient CreateLaunchClient(Uri uri)
    {
        // 核验后不能在新 TCP 连接上兑换配对码，防止端口易主。
        var connected = 0;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ConnectCallback = async (context, ct) =>
            {
                if (Interlocked.Exchange(ref connected, 1) != 0)
                    throw new IOException("首次配对连接已断开");
                var ip = uri.IdnHost == "::1" ? IPAddress.IPv6Loopback : IPAddress.Loopback;
                var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(ip, uri.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new HttpClient(new BoundedResponseHandler(handler, 4096))
        {
            BaseAddress = uri, Timeout = TimeSpan.FromSeconds(5),
        };
    }

    private static async Task<bool?> PingAsync() =>
        (await ProbeAsync(new Uri(OasSettings.BackendAddress))).Ready;

    // 只有明确拒绝连接才视为端口空闲；错误响应、超时都不能据此启动第二个进程。
    private static async Task<(bool? Ready, string? Error)> ProbeAsync(Uri uri, CancellationToken ct = default)
    {
        try
        {
            // Windows 依次尝试 localhost 的 IPv6 和 IPv4 时，明确拒绝可能需要约 4 秒。
            using var http = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            }) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(7) };
            using var res = await http.GetAsync("/test", HttpCompletionOption.ResponseHeadersRead, ct);
            return res.IsSuccessStatusCode
                ? (true, null)
                : (false, $"后端探活返回 HTTP {(int)res.StatusCode}，请检查地址和端口占用后重试。");
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            return (null, null);
        }
        catch (OperationCanceledException)
        {
            return (false, "后端探活超时，请检查服务状态和端口后重试。");
        }
        catch (HttpRequestException)
        {
            return (false, "后端连接异常，请检查地址和端口占用后重试。");
        }
    }
}

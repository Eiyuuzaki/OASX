using System.IO;
using System.Reflection;
using System.Windows;
using OASX.Services;
using OASX.Views;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>安全与生命周期专项回归：诊断路径注入防护、SSE append 解析、
/// device 目录不抢占 canonical、LogPage 卸载释放流与事件订阅。</summary>
internal static class SecurityAndLifecycleTests
{
    internal static async Task Run()
    {
        DiagnosticPathValidation();
        LogStreamAppendParsing();
        CanonicalPrefersRealSchedulerOverDevice();
        await LogPageUnloadedCleansSubscriptionsAndStream();
    }

    private static void DiagnosticPathValidation()
    {
        var method = typeof(SettingsPage).GetMethod("TryResolveLocalDiagnosticZipPath", StaticPrivate)
            ?? throw new MissingMethodException(nameof(SettingsPage), "TryResolveLocalDiagnosticZipPath");
        var local = new Uri("http://127.0.0.1:22288");
        var remote = new Uri("https://backend.example:22288");

        var validZip = Path.Combine(Output, "oas_diag_all_20261217.zip");
        File.WriteAllText(validZip, "PK");

        bool Invoke(Uri? backend, string? raw, out string resolved)
        {
            object?[] args = [backend, raw, null];
            var ok = (bool)method.Invoke(null, args)!;
            resolved = (string?)args[2] ?? "";
            return ok;
        }

        Check(Invoke(local, validZip, out var okPath) && okPath == Path.GetFullPath(validZip),
            "本机真实存在的 oas_diag_*.zip 通过诊断路径校验");
        Check(!Invoke(remote, validZip, out _), "远端后端返回的本地路径被拒绝");
        Check(!Invoke(local, validZip + "\",calc.exe", out _), "含双引号的命令行注入载荷被拒绝");
        Check(!Invoke(local, @"\\attacker\share\oas_diag_1.zip", out _), "UNC 路径被拒绝");
        Check(!Invoke(local, @"C:\Windows\System32\calc.exe", out _), "非 oas_diag_*.zip 可执行文件被拒绝");
    }

    private static void LogStreamAppendParsing()
    {
        var extract = typeof(OasLogStream).GetMethod("ExtractLines", StaticPrivate)
            ?? throw new MissingMethodException(nameof(OasLogStream), "ExtractLines");

        var backendAppend = """
            {"script_name":"oas1","file_name":"2026-12-17_oas1.txt","lines":[
              {"file_name":"2026-12-17_oas1.txt","line_no":1,"offset":0,"byte_length":20,"text":"2026-12-17 INFO ok","line_truncated":false},
              {"file_name":"2026-12-17_oas1.txt","line_no":2,"offset":20,"byte_length":22,"text":"2026-12-17 WARN tip","line_truncated":false}
            ]}
            """;
        var parsed = (string[])extract.Invoke(null, [backendAppend])!;
        Check(parsed.SequenceEqual(["2026-12-17 INFO ok", "2026-12-17 WARN tip"]),
            "OasLogStream 正确解析后端 append 事件的 LogLine 对象数组");

        var legacy = """{"lines":["line-a","line-b"]}""";
        var legacyParsed = (string[])extract.Invoke(null, [legacy])!;
        Check(legacyParsed.SequenceEqual(["line-a", "line-b"]),
            "OasLogStream 仍兼容旧版字符串数组");
    }

    private static void CanonicalPrefersRealSchedulerOverDevice()
    {
        var ctx = new GlobalAccountContext();
        var entries = new List<AccountEntry>
        {
            new("device", "r1@100", "测试甲", 60, "区服", "1001", ["2026-12-17", "2026-12-16"],
                LatestDate: "2026-12-17", Configs: ["oas1", "device"]),
            new("oas1", "r1@100", "测试甲", 60, "区服", "1001", ["2026-12-17", "2026-12-16"],
                LatestDate: "2026-12-16", Configs: ["oas1", "device"]),
        };
        Field(typeof(GlobalAccountContext), "_accounts").SetValue(ctx, entries);
        var options = ctx.BuildOptions();
        Check(options.Count == 1 && options[0].Entry.Config == "oas1",
            "device 目录日期更新时仍优先选择真实调度器作为 canonical");
    }

    private static async Task LogPageUnloadedCleansSubscriptionsAndStream()
    {
        var ctx = GlobalAccountContext.Instance;
        var before = CurrentChangedCount(ctx);
        Inject(new FakeBackend((r, _) => Task.FromResult(
            r.RequestUri!.AbsolutePath == "/config_list"
                ? FakeBackend.Json(Array.Empty<string>())
                : FakeBackend.Error())));

        var page = new LogPage();
        var stream = (OasLogStream)Field(typeof(LogPage), "_stream").GetValue(page)!;
        stream.Start("oas1");
        var cts = (CancellationTokenSource)Field(typeof(OasLogStream), "_cts").GetValue(stream)!;
        Check(!cts.IsCancellationRequested && stream.IsRunning,
            "卸载前日志 SSE 流正在运行且取消令牌尚未取消");
        Check(CurrentChangedCount(ctx) == before + 1, "LogPage 构造后订阅了全局账号切换事件");

        Call(page, "Page_Unloaded", page, new RoutedEventArgs());
        Check(cts.IsCancellationRequested, "LogPage 卸载同步取消了日志 SSE 流");
        Check(CurrentChangedCount(ctx) == before, "LogPage 卸载后取消了全局账号切换订阅（无内存泄漏）");
        // 503 假后端下 IsRunning 在重试中保持 true，cts 取消是清理动作的直接证据。
        await Until(() => !stream.IsRunning, "LogPage 卸载后 SSE 流停止");
    }

    private static int CurrentChangedCount(GlobalAccountContext ctx)
    {
        var del = (Delegate?)Field(typeof(GlobalAccountContext), "CurrentChanged").GetValue(ctx);
        return del?.GetInvocationList().Length ?? 0;
    }
}

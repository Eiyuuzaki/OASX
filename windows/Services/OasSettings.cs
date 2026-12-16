using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OASX.Services;

/// <summary>
/// 应用设置：%LOCALAPPDATA%\OASX\settings.json 持久化。
///
/// ⚠️ 故意不用 ApplicationData.Current / LocalSettings——
/// 这套 WinRT 存储对 unpackaged 应用的 API 面在 WASDK 1.x/2.x 之间
/// 反复变动（Current 要求包标识，unpackaged 调用直接以 0x80073D54
/// 崩溃），纯文件存储零平台耦合，也方便排查。
/// </summary>
public static class OasSettings
{
    /// <summary>
    /// 设置文件路径：多候选 + 可写探测。
    /// 某些宿主环境（沙箱/继承 ACL）下 %LOCALAPPDATA%\OASX 可能不可写，
    /// 因此按序探测：LocalAppData → RoamingAppData → exe 目录，取第一个可写的。
    /// </summary>
    private static string? _resolvedPath;

    private static string FilePath => _resolvedPath ??= ResolveWritablePath();

    private static string ResolveWritablePath()
    {
        // 设置必须落在**用户级固定位置**：早期版本按「第一个可写」回退到
        // exe 旁，导致每个构建目录各一份 settings.json——换 exe 启动
        // （重新发布/换构建）时设置全丢，表现为「材质/主题重启就掉」。
        var candidates = new List<string>();
        // LOCALAPPDATA 环境变量最可靠（SpecialFolder 在个别宿主下返回空）
        var localEnv = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localEnv))
        {
            candidates.Add(Path.Combine(localEnv, "OASX", "settings.json"));
        }
        var local = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            candidates.Add(Path.Combine(local, "OASX", "settings.json"));
        }
        var roaming = Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(roaming))
        {
            candidates.Add(Path.Combine(roaming, "OASX", "settings.json"));
        }
        // 最后才是 exe 目录（便携/完全无权限环境兜底）
        var exeDir = Path.Combine(AppContext.BaseDirectory, "settings.json");
        candidates.Add(exeDir);

        foreach (var c in candidates)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(c)!);
                var probe = c + ".probe";
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                // 一次性迁移：新位置没有设置，而 exe 旁有旧设置 → 导入
                if (!File.Exists(c) && File.Exists(exeDir)
                    && !string.Equals(c, exeDir, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        File.Copy(exeDir, c, overwrite: false);
                    }
                    catch
                    {
                        // 迁移失败不影响使用（会以默认值启动）
                    }
                }
                try
                {
                    LogPaths.Append("settings_path.log",
                        $"{DateTime.Now:HH:mm:ss} OK   {c}");
                }
                catch
                {
                    // 诊断日志失败不影响主流程
                }
                return c;
            }
            catch (Exception ex)
            {
                // 该候选不可写，试下一个（记录原因：历史 bug 里这里静默过，
                // 导致"设置存到 exe 旁、换构建就丢"很久没被发现）
                try
                {
                    LogPaths.Append("settings_path.log",
                        $"{DateTime.Now:HH:mm:ss} FAIL {c} :: {ex.GetType().Name}: " +
                        $"{ex.Message}");
                }
                catch
                {
                    // 诊断日志失败不影响主流程
                }
            }
        }
        return candidates[0];   // 全失败：仍用首选，Save 会落错误日志
    }

    private static readonly object Gate = new();
    private static Dictionary<string, string>? _cache;
    private static bool _loadFailed;

    private static Dictionary<string, string> Load()
    {
        lock (Gate)
        {
            if (_cache is not null) return _cache;
            _loadFailed = false;
            try
            {
                if (File.Exists(FilePath))
                {
                    _cache = JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(FilePath)) ?? [];
                    return _cache;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 瞬时文件锁/权限错误：不缓存为空表，避免后续 Set 覆写掉已有配置。
                _loadFailed = true;
                LogPaths.Append("settings_error.log", $"{DateTime.Now:HH:mm:ss} load {ex.GetType().Name}");
                return [];
            }
            catch
            {
                // JSON 损坏就重置（与 GetStorage 的容错一致）
            }
            _cache = [];
            return _cache;
        }
    }

    internal static bool TrySet(params (string Key, string Value)[] changes)
    {
        lock (Gate)
        {
            var current = Load();
            if (_loadFailed) return false;
            var next = new Dictionary<string, string>(current);
            foreach (var (key, value) in changes) next[key] = value;
            var temp = $"{FilePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, next, new JsonSerializerOptions { WriteIndented = true });
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, FilePath, overwrite: true);
                _cache = next;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogPaths.Append("settings_error.log", $"{DateTime.Now:HH:mm:ss} {ex.GetType().Name}");
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                return false;
            }
        }
    }

    internal static bool NeedsSetup => Load().Count == 0;
    internal static bool SetupDeferred => Get("onboarding", "") == "later";
    internal static bool Contains(string key) => Load().ContainsKey(key);

    public static string Get(string key, string fallback) =>
        Load().TryGetValue(key, out var v) ? v : fallback;

    /// <summary>写入设置。返回是否落盘成功——关键调用点必须检查，
    /// 否则目录不可写时表现为"设了又掉"（历史上静默吞掉很久没被发现）。</summary>
    public static bool Set(string key, string value) => TrySet((key, value));

    /// <summary>OAS 后端地址（默认本机 22288）。</summary>
    public static string BackendAddress
    {
        get => Get("backendAddress", "http://127.0.0.1:22288");
        set => Set("backendAddress", value);
    }

    /// <summary>主题模式：system / light / dark。</summary>
    public static string ThemeMode
    {
        get => Get("themeMode", "system");
        set => Set("themeMode", value);
    }

    /// <summary>背景材质：mica / acrylic / none（BGI 同款选项）。</summary>
    public static string BackdropMode
    {
        get => Get("backdropMode", "mica");
        set => Set("backdropMode", value);
    }
}

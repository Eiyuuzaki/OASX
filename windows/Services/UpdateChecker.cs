using System.Net.Http;
using System.Xml.Linq;

namespace OASX.Services;

/// <summary>
/// 更新检查：读 GitHub Releases 的 Atom 订阅源（releases.atom）。
/// 不用 REST API：api.github.com 对未认证请求按 IP 限流（代理出口 IP 常被打满，
/// 实测返回 403 "API rate limit exceeded"），而 atom 源没有这个限制。
/// </summary>
public static class UpdateChecker
{
    private const string AtomUrl =
        "https://github.com/Eiyuuzaki/OASX/releases.atom";

    public record CheckResult(
        bool Success, bool HasUpdate, string CurrentVersion,
        string? LatestVersion, string? DownloadUrl, string? ReleaseUrl,
        string? Note, string? Error);

    /// <summary>当前版本（与关于页显示口径一致）。</summary>
    public static string CurrentVersion =>
        System.Reflection.Assembly.GetExecutingAssembly()
            .GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>查询最新 Release 并比较版本（异步、12 秒超时）。</summary>
    public static async Task<CheckResult> CheckAsync()
    {
        var current = CurrentVersion;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 OASX-UpdateChecker");
            using var resp = await http.GetAsync(AtomUrl);
            if (!resp.IsSuccessStatusCode)
            {
                return new CheckResult(false, false, current, null, null, null, null,
                    $"GitHub 返回 {(int)resp.StatusCode}");
            }
            var xml = await resp.Content.ReadAsStringAsync();
            var doc = XDocument.Parse(xml);
            XNamespace ns = "http://www.w3.org/2005/Atom";
            var entry = doc.Root?.Elements(ns + "entry").FirstOrDefault();
            if (entry is null)
            {
                return new CheckResult(true, false, current, null, null, null,
                    "仓库还没有发布版本", null);
            }
            var tag = entry.Element(ns + "title")?.Value?.Trim() ?? "";
            var link = entry.Element(ns + "link")?.Attribute("href")?.Value;
            var content = entry.Element(ns + "content")?.Value;
            if (tag.Length == 0)
            {
                return new CheckResult(false, false, current, null, null, null, null,
                    "解析 Release 标题失败");
            }
            var latest = tag.TrimStart('v', 'V');
            var hasUpdate = CompareVersions(latest, current) > 0;
            return new CheckResult(
                true, hasUpdate, current, tag, link, link,
                FirstLine(content), null);
        }
        catch (TaskCanceledException)
        {
            return new CheckResult(false, false, current, null, null, null, null,
                "检查超时（网络不可达？）");
        }
        catch (Exception ex)
        {
            var msg = ex.Message;
            return new CheckResult(false, false, current, null, null, null, null,
                msg.Length > 80 ? msg[..80] : msg);
        }
    }

    /// <summary>版本比较：比较核心版本号；核心版本相同时，预发布版本低于正式版本，预发布段按点分段比较，返回 -1/0/1。</summary>
    public static int CompareVersions(string a, string b)
    {
        var (coreA, prereleaseA) = ParseVersion(a);
        var (coreB, prereleaseB) = ParseVersion(b);
        for (var i = 0; i < Math.Max(coreA.Length, coreB.Length); i++)
        {
            var va = i < coreA.Length ? coreA[i] : 0;
            var vb = i < coreB.Length ? coreB[i] : 0;
            if (va != vb) return va > vb ? 1 : -1;
        }

        if (prereleaseA is null && prereleaseB is null) return 0;
        if (prereleaseA is null) return 1;
        if (prereleaseB is null) return -1;

        var partsA = prereleaseA.Split('.');
        var partsB = prereleaseB.Split('.');
        for (var i = 0; i < Math.Min(partsA.Length, partsB.Length); i++)
        {
            var partA = partsA[i];
            var partB = partsB[i];
            var numericA = partA.Length > 0 && partA.All(char.IsAsciiDigit);
            var numericB = partB.Length > 0 && partB.All(char.IsAsciiDigit);
            int comparison;
            if (numericA && numericB)
            {
                comparison = System.Numerics.BigInteger.Parse(partA)
                .CompareTo(System.Numerics.BigInteger.Parse(partB));
            }
            else
            {
                comparison = StringComparer.OrdinalIgnoreCase.Compare(partA, partB);
            }
            if (comparison != 0) return comparison > 0 ? 1 : -1;
        }
        return partsA.Length.CompareTo(partsB.Length) switch
        {
            > 0 => 1,
                < 0 => -1,
                _ => 0,
        };
    }

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var line = text.Split('\n')
            .Select(l => System.Net.WebUtility.HtmlDecode(l).Trim())
            .FirstOrDefault(l => l.Length > 0);
        return line is { Length: > 80 } ? line[..80] : line;
    }
    private static (int[] Core, string? Prerelease) ParseVersion(string v)
    {
        v = v.Trim();
        var buildMetadataSeparator = v.IndexOf('+');
        if (buildMetadataSeparator >= 0)
        {
            v = v[..buildMetadataSeparator];
        }

        var separator = v.IndexOf('-');
        var corePart = separator >= 0 ? v[..separator] : v;
        string? prerelease = separator >= 0 ? v[(separator + 1)..] : null;
        var segments = corePart.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var core = new List<int>(Math.Max(segments.Length, 1));

        foreach (var segment in segments)
        {
            var digitCount = 0;
            while (digitCount < segment.Length && char.IsAsciiDigit(segment[digitCount]))
            {
                digitCount++;
            }

            var value = digitCount > 0 &&
                int.TryParse(segment[..digitCount], out var parsed)
                ? parsed
                : 0;
            core.Add(value);

            if (prerelease is null && digitCount > 0 && digitCount < segment.Length)
            {
                prerelease = segment[digitCount..];
            }
        }

        if (core.Count == 0) core.Add(0);
        return (core.ToArray(), prerelease);
    }

}
using System.IO;

namespace PriorityRegression;

/// <summary>源级断言辅助：从测试运行目录向上定位仓库根，读取生产源码全文并截取片段。
/// 用于行为上不可直测的语句顺序/守卫存在性断言（页面模态框、重入顺序等）。</summary>
internal static class SourceFiles
{
    internal static string Read(string relativePath)
    {
        var triedRoots = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var root = directory.FullName;
                if (visited.Add(root))
                {
                    triedRoots.Add(root);
                    var candidate = Path.Combine(root, relativePath);
                    if (File.Exists(candidate)) return File.ReadAllText(candidate);
                }
                directory = directory.Parent;
            }
        }
        throw new InvalidOperationException(
            $"找不到源文件“{relativePath}”。试过的根目录：{string.Join("；", triedRoots)}");
    }

    internal static string Slice(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) throw new InvalidOperationException($"找不到起始标记“{startMarker}”。");
        var end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        if (end < 0) throw new InvalidOperationException($"找不到结束标记“{endMarker}”。");
        return text[start..end];
    }
}

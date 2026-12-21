using OASX.Services;
using static PriorityRegression.Program;

namespace PriorityRegression;

/// <summary>版本比较按 SemVer 剥离 +build 元数据：带 build 的正式版不判预发布，
/// 预发布仍低于同核心正式版，预发布数字段按数值比较。</summary>
internal static class UpdateCheckerTests
{
    internal static Task Run()
    {
        Check(UpdateChecker.CompareVersions("1.2.3+abc", "1.2.3") == 0,
            "1.2.3+abc 与 1.2.3 等价（build 元数据不判预发布）");
        Check(UpdateChecker.CompareVersions("1.2.3", "1.2.3+abc") == 0,
            "无元数据与 build 元数据等价");
        Check(UpdateChecker.CompareVersions("1.2.4+build", "1.2.3") > 0,
            "1.2.4+build 高于 1.2.3");
        Check(UpdateChecker.CompareVersions("1.2.3+build.5", "1.2.4") < 0,
            "1.2.3+build.5 低于 1.2.4");
        Check(UpdateChecker.CompareVersions("1.2.3-beta", "1.2.3") < 0,
            "预发布 1.2.3-beta 仍低于正式版");
        Check(UpdateChecker.CompareVersions("1.2.3+abc", "1.2.3-beta") > 0,
            "带 build 的正式版高于预发布版");
        Check(UpdateChecker.CompareVersions("1.2.3-beta+build", "1.2.3-beta") == 0,
            "相同预发布段忽略 build 元数据");
        Check(UpdateChecker.CompareVersions("1.2.3-beta.2", "1.2.3-beta.10") < 0,
            "预发布数字段按数值比较（2 < 10）");
        return Task.CompletedTask;
    }
}

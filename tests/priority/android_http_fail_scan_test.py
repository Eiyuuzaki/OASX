"""源级核验（M-3）：HTTP 非 2xx 全部经 fail() 抛 HttpStatusException。

describeImageError 与轮换的 401/明确拒绝判定都依赖类型化
HttpStatusException.code；任何绕过 fail() 手写抛 HTTP 状态的路径
都会让 401 识别失效、明确拒绝分支成死代码。本扫描锁定：
1. Api.kt 中每个 `!resp.isSuccessful` 判定点都调用 fail(；
2. HttpStatusException 只在 fail() 内构造（throw HttpStatusException 仅一处）；
3. 不存在手写 "HTTP 401" 类子串判定（401 判定走 e.code 类型比较）。
"""
import pathlib
import re


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    mobile = root / "android/app/src/main/java/com/oas/oasx/mobile"
    api = (mobile / "net/Api.kt").read_text(encoding="utf-8")
    errors = (mobile / "data/ErrorsApi.kt").read_text(encoding="utf-8")

    # 判定点定位走全文正则（容忍 `! resp.isSuccessful` 带空格与
    # 判定/fail( 分行）；窗口取判定所在 if 块（大括号配平），
    # 无块时取本行+下一行，避免单行检查漏报多行判定。
    status_sites = list(re.finditer(r"!\s*resp\.isSuccessful", api))
    assert status_sites, "Api.kt 未找到 !resp.isSuccessful 判定点"
    for match in status_sites:
        line_no = api.count("\n", 0, match.start()) + 1
        line_start = api.rfind("\n", 0, match.start()) + 1
        line_end = api.find("\n", match.start())
        if line_end == -1:
            line_end = len(api)
        line_text = api[line_start:line_end].strip()
        # 跳过条件右括号与空白，定位 if 块起始
        pos = match.end()
        while pos < len(api) and (api[pos].isspace() or api[pos] == ")"):
            pos += 1
        if pos < len(api) and api[pos] == "{":
            depth = 0
            end = pos
            while end < len(api):
                if api[end] == "{":
                    depth += 1
                elif api[end] == "}":
                    depth -= 1
                    if depth == 0:
                        end += 1
                        break
                end += 1
            window = api[match.start():end]
        else:
            next_line_end = api.find("\n", line_end + 1)
            if next_line_end == -1:
                next_line_end = len(api)
            window = api[match.start():next_line_end]
        assert "fail(" in window, (
            f"非 2xx 判定点未走 fail()，第 {line_no} 行: {line_text}"
        )

    throw_sites = re.findall(r"throw HttpStatusException\(", api)
    assert len(throw_sites) == 1, f"HttpStatusException 构造点应仅 fail() 一处，实际 {len(throw_sites)} 处"
    assert "private fun fail(" in api, "fail() 定义缺失"

    # 手写 HTTP 状态子串判定（如 message.contains("HTTP 401")）不得存在；
    # fail() 的消息模板 "$method $path -> HTTP $code" 是唯一合法来源。
    for ln in api.splitlines():
        if "HTTP $" in ln:
            assert "HttpStatusException(code" in ln, f"HTTP 状态字符串出现在 fail() 之外: {ln.strip()}"
    assert 'contains("HTTP' not in api, "存在 HTTP 状态子串判定"
    assert 'contains("401")' not in api, "存在 401 子串判定"

    assert "HttpStatusException" in errors, "ErrorsApi 未按 HttpStatusException 类型判定"
    assert 'contains("HTTP' not in errors, "ErrorsApi 存在 HTTP 状态子串判定"

    print(f"PASS: {len(status_sites)} 个非 2xx 判定点全部经 fail()，HttpStatusException 构造点唯一")


if __name__ == "__main__":
    main()

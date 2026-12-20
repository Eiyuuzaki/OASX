"""源级核验（M-3）：HTTP 非 2xx 全部经 fail() 抛 HttpStatusException。

describeImageError 与轮换的 401/明确拒绝判定都依赖类型化
HttpStatusException.code；任何绕过 fail() 手写抛 HTTP 状态的路径
都会让 401 识别失效、明确拒绝分支成死代码。本扫描锁定：
1. Api.kt 中每个 `!resp.isSuccessful` 判定点都调用 fail(；
2. HttpStatusException 只在 fail() 内构造（throw HttpStatusException 仅一处）；
3. 不存在手写 "HTTP 401" 类子串判定（401 判定走 e.code 类型比较）。

判定窗口通过括号配平定位条件结束位置，再配平大括号确定条件块；
无块时检查条件结束行。窗口内先剥离注释与字符串，再检查 fail( 调用形式，
避免注释/字符串假通过，并覆盖多行条件。
"""
import pathlib
import re


def _strip_comments_and_strings(text):
    """剥离注释与字符串内容，保留换行和文本长度。"""
    result = []
    i = 0
    state = "normal"
    block_depth = 0
    while i < len(text):
        if state == "normal":
            if text.startswith("//", i):
                result.extend("  ")
                i += 2
                state = "line_comment"
            elif text.startswith("/*", i):
                result.extend("  ")
                i += 2
                block_depth = 1
                state = "block_comment"
            elif text.startswith('"""', i):
                result.extend("   ")
                i += 3
                state = "triple_string"
            elif text[i] == '"':
                result.append(" ")
                i += 1
                state = "string"
            else:
                result.append(text[i])
                i += 1
        elif state == "line_comment":
            if text[i] == "\n":
                result.append("\n")
                state = "normal"
            else:
                result.append(" ")
            i += 1
        elif state == "block_comment":
            # Kotlin 块注释可嵌套，须计深度，防内层 */ 提前结束剥离。
            if text.startswith("/*", i):
                result.extend("  ")
                i += 2
                block_depth += 1
            elif text.startswith("*/", i):
                result.extend("  ")
                i += 2
                block_depth -= 1
                if block_depth == 0:
                    state = "normal"
            else:
                result.append("\n" if text[i] == "\n" else " ")
                i += 1
        elif state == "string":
            if text[i] == "\\" and i + 1 < len(text):
                result.extend(
                    "\n" if char == "\n" else " " for char in text[i:i + 2]
                )
                i += 2
            elif text[i] == '"':
                result.append(" ")
                i += 1
                state = "normal"
            else:
                result.append("\n" if text[i] == "\n" else " ")
                i += 1
        else:  # triple_string
            if text.startswith('"""', i):
                result.extend("   ")
                i += 3
                state = "normal"
            else:
                result.append("\n" if text[i] == "\n" else " ")
                i += 1
    return "".join(result)


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    mobile = root / "android/app/src/main/java/com/oas/oasx/mobile"
    api = (mobile / "net/Api.kt").read_text(encoding="utf-8")
    errors = (mobile / "data/ErrorsApi.kt").read_text(encoding="utf-8")

    # 判定点定位走全文正则。向前配平括号找到 if 条件左括号，
    # 再向后配平到条件右括号，并跳过空白定位块；无块时检查条件结束行。
    # 若找不到条件左括号，则回退到旧式从判定点后定位块/行的方式。
    # 无块且 fail( 位于下一行的写法不在条件结束行内，须改为带块或同行。
    status_sites = list(re.finditer(r"!\s*resp\.isSuccessful", api))
    assert status_sites, "Api.kt 未找到 !resp.isSuccessful 判定点"
    for match in status_sites:
        line_no = api.count("\n", 0, match.start()) + 1
        line_start = api.rfind("\n", 0, match.start()) + 1
        line_end = api.find("\n", match.start())
        if line_end == -1:
            line_end = len(api)
        line_text = api[line_start:line_end].strip()

        depth = 0
        cond_open = None
        for pos in range(match.start() - 1, -1, -1):
            if api[pos] == ")":
                depth += 1
            elif api[pos] == "(":
                if depth == 0:
                    cond_open = pos
                    break
                depth -= 1

        if cond_open is not None:
            depth = 0
            cond_close = None
            for pos in range(cond_open, len(api)):
                if api[pos] == "(":
                    depth += 1
                elif api[pos] == ")":
                    depth -= 1
                    if depth == 0:
                        cond_close = pos
                        break

            if cond_close is not None:
                pos = cond_close + 1
                while pos < len(api) and api[pos].isspace():
                    pos += 1
                if pos < len(api) and api[pos] == "{":
                    brace_depth = 0
                    end = pos
                    while end < len(api):
                        if api[end] == "{":
                            brace_depth += 1
                        elif api[end] == "}":
                            brace_depth -= 1
                            if brace_depth == 0:
                                end += 1
                                break
                        end += 1
                    window = api[match.start():end]
                else:
                    end = api.find("\n", cond_close)
                    if end == -1:
                        end = len(api)
                    window = api[match.start():end]
            else:
                cond_open = None

        if cond_open is None:
            # 异常形态兜底：沿用从判定点后跳空白定位块/行的旧行为。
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

        stripped_window = _strip_comments_and_strings(window)
        assert re.search(r"(?<![A-Za-z0-9_.])fail\s*\(", stripped_window), (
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

    print(f"PASS: {len(status_sites)} 个非 2xx 判定点全部经 fail() 调用形式检查，HttpStatusException 构造点唯一")


if __name__ == "__main__":
    main()

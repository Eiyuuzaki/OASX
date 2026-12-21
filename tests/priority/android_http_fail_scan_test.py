"""源级核验（M-3）：HTTP 非 2xx 全部经 fail() 抛 HttpStatusException。

describeImageError 与轮换的 401/明确拒绝判定都依赖类型化
HttpStatusException.code；任何绕过 fail() 手写抛 HTTP 状态的路径
都会让 401 识别失效、明确拒绝分支成死代码。本扫描锁定：
1. Api.kt 中每个 `!resp.isSuccessful` 判定点都调用 fail(；
2. HttpStatusException 只在 fail() 内构造（类声明外构造仅一处，构造即计数）；
3. 不存在手写 "HTTP 401" 类子串判定（401 判定走 e.code 类型比较）。

判定窗口从判定点开始，依据剥离注释与字符串后的文本定位条件结束位置。
剥离为等长替换（注释/字符串填空格、保留换行），判定点前注释/字符串不影响偏移，合成用例覆盖。
条件后是块时窗口覆盖配平后的整个块；否则覆盖受辖语句，包括跨行语句
及 lambda 等括号内换行。窗口内检查 fail( 调用形式，避免注释或字符串假通过。

扫描范围依据（2026-12-21 grep 实测）：HTTP 状态判定点
（isSuccessful 判定、HttpStatusException 构造、HTTP 状态子串判定）
在生产源码集（android/app/src/main）中仅存在于 Api.kt；
ErrorsApi.kt 与 SettingsPage.kt 仅以类型化 e.code 比较消费
HttpStatusException，不构造状态。android 仅 :app 一个模块
（settings.gradle.kts include 实测），构建脚本无自定义
srcDir/sourceSets（grep 实测无命中）；android/app/src 下仅
main 与 test 两个源集（ls 实测，无 flavor 生产源集），
生产源码集即 android/app/src/main，无遗漏源集。
main() 末尾的 Kotlin/Java 源码兜底扫描锁定该口径：扫描根为
android/app/src/main（src/test 测试源码合法构造
HttpStatusException 造测试夹具，不在守门范围），Api.kt 之外任何
.kt/.java 出现已知判定形态即失败，范围不再依赖人工清单。
已知形态（正则，构造即命中，不要求 throw）：
\\bisSuccessful\\b、\\bHttpStatusException\\s*\\(、
\\bcontains\\s*\\(\\s*"HTTP、\\bstartsWith\\s*\\(\\s*"HTTP。
数值 code 比较不入谓词：resp.code 仅在 Api.kt 内传给 fail()，
e.code 为类型化消费，Char.code 与 HTTP 无关。
兜底谓词为字符串级保守匹配（不剥离注释与字符串）：注释或字符串
中出现已知形态同样失败，宁可误报由人工改写注释，不漏检判定点。
扫描不跳过任何目录：扫描根 src/main 之下没有 Gradle 构建产物
（产物位于 android/app/build，在扫描根之外），根内全部
.kt/.java 一律入扫，含名为 build 的源码包名段。旧版按相对
扫描根前两层路径段跳过 build/.gradle 的规则已删除：src/main
下无产物可跳，跳过只会让顶层包名恰为 build 的源码绕过扫描。
本脚本无后缀分派：扫描对象只有 .kt 文件，nested_block 默认 True
即生产路径；.kts 不在本脚本扫描范围（.kts 分派由
android_auth_fallback_test.py 负责）。变异验证的对象是默认嵌套
语义本身，不是 .kts 分派。
"""
import pathlib
import re
import tempfile


def _check(condition, message):
    # 显式 raise 而非 assert：assert 在 python -O 下会被跳过，
    # 自检失效会让回归静默通过（与 auth 守门同口径）。
    if not condition:
        raise AssertionError(message)


def _strip_comments_and_strings(text, nested_block=True):
    """剥离注释与字符串内容，保留换行和文本长度。

    字符字面量 '…' 一并剥离（含 '"'、'\\'' 与转义）：未建模时
    '"' 会误开字符串状态，吞掉其后真实代码的剥离定位
    （android 树内 NotifyApi/TransferApi 等文件确有 '"' 字面量）。
    字符字面量与普通字符串均不能跨行（Java/Kotlin 语法），
    char/string 状态遇换行立即复位 normal：未闭合的 ' 或 "
    只影响本行，不把后续整文件吞成字面量而错位剥离定位。
    转义不跨换行：反斜杠后接换行时换行不被当转义内容消费，
    仍触发复位（与 android_auth_fallback_test.py 的
    strip_comments 同口径，跨实现一致性自检在该脚本内）。
    原始字符串 \"\"\" 真建模：triple_string 状态跨行剥离至结束
    三引号，内部 // 与 } 均按字符串内容剥离，不触发注释剥离
    或块配平干扰；合成用例取敏感形态（raw 内 fail 文本不得
    假通过、raw 内 } 不得截断受辖块），未建模当普通字符串
    逐行复位时两用例结果均翻转。
    嵌套块注释语义：Kotlin 可嵌套（nested_block 计数深度），
    Java 不可嵌套（首个 */ 结束）。本脚本无后缀分派，扫描对象
    只有 .kt 文件，默认 True 即生产路径；.kts 不在本脚本范围。
    """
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
            elif text[i] == "'":
                result.append(" ")
                i += 1
                state = "char"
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
            # 嵌套语义（Kotlin）须计深度，防内层 */ 提前结束
            # 剥离；非嵌套语义（Java）首个 */ 即结束，内层 /*
            # 按普通注释字符消费。
            if nested_block and text.startswith("/*", i):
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
            if text[i] == "\n":
                result.append("\n")
                i += 1
                state = "normal"
            elif text[i] == "\\" and i + 1 < len(text) and text[i + 1] != "\n":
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
        elif state == "char":
            if text[i] == "\n":
                result.append("\n")
                i += 1
                state = "normal"
            elif text[i] == "\\" and i + 1 < len(text) and text[i + 1] != "\n":
                result.extend(
                    "\n" if char == "\n" else " " for char in text[i:i + 2]
                )
                i += 2
            elif text[i] == "'":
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


def _find_condition_close(stripped, match_start):
    """从判定点向前定位条件左括号，再向后定位配平的右括号。"""
    depth = 0
    cond_open = None
    for pos in range(match_start - 1, -1, -1):
        if stripped[pos] == ")":
            depth += 1
        elif stripped[pos] == "(":
            if depth == 0:
                cond_open = pos
                break
            depth -= 1

    if cond_open is None:
        return None

    depth = 0
    for pos in range(cond_open, len(stripped)):
        if stripped[pos] == "(":
            depth += 1
        elif stripped[pos] == ")":
            depth -= 1
            if depth == 0:
                return pos
    return None


def _find_block_end(stripped, brace_start):
    """定位块的配平结束位置，返回右花括号之后的位置。"""
    depth = 0
    for pos in range(brace_start, len(stripped)):
        if stripped[pos] == "{":
            depth += 1
        elif stripped[pos] == "}":
            depth -= 1
            if depth == 0:
                return pos + 1
    return len(stripped)


def _find_statement_end(stripped, start):
    """定位无块受辖语句的结束位置。"""
    pos = start
    while pos < len(stripped) and stripped[pos].isspace():
        pos += 1

    paren_depth = 0
    bracket_depth = 0
    brace_depth = 0
    while pos < len(stripped):
        char = stripped[pos]
        depth_zero = paren_depth == 0 and bracket_depth == 0 and brace_depth == 0

        if char == "}" and brace_depth == 0:
            return pos

        if depth_zero:
            if char == "\n":
                return pos
            if char == ";":
                return pos + 1
            # else 分支不属于 if 的受辖语句：深度 0 的 else 处截止，
            # 防 else 内的 fail( 假通过（如 if (...) log() else fail()）。
            # Kotlin 标识符可含 $ 与 _（x$else、_else），前后字符须
            # 同查，否则标识符内的 else 会被误判为截止关键字。
            if stripped.startswith("else", pos) and (
                (pos == 0 or not (stripped[pos - 1].isalnum() or stripped[pos - 1] in "_$"))
                and (
                    pos + 4 >= len(stripped)
                    or not (stripped[pos + 4].isalnum() or stripped[pos + 4] in "_$")
                )
            ):
                return pos

        if char == "(":
            paren_depth += 1
        elif char == ")":
            paren_depth = max(0, paren_depth - 1)
        elif char == "[":
            bracket_depth += 1
        elif char == "]":
            bracket_depth = max(0, bracket_depth - 1)
        elif char == "{":
            brace_depth += 1
        elif char == "}":
            brace_depth = max(0, brace_depth - 1)
        pos += 1

    return len(stripped)


def _assert_site_calls_fail(text, match, label):
    """检查单个判定点的受辖语句窗口是否调用 fail(。"""
    stripped = _strip_comments_and_strings(text)
    cond_close = _find_condition_close(stripped, match.start())

    if cond_close is not None:
        pos = cond_close + 1
    else:
        # 条件括号无法定位时，从判定点后采用同一受辖语句抽取逻辑。
        pos = match.end()

    while pos < len(stripped) and (stripped[pos].isspace() or stripped[pos] == ")"):
        pos += 1

    if pos < len(stripped) and stripped[pos] == "{":
        end = _find_block_end(stripped, pos)
    else:
        end = _find_statement_end(stripped, pos)

    window = stripped[match.start():end]
    _check(
        re.search(r"(?<![A-Za-z0-9_.])fail\s*\(", window),
        f"{label}: 含无块下一行形态的受辖语句未调用 fail()",
    )


def _run_synthetic_tests():
    """用合成 Kotlin 片段验证判定窗口抽取。"""
    pattern = re.compile(r"!\s*resp\.isSuccessful")
    cases = [
        ("同行 fail 通过", "if (!resp.isSuccessful) fail(resp)\n", True),
        ("块形式通过", "if (!resp.isSuccessful) { fail(resp) }\n", True),
        ("无块下一行 fail 通过", "if (!resp.isSuccessful)\n    fail(resp)\n", True),
        ("无块下一行 throw 必须失败", "if (!resp.isSuccessful)\n    throw Error()\n", False),
        (
            "块内仅注释 fail 必须失败",
            "if (!resp.isSuccessful) {\n    // fail(resp)\n    throw Error()\n}\n",
            False,
        ),
        (
            "多行条件与块通过",
            "if (\n    !resp.isSuccessful\n) {\n    fail(resp)\n}\n",
            True,
        ),
        (
            "无块多行 fail 调用通过",
            "if (!resp.isSuccessful)\n    fail(\n        resp\n    )\n",
            True,
        ),
        (
            "受辖 throw 后续 fail 不得假通过",
            "if (!resp.isSuccessful)\n    throw Error()\nfail(resp)\n",
            False,
        ),
        (
            "else 分支 fail 不得假通过",
            "if (!resp.isSuccessful) log() else fail(resp)\n",
            False,
        ),
        (
            "判定点前行注释含假 fail 真 fail 通过",
            "// fail(resp) 假文本\nif (!resp.isSuccessful) fail(resp)\n",
            True,
        ),
        (
            "判定点前块注释含假 fail 且真语句 throw 必须失败",
            "/* fail(resp) */\nif (!resp.isSuccessful) throw Error()\n",
            False,
        ),
        (
            "判定点前字符串含假 fail 真 fail 通过",
            'val s = "fail(resp)"\nif (!resp.isSuccessful) fail(resp)\n',
            True,
        ),
        (
            "判定点前字符串含假 fail 且真语句 throw 必须失败",
            'val s = "fail(resp)"\nif (!resp.isSuccessful) throw Error()\n',
            False,
        ),
        (
            "xelse 标识符不误判 else 截止",
            "if (!resp.isSuccessful) xelse(fail(resp))\n",
            True,
        ),
        (
            "x$else 标识符不误判 else 截止",
            "if (!resp.isSuccessful) x$else(fail(resp))\n",
            True,
        ),
        (
            "_else 标识符不误判 else 截止",
            "if (!resp.isSuccessful) _else(fail(resp))\n",
            True,
        ),
        (
            "判定点前字符字面量双引号真 fail 通过",
            "val q = '\"'\nif (!resp.isSuccessful) fail(resp)\n",
            True,
        ),
        (
            "判定点前字符字面量双引号且真语句 throw 必须失败",
            "val q = '\"'\nif (!resp.isSuccessful) throw Error()\n",
            False,
        ),
        (
            "判定点前字符字面量转义真 fail 通过",
            "val q = '\\''\nif (!resp.isSuccessful) fail(resp)\n",
            True,
        ),
        (
            "判定点前未闭合字符字面量真 fail 通过",
            "val q = 'x\nif (!resp.isSuccessful) fail(resp)\n",
            True,
        ),
        (
            "判定点前未闭合字符字面量且真语句 throw 必须失败",
            "val q = 'x\nif (!resp.isSuccessful) throw Error()\n",
            False,
        ),
        (
            "判定点前未闭合字符串真 fail 通过",
            'val s = "abc\nif (!resp.isSuccessful) fail(resp)\n',
            True,
        ),
        (
            "判定点前字符字面量转义后接换行真 fail 通过",
            "val q = '\\\nif (!resp.isSuccessful) fail(resp)\n",
            True,
        ),
        (
            "判定点前字符字面量转义后接换行且真语句 throw 必须失败",
            "val q = '\\\nif (!resp.isSuccessful) throw Error()\n",
            False,
        ),
        (
            "判定点前字符串转义后接换行真 fail 通过",
            'val s = "abc\\\nif (!resp.isSuccessful) fail(resp)\n',
            True,
        ),
        (
            "原始字符串内 fail 文本不得假通过",
            'if (!resp.isSuccessful) { val s = """\nfail(resp)\n"""; throw Error() }\n',
            False,
        ),
        (
            "原始字符串内右花括号不截断受辖块真 fail 通过",
            'if (!resp.isSuccessful) { val s = """\n}\n"""; fail(resp) }\n',
            True,
        ),
    ]

    for name, text, should_pass in cases:
        matches = list(pattern.finditer(text))
        try:
            _check(matches, f"{name}: 合成文本未找到判定点")
            for match in matches:
                _assert_site_calls_fail(text, match, name)
        except AssertionError as error:
            if should_pass:
                raise AssertionError(f"合成用例「{name}」未通过：{error}") from error
        else:
            if not should_pass:
                raise AssertionError(f"合成用例「{name}」应抛出 AssertionError")

    # 嵌套块注释分语义：Kotlin 嵌套时目标在注释内被剥离，
    # Java 非嵌套时首个 */ 结束注释、目标为代码保留。
    _nested_sample = "/* /* */ fail(resp) */"
    _check(
        "fail(resp)" not in _strip_comments_and_strings(_nested_sample),
        "Kotlin 嵌套块注释内文本应被剥离",
    )
    _check(
        "fail(resp)" in _strip_comments_and_strings(
            _nested_sample, nested_block=False
        ),
        "Java 非嵌套块注释首个 */ 后文本应保留",
    )

    # Kotlin/Java 源码兜底谓词：已知形态须命中（含限定名/空白/
    # 无 throw 构造变体），类型化消费与词边界外标识符不得误报。
    _check(
        _foreign_status_sites("if (!resp.isSuccessful) x()") == ["isSuccessful"],
        "兜底谓词应命中 isSuccessful",
    )
    _check(
        _foreign_status_sites("throw HttpStatusException(500, m)")
        == ["HttpStatusException 构造"],
        "兜底谓词应命中 HttpStatusException 构造",
    )
    _check(
        _foreign_status_sites("throw Api.HttpStatusException(500, m)")
        == ["HttpStatusException 构造"],
        "兜底谓词应命中限定名构造 Api.HttpStatusException(",
    )
    _check(
        _foreign_status_sites("HttpStatusException (500, m)")
        == ["HttpStatusException 构造"],
        "兜底谓词应命中括号前空白的构造",
    )
    _check(
        _foreign_status_sites("val e = HttpStatusException(500, m)")
        == ["HttpStatusException 构造"],
        "兜底谓词应命中无 throw 的构造（构造即命中）",
    )
    _check(
        _foreign_status_sites('if (msg.contains("HTTP 401")) x()')
        == ['contains("HTTP'],
        "兜底谓词应命中 HTTP 子串判定",
    )
    _check(
        _foreign_status_sites('if (msg.contains( "HTTP 401")) x()')
        == ['contains("HTTP'],
        "兜底谓词应命中括号后空白的 contains 子串判定",
    )
    _check(
        _foreign_status_sites('if (msg.startsWith("HTTP")) x()')
        == ['startsWith("HTTP'],
        "兜底谓词应命中 startsWith 子串判定",
    )
    _check(
        _foreign_status_sites("catch (e: Api.HttpStatusException) { if (e.code != 401) throw e }")
        == [],
        "类型化 e.code 消费不得被兜底谓词误报",
    )
    _check(
        _foreign_status_sites("assertThrows<Api.HttpStatusException> { }")
        == [],
        "无构造括号的类型引用不得被兜底谓词误报",
    )
    _check(
        _foreign_status_sites("val ok = isSuccessfulExtra")
        == [],
        "词边界外的 isSuccessfulExtra 不得被兜底谓词误报",
    )

    # 正则代表性空白变体：contains/startsWith 各空白形态须命中，
    # 词形不足（HTT/小写 http）不得误报。空白专用变异（去掉
    # 括号后 \s*）须由本组用例捕获，见变异证据。
    _ws_samples = (
        'msg.contains("HTTP 401")',
        'msg.contains( "HTTP 401")',
        'msg.contains  ("HTTP 401")',
        'msg.contains(\n    "HTTP 401")',
        'msg.contains(\t"HTTP 401")',
        'msg.startsWith("HTTP")',
        'msg.startsWith( "HTTP")',
        'msg.startsWith  ("HTTP")',
        'msg.startsWith(\n    "HTTP")',
        'msg.startsWith(\t"HTTP")',
    )
    for _sample in _ws_samples:
        _check(
            _foreign_status_sites(_sample) != [],
            f"兜底谓词应命中空白变体: {_sample!r}",
        )
    _ws_negative_samples = (
        (
            'msg.contains("HTT 401")',
            "词形不足的 HTT 不得被兜底谓词误报",
        ),
        (
            'msg.contains("http 401")',
            "小写 http 不得被兜底谓词误报",
        ),
    )
    for _sample, _message in _ws_negative_samples:
        _check(
            _foreign_status_sites(_sample) == [],
            _message,
        )

    # 构造点唯一性定位断言：fail() 体内恰一处、体外零构造
    # （声明除外）；注释/字符串内构造经剥离不计数；声明前缀
    # （data/private）不影响声明识别；块体 fail 同样定位。
    _api_ok = (
        "class HttpStatusException(val code: Int, message: String)\n"
        "private fun fail(code: Int): Nothing =\n"
        "    throw HttpStatusException(code, \"m\")\n"
    )
    _construction_cases = [
        ("表达式体 fail 唯一构造通过", _api_ok, True),
        (
            "块体 fail 唯一构造通过",
            "class HttpStatusException(val code: Int, message: String)\n"
            "private fun fail(code: Int): Nothing {\n"
            "    throw HttpStatusException(code, \"m\")\n"
            "}\n",
            True,
        ),
        (
            "fail 体外第二构造必须失败",
            _api_ok + "fun other() = HttpStatusException(500, \"m\")\n",
            False,
        ),
        (
            "fail 体内两处构造必须失败",
            "class HttpStatusException(val code: Int, message: String)\n"
            "private fun fail(code: Int): Nothing {\n"
            "    val e = HttpStatusException(code, \"m\")\n"
            "    throw HttpStatusException(code, \"m\")\n"
            "}\n",
            False,
        ),
        (
            "fail 体内无构造必须失败",
            "class HttpStatusException(val code: Int, message: String)\n"
            "private fun fail(code: Int): Nothing = throw RuntimeException(\"m\")\n",
            False,
        ),
        (
            "注释内构造不计数通过",
            _api_ok + "// HttpStatusException(500, \"m\") 注释文本\n",
            True,
        ),
        (
            "字符串内构造不计数通过",
            _api_ok + 'val s = "HttpStatusException(500)"\n',
            True,
        ),
        (
            "data class 声明识别通过",
            "data class HttpStatusException(val code: Int, message: String)\n"
            "private fun fail(code: Int): Nothing =\n"
            "    throw HttpStatusException(code, \"m\")\n",
            True,
        ),
        (
            "private class 声明识别通过",
            "private class HttpStatusException(val code: Int, message: String)\n"
            "private fun fail(code: Int): Nothing =\n"
            "    throw HttpStatusException(code, \"m\")\n",
            True,
        ),
        (
            "fail 定义缺失必须失败",
            "class HttpStatusException(val code: Int, message: String)\n",
            False,
        ),
        (
            "fail 两处定义必须失败",
            _api_ok
            + "private fun fail(code: Int): Nothing = throw RuntimeException(\"m\")\n",
            False,
        ),
        (
            "非 private fail 必须失败",
            "class HttpStatusException(val code: Int, message: String)\n"
            "fun fail(code: Int): Nothing =\n"
            "    throw HttpStatusException(code, \"m\")\n",
            False,
        ),
    ]
    for _name, _text, _should_pass in _construction_cases:
        try:
            _check_construction_unique(_text)
        except AssertionError as _error:
            if _should_pass:
                raise AssertionError(f"构造定位用例「{_name}」未通过：{_error}") from _error
        else:
            if not _should_pass:
                raise AssertionError(f"构造定位用例「{_name}」应抛出 AssertionError")

    # _read_source 失败定位：不存在与非 UTF-8 均报路径。
    try:
        _read_source(pathlib.Path("definitely_missing_probe_28.kt"))
    except AssertionError as _error:
        _check(
            "definitely_missing_probe_28.kt" in str(_error),
            "_read_source 不存在文件应报路径",
        )
    else:
        raise AssertionError("_read_source 不存在文件应抛出 AssertionError")
    with tempfile.NamedTemporaryFile("wb", suffix=".kt", delete=False) as _tmp:
        _tmp.write(b"\xff\xfe invalid")
        _tmp_path = pathlib.Path(_tmp.name)
    try:
        _read_source(_tmp_path)
    except AssertionError as _error:
        _check(str(_tmp_path) in str(_error), "_read_source 非 UTF-8 应报路径")
    else:
        raise AssertionError("_read_source 非 UTF-8 应抛出 AssertionError")
    finally:
        _tmp_path.unlink(missing_ok=True)

    print(
        f"合成自测通过：判定窗口 {len(cases)} 个用例、"
        f"构造定位 {len(_construction_cases)} 个用例、"
        f"空白变体 {len(_ws_samples)} 个用例、"
        f"词形负例 {len(_ws_negative_samples)} 个用例，"
        "及兜底谓词/嵌套语义/读失败自检"
    )


# Kotlin/Java 源码兜底的已知判定形态（正则）：构造即命中，
# 限定名（Api.HttpStatusException()）、括号前空白、无 throw 的
# 先构造后抛均在覆盖内。类型化消费（catch 后比较 e.code、
# assertThrows<T> 类型引用）不命中。
_FOREIGN_PATTERNS = [
    ("isSuccessful", re.compile(r"\bisSuccessful\b")),
    ("HttpStatusException 构造", re.compile(r"\bHttpStatusException\s*\(")),
    ('contains("HTTP', re.compile(r'\bcontains\s*\(\s*"HTTP')),
    ('startsWith("HTTP', re.compile(r'\bstartsWith\s*\(\s*"HTTP')),
]


def _foreign_status_sites(text):
    """Api.kt 之外不得出现的 HTTP 状态判定形态（源码兜底扫描谓词）。

    命中任一已知形态即视为绕过 fail() 的判定点。字符串级保守
    匹配：不剥离注释与字符串，注释中出现已知形态同样命中
    （口径见模块头）。
    """
    return [label for label, pattern in _FOREIGN_PATTERNS if pattern.search(text)]


def _find_fail_body(stripped):
    """定位 fail() 函数体在剥离文本中的 (start, end)，找不到返回 None。

    表达式体（= ...）取受辖语句范围；块体（{ ... }）取配平块。
    定位在剥离文本上进行，注释/字符串内的 fail 字样不干扰。
    """
    match = re.search(r"\bfun\s+fail\s*\(", stripped)
    if match is None:
        return None
    # 参数右括号：从左括号起配平。
    depth = 0
    pos = match.end() - 1
    while pos < len(stripped):
        if stripped[pos] == "(":
            depth += 1
        elif stripped[pos] == ")":
            depth -= 1
            if depth == 0:
                break
        pos += 1
    if pos >= len(stripped):
        return None
    pos += 1
    # 参数之后：深度 0 的首个 = 为表达式体，首个 { 为块体；
    # 返回类型中的泛型括号不含 =/{，不干扰。
    depth = 0
    while pos < len(stripped):
        char = stripped[pos]
        if depth == 0 and char == "=":
            return (pos + 1, _find_statement_end(stripped, pos + 1))
        if depth == 0 and char == "{":
            return (pos, _find_block_end(stripped, pos))
        if char in "([{":
            depth += 1
        elif char in ")]}":
            depth -= 1
        pos += 1
    return None


def _check_construction_unique(api_text):
    """HttpStatusException 构造点唯一性：仅 fail() 体内一处。

    在剥离文本上定位：fail() 体内构造须恰一处；体外构造（类声明
    除外）须为零。fail 定义本身须恰一处且为 private（正向约束：
    构造点唯一性以 fail 为唯一出口，fail 对外可见会让调用方绕过
    判定点直接构造状态，旧版 "private fun fail(" 检查恢复为显式
    断言，不再只靠定位正则隐式保证）。类声明正则对 data/private
    等前缀不敏感（\\bclass 前缀词以空格分隔，前缀不影响匹配）；
    注释/字符串内的 HttpStatusException( 经剥离不计数。替代旧的
    「构造总数 − 声明数」全局减法：减法在注释/字符串命中或声明
    写法变化时错位，定位断言直接钉死唯一合法构造位置。
    """
    stripped = _strip_comments_and_strings(api_text)
    fail_defs = len(re.findall(r"\bfun\s+fail\s*\(", stripped))
    _check(fail_defs == 1, f"fail() 定义应恰一处，实际 {fail_defs} 处")
    _check(
        re.search(r"\bprivate\s+fun\s+fail\s*\(", stripped),
        "fail() 须为 private（唯一构造出口不得对外可见）",
    )
    body = _find_fail_body(stripped)
    _check(body is not None, "fail() 定义缺失或函数体无法定位")
    start, end = body
    inside = len(re.findall(r"\bHttpStatusException\s*\(", stripped[start:end]))
    _check(inside == 1, f"fail() 体内 HttpStatusException 构造应恰一处，实际 {inside} 处")
    outside = (
        stripped[:start] + stripped[end:]
    )
    declarations = len(re.findall(r"\bclass\s+HttpStatusException\s*\(", outside))
    constructions = len(re.findall(r"\bHttpStatusException\s*\(", outside))
    _check(
        constructions - declarations == 0,
        f"fail() 之外 HttpStatusException 构造应为零（声明除外），实际 {constructions - declarations} 处",
    )


def _read_source(path):
    """读源文件；非 UTF-8 或读失败（不存在/权限）时报路径失败，
    不让扫描静默崩溃无定位。"""
    try:
        return path.read_text(encoding="utf-8")
    except UnicodeDecodeError as error:
        raise AssertionError(f"非 UTF-8 源文件无法扫描: {path}") from error
    except OSError as error:
        raise AssertionError(f"源文件无法读取: {path}（{error}）") from error


def main():
    _run_synthetic_tests()

    root = pathlib.Path(__file__).resolve().parents[2]
    mobile = root / "android/app/src/main/java/com/oas/oasx/mobile"
    api = _read_source(mobile / "net/Api.kt")
    errors = _read_source(mobile / "data/ErrorsApi.kt")

    status_sites = list(re.finditer(r"!\s*resp\.isSuccessful", api))
    _check(bool(status_sites), "Api.kt 未找到 !resp.isSuccessful 判定点")
    for match in status_sites:
        line_no = api.count("\n", 0, match.start()) + 1
        line_start = api.rfind("\n", 0, match.start()) + 1
        line_end = api.find("\n", match.start())
        if line_end == -1:
            line_end = len(api)
        line_text = api[line_start:line_end].strip()
        _assert_site_calls_fail(api, match, f"非 2xx 判定点，第 {line_no} 行: {line_text}")

    # 构造点唯一性：fail() 体内定位断言（剥离文本上计数，
    # 注释/字符串内构造不误计），见 _check_construction_unique。
    _check_construction_unique(api)

    # 手写 HTTP 状态子串判定（如 message.contains("HTTP 401")）不得存在；
    # fail() 的消息模板 "$method $path -> HTTP $code" 是唯一合法来源。
    for ln in api.splitlines():
        if "HTTP $" in ln:
            _check("HttpStatusException(code" in ln, f"HTTP 状态字符串出现在 fail() 之外: {ln.strip()}")
    _check(
        not re.search(r'\bcontains\s*\(\s*"HTTP', api)
        and not re.search(r'\bstartsWith\s*\(\s*"HTTP', api),
        "存在 HTTP 状态子串判定",
    )
    _check(not re.search(r'\bcontains\s*\(\s*"401"', api), "存在 401 子串判定")

    _check("HttpStatusException" in errors, "ErrorsApi 未按 HttpStatusException 类型判定")
    _check(
        not re.search(r'\bcontains\s*\(\s*"HTTP', errors)
        and not re.search(r'\bstartsWith\s*\(\s*"HTTP', errors),
        "ErrorsApi 存在 HTTP 状态子串判定",
    )

    # Kotlin/Java 源码兜底：生产源码集（android/app/src/main）内
    # Api.kt 之外不得出现 HTTP 状态判定形态（范围口径见模块头）。
    # 不跳过任何目录：扫描根下无 Gradle 产物，根内全部 .kt/.java
    # 入扫，含名为 build 的源码包名段。
    main_root = root / "android/app/src/main"
    api_path = (mobile / "net/Api.kt").resolve()
    foreign = []
    for path in sorted(main_root.rglob("*")):
        if path.suffix not in (".kt", ".java") or path.resolve() == api_path:
            continue
        hits = _foreign_status_sites(_read_source(path))
        if hits:
            foreign.append(f"{path.relative_to(root)}: {hits}")
    _check(not foreign, f"Api.kt 之外出现 HTTP 状态判定点: {foreign}")

    print(f"PASS: {len(status_sites)} 个非 2xx 判定点全部经 fail() 调用形式检查，HttpStatusException 构造点唯一")


if __name__ == "__main__":
    main()

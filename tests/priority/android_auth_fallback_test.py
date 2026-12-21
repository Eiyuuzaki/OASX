"""源级核验：Android 凭据解密失败时删除坏凭据并降级为未配对，不向请求链抛异常；
SF-4 规范化小写化后的旧键迁移：新键未命中回退旧键、迁移删旧键、清除不复活；
migrated 置位后旧键回退永久关闭（MF-1：clear→重配对→新键损坏不复活其他拼写旧键）；
修复态守卫按后端路径精确豁免 pair/revoke 恢复路径，守卫拒绝走
RepairGuardException 类型判定。"""
import os
import pathlib
import sys
from pathlib import Path


def _check(condition, message):
    # 显式 raise 而非 assert：assert 在 python -O 下会被跳过，
    # 守门失效会让回归静默通过。全脚本断言统一走 _check，
    # -O 与常规解释器下一致生效。
    if not condition:
        raise AssertionError(message)


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    store = (root / "android/app/src/main/java/com/oas/oasx/mobile/data/AuthStore.kt").read_text(encoding="utf-8")
    api = (root / "android/app/src/main/java/com/oas/oasx/mobile/net/Api.kt").read_text(encoding="utf-8")

    start = store.index('fun tokenFor(baseUrl: String)')
    body = store[start:store.index('fun saveToken', start)]

    _check('fun hasToken(baseUrl: String): Boolean = tokenFor(baseUrl) != null' in store, "hasToken 应走 tokenFor 解密判定")
    _check('prefs().contains(tokenKey(baseUrl))' not in store, "hasToken 不得只查键存在")
    # tokenFor/pendingToken 共用 readEncrypted：解密失败删坏槽位降级未配对。
    _check('readEncrypted(baseUrl, TokenPrefix)' in body, "tokenFor 应走 readEncrypted")
    _check('readEncrypted(baseUrl, PendingPrefix)' in store, "pendingToken 应走 readEncrypted")
    for token in [
        'AuthCrypto.decrypt(masterKey(), encoded, canonical)',
        'catch (e: java.security.GeneralSecurityException)',
        'catch (e: java.security.ProviderException)',
        'prefs.edit().remove(newKey).apply()',
    ]:
        _check(token in body, token)
    _check(body.count('remove(newKey)') == 2, "解密失败两处删坏槽位")
    _check(body.index('try {') < body.index('AuthCrypto.decrypt('), "解密须在 try 内")

    # 旧键迁移：旧 AAD 解密、新 AAD 重加密、删旧键；迁移写失败不抛错。
    # migrated 标记与迁移写同一 commit 落盘（MF-1）。
    for token in [
        'AuthCrypto.decrypt(masterKey(), oldEncoded, legacyCanonical)',
        'AuthCrypto.encrypt(masterKey(), plaintext, canonical)',
        'putString(newKey, reEncrypted)',
        '.putBoolean(migratedMarker, true).remove(oldKey).commit()',
        'prefs.edit().remove(oldKey).apply()',
    ]:
        _check(token in body, token)
    # migrated 门控：置位后旧键回退永久关闭，新键损坏/缺失也不回退。
    for token in [
        'auth.migrated.token.',
        'auth.migrated.rotation.',
        'auth.migrated.repair.',
        'private fun migratedKey(prefix: String, canonical: String)',
    ]:
        _check(token in store, token)
    _check('if (prefs.contains(migratedMarker))' in body, "readEncrypted 须先查 migrated 门控")
    _check('putBoolean(migratedKey(RepairPrefix, canonical), true)' in store, "repair 槽位须置 migrated 标记")
    # 清除/重写路径新旧键全删，旧键不得复活已撤销凭据。
    clear_start = store.index('fun clearToken(baseUrl: String)')
    clear_body = store[clear_start:store.index('private fun repairKey', clear_start)]
    for token in [
        'remove(legacyTokenKey(baseUrl))',
        'remove(legacyPendingKey(baseUrl))',
        'remove(legacyRepairKey(baseUrl))',
    ]:
        _check(token in clear_body, token)
    save_start = store.index('fun saveToken(baseUrl: String')
    save_body = store[save_start:store.index('fun needsRepair', save_start)]
    _check('remove(legacyTokenKey(baseUrl))' in save_body, "saveToken 须删旧键防复活")
    # 配对成功三槽位 migrated 全置位，旧键回退永久关闭。
    for token in [
        'putBoolean(migratedKey(TokenPrefix, canonical), true)',
        'putBoolean(migratedKey(PendingPrefix, canonical), true)',
        'putBoolean(migratedKey(RepairPrefix, canonical), true)',
    ]:
        _check(token in save_body, token)

    # 修复态守卫按后端路径精确豁免 pair/revoke 恢复路径，守卫拒绝走 RepairGuardException 类型判定。
    _check('fun isAuthRecoveryPath(encodedPath: String, basePath: String): Boolean' in api, "恢复路径判定函数缺失")
    _check('encodedPath == "$prefix/auth/pair" || encodedPath == "$prefix/auth/revoke"' in api, "恢复路径须精确匹配 pair/revoke")
    # 守卫判定抽为 repairGuardBlocks 供 JVM 单测覆盖行为；拦截器经它
    # 判定，判定体内仍以 !isAuthRecoveryPath 精确豁免恢复路径。
    _check('fun repairGuardBlocks(' in api, "守卫判定函数缺失")
    _check('repairNeeded && !isAuthRecoveryPath(encodedPath, basePath) && !isWebSocketRequest' in api, "守卫判定条件不完整")
    _check('repairGuardBlocks(' in api and 'repairFlagReader(backend.baseUrl)' in api, "拦截器须经守卫判定")
    _check('endsWith("/auth/pair")' not in api, "恢复路径不得用后缀匹配（伪装路径可绕过）")
    _check('class RepairGuardException(message: String) : java.io.IOException(message)' in api, "守卫拒绝须走类型化异常")
    _check('throw RepairGuardException("凭据身份不一致，请在设置中重新配对")' in api, "守卫拒绝须抛 RepairGuardException")
    settings = (root / "android/app/src/main/java/com/oas/oasx/mobile/ui/SettingsPage.kt").read_text(encoding="utf-8")
    _check('catch (e: Api.RepairGuardException)' in settings, "设置页须按类型捕获守卫拒绝")
    _check('if (!AuthStore.needsRepair(base)) throw e' not in settings, "设置页不得以 needsRepair 二次判定守卫拒绝")

    # 词法感知剥离注释（行注释、嵌套块注释、行首 #），字符串
    # 与字符字面量内的 // /* 不误切。两处共用：下方 setNeeds
    # 写入口扫描（防注释文本假阳性）与后文重试计数（防注释文本
    # 凑数）。字符字面量 '…' 已建模（含 '"'、'\'' 与转义）：
    # 扫描覆盖 android 整树（含 .java），Java 中 '"' 很常见，
    # 未建模会使状态机错位、把真实代码中的 // 当字符串内容吞掉
    # 而漏检同行写入口。字符字面量与普通字符串均不能跨行
    # （Java/Kotlin 语法），char/string 状态遇换行立即复位
    # code：未闭合的 ' 或 " 只影响本行，不会把后续整文件吞成
    # 字面量而静默漏检。转义不跨换行：\ 后接换行时换行不
    # 被当转义内容消费，仍触发复位（否则转义分支吞掉换行、
    # 状态不复位，后续行仍被当字面量）。局限：Kotlin 字符串模板 "${…}" 内嵌套
    # 引号未建模（模板内出现引号会使字符串状态提前结束）；
    # android 树内当前无此类写法（已核）。出现时守门双向都
    # 可能出错：字符串提前结束后其后 // 可能被当注释剥离而
    # 漏检同行写入口，反之模板后代码也可能被当代码扫描而
    # 多报——引入模板内嵌套引号写法前须先为 ${…} 建模。
    # 原始字符串 """ 真建模：raw 状态跨行保留至结束三引号，
    # 内部 // 与换行均不触发注释剥离或状态复位（与普通字符串
    # 换行复位不同）；自检取敏感用例（raw 内第二行 // 后目标
    # 保留、闭合后同行 // 目标剥离），未建模当普通字符串逐行
    # 复位时两用例结果均翻转，不会偶然通过。
    # 嵌套块注释按扩展名分语义：Kotlin 块注释可嵌套（depth
    # 计数），Java 不可嵌套（首个 */ 即结束）。nested_block
    # 由调用点按文件后缀传入（.kt/.kts 嵌套、.java 非嵌套）；
    # 自检与跨实现一致性样例按语义标注。按 Kotlin 语义扫 Java
    # 文件会把首个 */ 后的真实代码当注释吞掉而漏检，反之按
    # Java 语义扫 Kotlin 文件会把内层注释文本当代码而多报。
    # 扫描源文件后缀仅 .kt/.kts/.java 三类（iter_source_files
    # 同口径）；分派对未知后缀显式报错，不静默落入非嵌套分支。
    _SOURCE_SUFFIXES = (".kt", ".kts", ".java")

    def _nested_block_for_suffix(suffix):
        if suffix in (".kt", ".kts"):
            return True
        if suffix == ".java":
            return False
        raise ValueError(f"未知源文件后缀，无块注释语义分派: {suffix!r}")

    def strip_comments(text, nested_block=True):
        out = []
        i, n = 0, len(text)
        state = "code"  # code | line | block | string | raw | char
        depth = 0
        at_line_start = True
        while i < n:
            c = text[i]
            nxt = text[i + 1] if i + 1 < n else ""
            if state == "code":
                if c == "/" and nxt == "/":
                    state = "line"
                    i += 2
                    continue
                if c == "/" and nxt == "*":
                    state = "block"
                    depth = 1
                    i += 2
                    continue
                if c == "#" and at_line_start:
                    state = "line"
                    i += 1
                    continue
                if text.startswith('"""', i):
                    state = "raw"
                    out.append('"""')
                    i += 3
                    at_line_start = False
                    continue
                if c == '"':
                    state = "string"
                    out.append(c)
                    i += 1
                    at_line_start = False
                    continue
                if c == "'":
                    state = "char"
                    out.append(c)
                    i += 1
                    at_line_start = False
                    continue
                out.append(c)
                if c == "\n":
                    at_line_start = True
                elif not c.isspace():
                    at_line_start = False
                i += 1
                continue
            if state == "line":
                if c == "\n":
                    state = "code"
                    out.append(c)
                    at_line_start = True
                i += 1
                continue
            if state == "block":
                # 嵌套语义（Kotlin）：内层 /* 加深；非嵌套语义
                # （Java）：/* 按普通注释字符消费，首个 */ 结束。
                if nested_block and c == "/" and nxt == "*":
                    depth += 1
                    i += 2
                    continue
                if c == "*" and nxt == "/":
                    depth -= 1
                    i += 2
                    if depth == 0:
                        state = "code"
                    continue
                if c == "\n":
                    out.append(c)
                i += 1
                continue
            if state == "string":
                # 普通字符串不能跨行：遇换行复位 code，未闭合的
                # " 只影响本行（同 char 状态，见下）。转义不跨
                # 换行：\ 后接换行时不消费换行，下一轮仍复位。
                if c == "\n":
                    state = "code"
                    out.append(c)
                    at_line_start = True
                    i += 1
                    continue
                out.append(c)
                if c == "\\" and i + 1 < n and text[i + 1] != "\n":
                    out.append(text[i + 1])
                    i += 2
                    continue
                if c == '"':
                    state = "code"
                i += 1
                continue
            if state == "char":
                # 字符字面量：转义（\'、\\、\" 等）整段保留，
                # 未转义的 ' 结束字面量；字面量内的 " 不开字符串
                # 状态、// 不开注释状态。字面量不能跨行：遇换行
                # 复位 code，未闭合的 ' 不吞后续行。转义不跨
                # 换行：\ 后接换行时不消费换行，下一轮仍复位。
                if c == "\n":
                    state = "code"
                    out.append(c)
                    at_line_start = True
                    i += 1
                    continue
                out.append(c)
                if c == "\\" and i + 1 < n and text[i + 1] != "\n":
                    out.append(text[i + 1])
                    i += 2
                    continue
                if c == "'":
                    state = "code"
                i += 1
                continue
            # raw 三引号字符串：原样保留至结束三引号
            if text.startswith('"""', i):
                out.append('"""')
                i += 3
                state = "code"
                continue
            out.append(c)
            i += 1
        return "".join(out)

    # strip_comments 自检：行/块/嵌套块注释内的计数目标不计数，
    # 字符串内的 // 不误切真实代码。
    _check(strip_comments('val a = "https://x" // if (!committed)\nif (!committed) {}').count('if (!committed)') == 1, "strip_comments 行注释自检失败")
    _check(strip_comments('/* if (!committed) */ if (!committed) {}').count('if (!committed)') == 1, "strip_comments 块注释自检失败")
    _check(strip_comments('/* /* */ if (!committed) */').count('if (!committed)') == 0, "strip_comments 嵌套块注释自检失败")
    _check(strip_comments('val s = "/*"\nif (!committed) {}').count('if (!committed)') == 1, "strip_comments 字符串自检失败")
    # 字符字面量自检：'"' 不得开字符串状态吞掉其后真实代码，
    # '\'' 转义不得提前结束字面量，普通字符字面量后行注释仍剥。
    _check(strip_comments("char q = '\"';\nif (!committed) {}").count('if (!committed)') == 1, "strip_comments 字符字面量双引号自检失败")
    _check(strip_comments("char q = '\\'';\nif (!committed) {}").count('if (!committed)') == 1, "strip_comments 字符字面量转义自检失败")
    _check(strip_comments("char a = 'x'; // if (!committed)").count('if (!committed)') == 0, "strip_comments 字符字面量后行注释自检失败")
    # 行首 # 与三引号原始字符串内的 // 自检：# 行首按注释剥；
    # 原始字符串内的 // 是字符串内容，不得吞掉其后真实代码。
    _check(strip_comments('# if (!committed)\nif (!committed) {}').count('if (!committed)') == 1, "strip_comments 行首 # 自检失败")
    _check(strip_comments('val s = """a // b"""\nif (!committed) {}').count('if (!committed)') == 1, "strip_comments 原始字符串自检失败")
    # 未闭合字面量换行复位自检：未闭合的 ' 或 " 只影响本行，
    # 下一行行注释仍须剥离（无复位时 // 会被当字面量内容、
    # 注释内计数目标误计）。char 与 raw 检测优先级：字面量内
    # 的 """ 不得触发原始字符串状态，其后行注释仍须剥离。
    _check(strip_comments("val q = 'x\n// if (!committed)").count('if (!committed)') == 0, "strip_comments 未闭合字符字面量换行复位自检失败")
    _check(strip_comments('val s = "abc\n// if (!committed)').count('if (!committed)') == 0, "strip_comments 未闭合字符串换行复位自检失败")
    _check(strip_comments('val q = \'"""\'; // if (!committed)').count('if (!committed)') == 0, "strip_comments 字面量内三引号优先级自检失败")
    # 转义后接换行自检：\ 紧接换行时换行不得被转义分支消费，
    # 状态仍须复位、下一行行注释仍须剥离（转义吞换行时状态
    # 不复位，注释内计数目标会被当字面量内容误计）。
    _check(strip_comments("val q = '\\\n// if (!committed)").count('if (!committed)') == 0, "strip_comments 字符字面量转义后接换行复位自检失败")
    _check(strip_comments('val s = "abc\\\n// if (!committed)').count('if (!committed)') == 0, "strip_comments 字符串转义后接换行复位自检失败")
    # 多行原始字符串敏感自检：合法多行 """ 不得被截断——
    # raw 内第二行 // 是字符串内容不剥离（目标保留计数），
    # 结束三引号在后续行仍被识别、闭合后同行 // 须剥离
    # （目标不计）。两用例对「未建模当普通字符串逐行复位」
    # 敏感：未建模时第一例第二行 // 被当行注释剥离（计数
    # 翻转为 0）、第二例闭合后 // 被当字符串内容保留（计数
    # 翻转为 1），不会偶然通过。
    _check(strip_comments('val s = """a\n// if (!committed)\nb"""').count('if (!committed)') == 1, "strip_comments 多行原始字符串内 // 不剥离自检失败")
    _check(strip_comments('val s = """a\nb""" // if (!committed)').count('if (!committed)') == 0, "strip_comments 原始字符串闭合后 // 剥离自检失败")
    # 首行原始字符串用例（与第二行用例互补）：raw 首行 // 是
    # 字符串内容保留计数，闭合后真实代码仍计数。
    _check(strip_comments('val s = """a // if (!committed)\nb"""\nif (!committed) {}').count('if (!committed)') == 2, "strip_comments 原始字符串首行 // 自检失败")
    # 嵌套块注释分语义自检：同一输入按 Kotlin 嵌套语义目标
    # 在注释内不计数，按 Java 非嵌套语义首个 */ 结束注释、
    # 目标为代码计数。
    _check(strip_comments('/* /* */ if (!committed) */', nested_block=False).count('if (!committed)') == 1, "strip_comments Java 非嵌套块注释自检失败")
    # 后缀分派自检：.kts（Gradle Kotlin 脚本）与 .kt 同为嵌套
    # 语义，.java 非嵌套；未知后缀显式报错不静默分派。
    _check(_nested_block_for_suffix(".kt") is True, "后缀分派 .kt 应为嵌套语义")
    _check(_nested_block_for_suffix(".kts") is True, "后缀分派 .kts 应为嵌套语义")
    _check(_nested_block_for_suffix(".java") is False, "后缀分派 .java 应为非嵌套语义")
    _check(strip_comments('/* /* */ if (!committed) */', nested_block=_nested_block_for_suffix(".kts")).count('if (!committed)') == 0, "strip_comments .kts 嵌套块注释自检失败")
    try:
        _nested_block_for_suffix(".scala")
    except ValueError:
        pass
    else:
        raise AssertionError("后缀分派未知后缀应显式报错")

    # 两扫描器跨实现一致性自检：本脚本 strip_comments（剥注释、
    # 保留字符串/字面量内容）与 android_http_fail_scan_test.py
    # 的 _strip_comments_and_strings（等长剥注释与字符串/字面量）
    # 是两份独立实现，注释剥离判定须一致：同一输入下注释内
    # 计数目标在两者输出中均不得出现、真实代码中均须出现。
    # 字符串内容方向两实现语义不同（保留 vs 剥离），不在一致性
    # 断言内。等长剥离另断言输出长度不变。样例按块注释语义
    # 标注：默认 Kotlin 嵌套语义，Java 非嵌套样例两实现同断言
    # （首个 */ 结束注释，目标为代码）。
    import importlib.util as _ilu

    _spec = _ilu.spec_from_file_location(
        "android_http_fail_scan_test",
        Path(__file__).resolve().parent / "android_http_fail_scan_test.py",
    )
    _http_scan = _ilu.module_from_spec(_spec)
    _spec.loader.exec_module(_http_scan)
    _strip_b = _http_scan._strip_comments_and_strings
    for _sample, _expected in (
        ('val a = "https://x" // if (!committed)\nif (!committed) {}', 1),
        ("char q = '\"'; // if (!committed)", 0),
        ("char q = '\"';\nif (!committed) {}", 1),
        ("val q = 'x\n// if (!committed)", 0),
        ("val q = '\\\n// if (!committed)", 0),
        ("val q = '\\\nif (!committed) {}", 1),
        # Kotlin 嵌套块注释语义：目标在注释内不计数。
        ("/* /* */ if (!committed) */", 0),
    ):
        _check(strip_comments(_sample).count('if (!committed)') == _expected, f"跨实现一致性自检（strip_comments）失败: {_sample!r}")
        _check(_strip_b(_sample).count('if (!committed)') == _expected, f"跨实现一致性自检（_strip_comments_and_strings）失败: {_sample!r}")
        _check(len(_strip_b(_sample)) == len(_sample), "等长剥离长度自检失败")
    # Java 非嵌套块注释语义：首个 */ 结束注释，目标为代码，
    # 两实现同断言。
    _java_sample = "/* /* */ if (!committed) */"
    _check(strip_comments(_java_sample, nested_block=False).count('if (!committed)') == 1, "跨实现一致性自检（Java 非嵌套，strip_comments）失败")
    _check(_strip_b(_java_sample, nested_block=False).count('if (!committed)') == 1, "跨实现一致性自检（Java 非嵌套，_strip_comments_and_strings）失败")
    _check(len(_strip_b(_java_sample, nested_block=False)) == len(_java_sample), "等长剥离长度自检失败（Java 非嵌套）")

    # 修复标志只置 true：写 false 入口已删除（markNeedsRepair），
    # 防「先写 false 再读」吞遗留终态的回归靠源级断言守门。
    # 守门扫描范围取 git ls-files -co --exclude-standard 下
    # android/ 的 .kt/.kts/.java（含全部源集）：已跟踪文件与未跟踪
    # 未忽略文件一律入扫——范围由版本库与忽略规则定义，不
    # 依赖「build/ 仅产物」的剪枝前提：被跟踪的手写源码（含
    # build/ 下的 .kt）入扫，本地新建未 git add 的 .kt 也入扫
    # （本地预提交检查不漏），未跟踪构建产物被 .gitignore
    # 排除不入扫。CI 干净检出无未跟踪文件，范围与已跟踪一致。
    # git 不可用时回退 os.walk 遍历剪枝并打印警告；CI 环境
    # （CI=true）git 失败直接报错，不静默回退（见
    # iter_source_files）。setNeeds 前缀的调用与引用形态
    # （setNeedsRepair(、带空格写法、::setNeedsRepair 方法
    # 引用、setNeeds 前缀改名如 setNeedsRepairFlag() 都会被
    # 拦下；扫描前用 strip_comments 剥离注释，注释文本里的
    # setNeeds( 不触发（防假阳性，自检见下）。局限：不以 setNeeds 命名的写入口（如直接对 repair 键
    # 写 false）不在此守门覆盖内，靠代码审查与行为测试兜底；
    # 反射/字符串形式引用（如 "setNeedsRepair"）同不在覆盖内。
    _check('fun markNeedsRepair(baseUrl: String)' in store, "单向置位入口 markNeedsRepair 缺失")
    import re as _re

    write_entry = _re.compile(r"(?:\bsetNeeds\w*\s*\(|::\s*setNeeds\w*)")
    # 扫描前剥注释自检：注释内的 setNeeds( 不得触发守门（假阳
    # 性），真实代码中的仍须触发；字符字面量 '"' 后的行注释
    # 仍须剥（字面量未建模时 // 会被当字符串内容、注释内写
    # 入口误触发），字面量后的真实调用仍须触发（漏检方向）。
    _check(not write_entry.search(strip_comments('// setNeedsRepair(false)\n/* setNeedsRepair(false) */')), "注释内 setNeeds 不得触发写入口守门")
    _check(write_entry.search(strip_comments('setNeedsRepair(false)')), "真实 setNeeds 调用须触发写入口守门")
    _check(not write_entry.search(strip_comments("char q = '\"'; // setNeedsRepair(false)")), "字符字面量后注释内 setNeeds 不得触发写入口守门")
    _check(write_entry.search(strip_comments("char q = '\"';\nsetNeedsRepair(false)")), "字符字面量后真实 setNeeds 调用须触发写入口守门")
    # 未闭合字面量换行复位（写入口方向）：上一行未闭合的 '
    # 不得吞掉下一行行注释的剥离（注释内写入口误触发），
    # 下一行真实调用仍须触发（漏检方向）。
    _check(not write_entry.search(strip_comments("val q = 'x\n// setNeedsRepair(false)")), "未闭合字符字面量后注释内 setNeeds 不得触发写入口守门")
    _check(write_entry.search(strip_comments("val q = 'x\nsetNeedsRepair(false)")), "未闭合字符字面量后真实 setNeeds 调用须触发写入口守门")
    # 转义后接换行（写入口方向）：\ 吞换行会使状态不复位，
    # 下一行注释内写入口误触发、真实调用被当字面量漏检。
    _check(not write_entry.search(strip_comments("val q = '\\\n// setNeedsRepair(false)")), "转义后接换行注释内 setNeeds 不得触发写入口守门")
    _check(write_entry.search(strip_comments("val q = '\\\nsetNeedsRepair(false)")), "转义后接换行真实 setNeeds 调用须触发写入口守门")
    # 原始字符串闭合后写入口方向：闭合后真实调用须触发（raw
    # 未正确退出会把其后代码当字符串内容——strip_comments 保
    # 留字符串内容故仍触发，此用例守闭合后同行注释剥离）；
    # 闭合后同行 // 内的写入口不得触发（raw 未建模时 // 被
    # 当字符串内容保留而误触发）。
    _check(write_entry.search(strip_comments('val s = """a\nb"""\nsetNeedsRepair(false)')), "原始字符串闭合后真实 setNeeds 调用须触发写入口守门")
    _check(not write_entry.search(strip_comments('val s = """a\nb""" // setNeedsRepair(false)')), "原始字符串闭合后注释内 setNeeds 不得触发写入口守门")
    offenders = []
    android_root = root / "android"

    def _is_module_root(dirpath):
        # Gradle 模块根以 build.gradle(.kts) 标记：只有模块根
        # 下的 build/.gradle 才是构建产物目录；源码包路径段
        # （如 com/oas/build/）的父目录无此标记，不误剪。
        # 约定：仅支持 build.gradle(.kts) 标记的模块；其他构建
        # 布局（如自定义脚本名、无构建脚本的子项目）的产物目录
        # 不会被剪枝而被当作源码扫描——方向是误报（多扫产物内
        # .kt 生成代码可能假阳性）。本判定只服务于 git 不可用
        # 时的回退遍历；主路径 git ls-files 不依赖此前提。
        return any(
            (dirpath / name).is_file()
            for name in ("build.gradle", "build.gradle.kts")
        )

    def iter_source_files(repo_root, android_root, use_git=True):
        # 主路径：git ls-files -co --exclude-standard 列已跟踪
        # 与未跟踪未忽略文件，取 android/ 下 .kt/.kts/.java 且工作
        # 区仍存在者（已跟踪但已删除的文件跳过）。范围由版本
        # 库与忽略规则定义：手写源码无论落在哪个目录（含
        # build/）只要被跟踪即入扫，本地新建未 add 的 .kt 也
        # 入扫，未跟踪构建产物被忽略规则排除——不依赖
        # 「build/ 仅产物」前提。git 不可用（无 git/非仓库/命令
        # 失败）时回退 os.walk 遍历剪枝：android 根与模块根
        # （含嵌套模块如 libs/x）下的 build/.gradle 子目录
        # 直接剪掉（回退路径保留此前「build/ 仅产物」前提，见
        # _is_module_root）。回退不静默：打印警告到 stderr；
        # CI 环境（CI=true）git 失败直接抛错——CI 守门范围
        # 不得悄悄变化。CI 两处分支语义统一：此处 git 失败在
        # CI 直接抛错，下方扫描范围自检 git 不可用在 CI 直接
        # 断言失败——CI 环境守门范围与自检覆盖均不得静默降级；
        # 本地回退/SKIP 均打印提示，不静默。
        if use_git:
            try:
                import subprocess as _subprocess

                _rel = android_root.relative_to(repo_root).as_posix()
                _out = _subprocess.run(
                    ["git", "ls-files", "-co", "--exclude-standard", "-z", "--", _rel],
                    cwd=repo_root,
                    capture_output=True,
                    check=True,
                ).stdout
                _found = []
                for _p in _out.split(b"\0"):
                    if not _p:
                        continue
                    _name = _p.decode("utf-8", errors="replace")
                    if _name.endswith(_SOURCE_SUFFIXES):
                        _path = repo_root / _name
                        if _path.is_file():
                            _found.append(_path)
                return sorted(_found)
            except Exception as _exc:
                if os.environ.get("CI") == "true":
                    raise
                print(
                    f"警告：git ls-files 扫描失败（{_exc}），回退 os.walk 剪枝遍历",
                    file=sys.stderr,
                )
        _found = []
        for dirpath, dirnames, filenames in os.walk(android_root):
            current = Path(dirpath)
            if current == android_root or _is_module_root(current):
                dirnames[:] = [
                    d for d in dirnames if d not in ("build", ".gradle")
                ]
            for name in sorted(filenames):
                if name.endswith(_SOURCE_SUFFIXES):
                    _found.append(current / name)
        return sorted(_found)

    # 扫描范围自检（临时目录树实测）：
    # 主路径（临时 git 仓库）：已跟踪文件入扫（含 build/ 下
    # 被跟踪的 .kt 与源码包 build 段），未跟踪未忽略文件入扫，
    # 被 .gitignore 忽略的文件不入扫。临时仓库确实执行
    # git init（下方 _args 首条），.gitignore 排除用例
    # （Ignored.kt）依赖之生效；git init 失败时 _git_ok=False
    # 走 SKIP/CI 失败分支，不假通过。
    # 回退路径（use_git=False）：模块根与嵌套模块 build
    # 排除、源码包 build 段不排除、.gradle 排除。
    import tempfile as _tempfile

    with _tempfile.TemporaryDirectory() as _tmp:
        _root = Path(_tmp)
        for _rel in (
            "build/X.kt",
            ".gradle/X.kt",
            "app/build.gradle.kts",
            "app/build/generated/X.kt",
            "app/src/main/java/com/oas/build/Foo.kt",
            "app/src/main/java/com/oas/Script.kts",
            "libs/x/build.gradle",
            "libs/x/build/Y.kt",
            "libs/x/src/main/java/com/oas/Bar.kt",
        ):
            _p = _root / _rel
            _p.parent.mkdir(parents=True, exist_ok=True)
            _p.write_text("", encoding="utf-8")
        _found_fallback = {
            str(p.relative_to(_root)).replace(os.sep, "/")
            for p in iter_source_files(_root, _root, use_git=False)
        }
        _check(
            _found_fallback
            == {
                "app/build.gradle.kts",
                "app/src/main/java/com/oas/build/Foo.kt",
                "app/src/main/java/com/oas/Script.kts",
                "libs/x/src/main/java/com/oas/Bar.kt",
            },
            f"守门回退遍历剪枝自检失败: {sorted(_found_fallback)}",
        )
        import subprocess as _subprocess

        _git_ok = True
        try:
            for _args in (
                ["git", "init", "-q"],
                ["git", "add", "-A"],
            ):
                _subprocess.run(_args, cwd=_root, capture_output=True, check=True)
        except Exception:
            _git_ok = False
        if _git_ok:
            _untracked = _root / "app/src/main/java/com/oas/Untracked.kt"
            _untracked.write_text("", encoding="utf-8")
            (_root / ".gitignore").write_text("Ignored.kt\n", encoding="utf-8")
            (_root / "app/src/main/java/com/oas/Ignored.kt").write_text("", encoding="utf-8")
            _found_git = {
                str(p.relative_to(_root)).replace(os.sep, "/")
                for p in iter_source_files(_root, _root, use_git=True)
            }
            _check(
                _found_git
                == {
                    "build/X.kt",
                    ".gradle/X.kt",
                    "app/build.gradle.kts",
                    "app/build/generated/X.kt",
                    "app/src/main/java/com/oas/build/Foo.kt",
                    "app/src/main/java/com/oas/Script.kts",
                    "app/src/main/java/com/oas/Untracked.kt",
                    "libs/x/build/Y.kt",
                    "libs/x/src/main/java/com/oas/Bar.kt",
                },
                f"守门 git 扫描范围自检失败: {sorted(_found_git)}",
            )
        elif os.environ.get("CI") == "true":
            raise AssertionError("CI 环境 git 不可用，git 扫描范围自检不得跳过")
        else:
            print("SKIP: git 不可用，git 扫描范围自检跳过（本地）")

    for path in iter_source_files(root, android_root):
        text = path.read_text(encoding="utf-8", errors="replace")
        # 扫描前剥离注释：注释文本里的 setNeeds( 不是写入口，
        # 不剥会假阳性（自检见上）。块注释语义按扩展名分：
        # .kt/.kts 嵌套、.java 非嵌套（未知后缀分派显式报错）。
        if write_entry.search(strip_comments(text, nested_block=_nested_block_for_suffix(path.suffix))):
            offenders.append(str(path.relative_to(root)))
    _check(not offenders, f"setNeeds 写 false 入口被重新引入: {offenders}")
    _check('markRepairFlag' in api, "Api 修复标志接缝缺失")
    _check('AuthStore.markNeedsRepair(base)' in api, "Api 须经单向入口置修复标志")
    # migrated 惰性补标记走 commit 同步落盘且检查返回值：apply
    # 异步写盘时进程被杀会丢标记，留下新键损坏+其他拼写旧键的
    # 复活窗口；commit 失败须重试/降级，不静默当作已落盘。
    _check('private fun commitMarker(prefs: SharedPreferences, key: String): Boolean' in store, "commitMarker 缺失")
    _check('commitMarker(prefs, migratedMarker)' in body, "readEncrypted 补标记须走 commitMarker")
    _check('commitMarker(prefs, migratedKey(RepairPrefix, canonical))' in store, "repair 补标记须走 commitMarker")
    _check('putBoolean(migratedMarker, true).apply()' not in body, "补标记不得用 apply 异步写盘")
    _check('putBoolean(migratedMarker, true).commit()' not in body, "补标记不得绕过 commitMarker 直接 commit")
    # 迁移写同样检查 commit 返回值并重试。
    _check('val committed = prefs.edit().putString(newKey, reEncrypted)' in body, "token 迁移写须检查 commit 返回值")
    _check('val committed = prefs.edit().putBoolean(newKey, value)' in store, "repair 迁移写须检查 commit 返回值")
    # 重试分支本身须存在（不只写法存在）：两处迁移写各有
    # if (!committed) 重试，commitMarker 内两次 commit（首次+重试）。
    # 计数前用上方 strip_comments 剥离注释防注释文本凑数；剥离后
    # 文本计数仍可被死代码满足，只作源级辅助守门；重试行为本身
    # 由 AuthStoreMigrationTest 三处写失败用例覆盖（「内存已
    # 应用」模型假设：同进程内存已应用、重启后重试成功）。
    store_code = strip_comments(store)
    _check(store_code.count('if (!committed)') >= 2, "两处迁移写各须有 if (!committed) 重试分支")
    _check(store_code.count('putBoolean(key, true).commit()') >= 2, "commitMarker 须两次 commit（首次+重试）")
    # needsRepair 新键命中补标记：saveToken/markNeedsRepair/needsRepair
    # 三处写 RepairPrefix migrated 标记。
    _check(store_code.count('putBoolean(migratedKey(RepairPrefix, canonical), true)') >= 3, "RepairPrefix migrated 标记须三处写入")
    # 显式 Authorization 只在核验端点放行修复守卫：通用放行会让
    # 修复态下任意业务路径凭自带头绕过守卫。
    _check('fun isCredentialVerificationPath(encodedPath: String, basePath: String): Boolean' in api, "核验路径判定函数缺失")
    _check('encodedPath == "${basePath.trimEnd(\'/\')}/auth/status"' in api, "核验路径须精确匹配 /auth/status")
    _check('if (guardBlocks && !explicitVerification)' in api, "守卫拦截须以核验放行取反为条件")
    _check('isCredentialVerificationPath(request.url.encodedPath, basePath)' in api, "拦截器须经核验路径判定")

    print('PASS: undecryptable token removed/unpaired; legacy-key migration with old-key deletion; migrated marker permanently closes legacy fallback; repair guard exact-exempts pair/revoke with typed rejection')


if __name__ == "__main__":
    main()

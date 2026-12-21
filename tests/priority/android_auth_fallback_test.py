"""源级核验：Android 凭据解密失败时删除坏凭据并降级为未配对，不向请求链抛异常；
SF-4 规范化小写化后的旧键迁移：新键未命中回退旧键、迁移删旧键、清除不复活；
migrated 置位后旧键回退永久关闭（MF-1：clear→重配对→新键损坏不复活其他拼写旧键）；
修复态守卫按后端路径精确豁免 pair/revoke 恢复路径，守卫拒绝走
RepairGuardException 类型判定。"""
import os
import pathlib
from pathlib import Path


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    store = (root / "android/app/src/main/java/com/oas/oasx/mobile/data/AuthStore.kt").read_text(encoding="utf-8")
    api = (root / "android/app/src/main/java/com/oas/oasx/mobile/net/Api.kt").read_text(encoding="utf-8")

    start = store.index('fun tokenFor(baseUrl: String)')
    body = store[start:store.index('fun saveToken', start)]

    assert 'fun hasToken(baseUrl: String): Boolean = tokenFor(baseUrl) != null' in store
    assert 'prefs().contains(tokenKey(baseUrl))' not in store
    # tokenFor/pendingToken 共用 readEncrypted：解密失败删坏槽位降级未配对。
    assert 'readEncrypted(baseUrl, TokenPrefix)' in body
    assert 'readEncrypted(baseUrl, PendingPrefix)' in store
    for token in [
        'AuthCrypto.decrypt(masterKey(), encoded, canonical)',
        'catch (e: java.security.GeneralSecurityException)',
        'catch (e: java.security.ProviderException)',
        'prefs.edit().remove(newKey).apply()',
    ]:
        assert token in body, token
    assert body.count('remove(newKey)') == 2
    assert body.index('try {') < body.index('AuthCrypto.decrypt(')

    # 旧键迁移：旧 AAD 解密、新 AAD 重加密、删旧键；迁移写失败不抛错。
    # migrated 标记与迁移写同一 commit 落盘（MF-1）。
    for token in [
        'AuthCrypto.decrypt(masterKey(), oldEncoded, legacyCanonical)',
        'AuthCrypto.encrypt(masterKey(), plaintext, canonical)',
        'putString(newKey, reEncrypted)',
        '.putBoolean(migratedMarker, true).remove(oldKey).commit()',
        'prefs.edit().remove(oldKey).apply()',
    ]:
        assert token in body, token
    # migrated 门控：置位后旧键回退永久关闭，新键损坏/缺失也不回退。
    for token in [
        'auth.migrated.token.',
        'auth.migrated.rotation.',
        'auth.migrated.repair.',
        'private fun migratedKey(prefix: String, canonical: String)',
    ]:
        assert token in store, token
    assert 'if (prefs.contains(migratedMarker))' in body
    assert 'putBoolean(migratedKey(RepairPrefix, canonical), true)' in store
    # 清除/重写路径新旧键全删，旧键不得复活已撤销凭据。
    clear_start = store.index('fun clearToken(baseUrl: String)')
    clear_body = store[clear_start:store.index('private fun repairKey', clear_start)]
    for token in [
        'remove(legacyTokenKey(baseUrl))',
        'remove(legacyPendingKey(baseUrl))',
        'remove(legacyRepairKey(baseUrl))',
    ]:
        assert token in clear_body, token
    save_start = store.index('fun saveToken(baseUrl: String')
    save_body = store[save_start:store.index('fun needsRepair', save_start)]
    assert 'remove(legacyTokenKey(baseUrl))' in save_body
    # 配对成功三槽位 migrated 全置位，旧键回退永久关闭。
    for token in [
        'putBoolean(migratedKey(TokenPrefix, canonical), true)',
        'putBoolean(migratedKey(PendingPrefix, canonical), true)',
        'putBoolean(migratedKey(RepairPrefix, canonical), true)',
    ]:
        assert token in save_body, token

    # 修复态守卫按后端路径精确豁免 pair/revoke 恢复路径，守卫拒绝走 RepairGuardException 类型判定。
    assert 'fun isAuthRecoveryPath(encodedPath: String, basePath: String): Boolean' in api
    assert 'encodedPath == "$prefix/auth/pair" || encodedPath == "$prefix/auth/revoke"' in api
    # 守卫判定抽为 repairGuardBlocks 供 JVM 单测覆盖行为；拦截器经它
    # 判定，判定体内仍以 !isAuthRecoveryPath 精确豁免恢复路径。
    assert 'fun repairGuardBlocks(' in api
    assert 'repairNeeded && !isAuthRecoveryPath(encodedPath, basePath) && !isWebSocketRequest' in api
    assert 'repairGuardBlocks(' in api and 'repairFlagReader(backend.baseUrl)' in api
    assert 'endsWith("/auth/pair")' not in api
    assert 'class RepairGuardException(message: String) : java.io.IOException(message)' in api
    assert 'throw RepairGuardException("凭据身份不一致，请在设置中重新配对")' in api
    settings = (root / "android/app/src/main/java/com/oas/oasx/mobile/ui/SettingsPage.kt").read_text(encoding="utf-8")
    assert 'catch (e: Api.RepairGuardException)' in settings
    assert 'if (!AuthStore.needsRepair(base)) throw e' not in settings

    # 修复标志只置 true：写 false 入口已删除（markNeedsRepair），
    # 防「先写 false 再读」吞遗留终态的回归靠源级断言守门。
    # 守门扫 android/ 整树（含 .kt/.java 与全部源集，排除 build
    # 等构建产物目录），不止 store/api 两文件：setNeeds 前缀的
    # 调用与引用形态（setNeedsRepair(、带空格写法、::setNeedsRepair
    # 方法引用、setNeeds 前缀改名如 setNeedsRepairFlag() 都会被
    # 拦下。局限：不以 setNeeds 命名的写入口（如直接对 repair 键
    # 写 false）不在此守门覆盖内，靠代码审查与行为测试兜底。
    assert 'fun markNeedsRepair(baseUrl: String)' in store
    import re as _re

    write_entry = _re.compile(r"(?:\bsetNeeds\w*\s*\(|::\s*setNeeds\w*)")
    offenders = []
    android_root = root / "android"

    def _check(condition, message):
        # 自检显式 raise：assert 在 python -O 下会被跳过，自检
        # 失效会让守门谓词/剥离逻辑的回归静默通过。
        if not condition:
            raise AssertionError(message)

    def _is_module_root(dirpath):
        # Gradle 模块根以 build.gradle(.kts) 标记：只有模块根
        # 下的 build/.gradle 才是构建产物目录；源码包路径段
        # （如 com/oas/build/）的父目录无此标记，不误剪。
        return any(
            (dirpath / name).is_file()
            for name in ("build.gradle", "build.gradle.kts")
        )

    def iter_source_files(android_root):
        # os.walk 遍历剪枝：android 根与模块根（含嵌套模块如
        # libs/x）下的 build/.gradle 子目录直接剪掉，不再进入
        # ——既排除嵌套模块构建产物（只查相对段前两层会漏
        # 嵌套模块），也省去遍历构建产物树的开销。剪枝按目录
        # 结构判断而非绝对路径段：仓库位于名为 build 的目录
        # 下时相对结构不变，守门不整体失效。
        for dirpath, dirnames, filenames in os.walk(android_root):
            current = Path(dirpath)
            if current == android_root or _is_module_root(current):
                dirnames[:] = [
                    d for d in dirnames if d not in ("build", ".gradle")
                ]
            for name in sorted(filenames):
                if name.endswith((".kt", ".java")):
                    yield current / name

    # 剪枝自检（临时目录树实测遍历行为）：模块根与嵌套模块
    # build 排除、源码包 build 段不排除、.gradle 排除。
    import tempfile as _tempfile

    with _tempfile.TemporaryDirectory() as _tmp:
        _root = Path(_tmp)
        for _rel in (
            "build/X.kt",
            ".gradle/X.kt",
            "app/build.gradle.kts",
            "app/build/generated/X.kt",
            "app/src/main/java/com/oas/build/Foo.kt",
            "libs/x/build.gradle",
            "libs/x/build/Y.kt",
            "libs/x/src/main/java/com/oas/Bar.kt",
        ):
            _p = _root / _rel
            _p.parent.mkdir(parents=True, exist_ok=True)
            _p.write_text("", encoding="utf-8")
        _found = {
            str(p.relative_to(_root)).replace(os.sep, "/")
            for p in iter_source_files(_root)
        }
        _check(
            _found
            == {
                "app/src/main/java/com/oas/build/Foo.kt",
                "libs/x/src/main/java/com/oas/Bar.kt",
            },
            f"守门遍历剪枝自检失败: {sorted(_found)}",
        )

    for path in iter_source_files(android_root):
        text = path.read_text(encoding="utf-8", errors="replace")
        if write_entry.search(text):
            offenders.append(str(path.relative_to(root)))
    assert not offenders, f"setNeeds 写 false 入口被重新引入: {offenders}"
    assert 'markRepairFlag' in api
    assert 'AuthStore.markNeedsRepair(base)' in api
    # migrated 惰性补标记走 commit 同步落盘且检查返回值：apply
    # 异步写盘时进程被杀会丢标记，留下新键损坏+其他拼写旧键的
    # 复活窗口；commit 失败须重试/降级，不静默当作已落盘。
    assert 'private fun commitMarker(prefs: SharedPreferences, key: String): Boolean' in store
    assert 'commitMarker(prefs, migratedMarker)' in body
    assert 'commitMarker(prefs, migratedKey(RepairPrefix, canonical))' in store
    assert 'putBoolean(migratedMarker, true).apply()' not in body
    assert 'putBoolean(migratedMarker, true).commit()' not in body
    # 迁移写同样检查 commit 返回值并重试。
    assert 'val committed = prefs.edit().putString(newKey, reEncrypted)' in body
    assert 'val committed = prefs.edit().putBoolean(newKey, value)' in store
    # 重试分支本身须存在（不只写法存在）：两处迁移写各有
    # if (!committed) 重试，commitMarker 内两次 commit（首次+重试）。
    # 计数前词法感知剥离注释（行注释、嵌套块注释、行首 #），
    # 字符串内的 // /* 不误切，防注释文本凑数；局限：字符字面量
    # （如 '"'）未建模（AuthStore.kt 无此类字面量，已核），剥离后
    # 文本计数仍可被死代码满足，只作源级辅助守门；重试行为本身
    # 由 AuthStoreMigrationTest 三处写失败用例覆盖（「内存已
    # 应用」模型假设：同进程内存已应用、重启后重试成功）。
    def strip_comments(text):
        out = []
        i, n = 0, len(text)
        state = "code"  # code | line | block | string | raw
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
                if c == "/" and nxt == "*":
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
                out.append(c)
                if c == "\\" and i + 1 < n:
                    out.append(text[i + 1])
                    i += 2
                    continue
                if c == '"':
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

    store_code = strip_comments(store)
    assert store_code.count('if (!committed)') >= 2
    assert store_code.count('putBoolean(key, true).commit()') >= 2
    # needsRepair 新键命中补标记：saveToken/markNeedsRepair/needsRepair
    # 三处写 RepairPrefix migrated 标记。
    assert store_code.count('putBoolean(migratedKey(RepairPrefix, canonical), true)') >= 3
    # 显式 Authorization 只在核验端点放行修复守卫：通用放行会让
    # 修复态下任意业务路径凭自带头绕过守卫。
    assert 'fun isCredentialVerificationPath(encodedPath: String, basePath: String): Boolean' in api
    assert 'encodedPath == "${basePath.trimEnd(\'/\')}/auth/status"' in api
    assert 'if (guardBlocks && !explicitVerification)' in api
    assert 'isCredentialVerificationPath(request.url.encodedPath, basePath)' in api

    print('PASS: undecryptable token removed/unpaired; legacy-key migration with old-key deletion; migrated marker permanently closes legacy fallback; repair guard exact-exempts pair/revoke with typed rejection')


if __name__ == "__main__":
    main()

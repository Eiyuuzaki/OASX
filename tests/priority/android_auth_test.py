"""验证真实 AuthCrypto，并源级核验 Keystore、鉴权 UI、WS 子协议和 POST 调用点。"""
import argparse
import os
import pathlib
import subprocess


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--java-home", type=pathlib.Path, required=True)
    parser.add_argument("--gradle-home", type=pathlib.Path, default=pathlib.Path.home() / ".gradle")
    args = parser.parse_args()
    root = pathlib.Path(__file__).resolve().parents[2]
    test_dir = pathlib.Path(__file__).parent
    cache = args.gradle_home / "caches/modules-2/files-2.1"
    libraries = [
        ("org.jetbrains.kotlin", "kotlin-stdlib", "2.1.0"),
        ("org.jetbrains.kotlinx", "kotlinx-serialization-core-jvm", "1.7.3"),
        ("org.jetbrains.kotlinx", "kotlinx-serialization-json-jvm", "1.7.3"),
        ("com.squareup.okhttp3", "okhttp", "4.12.0"),
        ("com.squareup.okio", "okio-jvm", "3.6.0"),
    ]
    jars = []
    for group, module, version in libraries:
        matches = list((cache / group / module / version).glob("*/*.jar"))
        if len(matches) != 1:
            raise RuntimeError(f"依赖缓存不唯一或缺失：{group}/{module}/{version}")
        jars.append(str(matches[0]))
    cp = os.pathsep.join([str(root / "android/app/build/tmp/kotlin-classes/debug"), str(test_dir), *jars])
    exe = ".exe" if os.name == "nt" else ""
    subprocess.run([str(args.java_home / "bin" / f"javac{exe}"), "-encoding", "UTF-8", "-cp", cp,
                    str(test_dir / "AuthCryptoProbe.java")], check=True)
    result = subprocess.run([str(args.java_home / "bin" / f"java{exe}"), "-cp", cp, "AuthCryptoProbe"],
                            text=True, encoding="utf-8", capture_output=True,
                            env=dict(os.environ, JAVA_TOOL_OPTIONS="-Dfile.encoding=UTF-8 -Dstdout.encoding=UTF-8 -Dstderr.encoding=UTF-8"), check=True)
    print(result.stdout.strip())

    mobile = root / "android/app/src/main/java/com/oas/oasx/mobile"
    store = (mobile / "data/AuthStore.kt").read_text(encoding="utf-8")
    crypto = (mobile / "data/AuthCrypto.kt").read_text(encoding="utf-8")
    api = (mobile / "net/Api.kt").read_text(encoding="utf-8")
    settings = (mobile / "ui/SettingsPage.kt").read_text(encoding="utf-8")
    socket = (mobile / "data/SchedulerSocket.kt").read_text(encoding="utf-8")
    home = (mobile / "ui/HomePage.kt").read_text(encoding="utf-8")
    tasks = (mobile / "ui/TasksPage.kt").read_text(encoding="utf-8")

    for token in ["AndroidKeyStore", "UUID.randomUUID()", "AuthCrypto.encrypt(masterKey(), token, canonical)",
                  "AuthCrypto.decrypt(masterKey(), encoded, canonical)", 'TokenPrefix + sha256(canonicalBase(baseUrl))']:
        assert token in store, token
    assert "putString(tokenKey(canonical), token)" not in store
    for token in ["AES/GCM/NoPadding", "GCMParameterSpec(128, iv)", "updateAAD", "Base64"]:
        assert token in crypto, token
    for source in [store, crypto]:
        assert "Log." not in source and "println(" not in source

    assert 'header("Authorization", "Bearer $token")' in api
    assert 'postWithBody("/auth/rotate/commit", body)' in api and 'post("/auth/revoke")' in api
    assert 'post("/auth/rotate")' not in api
    assert 'performRotation' in api and 'stagePending' in api and 'commitPending' in api
    assert 'isUnauthorized(e)' in api and 'generateCandidateToken' in api
    assert 'post("/home/kill_server")' in api and 'post("/home/execute_update")' in api
    assert 'put("code", code)' in api and 'put("client_id", clientId)' in api
    assert "/auth/pair/start" not in api and "/auth/pair/start" not in settings
    for token in ["Api.pairBackend", "Api.performRotation", "Api.revokeToken", "AuthStore.clearToken(base)",
                  "paired = false", "pairCode.length == 8", "AuthStore.saveToken"]:
        assert token in settings, token
    assert '轮换结果待核验' in settings and '撤销配对后重新配对' in settings
    assert '"oas.$token"' in socket or 'expectedProtocol = "oas.$token"' in socket
    assert 'subprotocol not confirmed' in socket
    assert 'Api.postJsonOrThrow<NotifyTestResp>("/notify/test")' in (mobile / 'ui/NotifyPage.kt').read_text(encoding='utf-8')
    assert "Api.post(path)" in home and "Api.get(path)" not in home
    assert 'Api.post("/${Api.pathSegment(script)}/start")' in tasks and 'Api.post("/${Api.pathSegment(script)}/stop")' in tasks
    assert 'Api.get("/${Api.pathSegment(script)}/start")' not in tasks and 'Api.get("/${Api.pathSegment(script)}/stop")' not in tasks
    print("PASS: Keystore storage boundary, auth UI, WS subprotocol, and explicit POST call sites")


if __name__ == "__main__":
    main()

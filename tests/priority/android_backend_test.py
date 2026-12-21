"""执行真实 Api 生产类，并静态核验设置页的提交顺序与 single-flight。"""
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
                    str(test_dir / "BackendProbe.java")], check=True)
    result = subprocess.run([str(args.java_home / "bin" / f"java{exe}"), "-cp", cp, "BackendProbe"],
                            text=True, encoding="utf-8", capture_output=True,
                            env=dict(os.environ, JAVA_TOOL_OPTIONS="-Dfile.encoding=UTF-8 -Dstdout.encoding=UTF-8 -Dstderr.encoding=UTF-8"))
    if result.returncode != 0:
        raise RuntimeError(f"BackendProbe failed:\n{result.stdout}\n{result.stderr}")
    print(result.stdout.strip())

    source = (root / "android/app/src/main/java/com/oas/oasx/mobile/ui/SettingsPage.kt").read_text(
        encoding="utf-8")
    required = [
        "var backendTestRunning by remember { mutableStateOf(false) }",
        "enabled = !backendTestRunning",
        "if (backendTestRunning) return@TextButton",
        "val backendTestScope = rememberCoroutineScope()",
        "backendTestScope.launch",
        "withContext(Dispatchers.IO)",
        "Api.testBackend(base, allowInsecure)",
        "Api.updateBackend(base, allowInsecure)",
        'Prefs.saveBackend(base, allowInsecure)',
    ]
    for token in required:
        assert token in source, token
    for forbidden in [
        "Api.baseUrl = base",
        "Api.allowInsecureBackend = allowInsecure",
        "val oldBase = Api.baseUrl",
        "val oldInsecure = Api.allowInsecureBackend",
    ]:
        assert forbidden not in source, forbidden
    network = source.index("Api.testBackend(base, allowInsecure)")
    api_commit = source.index("Api.updateBackend(base, allowInsecure)")
    prefs_commit = source.index('Prefs.saveBackend(base, allowInsecure)', api_commit)
    callback = source.index("onBackendSaved(base)", prefs_commit)
    assert network < api_commit < prefs_commit < callback
    print("PASS: SettingsPage single-flight and success-only main-scope commit ordering")


if __name__ == "__main__":
    main()

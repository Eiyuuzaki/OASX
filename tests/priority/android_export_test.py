"""编译真实导出路径类，并核验文件名净化与 canonical OASX 目录边界。"""
import argparse
import os
import pathlib
import subprocess


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--java-home", type=pathlib.Path, required=True)
    parser.add_argument("--gradle-home", type=pathlib.Path, default=pathlib.Path.home() / ".gradle")
    parser.add_argument("--android-jar", type=pathlib.Path, default=None)
    args = parser.parse_args()
    if args.android_jar is None:
        sdk = os.environ.get("ANDROID_HOME") or os.environ.get("ANDROID_SDK_ROOT")
        args.android_jar = (
            pathlib.Path(sdk) / "platforms/android-35/android.jar"
            if sdk else pathlib.Path("D:/Android/Sdk/platforms/android-35/android.jar")
        )
    root = pathlib.Path(__file__).resolve().parents[2]
    test_dir = pathlib.Path(__file__).parent
    kotlin = args.gradle_home / "caches/modules-2/files-2.1/org.jetbrains.kotlin/kotlin-stdlib/2.1.0"
    matches = list(kotlin.glob("*/*.jar"))
    if len(matches) != 1:
        raise RuntimeError("kotlin-stdlib 缓存不唯一或缺失")
    if not args.android_jar.is_file():
        raise RuntimeError(f"android.jar 不存在：{args.android_jar}")
    exe = ".exe" if os.name == "nt" else ""
    cp = os.pathsep.join([
        str(root / "android/app/build/tmp/kotlin-classes/debug"),
        str(test_dir),
        str(args.android_jar),
        str(matches[0]),
    ])
    subprocess.run([str(args.java_home / "bin" / f"javac{exe}"), "-encoding", "UTF-8", "-cp", cp,
                    str(test_dir / "ExportPathProbe.java")], check=True)
    result = subprocess.run([str(args.java_home / "bin" / f"java{exe}"), "-cp", cp, "ExportPathProbe"],
                            text=True, encoding="utf-8", capture_output=True,
                            env=dict(os.environ, JAVA_TOOL_OPTIONS="-Dfile.encoding=UTF-8 -Dstdout.encoding=UTF-8 -Dstderr.encoding=UTF-8"))
    if result.returncode != 0:
        raise RuntimeError(f"ExportPathProbe failed:\n{result.stdout}\n{result.stderr}")

    source = (root / "android/app/src/main/java/com/oas/oasx/mobile/ui/TransferPage.kt").read_text(
        encoding="utf-8")
    assert 'safeExportFileName(cfg, selectedTask, selectedMode)' in source
    assert 'LinkOption.NOFOLLOW_LINKS' in source
    assert 'val target = exportTargetFile(base, name)' in source
    assert 'target.path.startsWith(canonicalDir.path + File.separator)' in source
    assert 'throw IOException("导出路径越界")' in source
    assert '"${cfg}-${task}-${mode}.json"' not in source
    assert '"${cfg}-${mode}.json"' not in source
    assert 'File(dir, name)' not in source
    print(result.stdout.strip())
    print('PASS: export filename and canonical OASX boundary source checks')


if __name__ == "__main__":
    main()

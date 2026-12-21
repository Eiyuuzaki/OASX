"""调用真实 Android 编译类，以 Python JSON 解析器独立核验请求边界。"""
import argparse
import base64
import json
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
                    str(test_dir / "TransferBodyProbe.java")], check=True)
    valid = ['{}', '[]', 'null', 'true', 'false', '0', '-0', '1.5', '-1.2e+30',
             '123456789012345678901234567890', '"中文\\\"\\\\"',
             ' {"name":"内部名称","task_name":"内部任务","config_name":"内部目标"} ',
             '[1,{"x":"\\n\\t\\u0001"},false,null]', '{"x":1,"x":2}',
             json.dumps({"文本": '中文"\\\n\t', "数字": [1, 2.5], "空": None}, ensure_ascii=False)]
    invalid = ['', '{', '{} {}', '{},"config_name":"different-config"',
               '{"x":1} , "name":"other"', 'garbage', '01', '-01', '+1', '.1', '1.',
               '1e', 'NaN', 'Infinity', 'True', 'NULL', '{"x":garbage}', '{"x":01}',
               '{"x":garbage,"x":1}', '{"x":1,}', '[1,]', '{x:1}',
               '"a\nb"', '"a\tb"', '"a\x01b"', '{}\x0b', '"\\x00"', '"\\uGGGG"']
    cases = [(mode, raw, True) for raw in valid for mode in ("task", "config")]
    cases += [(mode, raw, False) for raw in invalid
              for mode in ("task", "config", "send-task", "send-config")]
    data = "".join(mode + "|" + base64.b64encode(raw.encode()).decode() + "\n"
                   for mode, raw, _ in cases)
    result = subprocess.run([str(args.java_home / "bin" / f"java{exe}"),
                             "-Dfile.encoding=UTF-8", "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8",
                             "-cp", cp, "TransferBodyProbe"],
                            input=data, text=True, encoding="utf-8", capture_output=True,
                            env=dict(os.environ,
                                     JAVA_TOOL_OPTIONS="-Dfile.encoding=UTF-8 -Dstdout.encoding=UTF-8 -Dstderr.encoding=UTF-8"),
                            check=True)
    lines = result.stdout.splitlines()
    assert len(lines) == len(cases), (len(lines), len(cases), result.stderr)
    for (mode, raw, accepted), line in zip(cases, lines):
        assert line.startswith("OK:" if accepted else "REJECT:"), (mode, repr(raw), line)
        if not accepted:
            fields = line.split(":", 2)
            assert len(fields) == 3, (mode, repr(raw), line)
            _, cls, message = fields
            # 词法校验拒绝为 IllegalArgumentException，结构解析拒绝为 SerializationException；
            # 两者都是 JSON 边界拒绝，其它异常（如 NPE）不算通过。
            assert cls in ("java.lang.IllegalArgumentException",
                           "kotlinx.serialization.SerializationException",
                           "kotlinx.serialization.json.internal.JsonDecodingException"), (mode, repr(raw), cls, message)
            assert message, (mode, repr(raw), "rejection message is empty")
            continue
        body = json.loads(base64.b64decode(line[3:]))
        assert body["payload"] == json.loads(raw), (mode, repr(raw), body)
        assert body["task_name"] == '任务"\\中文'
        target = "config_name" if mode == "task" else "name"
        assert set(body) == {target, "task_name", "payload"}
        assert body[target] == ('目标配置"\\中文' if mode == "task" else '新配置"\\中文')
    print(f"通过 {len(cases)} 个真实生产实现 JSON 边界案例；未访问网络、未写真实配置。")


if __name__ == "__main__":
    main()

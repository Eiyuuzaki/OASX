// 平台包边界见 docs/architecture.md「平台包依赖边界」。
import 'dart:io';

import 'package:analyzer/dart/analysis/utilities.dart';
import 'package:analyzer/dart/ast/ast.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:path/path.dart' as p;
import 'package:yaml/yaml.dart';

void main() {
  late Directory root;

  void write(String path, String source) {
    final file = File(p.join(root.path, path));
    file.parent.createSync(recursive: true);
    file.writeAsStringSync(source);
  }

  setUp(() {
    root = Directory.systemTemp.createTempSync('platform_dependency');
    addTearDown(() => root.deleteSync(recursive: true));
  });

  test('平台包允许 SDK、第三方和包内引用，忽略注释与普通字符串', () {
    write('packages/oas_platform/lib/a.dart', '''
import 'dart:async';
import 'package:flutter/services.dart';
export 'b.dart' if (dart.library.js_interop) 'web.dart';
part 'a.g.dart';
// import 'package:oasx/notices/notice.dart';
const example = "package:oasx/notices/notice.dart";
''');
    write('packages/oas_platform/lib/a.g.dart', "part of 'a.dart';");
    write('packages/oas_platform/pubspec.yaml', '''
name: oas_platform
dependencies:
  flutter:
    sdk: flutter
  helper:
    path: ../helper
''');
    expect(_checkPlatform(root), isEmpty);
  });

  test('拒绝包 URI、多行条件引用、相对路径、file URI 和 part 引用应用', () {
    final absolute = File(p.join(root.path, 'app/lib/main.dart')).uri;
    write('packages/oas_platform/lib/bridge.dart', '''
import 'package:oasx/notices/notice_sink.dart';
export 'local.dart'
    if (dart.library.io) '../../../app/lib/main.dart';
part '$absolute';
''');
    write(
      'packages/oas_platform/lib/generated.g.dart',
      "part of 'package:oasx/main.dart';",
    );
    write(
      'packages/oas_platform/example/main.dart',
      "import '../../../app/lib/main.dart';",
    );
    expect(_checkPlatform(root), [
      'packages/oas_platform/example/main.dart:1 app_dependency ../../../app/lib/main.dart',
      'packages/oas_platform/lib/bridge.dart:1 app_dependency package:oasx/notices/notice_sink.dart',
      'packages/oas_platform/lib/bridge.dart:3 app_dependency ../../../app/lib/main.dart',
      'packages/oas_platform/lib/bridge.dart:4 app_dependency $absolute',
      'packages/oas_platform/lib/generated.g.dart:1 app_dependency package:oasx/main.dart',
    ]);
  });

  test('依赖声明不能通过改名 path 或 override 指向应用', () {
    write('packages/oas_platform/pubspec.yaml', '''
name: oas_platform
dependencies:
  oasx: any
dev_dependencies:
  renamed_app:
    path: ../../app
dependency_overrides:
  other_app:
    path: ../../app
''');
    expect(_checkPlatform(root), [
      'packages/oas_platform/pubspec.yaml dependencies.oasx app_dependency',
      'packages/oas_platform/pubspec.yaml dependency_overrides.other_app app_dependency',
      'packages/oas_platform/pubspec.yaml dev_dependencies.renamed_app app_dependency',
    ]);
  });

  test('仓库中的平台包不反向依赖应用', () {
    expect(_checkPlatform(Directory.current.parent), isEmpty);
  });
}

List<String> _checkPlatform(Directory root) {
  final package = Directory(p.join(root.path, 'packages', 'oas_platform'));
  if (!package.existsSync()) return [];
  final app = p.normalize(p.absolute(p.join(root.path, 'app')));
  final violations = <String>[];
  bool targetsApp(String value, String from) {
    final uri = Uri.tryParse(value);
    if (uri == null) return false;
    if (uri.scheme == 'package') return uri.path.split('/').first == 'oasx';
    if (uri.hasScheme && uri.scheme != 'file') return false;
    final target = uri.scheme == 'file'
        ? p.fromUri(uri)
        : p.join(p.dirname(from), Uri.decodeComponent(uri.path));
    final normalized = p.normalize(p.absolute(target));
    return p.equals(app, normalized) || p.isWithin(app, normalized);
  }

  for (final area in ['lib', 'test', 'tool', 'example']) {
    final directory = Directory(p.join(package.path, area));
    if (!directory.existsSync()) continue;
    for (final file
        in directory
            .listSync(recursive: true, followLinks: false)
            .whereType<File>()
            .where((file) => file.path.endsWith('.dart'))) {
      final parsed = parseString(
        content: file.readAsStringSync(),
        path: file.path,
        throwIfDiagnostics: false,
      );
      for (final directive in parsed.unit.directives) {
        final uris = <StringLiteral>[];
        if (directive is NamespaceDirective) {
          uris.add(directive.uri);
          uris.addAll(directive.configurations.map((branch) => branch.uri));
        } else if (directive is PartDirective) {
          uris.add(directive.uri);
        } else if (directive is PartOfDirective && directive.uri != null) {
          uris.add(directive.uri!);
        }
        for (final literal in uris) {
          final value = literal.stringValue;
          if (value == null || !targetsApp(value, file.absolute.path)) continue;
          final from = p
              .relative(file.path, from: root.path)
              .replaceAll('\\', '/');
          final line = parsed.lineInfo.getLocation(literal.offset).lineNumber;
          violations.add('$from:$line app_dependency $value');
        }
      }
    }
  }
  final manifest = File(p.join(package.path, 'pubspec.yaml'));
  if (manifest.existsSync()) {
    final yaml = loadYaml(manifest.readAsStringSync()) as YamlMap;
    for (final section in [
      'dependencies',
      'dev_dependencies',
      'dependency_overrides',
    ]) {
      final dependencies = yaml[section];
      if (dependencies is! YamlMap) continue;
      for (final entry in dependencies.entries) {
        final dependency = entry.value;
        final path = dependency is YamlMap ? dependency['path'] : null;
        if (entry.key == 'oasx' ||
            (path is String && targetsApp(path, manifest.absolute.path))) {
          violations.add(
            'packages/oas_platform/pubspec.yaml $section.${entry.key} app_dependency',
          );
        }
      }
    }
  }
  return violations..sort();
}

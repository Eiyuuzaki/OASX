// 依赖方向守卫，规则见 docs/architecture.md「依赖方向」。
//
// 五条规则：
//   1. ui/ 以外不引用 ui/（入口 main.dart、app.dart 除外）；
//   2. ui/ 内按层引用：skeleton（顶层）→ 业务域 → common / themes（底层）。
//      common 可引 themes，themes 不得反向引用渲染部件。
//   3. state/ 按域建子目录，域之间不互引；跨域共用的状态放 state/common/。
//   4. ui/ 下不得引用 dart:io；平台能力经 lib/themes 或 service 的条件导出封装。
//   5. 禁止只有 export 语句的转发文件；统一出口需登记白名单。
//
// 生成物（*.gr.dart、*.g.dart、*.freezed.dart）不参与判断：auto_route 的
// 路由表需要引用被生成的页面。
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:path/path.dart' as p;

/// 已存在的反向边。只减不增；import 消失后要同步删掉这里。
const _allowedExternal = <String>{};

/// 允许只写 export 的统一出口。只减不增。
const _exportOnlyAllowed = <String>{'ui/themes/theme.dart'};

void main() {
  final edges = _parseLib(Directory('lib'));

  test('ui/ 以外的代码不引用 ui/', () {
    final actual = edges
        .where(
          (e) =>
              !e.from.startsWith('ui/') &&
              e.from != 'main.dart' &&
              e.from != 'app.dart' &&
              e.to.startsWith('ui/'),
        )
        .map((e) => '${e.from} -> ${e.to}')
        .toSet();

    expect(
      actual.difference(_allowedExternal).toList()..sort(),
      isEmpty,
      reason: '把被引用的类型移出 ui/，不要新增反向依赖。',
    );
    expect(
      _allowedExternal.difference(actual).toList()..sort(),
      isEmpty,
      reason: '这些 import 已经没了，从 _allowedExternal 里删掉。',
    );
  });

  test('下层不引用上层', () {
    final violations =
        edges
            .where((e) => _violation(e) != null)
            .map((e) => _violation(e)!)
            .toSet()
            .toList()
          ..sort();

    expect(
      violations,
      isEmpty,
      reason:
          'ui/ 的分层是 skeleton → 业务域 → common → themes。'
          '要共享的东西放 ui/common，不要从业务域往 skeleton 引。',
    );
  });

  test('state/ 各域之间不互相引用', () {
    final violations =
        edges
            .where((e) => _stateViolation(e) != null)
            .map((e) => _stateViolation(e)!)
            .toSet()
            .toList()
          ..sort();

    expect(
      violations,
      isEmpty,
      reason: 'state/ 各域之间不直接 import；跨域共用的状态和 provider 放 state/common/。',
    );
  });

  test('ui/ 下的文件不引用 dart:io', () {
    final lib = Directory('lib');
    final violations = <String>[];
    for (final file in _libDartFiles(lib)) {
      final from = _relativeToLib(file, lib);
      if (!from.startsWith('ui/')) continue;
      if (RegExp(
        r'''^\s*import\s+['"]dart:io['"]''',
        multiLine: true,
      ).hasMatch(file.readAsStringSync())) {
        violations.add(from);
      }
    }
    expect(
      violations..sort(),
      isEmpty,
      reason: 'dart:io 在 Web 上不存在；平台能力放到 lib/themes 或 lib/service，经条件导出封装。',
    );
  });

  test('禁止只有 export 语句的转发文件', () {
    final lib = Directory('lib');
    final violations = <String>[];
    for (final file in _libDartFiles(lib)) {
      final from = _relativeToLib(file, lib);
      if (_exportOnlyAllowed.contains(from)) continue;
      final body = file
          .readAsStringSync()
          .replaceAll(RegExp(r'/\*[\s\S]*?\*/'), '')
          .replaceAll(RegExp(r'//[^\n]*'), '')
          .trim();
      if (body.isEmpty) continue;
      final statements = body
          .split('\n')
          .map((line) => line.trim())
          .where((line) => line.isNotEmpty);
      if (statements.every(
        (line) => RegExp(r'^export\s+.+;$').hasMatch(line),
      )) {
        violations.add(from);
      }
    }
    expect(
      violations..sort(),
      isEmpty,
      reason: '把实现放到最终目录，调用方直接 import 实现文件；统一出口需登记白名单。',
    );
  });

  test('扫描器能识别相对、package 和条件 import', () {
    final root = Directory.systemTemp.createTempSync('import_direction');
    addTearDown(() => root.deleteSync(recursive: true));
    final lib = Directory('${root.path}/lib')..createSync();
    void write(String path, String source) {
      final file = File('${lib.path}/$path');
      file.parent.createSync(recursive: true);
      file.writeAsStringSync(source);
    }

    write('ui/skeleton/a.dart', '');
    write('ui/settings/b.dart', '');
    write('ui/common/c.dart', '');
    write(
      'ui/settings/d.dart',
      "import '../skeleton/a.dart';\n"
          "import 'package:oasx/ui/common/c.dart';\n"
          "import 'dart:async';\n"
          "export 'b.dart';\n",
    );
    write(
      'state/s.dart',
      "import '../ui/settings/b.dart';\n"
          "import '../ui/common/c.dart' if (dart.library.io) '../ui/skeleton/a.dart';\n",
    );

    write(
      'state/multiline.dart',
      "import '../ui/common/c.dart'\n"
          "    if (dart.library.io) '../ui/skeleton/a.dart';\n",
    );

    final parsed = _parseLib(lib);
    expect(parsed.map((e) => '${e.from} -> ${e.to}').toSet(), {
      'state/s.dart -> ui/settings/b.dart',
      'state/s.dart -> ui/common/c.dart',
      'state/s.dart -> ui/skeleton/a.dart',
      'ui/settings/d.dart -> ui/skeleton/a.dart',
      'ui/settings/d.dart -> ui/common/c.dart',
      'ui/settings/d.dart -> ui/settings/b.dart',
      'state/multiline.dart -> ui/common/c.dart',
      'state/multiline.dart -> ui/skeleton/a.dart',
    });
  });
}

List<File> _libDartFiles(Directory lib) => lib
    .listSync(recursive: true)
    .whereType<File>()
    .where((file) => file.path.endsWith('.dart'))
    .toList();

String _relativeToLib(File file, Directory lib) => file.absolute.path
    .replaceAll('\\', '/')
    .substring(lib.absolute.path.replaceAll('\\', '/').length + 1);

/// 返回 lib 内所有 import / export 边，路径统一成相对 lib 的 POSIX 形式。
List<_Edge> _parseLib(Directory lib) {
  final root = lib.absolute.path.replaceAll('\\', '/');
  final edges = <_Edge>[];
  for (final entity in lib.listSync(recursive: true)) {
    if (entity is! File || !entity.path.endsWith('.dart')) continue;
    final from = entity.absolute.path
        .replaceAll('\\', '/')
        .substring(root.length + 1);
    final source = entity.readAsStringSync();
    for (final spec in _directives(source)) {
      final to = _resolve(from, spec);
      if (to == null || to.startsWith('../')) continue;
      edges.add(_Edge(from, to));
    }
  }
  return edges
    ..sort((a, b) => '${a.from}${a.to}'.compareTo('${b.from}${b.to}'));
}

/// import / export 行里的全部字符串，条件 import 的分支也算。
Iterable<String> _directives(String source) sync* {
  final line = RegExp(r'''^\s*(?:import|export)\b[\s\S]*?;''', multiLine: true);
  final quoted = RegExp(r'''['"]([^'"]+)['"]''');
  for (final match in line.allMatches(source)) {
    for (final spec in quoted.allMatches(match.group(0)!)) {
      yield spec.group(1)!;
    }
  }
}

String? _resolve(String from, String spec) {
  if (spec.startsWith('package:oasx/')) {
    return p.posix.normalize(spec.substring('package:oasx/'.length));
  }
  if (spec.startsWith('package:') || spec.startsWith('dart:')) return null;
  return p.posix.normalize(p.posix.join(p.posix.dirname(from), spec));
}

/// 生成路由表要引用页面，不参与分层判断。
bool _generated(String path) =>
    path.endsWith('.gr.dart') ||
    path.endsWith('.g.dart') ||
    path.endsWith('.freezed.dart');

/// ui/ 下一级目录即层；ui/ 根文件不参与分层。
String? _layer(String path) {
  final parts = path.split('/');
  if (parts.length < 3 || parts.first != 'ui') return null;
  return parts[1];
}

const _bottom = {'common', 'themes'};

String? _violation(_Edge edge) {
  if (_generated(edge.from) || _generated(edge.to)) return null;
  final from = _layer(edge.from);
  final to = _layer(edge.to);
  if (from == null || to == null || from == to) return null;
  if (from == 'skeleton') return null;
  if (from == 'themes') return '${edge.from} -> ${edge.to}';
  final allowed = _bottom.contains(to);
  return allowed ? null : '${edge.from} -> ${edge.to}';
}

/// state/ 下一级目录即域；state/ 根下的平铺文件不参与判断。
/// common 是底层，任何域都可以引用。
String? _stateViolation(_Edge edge) {
  final from = edge.from;
  final to = edge.to;
  if (_generated(from) || _generated(to)) return null;
  if (!from.startsWith('state/') || !to.startsWith('state/')) return null;
  final fromParts = from.split('/');
  final toParts = to.split('/');
  if (fromParts.length < 3 || toParts.length < 3) return null;
  final fromDomain = fromParts[1];
  final toDomain = toParts[1];
  if (fromDomain == toDomain || toDomain == 'common') return null;
  return '$from -> $to';
}

class _Edge {
  _Edge(this.from, this.to);

  final String from;
  final String to;
}

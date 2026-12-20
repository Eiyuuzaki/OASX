import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:path/path.dart' as p;

import '../../tool/check_store_boundary.dart';

void main() {
  late Directory app;

  void write(String file, String source) {
    final target = File(p.join(app.path, file));
    target.parent.createSync(recursive: true);
    target.writeAsStringSync(source);
  }

  setUp(() {
    app = Directory.systemTemp.createTempSync('store_boundary');
    for (final area in ['lib', 'test', 'tool', 'web']) {
      Directory(p.join(app.path, area)).createSync(recursive: true);
    }
    addTearDown(() => app.deleteSync(recursive: true));
  });

  test('门面、存储域和白盒测试的合法引用通过', () {
    write('lib/main.dart', "import 'package:oasx/store/store.dart';");
    write('lib/store/store.dart', "export 'blob_store/blob.dart' show Blob;");
    write(
      'lib/store/blob_store/blob.dart',
      "import '../common/paths.dart';\n"
          "import 'package:path/path.dart';\n"
          "part 'blob.g.dart';",
    );
    write('lib/store/blob_store/blob.g.dart', "part of 'blob.dart';");
    write(
      'test/store/blob_test.dart',
      "import 'package:oasx/store/blob_store/blob.dart';",
    );
    expect(checkStoreBoundary(app), isEmpty);
  });

  test('外部只能导入门面，条件分支和多行指令也检查', () {
    write(
      'lib/themes/theme.dart',
      "import 'package:oasx/store/store.dart'\n"
          "    if (dart.library.io) '../store/common/paths.dart';",
    );
    write('lib/state/settings.dart', "export '../store/store.dart';");
    write('lib/ui/part.dart', "part of '../store/store.dart';");
    write('lib/main.dart', "import 'store/blob_store/blob.dart';");
    write(
      'test/themes/theme_test.dart',
      "import 'package:oasx/store/blob_store/blob.dart';",
    );
    write('tool/probe.dart', "import '../lib/store/blob_store/blob.dart';");
    write('web/probe.dart', "part '../lib/store/part.dart';");

    expect(checkStoreBoundary(app), [
      'lib/main.dart:1 store_facade_import store/blob_store/blob.dart',
      'lib/state/settings.dart:1 store_facade_import ../store/store.dart',
      'lib/themes/theme.dart:2 store_facade_import ../store/common/paths.dart',
      'lib/ui/part.dart:1 store_facade_import ../store/store.dart',
      'test/themes/theme_test.dart:1 '
          'store_facade_import package:oasx/store/blob_store/blob.dart',
      'tool/probe.dart:1 store_facade_import ../lib/store/blob_store/blob.dart',
      'web/probe.dart:1 store_facade_import ../lib/store/part.dart',
    ]);
  });

  test('存储代码的每个分支都留在边界内', () {
    write(
      'lib/store/store.dart',
      "export 'blob_store/blob.dart'\n"
          "    if (dart.library.io) 'package:oasx/themes/theme.dart' show Blob;\n"
          "part 'package:oasx/state/part.dart';",
    );
    write('lib/store/part.dart', "part of '../themes/theme.dart';");
    write(
      'lib/store/blob_store/blob.dart',
      "import 'package:business/business.dart';\n"
          "import '../../state/settings.dart';\n"
          "import '../structured_store/database.dart';",
    );
    write(
      'lib/store/common/paths.dart',
      "import '../store.dart';\n"
          "import '../../../test/support.dart';",
    );
    expect(checkStoreBoundary(app), [
      'lib/store/blob_store/blob.dart:1 store_dependency package:business/business.dart',
      'lib/store/blob_store/blob.dart:2 store_dependency ../../state/settings.dart',
      'lib/store/blob_store/blob.dart:3 store_internal_dependency ../structured_store/database.dart',
      'lib/store/common/paths.dart:1 store_internal_dependency ../store.dart',
      'lib/store/common/paths.dart:2 store_dependency ../../../test/support.dart',
      'lib/store/part.dart:1 store_dependency ../themes/theme.dart',
      'lib/store/store.dart:2 store_dependency package:oasx/themes/theme.dart',
      'lib/store/store.dart:3 store_dependency package:oasx/state/part.dart',
    ]);
  });

  test('门面逐项公开，Drift 留在结构化存储实现', () {
    write('lib/store/store.dart', "export 'structured_store/database.dart';");
    write('lib/state/settings.dart', "import 'package:drift/drift.dart';");
    write(
      'lib/store/structured_store/database.dart',
      "import 'package:drift/drift.dart';",
    );
    expect(checkStoreBoundary(app), [
      'lib/state/settings.dart:1 store_drift_internal package:drift/drift.dart',
      "lib/store/store.dart:1 store_explicit_export export 'structured_store/database.dart';",
    ]);
  });

  test('缺失扫描目录会报告 violation', () {
    Directory(p.join(app.path, 'web')).deleteSync(recursive: true);

    final violations = checkStoreBoundary(app);

    expect(
      violations.any(
        (violation) =>
            violation.contains('web') && violation.contains('missing_scan_dir'),
      ),
      isTrue,
    );
  });

  test('语法错误会报告 parse_error', () {
    write('lib/broken.dart', "import 'package:oasx/store/store.dart'");

    final violations = checkStoreBoundary(app);

    expect(
      violations.any(
        (violation) =>
            violation.contains('parse_error') &&
            violation.contains('lib/broken.dart'),
      ),
      isTrue,
    );
  });

  test('应用代码通过存储边界检查', () {
    expect(checkStoreBoundary(Directory.current), isEmpty);
  });
}

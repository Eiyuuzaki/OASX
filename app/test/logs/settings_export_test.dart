import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/logs/app_log.dart';
import 'package:oasx/logs/native_log_files.dart'
    if (dart.library.js_interop) 'package:oasx/logs/web_log_files.dart';
import 'package:oasx/ui/settings/settings_view.dart';

void main() {
  testWidgets('export gives platform-specific results and allows retry', (
    tester,
  ) async {
    var attempts = 0;
    final log = AppLog(
      files: _NoLogFiles(),
      save: (name, bytes) async {
        expect(name, endsWith('.txt'));
        expect(bytes, isEmpty);
        attempts++;
        if (attempts == 1) return null;
        if (attempts == 2) throw Exception('save fixture failed');
        return Uri.file(name);
      },
    );
    await tester.pumpWidget(
      ProviderScope(
        overrides: [appLogProvider.overrideWithValue(log)],
        child: const MaterialApp(home: Scaffold(body: SettingsView())),
      ),
    );

    final button = find.text('导出应用日志');
    await tester.tap(button);
    await tester.pumpAndSettle();
    expect(find.text('已请求下载应用日志'), kIsWeb ? findsOneWidget : findsNothing);

    await tester.tap(button);
    await tester.pumpAndSettle();
    expect(find.text('导出应用日志失败，请重试'), findsOneWidget);

    await tester.tap(button);
    await tester.pumpAndSettle();
    expect(find.text(kIsWeb ? '已请求下载应用日志' : '已保存当前会话的内存日志'), findsOneWidget);
    expect(attempts, 3);
  });
}

class _NoLogFiles extends AppLogFiles {
  @override
  Future<LogFile?> read() async => null;
}

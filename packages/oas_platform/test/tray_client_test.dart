import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:oas_platform/oas_platform.dart';

/// tray_manager 会把相对图标路径拼成 `<resolved_executable>/data/flutter_assets/<path>`，
/// 所以比较时取文件名。
String iconNameOf(MethodCall call) =>
    (call.arguments['iconPath'] as String).split(RegExp(r'[/\\]')).last;

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  testWidgets('一个闪烁驱动，清除未读和销毁后停止更新图标', (tester) async {
    debugDefaultTargetPlatformOverride = TargetPlatform.windows;
    addTearDown(() => debugDefaultTargetPlatformOverride = null);
    final calls = <MethodCall>[];
    const channel = MethodChannel('tray_manager');
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(channel, (call) async {
          calls.add(call);
          return null;
        });
    addTearDown(
      () => TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, null),
    );
    final client = TrayClient(
      iconPath: 'normal.ico',
      blankIconPath: 'blank.ico',
      tooltip: 'Test',
      menuEntries: const [TrayMenuEntry(id: 'show', label: 'Show')],
    );
    await client.initialize();
    final menuCall = calls.singleWhere(
      (call) => call.method == 'setContextMenu',
    );
    final menu = menuCall.arguments['menu'] as Map<Object?, Object?>;
    final items = menu['items'] as List<Object?>;
    final item = items.single as Map<Object?, Object?>;
    expect(item['key'], 'show');
    await client.setUnread(true);
    final start = calls.where((call) => call.method == 'setIcon').length;
    await client.setUnread(true);
    await tester.pump(const Duration(milliseconds: 710));
    expect(calls.where((call) => call.method == 'setIcon').length, start + 1);
    await client.setUnread(false);
    final stopped = calls.where((call) => call.method == 'setIcon').length;
    await tester.pump(const Duration(seconds: 2));
    expect(calls.where((call) => call.method == 'setIcon').length, stopped);
    await client.dispose();
    expect(calls.where((call) => call.method == 'destroy').length, 1);
  });

  test('左右键点击托盘图标都会发出交互事件', () async {
    debugDefaultTargetPlatformOverride = TargetPlatform.windows;
    addTearDown(() => debugDefaultTargetPlatformOverride = null);
    final calls = <MethodCall>[];
    const channel = MethodChannel('tray_manager');
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(channel, (call) async {
          calls.add(call);
          return null;
        });
    addTearDown(
      () => TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, null),
    );
    final client = TrayClient(
      iconPath: 'normal.ico',
      blankIconPath: 'blank.ico',
      tooltip: 'Test',
      menuEntries: const [],
    );
    await client.initialize();
    final interactions = <Object?>[];
    final actionIds = <String>[];
    final interactionSub = client.interactions.listen(interactions.add);
    final actionSub = client.actions.listen((a) => actionIds.add(a.id));
    client.onTrayIconMouseDown();
    client.onTrayIconRightMouseDown();
    // 事件是异步投递的，等一个事件循环轮次再断言。
    await Future<void>.delayed(Duration.zero);
    expect(interactions, hasLength(2));
    expect(actionIds, ['activate']);
    expect(
      calls.where((call) => call.method == 'popUpContextMenu'),
      hasLength(1),
    );
    await interactionSub.cancel();
    await actionSub.cancel();
    await client.dispose();
  });

  for (final dispose in [false, true]) {
    testWidgets('图标写入未完成时${dispose ? '销毁' : '清除未读'}不会停在空白图标', (tester) async {
      debugDefaultTargetPlatformOverride = TargetPlatform.windows;
      addTearDown(() => debugDefaultTargetPlatformOverride = null);
      // calls 记录调用顺序，applied 记录插件真正完成写入的顺序。
      final calls = <MethodCall>[];
      final applied = <MethodCall>[];
      final release = Completer<void>();
      var blockBlank = true;
      const channel = MethodChannel('tray_manager');
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, (call) async {
            calls.add(call);
            if (blockBlank &&
                call.method == 'setIcon' &&
                iconNameOf(call) == 'blank.ico') {
              await release.future;
            }
            applied.add(call);
            return null;
          });
      addTearDown(
        () => TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
            .setMockMethodCallHandler(channel, null),
      );
      final client = TrayClient(
        iconPath: 'normal.ico',
        blankIconPath: 'blank.ico',
        tooltip: 'Test',
        menuEntries: const [],
      );
      await client.initialize();
      final started = client.setUnread(true);
      await tester.pump();
      // 写入被阻塞期间闪烁计时器先切到空白、再切回图标，两个写入都压在队列里。
      await tester.pump(const Duration(milliseconds: 1410));
      final stopped = dispose ? client.dispose() : client.setUnread(false);
      await tester.pump();
      blockBlank = false;
      release.complete();
      await tester.pump();
      await started;
      await stopped;
      // 一次 blank 说明阻塞期间确实排进了闪烁帧，而不是被直接丢弃。
      expect(
        applied.where(
          (call) => call.method == 'setIcon' && iconNameOf(call) == 'blank.ico',
        ),
        hasLength(1),
      );
      final iconCount = applied
          .where((call) => call.method == 'setIcon')
          .length;
      await tester.pump(const Duration(seconds: 3));
      expect(
        applied.where((call) => call.method == 'setIcon').length,
        iconCount,
      );
      if (dispose) {
        expect(applied.last.method, 'destroy');
      } else {
        expect(iconNameOf(applied.last), 'normal.ico');
        await client.dispose();
      }
    });
  }
}

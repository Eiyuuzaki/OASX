import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/notices/notice.dart';
import 'package:oasx/notices/notice_decider.dart';
import 'package:oasx/state/notifications/notifications_state.dart';
import 'package:oasx/ui/notifications/notice_host.dart';

class _HostController extends NotificationsController {
  @override
  Future<NotificationsState> build() async => NotificationsState(
    entries: [
      NoticeEntry(
        notice: Notice(
          id: 'visible',
          kind: NoticeKind.complete,
          title: '应用内完成提醒',
          body: '内容',
          createdAt: DateTime.utc(2026),
        ),
        target: NoticeTarget.inApp,
        unread: true,
      ),
      NoticeEntry(
        notice: Notice(
          id: 'system',
          kind: NoticeKind.complete,
          title: '系统提醒不渲染横幅',
          body: '内容',
          createdAt: DateTime.utc(2026),
        ),
        target: NoticeTarget.system,
        unread: true,
      ),
    ],
  );
}

void main() {
  testWidgets('横幅在根 builder 中可渲染且超时不标记已读', (tester) async {
    await tester.pumpWidget(
      ProviderScope(
        overrides: [notificationsProvider.overrideWith(_HostController.new)],
        child: MaterialApp(
          builder: (context, child) =>
              NoticeHost(onRoute: (_) async {}, child: child!),
          home: const Scaffold(body: Text('正文')),
        ),
      ),
    );
    await tester.pumpAndSettle();
    expect(tester.takeException(), isNull);
    expect(find.text('应用内完成提醒'), findsOneWidget);
    expect(find.text('系统提醒不渲染横幅'), findsNothing);
    await tester.pump(const Duration(seconds: 7));
    await tester.pumpAndSettle();
    expect(find.text('应用内完成提醒'), findsNothing);
    final container = ProviderScope.containerOf(
      tester.element(find.byType(NoticeHost)),
    );
    expect(container.read(notificationsProvider).requireValue.unreadCount, 2);
    await tester.pumpWidget(const SizedBox.shrink());
  });
}

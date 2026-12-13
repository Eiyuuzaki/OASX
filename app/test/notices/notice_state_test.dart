import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/notices/notice.dart';
import 'package:oasx/notices/notice_decider.dart';
import 'package:oasx/notices/notice_preferences.dart';
import 'package:oasx/notices/notice_sink.dart';
import 'package:oasx/state/notifications/notifications_state.dart';
import 'package:oasx/state/tray/tray_state.dart';
import 'package:oasx/store/store.dart';

void main() {
  late _MemoryStructuredStore store;
  late _TestNoticeSink sink;

  ProviderContainer createContainer() => ProviderContainer(
    overrides: [
      storageReadyProvider.overrideWith((ref) async => store),
      noticeSinkProvider.overrideWithValue(sink),
    ],
  );

  setUp(() {
    store = _MemoryStructuredStore();
    sink = _TestNoticeSink();
  });

  test('偏好经 store 门面跨 provider 重建持久化', () async {
    final first = createContainer();
    addTearDown(first.dispose);
    await first.read(notificationsProvider.future);
    const preferences = NoticePreferences(
      enabled: false,
      complete: false,
      failure: true,
      approval: false,
      question: true,
    );
    await first
        .read(notificationsProvider.notifier)
        .updatePreferences((_) => preferences);

    final second = createContainer();
    addTearDown(second.dispose);
    expect(
      (await second.read(notificationsProvider.future)).preferences.toJson(),
      preferences.toJson(),
    );
  });

  test('后台提醒走系统通道，重复事件不重复发布，点击当前事件即标已读', () async {
    final container = createContainer();
    addTearDown(container.dispose);
    final controller = container.read(notificationsProvider.notifier);
    await container.read(notificationsProvider.future);
    controller.setVisibility(foreground: false);
    final notice = Notice(
      id: 'event-1',
      kind: NoticeKind.approval,
      title: '待确认',
      body: '内容',
      createdAt: DateTime.utc(2026),
      hostId: 'oas1',
      sessionId: 'session-1',
      route: const NoticeRoute(hostId: 'oas1', sessionId: 'session-1'),
    );

    final delivery = await controller.receive(notice);
    expect(delivery.target, NoticeTarget.system);
    expect(sink.shown, [notice.identity]);
    expect((await controller.receive(notice)).target, NoticeTarget.none);

    sink.tap(notice.identity);
    await Future<void>.delayed(Duration.zero);
    final state = container.read(notificationsProvider).requireValue;
    expect(state.unreadCount, 0);
    expect(state.pendingRoute?.sessionId, 'session-1');
  });

  test('系统通知仍在提交时点击也能匹配，并在提交完成后撤回', () async {
    final container = createContainer();
    addTearDown(container.dispose);
    final controller = container.read(notificationsProvider.notifier);
    await container.read(notificationsProvider.future);
    controller.setVisibility(foreground: false);
    final notice = Notice(
      id: 'event-race',
      kind: NoticeKind.approval,
      title: '待确认',
      body: '内容',
      createdAt: DateTime.utc(2026),
      hostId: 'oas1',
      sessionId: 'session-1',
      route: const NoticeRoute(hostId: 'oas1', sessionId: 'session-1'),
    );
    final showCompleter = Completer<void>();
    sink.showCompleter = showCompleter;

    final delivery = controller.receive(notice);
    expect(container.read(notificationsProvider).requireValue.unreadCount, 1);
    sink.tap(notice.identity);
    await Future<void>.delayed(Duration.zero);
    showCompleter.complete();

    expect((await delivery).target, NoticeTarget.system);
    expect(sink.cancelled, [notice.identity, notice.identity]);
    final state = container.read(notificationsProvider).requireValue;
    expect(state.unreadCount, 0);
    expect(state.pendingRoute?.sessionId, 'session-1');
  });

  test('等待系统通知提交期间被业务解决时，完成后立即撤回', () async {
    final container = createContainer();
    addTearDown(container.dispose);
    final controller = container.read(notificationsProvider.notifier);
    await container.read(notificationsProvider.future);
    controller.setVisibility(foreground: false);
    final notice = Notice(
      id: 'event-resolve-race',
      kind: NoticeKind.approval,
      title: '待确认',
      body: '内容',
      createdAt: DateTime.utc(2026),
      hostId: 'oas1',
      sessionId: 'session-1',
    );
    final showCompleter = Completer<void>();
    sink.showCompleter = showCompleter;

    final delivery = controller.receive(notice);
    await controller.resolve(notice.identity);
    showCompleter.complete();

    expect((await delivery).target, NoticeTarget.none);
    expect(sink.cancelled, [notice.identity, notice.identity]);
    final entry = container
        .read(notificationsProvider)
        .requireValue
        .entries
        .single;
    expect(entry.unread, isTrue);
    expect(entry.pending, isFalse);
    expect(entry.hidden, isTrue);
  });

  test('系统通知权限不可用时退回应用内提醒', () async {
    sink.permissionGranted = false;
    final container = createContainer();
    addTearDown(container.dispose);
    final controller = container.read(notificationsProvider.notifier);
    await container.read(notificationsProvider.future);
    controller.setVisibility(foreground: false);
    final notice = Notice(
      id: 'event-no-permission',
      kind: NoticeKind.failure,
      title: '失败',
      body: '内容',
      createdAt: DateTime.utc(2026),
    );

    final delivery = await controller.receive(notice);

    expect(delivery.target, NoticeTarget.inApp);
    expect(delivery.degradedReason, '系统通知权限不可用');
    expect(sink.shown, isEmpty);
    expect(container.read(notificationsProvider).requireValue.unreadCount, 1);
  });

  test('冷启动通知身份无当前进程匹配项时丢弃', () async {
    sink.launchTap = 'old-process-event';
    final container = createContainer();
    addTearDown(container.dispose);
    final state = await container.read(notificationsProvider.future);
    container.read(notificationsProvider.notifier).markInitialStateReady();
    expect(state.entries, isEmpty);
    expect(
      container.read(notificationsProvider).requireValue.pendingRoute,
      isNull,
    );
  });

  test('仅活跃待处理审批迁移，已查看、超时、关闭和解决的提醒不补发', () async {
    final container = createContainer();
    addTearDown(container.dispose);
    await container.read(notificationsProvider.future);
    final controller = container.read(notificationsProvider.notifier);
    controller.setVisibility(
      foreground: true,
      hostId: 'oas2',
      sessionId: 'viewed-session',
    );
    Notice make(String id, NoticeKind kind) => Notice(
      id: id,
      kind: kind,
      title: id,
      body: id,
      createdAt: DateTime.utc(2026),
      hostId: 'oas1',
      sessionId: 'session-1',
    );
    final viewed = Notice(
      id: 'viewed',
      kind: NoticeKind.approval,
      title: 'viewed',
      body: 'viewed',
      createdAt: DateTime.utc(2026),
      hostId: 'oas2',
      sessionId: 'viewed-session',
    );
    final approval = make('approval', NoticeKind.approval);
    final expired = make('expired', NoticeKind.question);
    final dismissed = make('dismissed', NoticeKind.approval);
    final resolved = make('resolved', NoticeKind.question);
    expect((await controller.receive(viewed)).target, NoticeTarget.none);
    controller.setVisibility(foreground: true);
    await controller.receive(make('completed', NoticeKind.complete));
    await controller.receive(approval);
    await controller.receive(expired);
    await controller.receive(dismissed);
    await controller.receive(resolved);
    controller.expire(expired.identity);
    controller.dismiss(dismissed.identity);
    await controller.resolve(resolved.identity);
    controller.setVisibility(foreground: false);
    await Future<void>.delayed(Duration.zero);
    expect(sink.shown, [approval.identity]);
    await controller.resolve(approval.identity);
    expect(
      container
          .read(notificationsProvider)
          .requireValue
          .entries
          .firstWhere((entry) => entry.notice.id == 'approval')
          .pending,
      isFalse,
    );
  });

  test('托盘偏好独立持久化，不保存平台可用性', () async {
    final first = createContainer();
    addTearDown(first.dispose);
    await first.read(traySettingsProvider.future);
    first.read(traySettingsProvider.notifier).setAvailable(true);
    await first.read(traySettingsProvider.notifier).setCloseToTray(true);
    await first.read(traySettingsProvider.notifier).setUnreadIndicator(false);
    final second = createContainer();
    addTearDown(second.dispose);
    final restored = await second.read(traySettingsProvider.future);
    expect(restored.closeToTray, isTrue);
    expect(restored.unreadIndicator, isFalse);
    expect(restored.available, isFalse);
  });

  test('连续修改托盘偏好不会互相覆盖', () async {
    final container = createContainer();
    addTearDown(container.dispose);
    await container.read(traySettingsProvider.future);
    final notifier = container.read(traySettingsProvider.notifier);
    await Future.wait([
      notifier.setCloseToTray(true),
      notifier.setUnreadIndicator(false),
    ]);
    final settings = container.read(traySettingsProvider).requireValue;
    expect(settings.closeToTray, isTrue);
    expect(settings.unreadIndicator, isFalse);
  });

  test('连续修改通知偏好时后一步基于前一步结果', () async {
    final container = createContainer();
    addTearDown(container.dispose);
    await container.read(notificationsProvider.future);
    final notifier = container.read(notificationsProvider.notifier);
    final enabled = notifier.updatePreferences(
      (prefs) => prefs.copyWith(enabled: false),
    );
    final complete = notifier.updatePreferences(
      (prefs) => prefs.copyWith(complete: prefs.enabled),
    );
    await Future.wait([enabled, complete]);
    final preferences = container
        .read(notificationsProvider)
        .requireValue
        .preferences;
    expect(preferences.enabled, isFalse);
    expect(preferences.complete, isFalse);
  });

  test('偏好写入失败时保留原状态', () async {
    final container = createContainer();
    addTearDown(container.dispose);
    await container.read(notificationsProvider.future);
    store.failWrites = true;

    await expectLater(
      container
          .read(notificationsProvider.notifier)
          .updatePreferences((_) => const NoticePreferences(enabled: false)),
      throwsStateError,
    );
    expect(
      container.read(notificationsProvider).requireValue.preferences.enabled,
      isTrue,
    );
  });
}

final class _TestNoticeSink implements NoticeSink {
  final _taps = StreamController<String>.broadcast();
  final shown = <String>[];
  final cancelled = <String>[];
  Completer<void>? showCompleter;
  String? launchTap;
  bool permissionGranted = true;

  @override
  Stream<String> get taps => _taps.stream;

  @override
  Future<String?> initialize() async => launchTap;

  @override
  Future<bool> isPermissionGranted() async => permissionGranted;

  @override
  Future<bool> requestPermission() async => true;

  @override
  Future<void> show(Notice notice) async {
    shown.add(notice.identity);
    await showCompleter?.future;
  }

  @override
  Future<void> cancel(Notice notice) async => cancelled.add(notice.identity);

  void tap(String id) => _taps.add(id);

  @override
  Future<void> dispose() => _taps.close();
}

final class _MemoryStructuredStore implements StructuredStore {
  final _records = <String, KvRecord>{};
  bool failWrites = false;

  @override
  Future<KvRecord?> read(String key) async => _records[key];

  @override
  Future<void> write(
    String key,
    String valueJson, {
    required String domain,
    String? destroyKey,
    DateTime? expireAt,
  }) async {
    if (failWrites) throw StateError('write failed');
    _records[key] = KvRecord(
      key: key,
      valueJson: valueJson,
      domain: domain,
      destroyKey: destroyKey,
      expireAt: expireAt,
      updatedAt: DateTime.now(),
    );
  }

  @override
  Future<void> delete(String key) async => _records.remove(key);

  @override
  Future<List<KvRecord>> readDomain(String domain) async => _records.values
      .where((record) => record.domain == domain)
      .toList(growable: false);

  @override
  Stream<List<KvRecord>> watchDomain(String domain) => Stream.value(
    _records.values.where((record) => record.domain == domain).toList(),
  );

  @override
  Future<int> schemaVersion() async => 1;

  @override
  Future<void> migrate(int toVersion) async {}

  @override
  Future<({int used, int? quota})> usage() async => (used: 0, quota: null);

  @override
  Future<Map<String, Object?>> snapshot() async => {};

  @override
  Future<void> restore(Map<String, Object?> snapshot) async {}

  @override
  Future<void> deleteExpired() async {}
}

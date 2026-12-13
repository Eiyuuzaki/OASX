import 'dart:async';
import 'dart:convert';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/logs/app_log.dart';
import 'package:oasx/notices/modal_gate.dart';
import 'package:oasx/notices/notice.dart';
import 'package:oasx/notices/notice_decider.dart';
import 'package:oasx/notices/notice_preferences.dart';
import 'package:oasx/notices/notice_sink.dart';
import 'package:oasx/platform/notices/notice_sink_adapter.dart';
import 'package:oasx/store/store.dart';

final notificationsProvider =
    AsyncNotifierProvider<NotificationsController, NotificationsState>(
      NotificationsController.new,
    );

final modalGateProvider = Provider<ModalGate>((ref) => ModalGate());

final noticeSinkProvider = Provider<NoticeSink>((ref) {
  final sink = NoticeSinkAdapter();
  ref.onDispose(sink.dispose);
  return sink;
});

final class NoticeEntry {
  const NoticeEntry({
    required this.notice,
    required this.target,
    required this.unread,
    this.dismissed = false,
    this.pending = false,
    this.hidden = false,
  });

  final Notice notice;
  final NoticeTarget target;
  final bool unread;
  final bool dismissed;
  final bool pending;
  final bool hidden;

  NoticeEntry copyWith({
    NoticeTarget? target,
    bool? unread,
    bool? dismissed,
    bool? pending,
    bool? hidden,
  }) => NoticeEntry(
    notice: notice,
    target: target ?? this.target,
    unread: unread ?? this.unread,
    dismissed: dismissed ?? this.dismissed,
    pending: pending ?? this.pending,
    hidden: hidden ?? this.hidden,
  );
}

final class NotificationsState {
  const NotificationsState({
    this.preferences = const NoticePreferences(),
    this.entries = const [],
    this.foreground = true,
    this.viewedHostId,
    this.viewedSessionId,
    this.pendingRoute,
  });

  final NoticePreferences preferences;
  final List<NoticeEntry> entries;
  final bool foreground;
  final String? viewedHostId;
  final String? viewedSessionId;
  final NoticeRoute? pendingRoute;

  int get unreadCount => entries.where((entry) => entry.unread).length;
  List<NoticeEntry> get banners => entries
      .where(
        (entry) =>
            foreground &&
            entry.target == NoticeTarget.inApp &&
            !entry.hidden &&
            !entry.dismissed,
      )
      .toList(growable: false);

  NotificationsState copyWith({
    NoticePreferences? preferences,
    List<NoticeEntry>? entries,
    bool? foreground,
    String? viewedHostId,
    String? viewedSessionId,
    bool clearViewedTarget = false,
    NoticeRoute? pendingRoute,
    bool clearPendingRoute = false,
  }) => NotificationsState(
    preferences: preferences ?? this.preferences,
    entries: entries ?? this.entries,
    foreground: foreground ?? this.foreground,
    viewedHostId: clearViewedTarget ? null : viewedHostId ?? this.viewedHostId,
    viewedSessionId: clearViewedTarget
        ? null
        : viewedSessionId ?? this.viewedSessionId,
    pendingRoute: clearPendingRoute ? null : pendingRoute ?? this.pendingRoute,
  );
}

class NotificationsController extends AsyncNotifier<NotificationsState> {
  final _seen = <String>{};
  final _resolved = <String>{};
  String? _pendingLaunchTap;
  final _consumedTaps = <String>{};
  bool _permissionGranted = false;
  Future<void> _preferenceWrites = Future.value();

  @override
  Future<NotificationsState> build() async {
    final store = await ref.watch(storageReadyProvider.future);
    final record = await store.read(NoticePreferences.storageKey);
    var preferences = const NoticePreferences();
    if (record != null) {
      final json = jsonDecode(record.valueJson) as Map<String, Object?>;
      preferences = NoticePreferences.fromJson(json);
    }
    final sink = ref.watch(noticeSinkProvider);
    String? launchTap;
    try {
      launchTap = await sink.initialize();
      _permissionGranted = await sink.isPermissionGranted();
    } on Object catch (error) {
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
      _permissionGranted = false;
    }
    _pendingLaunchTap = launchTap;
    final subscription = sink.taps.listen(_handleSystemTap);
    ref.onDispose(subscription.cancel);
    scheduleMicrotask(() {
      if (ref.mounted) markInitialStateReady();
    });
    return NotificationsState(preferences: preferences);
  }

  /// 连续改动串行落盘，每步都以最新状态为基础，避免两次保存互相覆盖。
  Future<void> updatePreferences(
    NoticePreferences Function(NoticePreferences) change,
  ) {
    final write = _preferenceWrites.then((_) async {
      final next = change(state.requireValue.preferences);
      final store = await ref.read(storageReadyProvider.future);
      await store.write(
        NoticePreferences.storageKey,
        jsonEncode(next.toJson()),
        domain: 'notifications',
      );
      state = AsyncData(state.requireValue.copyWith(preferences: next));
    });
    _preferenceWrites = write.catchError((Object _) {});
    return write;
  }

  Future<bool> requestSystemPermission() async {
    try {
      _permissionGranted = await ref
          .read(noticeSinkProvider)
          .requestPermission();
    } on Object catch (error) {
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
      _permissionGranted = false;
    }
    return _permissionGranted;
  }

  void setVisibility({
    required bool foreground,
    String? hostId,
    String? sessionId,
  }) {
    final current = state.asData?.value;
    if (current == null) return;
    final nextHost = hostId == null || sessionId == null ? null : hostId;
    final nextSession = hostId == null || sessionId == null ? null : sessionId;
    if (current.foreground == foreground &&
        current.viewedHostId == nextHost &&
        current.viewedSessionId == nextSession) {
      return;
    }
    state = AsyncData(
      current.copyWith(
        foreground: foreground,
        viewedHostId: nextHost,
        viewedSessionId: nextSession,
        clearViewedTarget: nextHost == null,
      ),
    );
    if (current.foreground && !foreground) {
      for (final entry in current.entries) {
        if (entry.pending &&
            !entry.hidden &&
            !entry.dismissed &&
            entry.target == NoticeTarget.inApp) {
          unawaited(_migrate(entry));
        }
      }
    }
  }

  Future<NoticeDelivery> receive(Notice notice) async {
    if (_resolved.contains(notice.identity)) {
      return const NoticeDelivery(target: NoticeTarget.none);
    }
    final current = state.requireValue;
    final decision = NoticeDecider().decide(
      notice: notice,
      preferences: current.preferences,
      foreground: current.foreground,
      viewedHostId: current.viewedHostId,
      viewedSessionId: current.viewedSessionId,
      seen: _seen,
    );
    if (decision.target == NoticeTarget.none) {
      return const NoticeDelivery(target: NoticeTarget.none);
    }
    var target = decision.target;
    String? degradedReason;
    if (target == NoticeTarget.system) {
      if (!_permissionGranted) {
        target = NoticeTarget.inApp;
        degradedReason = '系统通知权限不可用';
      }
    }
    final latest = state.requireValue;
    state = AsyncData(
      latest.copyWith(
        entries: [
          ...latest.entries,
          NoticeEntry(
            notice: notice,
            target: target,
            unread: true,
            pending: notice.requiresAttention,
          ),
        ],
      ),
    );
    if (target == NoticeTarget.system) {
      try {
        await ref.read(noticeSinkProvider).show(notice);
      } on Object catch (error) {
        target = NoticeTarget.inApp;
        degradedReason = error.toString();
        _replaceEntry(
          notice.identity,
          (entry) => entry.copyWith(target: NoticeTarget.inApp),
        );
      }
    }
    if (_resolved.contains(notice.identity)) {
      await ref.read(noticeSinkProvider).cancel(notice);
      return const NoticeDelivery(target: NoticeTarget.none);
    }
    final delivered = state.requireValue.entries
        .where((entry) => entry.notice.identity == notice.identity)
        .first;
    if (delivered.dismissed) {
      await ref.read(noticeSinkProvider).cancel(notice);
    }
    if (_pendingLaunchTap == notice.identity) {
      _pendingLaunchTap = null;
      acknowledge(notice.identity);
      state = AsyncData(
        state.requireValue.copyWith(pendingRoute: notice.route),
      );
    }
    if (degradedReason != null) {
      ref
          .read(appLogProvider)
          .record(AppEvent.platformError, error: StateError(degradedReason));
    }
    return NoticeDelivery(target: target, degradedReason: degradedReason);
  }

  void markInitialStateReady() {
    _pendingLaunchTap = null;
  }

  Future<void> _migrate(NoticeEntry entry) async {
    final id = entry.notice.identity;
    final current = state.requireValue;
    if (!current.preferences.allows(entry.notice.kind)) return;
    _replaceEntry(id, (entry) => entry.copyWith(target: NoticeTarget.system));
    try {
      if (!_permissionGranted) throw StateError('系统通知权限不可用');
      await ref.read(noticeSinkProvider).show(entry.notice);
      final latest = state.requireValue.entries
          .where((entry) => entry.notice.identity == id)
          .firstOrNull;
      if (latest == null || !latest.pending || latest.dismissed) {
        await ref.read(noticeSinkProvider).cancel(entry.notice);
        return;
      }
      _replaceEntry(id, (entry) => entry.copyWith(target: NoticeTarget.system));
    } on Object catch (error) {
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
      _replaceEntry(id, (entry) => entry.copyWith(target: NoticeTarget.inApp));
    }
  }

  Future<void> resolve(String id) async {
    _resolved.add(id);
    final entry = state.requireValue.entries
        .where((entry) => entry.notice.identity == id)
        .firstOrNull;
    if (entry == null) return;
    _replaceEntry(id, (entry) => entry.copyWith(pending: false, hidden: true));
    await _cancelNotice(id, state.requireValue);
  }

  void _replaceEntry(String id, NoticeEntry Function(NoticeEntry) update) {
    state = AsyncData(
      state.requireValue.copyWith(
        entries: [
          for (final entry in state.requireValue.entries)
            entry.notice.identity == id ? update(entry) : entry,
        ],
      ),
    );
  }

  void expire(String id) =>
      _replaceEntry(id, (entry) => entry.copyWith(hidden: true));

  void acknowledge(String id) {
    final current = state.requireValue;
    state = AsyncData(
      current.copyWith(
        entries: [
          for (final entry in current.entries)
            entry.notice.identity == id
                ? entry.copyWith(unread: false, dismissed: true)
                : entry,
        ],
      ),
    );
    unawaited(_cancelNotice(id, current));
  }

  void dismiss(String id) {
    final current = state.requireValue;
    state = AsyncData(
      current.copyWith(
        entries: [
          for (final entry in current.entries)
            entry.notice.identity == id
                ? entry.copyWith(dismissed: true)
                : entry,
        ],
      ),
    );
  }

  void clearPendingRoute() {
    state = AsyncData(state.requireValue.copyWith(clearPendingRoute: true));
  }

  void _handleSystemTap(String id) {
    if (state.hasValue) {
      _matchTap(id);
    } else {
      _pendingLaunchTap = id;
    }
  }

  void _matchTap(String id) {
    final entry = state.requireValue.entries
        .where((candidate) => candidate.notice.identity == id)
        .firstOrNull;
    if (entry == null || !_consumedTaps.add(id)) return;
    acknowledge(id);
    state = AsyncData(
      state.requireValue.copyWith(pendingRoute: entry.notice.route),
    );
  }

  Notice _findNotice(String id, NotificationsState current) => current.entries
      .where((entry) => entry.notice.identity == id)
      .first
      .notice;

  Future<void> _cancelNotice(String id, NotificationsState current) async {
    try {
      await ref.read(noticeSinkProvider).cancel(_findNotice(id, current));
    } on Object catch (error) {
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
    }
  }
}

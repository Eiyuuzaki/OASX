import 'dart:convert';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/store/store.dart';

final traySettingsProvider =
    AsyncNotifierProvider<TraySettingsController, TraySettings>(
      TraySettingsController.new,
    );

final class TraySettings {
  const TraySettings({
    this.closeToTray = false,
    this.unreadIndicator = true,
    this.available = false,
  });

  final bool closeToTray;
  final bool unreadIndicator;
  final bool available;

  TraySettings copyWith({
    bool? closeToTray,
    bool? unreadIndicator,
    bool? available,
  }) => TraySettings(
    closeToTray: closeToTray ?? this.closeToTray,
    unreadIndicator: unreadIndicator ?? this.unreadIndicator,
    available: available ?? this.available,
  );

  Map<String, Object?> toJson() => {
    'version': 1,
    'closeToTray': closeToTray,
    'unreadIndicator': unreadIndicator,
  };

  factory TraySettings.fromJson(Map<String, Object?> json) => TraySettings(
    closeToTray: json['closeToTray'] as bool? ?? false,
    unreadIndicator: json['unreadIndicator'] as bool? ?? true,
  );
}

class TraySettingsController extends AsyncNotifier<TraySettings> {
  Future<void> _writes = Future.value();

  @override
  Future<TraySettings> build() async {
    final store = await ref.watch(storageReadyProvider.future);
    final record = await store.read('oasx.tray.settings');
    if (record == null) return const TraySettings();
    return TraySettings.fromJson(
      jsonDecode(record.valueJson) as Map<String, Object?>,
    );
  }

  Future<void> setCloseToTray(bool value) =>
      _update((settings) => settings.copyWith(closeToTray: value));

  Future<void> setUnreadIndicator(bool value) =>
      _update((settings) => settings.copyWith(unreadIndicator: value));

  void setAvailable(bool value) {
    state = AsyncData(state.requireValue.copyWith(available: value));
  }

  /// 连续改动串行落盘，每步都以最新状态为基础，避免两次保存互相覆盖。
  Future<void> _update(TraySettings Function(TraySettings) change) {
    final write = _writes.then((_) async {
      final next = change(state.requireValue);
      final store = await ref.read(storageReadyProvider.future);
      await store.write(
        'oasx.tray.settings',
        jsonEncode(next.toJson()),
        domain: 'tray',
      );
      state = AsyncData(next.copyWith(available: state.requireValue.available));
    });
    _writes = write.catchError((Object _) {});
    return write;
  }
}

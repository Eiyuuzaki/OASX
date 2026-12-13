import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:tray_manager/tray_manager.dart';

final class TrayMenuAction {
  const TrayMenuAction(this.id);

  final String id;
}

final class TrayMenuEntry {
  const TrayMenuEntry({required this.id, required this.label});
  final String id;
  final String label;
}

final class TrayClient with TrayListener {
  TrayClient({
    required this.iconPath,
    required this.blankIconPath,
    required this.menuEntries,
    required this.tooltip,
  });

  final String iconPath;
  final String blankIconPath;
  final List<TrayMenuEntry> menuEntries;
  final String tooltip;
  final _actions = StreamController<TrayMenuAction>.broadcast();
  final _interactions = StreamController<void>.broadcast();
  final _errors = StreamController<Object>.broadcast();
  bool _created = false;
  bool _attention = false;
  bool _showAttention = false;
  Timer? _blinkTimer;
  Future<void> _iconWrites = Future.value();

  Stream<TrayMenuAction> get actions => _actions.stream;

  /// 用户用左键或右键点了托盘图标。
  Stream<void> get interactions => _interactions.stream;

  Stream<Object> get errors => _errors.stream;

  Future<void> initialize() async {
    trayManager.addListener(this);
    await _setIcon(iconPath);
    _created = true;
    if (defaultTargetPlatform != TargetPlatform.linux) {
      await trayManager.setToolTip(tooltip);
    }
    await trayManager.setContextMenu(
      Menu(
        items: [
          for (final entry in menuEntries)
            MenuItem(key: entry.id, label: entry.label),
        ],
      ),
    );
  }

  Future<void> setUnread(bool unread) async {
    if (!_created || _attention == unread) return;
    _attention = unread;
    _blinkTimer?.cancel();
    if (!unread) {
      _showAttention = false;
      await _setIcon(iconPath);
      return;
    }
    // 先显示图标，再在一隐一现之间切换，避免一开始就整块消失。
    _showAttention = false;
    _blinkTimer = Timer.periodic(const Duration(milliseconds: 500), (_) {
      _showAttention = !_showAttention;
      _setIcon(_showAttention ? blankIconPath : iconPath)
          .catchError((Object error) {
            if (!_errors.isClosed) _errors.add(error);
          });
    });
    await _setIcon(iconPath);
  }

  Future<void> dispose() async {
    final wasCreated = _created;
    _created = false;
    _blinkTimer?.cancel();
    _blinkTimer = null;
    trayManager.removeListener(this);
    await _actions.close();
    await _interactions.close();
    await _errors.close();
    await _iconWrites;
    if (wasCreated) await trayManager.destroy();
  }

  Future<void> _setIcon(String path) {
    final write = _iconWrites.then((_) => _writeIcon(path));
    _iconWrites = write.catchError((Object _) {});
    return write;
  }

  Future<void> _writeIcon(String path) async {
    if (defaultTargetPlatform == TargetPlatform.macOS) {
      final bytes = await File(path).readAsBytes();
      await const MethodChannel('tray_manager').invokeMethod<void>('setIcon', {
        'iconPath': path,
        'base64Icon': base64Encode(bytes),
        'isTemplate': false,
        'iconSize': 18,
        'iconPosition': 'left',
      });
    } else {
      await trayManager.setIcon(path);
    }
  }

  @override
  void onTrayIconMouseDown() {
    _interactions.add(null);
    _actions.add(const TrayMenuAction('activate'));
  }

  @override
  void onTrayIconRightMouseDown() {
    _interactions.add(null);
    unawaited(trayManager.popUpContextMenu());
  }

  @override
  void onTrayMenuItemClick(MenuItem menuItem) {
    final id = menuItem.key;
    if (id != null) _actions.add(TrayMenuAction(id));
  }
}

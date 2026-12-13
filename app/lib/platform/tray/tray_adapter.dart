import 'dart:io';

import 'package:flutter/services.dart';
import 'package:image/image.dart' as image;
import 'package:oas_platform/oas_platform.dart';
import 'package:oasx/platform/tray/tray_icon.dart';
import 'package:path/path.dart' as p;
import 'package:path_provider/path_provider.dart';

final class TrayAdapter {
  TrayClient? _client;

  Stream<TrayMenuAction> get actions =>
      _client?.actions ?? const Stream.empty();
  Stream<void> get interactions =>
      _client?.interactions ?? const Stream.empty();
  Stream<Object> get errors => _client?.errors ?? const Stream.empty();

  Future<void> initialize() async {
    final support = await getApplicationSupportDirectory();
    final directory = Directory(p.join(support.path, 'tray'))
      ..createSync(recursive: true);
    final data = (await rootBundle.load('assets/images/Icon-app.png')).buffer
        .asUint8List();
    final source = image.decodePng(data);
    if (source == null) throw const FormatException('应用托盘图标不是有效 PNG');
    final normal = buildTrayIcon(source);
    final blank = buildBlankTrayIcon();
    final extension = Platform.isWindows ? 'ico' : 'png';
    final normalPath = p.join(directory.path, 'oasx-tray.$extension');
    final blankPath = p.join(directory.path, 'oasx-tray-blank.$extension');
    final normalBytes = Platform.isWindows
        ? image.encodeIco(normal)
        : image.encodePng(normal);
    final blankBytes = Platform.isWindows
        ? image.encodeIco(blank)
        : image.encodePng(blank);
    await File(normalPath).writeAsBytes(normalBytes, flush: true);
    await File(blankPath).writeAsBytes(blankBytes, flush: true);
    final client = TrayClient(
      iconPath: normalPath,
      blankIconPath: blankPath,
      tooltip: 'OASX',
      menuEntries: const [
        TrayMenuEntry(id: 'show_window', label: '显示主窗口'),
        TrayMenuEntry(id: 'open_notifications', label: '打开通知中心'),
        TrayMenuEntry(id: 'exit_app', label: '退出 OASX'),
      ],
    );
    try {
      await client.initialize();
    } on Object {
      await client.dispose();
      rethrow;
    }
    _client = client;
  }

  Future<void> setUnread(bool unread) async => _client?.setUnread(unread);

  Future<void> dispose() async {
    final client = _client;
    _client = null;
    await client?.dispose();
  }
}

import 'dart:async';

import 'package:oasx/notices/notice.dart';

abstract interface class NoticeSink {
  Stream<String> get taps;
  Future<String?> initialize();
  Future<bool> isPermissionGranted();
  Future<bool> requestPermission();
  Future<void> show(Notice notice);
  Future<void> cancel(Notice notice);
  Future<void> dispose();
}

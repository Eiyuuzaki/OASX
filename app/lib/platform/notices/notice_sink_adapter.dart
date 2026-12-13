import 'dart:async';

import 'package:oas_platform/oas_platform.dart';

import 'package:oasx/notices/notice.dart';
import 'package:oasx/notices/notice_sink.dart';

final class NoticeSinkAdapter implements NoticeSink {
  NoticeSinkAdapter({SystemNotificationClient? client})
    : _client = client ?? SystemNotificationClient();

  final SystemNotificationClient _client;
  @override
  Stream<String> get taps => _client.taps.map((tap) => tap.id);

  @override
  Future<String?> initialize() async => (await _client.initialize())?.id;

  @override
  Future<bool> isPermissionGranted() => _client.isPermissionGranted();

  @override
  Future<bool> requestPermission() => _client.requestPermission();

  @override
  Future<void> show(Notice notice) => _client.show(
    SystemNotificationRequest(
      id: notice.identity,
      title: 'OASX · 有一项需要处理',
      body: '打开 OASX 查看详情',
    ),
  );

  @override
  Future<void> cancel(Notice notice) => _client.cancel(notice.identity);

  @override
  Future<void> dispose() => _client.dispose();
}

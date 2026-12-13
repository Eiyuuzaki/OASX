import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';

enum NotificationPlatformCapability { display, cancel, permission, launchTap }

final class SystemNotificationRequest {
  const SystemNotificationRequest({
    required this.id,
    required this.title,
    required this.body,
  });

  final String id;
  final String title;
  final String body;
}

final class SystemNotificationTap {
  const SystemNotificationTap(this.id);

  final String id;
}

final class SystemNotificationClient {
  SystemNotificationClient({FlutterLocalNotificationsPlugin? plugin})
    : _plugin = plugin ?? FlutterLocalNotificationsPlugin();

  final FlutterLocalNotificationsPlugin _plugin;
  final _taps = StreamController<SystemNotificationTap>.broadcast();
  bool _initialized = false;

  Stream<SystemNotificationTap> get taps => _taps.stream;

  Set<NotificationPlatformCapability> get capabilities => {
    NotificationPlatformCapability.display,
    NotificationPlatformCapability.permission,
    NotificationPlatformCapability.launchTap,
    if (kIsWeb ||
        defaultTargetPlatform != TargetPlatform.windows ||
        MsixUtils.hasPackageIdentity())
      NotificationPlatformCapability.cancel,
  };

  Future<SystemNotificationTap?> initialize() async {
    if (!_initialized) {
      final initialized = await _plugin.initialize(
        settings: const InitializationSettings(
          android: AndroidInitializationSettings('@mipmap/ic_launcher'),
          iOS: DarwinInitializationSettings(
            requestAlertPermission: false,
            requestBadgePermission: false,
            requestSoundPermission: false,
          ),
          macOS: DarwinInitializationSettings(
            requestAlertPermission: false,
            requestBadgePermission: false,
            requestSoundPermission: false,
          ),
          linux: LinuxInitializationSettings(defaultActionName: '打开'),
          windows: WindowsInitializationSettings(
            appName: 'OASX',
            appUserModelId: '23723OAS.OASX',
            guid: '8ef9b2df-0c4e-4c1b-ae72-4f87efaf4171',
          ),
          web: WebInitializationSettings(),
        ),
        onDidReceiveNotificationResponse: _onResponse,
      );
      _initialized = initialized ?? true;
    }
    if (!_initialized) throw UnsupportedError('当前浏览器不支持持久系统通知');
    final launch = await _plugin.getNotificationAppLaunchDetails();
    final payload = launch?.notificationResponse?.payload;
    _permissionGranted = await isPermissionGranted();
    return launch?.didNotificationLaunchApp == true && payload != null
        ? _tapFromPayload(payload)
        : null;
  }

  Future<bool> requestPermission() async {
    final android = _plugin
        .resolvePlatformSpecificImplementation<
          AndroidFlutterLocalNotificationsPlugin
        >();
    if (android != null) {
      _permissionGranted =
          await android.requestNotificationsPermission() ?? false;
      return _permissionGranted;
    }
    final darwin = _plugin
        .resolvePlatformSpecificImplementation<
          IOSFlutterLocalNotificationsPlugin
        >();
    if (darwin != null) {
      _permissionGranted = await darwin.requestPermissions() ?? false;
      return _permissionGranted;
    }
    final macos = _plugin
        .resolvePlatformSpecificImplementation<
          MacOSFlutterLocalNotificationsPlugin
        >();
    if (macos != null) {
      _permissionGranted = await macos.requestPermissions() ?? false;
      return _permissionGranted;
    }
    if (kIsWeb) {
      final web = _plugin
          .resolvePlatformSpecificImplementation<
            WebFlutterLocalNotificationsPlugin
          >();
      _permissionGranted = await web?.requestNotificationsPermission() ?? false;
      return _permissionGranted;
    }
    _permissionGranted = true;
    return _permissionGranted;
  }

  Future<bool> isPermissionGranted() async {
    final android = _plugin
        .resolvePlatformSpecificImplementation<
          AndroidFlutterLocalNotificationsPlugin
        >();
    if (android != null)
      return await android.areNotificationsEnabled() ?? false;
    final iOS = _plugin
        .resolvePlatformSpecificImplementation<
          IOSFlutterLocalNotificationsPlugin
        >();
    if (iOS != null) {
      return await iOS.checkPermissions().then(
        (value) => value?.isEnabled ?? false,
      );
    }
    final macOS = _plugin
        .resolvePlatformSpecificImplementation<
          MacOSFlutterLocalNotificationsPlugin
        >();
    if (macOS != null) {
      return await macOS.checkPermissions().then(
        (value) => value?.isEnabled ?? false,
      );
    }
    if (kIsWeb) {
      final web = _plugin
          .resolvePlatformSpecificImplementation<
            WebFlutterLocalNotificationsPlugin
          >();
      return web?.permissionStatus == WebNotificationPermission.granted;
    }
    return true;
  }

  Future<void> show(SystemNotificationRequest request) async {
    if (!_initialized) throw UnsupportedError('系统通知能力尚未初始化');
    if (!_permissionGranted) throw StateError('系统通知权限未授予');
    final numericId = _notificationId(request.id);
    await _plugin.show(
      id: numericId,
      title: request.title,
      body: request.body,
      notificationDetails: const NotificationDetails(
        android: AndroidNotificationDetails(
          'oasx_events',
          'OASX 通知',
          channelDescription: '任务和会话提醒',
          importance: Importance.high,
          priority: Priority.high,
        ),
        iOS: DarwinNotificationDetails(),
        macOS: DarwinNotificationDetails(),
        linux: LinuxNotificationDetails(),
        windows: WindowsNotificationDetails(),
      ),
      payload: jsonEncode({'id': request.id}),
    );
  }

  Future<void> cancel(String id) async {
    if (!capabilities.contains(NotificationPlatformCapability.cancel)) {
      throw UnsupportedError('当前 Windows 程序无包身份，不支持撤回系统通知');
    }
    await _plugin.cancel(id: _notificationId(id));
  }

  Future<void> dispose() => _taps.close();

  void _onResponse(NotificationResponse response) {
    final payload = response.payload;
    if (payload == null || _taps.isClosed) return;
    final tap = _tapFromPayload(payload);
    if (tap != null) _taps.add(tap);
  }

  SystemNotificationTap? _tapFromPayload(String payload) {
    try {
      final decoded = jsonDecode(payload);
      if (decoded is! Map<String, dynamic> || decoded['id'] is! String)
        return null;
      return SystemNotificationTap(decoded['id'] as String);
    } on FormatException {
      return null;
    }
  }

  int _notificationId(String value) {
    var hash = 2166136261;
    for (final unit in value.codeUnits) {
      hash = ((hash ^ unit) * 16777619) & 0x7fffffff;
    }
    return hash;
  }

  bool _permissionGranted = false;
}

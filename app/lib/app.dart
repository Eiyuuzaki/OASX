import 'dart:async';

import 'package:auto_route/auto_route.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oas_platform/oas_platform.dart';
import 'package:oasx/logs/app_log.dart';
import 'package:oasx/platform/tray/tray_adapter.dart';
import 'package:oasx/state/appearance_state.dart';
import 'package:oasx/state/navigation_state.dart';
import 'package:oasx/state/notifications/notifications_state.dart';
import 'package:oasx/state/settings_state.dart';
import 'package:oasx/state/tray/tray_blink.dart';
import 'package:oasx/state/tray/tray_state.dart';
import 'package:oasx/ui/common/surfaces/theme_background.dart';
import 'package:oasx/ui/notifications/notice_host.dart';
import 'package:oasx/ui/skeleton/root_gate.dart';
import 'package:oasx/ui/skeleton/router/app_router.dart';
import 'package:oasx/ui/skeleton/router/app_router.gr.dart';
import 'package:oasx/ui/skeleton/storage_gate.dart';
import 'package:oasx/ui/themes/app_theme.dart';
import 'package:oasx/ui/themes/legacy_theme.dart';
import 'package:oasx/ui/themes/motion.dart';
import 'package:oasx/ui/themes/theme_reveal.dart';
import 'package:window_manager/window_manager.dart';

class OasxApp extends ConsumerStatefulWidget {
  const OasxApp({super.key, this.initialScreen});

  final EntryScreen? initialScreen;

  @override
  ConsumerState<OasxApp> createState() => _OasxAppState();
}

class _OasxAppState extends ConsumerState<OasxApp>
    with WidgetsBindingObserver, WindowListener {
  TrayAdapter? _tray;
  StreamSubscription<TrayMenuAction>? _trayActions;
  StreamSubscription<void>? _trayInteractions;
  StreamSubscription<Object>? _trayErrors;
  final _blink = TrayBlink();
  bool _exiting = false;
  bool _hasModalOverlay = false;
  final Set<Route<dynamic>> _modalOverlays = {};

  bool get _desktop =>
      !kIsWeb &&
      switch (defaultTargetPlatform) {
        TargetPlatform.windows ||
        TargetPlatform.macOS ||
        TargetPlatform.linux => true,
        _ => false,
      };

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    if (_desktop) unawaited(_initializeDesktop());
  }

  Future<void> _initializeDesktop() async {
    TrayAdapter? initializingTray;
    try {
      await ref.read(traySettingsProvider.future);
      if (!mounted) return;
      await windowManager.ensureInitialized();
      windowManager.addListener(this);
      await windowManager.setPreventClose(true);
      final tray = TrayAdapter();
      initializingTray = tray;
      await tray.initialize();
      if (!mounted) {
        await tray.dispose();
        return;
      }
      _tray = tray;
      _trayActions = tray.actions.listen(_handleTrayAction);
      _trayInteractions = tray.interactions.listen((_) => _silenceTrayBlink());
      _trayErrors = tray.errors.listen((error) {
        ref.read(appLogProvider).record(AppEvent.platformError, error: error);
      });
      ref.read(traySettingsProvider.notifier).setAvailable(true);
      _syncTrayFromState();
    } on Object catch (error) {
      await _trayActions?.cancel();
      await _trayInteractions?.cancel();
      await _trayErrors?.cancel();
      _trayActions = null;
      _trayInteractions = null;
      _trayErrors = null;
      _tray = null;
      try {
        await initializingTray?.dispose();
      } on Object catch (disposeError) {
        ref
            .read(appLogProvider)
            .record(AppEvent.platformError, error: disposeError);
      }
      if (!mounted) return;
      if (ref.read(traySettingsProvider).hasValue) {
        ref.read(traySettingsProvider.notifier).setAvailable(false);
      }
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
      try {
        await windowManager.setPreventClose(false);
      } on Object catch (windowError) {
        ref
            .read(appLogProvider)
            .record(AppEvent.platformError, error: windowError);
      }
    }
  }

  void _handleTrayAction(TrayMenuAction action) {
    switch (action.id) {
      case 'show_window':
      case 'activate':
        unawaited(_showWindow());
      case 'open_notifications':
        unawaited(_openNotifications());
      case 'exit_app':
        unawaited(_exitApp());
    }
  }

  Future<void> _showWindow() async {
    try {
      await windowManager.show();
      await windowManager.restore();
      await windowManager.focus();
    } on Object catch (error) {
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
    }
  }

  Future<void> _openNotifications() async {
    await _showWindow();
    if (mounted) {
      await ref.read(appRouterProvider).navigatePath('/notificationsview');
    }
  }

  Future<void> _syncTrayUnread(bool unread) async {
    try {
      await _tray?.setUnread(unread);
    } on Object catch (error) {
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
    }
  }

  void _syncTrayFromState() {
    final settings = ref.read(traySettingsProvider).asData?.value;
    final count =
        ref.read(notificationsProvider).asData?.value.unreadCount ?? 0;
    unawaited(
      _syncTrayUnread(
        _blink.shouldBlink(
          enabled: settings?.unreadIndicator == true,
          unreadCount: count,
        ),
      ),
    );
  }

  /// 用户点了托盘图标就停下这一轮闪烁；未读并不因此变成已读。
  void _silenceTrayBlink() {
    _blink.silence(
      ref.read(notificationsProvider).asData?.value.unreadCount ?? 0,
    );
    unawaited(_syncTrayUnread(false));
  }

  @override
  void onWindowClose() {
    final closeToTray =
        ref.read(traySettingsProvider).asData?.value.closeToTray == true;
    if (closeToTray && _tray != null) {
      unawaited(windowManager.hide());
    } else {
      unawaited(_exitApp());
    }
  }

  @override
  void onWindowBlur() {
    _syncNoticeVisibility(foreground: false);
  }

  @override
  void onWindowFocus() {
    _syncNoticeVisibility(foreground: true);
  }

  void _syncNoticeVisibility({bool? foreground}) {
    final active = ref.read(navigationProvider).active;
    final isForeground =
        foreground ??
        (WidgetsBinding.instance.lifecycleState == null ||
            WidgetsBinding.instance.lifecycleState ==
                AppLifecycleState.resumed);
    final targetVisible = isForeground && !_hasModalOverlay;
    ref
        .read(notificationsProvider.notifier)
        .setVisibility(
          foreground: isForeground,
          hostId: targetVisible ? active?.instanceId : null,
          sessionId: targetVisible ? active?.taskId : null,
        );
  }

  void _observeModalOverlay(Route<dynamic> route, bool opened) {
    if (opened) {
      _modalOverlays.add(route);
    } else {
      _modalOverlays.remove(route);
    }
    _hasModalOverlay = _modalOverlays.isNotEmpty;
    _syncNoticeVisibility();
  }

  Future<void> _exitApp() async {
    if (_exiting) return;
    _exiting = true;
    // 先收掉托盘再销毁窗口：窗口销毁后进程随即结束，托盘图标就摘不掉了。
    await _trayActions?.cancel();
    await _trayInteractions?.cancel();
    await _trayErrors?.cancel();
    _trayActions = null;
    _trayInteractions = null;
    _trayErrors = null;
    final tray = _tray;
    _tray = null;
    try {
      await tray?.dispose();
    } on Object catch (error) {
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
    }
    try {
      await windowManager.setPreventClose(false);
      await windowManager.destroy();
    } on Object catch (error) {
      _exiting = false;
      ref.read(appLogProvider).record(AppEvent.platformError, error: error);
      await windowManager.setPreventClose(true);
      await _showWindow();
      return;
    }
    windowManager.removeListener(this);
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _syncNoticeVisibility(foreground: state == AppLifecycleState.resumed);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    unawaited(_trayActions?.cancel());
    unawaited(_trayInteractions?.cancel());
    unawaited(_trayErrors?.cancel());
    unawaited(_tray?.dispose());
    windowManager.removeListener(this);
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(navigationProvider, (_, next) {
      _syncNoticeVisibility();
    });
    ref.listen(notificationsProvider, (_, next) {
      _syncTrayFromState();
    });
    ref.listen(traySettingsProvider, (previous, next) {
      final before = previous?.asData?.value.unreadIndicator;
      final after = next.asData?.value.unreadIndicator;
      if (before != null && before != after) _blink.allow();
      _syncTrayFromState();
    });
    final router = ref.watch(appRouterProvider);
    final accent = ref.watch(accentProvider);
    final pack = ref.watch(activeThemePackProvider);
    final fonts = ref.watch(activeThemeFontsProvider);
    final mode = ref.watch(settingsProvider).themeMode;
    final reduced = AppMotion.reduced(context);
    final light = buildLightTheme(
      accent: accent,
      themePack: pack,
      loadedFonts: fonts,
      instantPages: reduced,
      fluid: !reduced,
    );
    final dark = buildDarkTheme(
      accent: accent,
      themePack: pack,
      loadedFonts: fonts,
      instantPages: reduced,
      fluid: !reduced,
    );
    return MaterialApp.router(
      title: 'OASX',
      debugShowCheckedModeBanner: false,
      theme: light,
      darkTheme: dark,
      themeMode: mode,
      themeAnimationStyle: reduced || ThemeRevealHost.active
          ? const AnimationStyle(duration: Duration.zero)
          : const AnimationStyle(
              duration: AppMotion.standard,
              curve: AppMotion.std,
            ),
      builder: (context, child) => Theme(
        data: legacyPageTheme(Theme.of(context)),
        child: AppMotionScope(
          fluid: !reduced,
          child: NoticeHost(
            onRoute: (route) => router.navigatePath(
              '/instances/${Uri.encodeComponent(route.hostId)}/overview',
            ),
            child: ThemeRevealHost(
              child: ThemeBackground(child: StorageGate(child: child!)),
            ),
          ),
        ),
      ),
      routerConfig: router.config(
        navigatorObservers: () => [
          _NoticeOverlayObserver(_observeModalOverlay),
        ],
        rebuildStackOnDeepLink: true,
        deepLinkBuilder: (link) {
          if (link.path != '/') return link;
          return switch (RootGate.resolve(widget.initialScreen)) {
            EntryScreen.main => link,
            EntryScreen.setup => DeepLink.single(SetupRoute()),
            EntryScreen.login => DeepLink.single(const LoginRoute()),
          };
        },
      ),
    );
  }
}

class _NoticeOverlayObserver extends NavigatorObserver {
  _NoticeOverlayObserver(this.onOverlayChanged);

  final void Function(Route<dynamic> route, bool opened) onOverlayChanged;
  final Set<Route<dynamic>> _overlays = {};

  @override
  void didPush(Route<dynamic> route, Route<dynamic>? previousRoute) {
    if (route is PopupRoute<dynamic> && _overlays.add(route)) {
      onOverlayChanged(route, true);
    }
  }

  @override
  void didPop(Route<dynamic> route, Route<dynamic>? previousRoute) {
    if (_overlays.remove(route)) onOverlayChanged(route, false);
  }
}

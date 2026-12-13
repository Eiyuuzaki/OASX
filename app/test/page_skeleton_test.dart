import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:liquid_glass_widgets/liquid_glass_widgets.dart';
import 'package:oasx/app.dart';
import 'package:oasx/notices/notice_preferences.dart';
import 'package:oasx/state/appearance_state.dart';
import 'package:oasx/state/navigation_state.dart';
import 'package:oasx/state/notifications/notifications_state.dart';
import 'package:oasx/store/store.dart';
import 'package:oasx/themes/legacy_preferences.dart';
import 'package:oasx/themes/theme_library.dart';
import 'package:oasx/ui/common/surfaces/liquid_surface.dart';
import 'package:oasx/ui/skeleton/root_gate.dart';
import 'package:oasx/ui/skeleton/router/app_router.dart';
import 'package:shared_preferences/shared_preferences.dart';

import 'store/support/storage_test_support.dart';

Future<void> openApp(
  WidgetTester tester,
  Size size, {
  EntryScreen initialScreen = EntryScreen.main,
  String? initialPath,
  Color? wallpaperAccent,
}) async {
  final dispatcher = tester.binding.platformDispatcher;
  dispatcher.localeTestValue = const Locale('zh', 'CN');
  addTearDown(dispatcher.clearLocaleTestValue);
  if (initialPath != null) {
    dispatcher.defaultRouteNameTestValue = initialPath;
    addTearDown(dispatcher.clearDefaultRouteNameTestValue);
  }
  tester.view.devicePixelRatio = 1;
  tester.view.physicalSize = size;
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(tester.view.resetDevicePixelRatio);
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        ...storageOverrides(),
        storageMigrationProvider.overrideWithValue(migrateLegacyPreferences),
        userThemesProvider.overrideWith((ref) async => []),
        wallpaperAccentProvider.overrideWith((ref) async => wallpaperAccent),
      ],
      child: OasxApp(initialScreen: initialScreen),
    ),
  );
  await tester.pumpAndSettle();
}

AppRouter appRouter(WidgetTester tester) {
  final context = tester.element(find.byType(OasxApp));
  return ProviderScope.containerOf(context).read(appRouterProvider);
}

void main() {
  setUp(() => SharedPreferences.setMockInitialValues({}));
  testWidgets('wide layout uses the global mist theme without liquid glass', (
    tester,
  ) async {
    await openApp(tester, const Size(1200, 800));
    final context = tester.element(find.text('调度器'));
    expect(Theme.of(context).colorScheme.primary, const Color(0xff4b67b4));
    expect(Theme.of(context).colorScheme.surface, const Color(0xfff0f4fd));
    expect(find.byType(LiquidSurface), findsNothing);
  });

  testWidgets('narrow menu carries its page background into the glass dialog', (
    tester,
  ) async {
    await openApp(
      tester,
      const Size(390, 844),
      initialPath: '/settings/appearanceview',
      wallpaperAccent: const Color(0xff4b67b4),
    );
    expect(find.byType(LiquidSurface), findsOneWidget);
    expect(
      tester.widget<NavigationBar>(find.byType(NavigationBar)).backgroundColor,
      Colors.transparent,
    );
    final pageContext = tester.element(find.text('配色'));
    final source = LiquidGlassScope.of(pageContext);
    expect(source?.currentContext, isNotNull);
    await tester.tap(find.text('配色'));
    await tester.pumpAndSettle();
    expect(find.text('壁纸取色'), findsOneWidget);
    final overlay = tester.widget<LiquidSurface>(
      find.byWidgetPredicate(
        (widget) => widget is LiquidSurface && widget.backgroundKey != null,
      ),
    );
    expect(overlay.backgroundKey, same(source));
    await tester.tap(find.text('暮紫'));
    await tester.pumpAndSettle();
    expect(find.byType(Dialog), findsNothing);
    expect(find.byType(LiquidSurface), findsOneWidget);
    expect(
      Theme.of(tester.element(find.text('配色'))).colorScheme.primary,
      isNot(const Color(0xff4b67b4)),
    );
  });

  testWidgets('modal dialog clears and restores the viewed session target', (
    tester,
  ) async {
    await openApp(tester, const Size(1200, 800));
    final pageContext = tester.element(find.text('调度器'));
    final container = ProviderScope.containerOf(pageContext);
    await container.read(notificationsProvider.future);
    container.read(navigationProvider.notifier).showDestination((
      path: '/instances/oas1/tasks/session-1',
      primaryMenuId: 'oas1',
      secondaryMenuId: 'session-1',
      title: '测试会话',
      instanceId: 'oas1',
      taskId: 'session-1',
    ));
    await tester.pumpAndSettle();
    expect(
      container.read(notificationsProvider).requireValue.viewedSessionId,
      'session-1',
    );

    final dialog = showDialog<void>(
      context: pageContext,
      builder: (context) => const AlertDialog(title: Text('测试弹窗')),
    );
    await tester.pumpAndSettle();
    expect(
      container.read(notificationsProvider).requireValue.viewedHostId,
      isNull,
    );
    expect(
      container.read(notificationsProvider).requireValue.viewedSessionId,
      isNull,
    );

    Navigator.of(pageContext, rootNavigator: true).pop();
    await tester.pumpAndSettle();
    await dialog;
    expect(
      container.read(notificationsProvider).requireValue.viewedSessionId,
      'session-1',
    );

    await appRouter(tester).navigatePath('/settingsview');
    await tester.pumpAndSettle();
    expect(
      container.read(notificationsProvider).requireValue.viewedHostId,
      isNull,
    );
    expect(
      container.read(notificationsProvider).requireValue.viewedSessionId,
      isNull,
    );
  });

  testWidgets(
    'notification test view exercises filtering and unread dispatch',
    (tester) async {
      await openApp(
        tester,
        const Size(1200, 800),
        initialPath: '/notificationtestview',
      );
      final pageContext = tester.element(find.text('触发任务完成'));
      final container = ProviderScope.containerOf(pageContext);
      await container.read(notificationsProvider.future);
      final notifications = container.read(notificationsProvider.notifier);
      await notifications.updatePreferences(
        (_) => const NoticePreferences(complete: false),
      );

      await tester.tap(find.text('触发任务完成'));
      await tester.pumpAndSettle();
      expect(find.text('任务已完成'), findsNothing);
      expect(container.read(notificationsProvider).requireValue.unreadCount, 0);

      await notifications.updatePreferences((_) => const NoticePreferences());
      await tester.tap(find.text('模拟正在查看目标会话'));
      await tester.pumpAndSettle();
      for (final label in ['触发任务完成', '触发任务失败', '触发待审批', '触发提问']) {
        await tester.tap(find.text(label));
        await tester.pumpAndSettle();
      }
      expect(container.read(notificationsProvider).requireValue.unreadCount, 0);

      await tester.tap(find.text('模拟正在查看目标会话'));
      await tester.pumpAndSettle();
      for (final label in ['触发任务完成', '触发任务失败', '触发待审批', '触发提问']) {
        await tester.tap(find.text(label));
        await tester.pumpAndSettle();
      }
      expect(container.read(notificationsProvider).requireValue.unreadCount, 4);
      await tester.tap(find.text('任务已完成'));
      await tester.pumpAndSettle();
      expect(appRouter(tester).currentPath, '/instances/oas1/overview');
      expect(container.read(notificationsProvider).requireValue.unreadCount, 3);
      await appRouter(tester).navigatePath('/notificationtestview');
      await tester.pumpAndSettle();

      await notifications.updatePreferences(
        (_) => const NoticePreferences(enabled: false),
      );
      await tester.tap(find.text('触发操作轻提示'));
      await tester.pumpAndSettle();
      expect(find.text('操作已保存'), findsOneWidget);
      await tester.tap(find.text('申请模态许可'));
      await tester.pumpAndSettle();
      expect(find.text('模态许可测试'), findsOneWidget);
      await tester.tap(find.text('关闭'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('申请模态许可'));
      await tester.pumpAndSettle();
      expect(find.text('模态许可测试'), findsOneWidget);
      await tester.tap(find.text('关闭'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('全部已读'));
      await tester.pumpAndSettle();
      expect(container.read(notificationsProvider).requireValue.unreadCount, 0);
    },
  );

  testWidgets('direct task links isolate and restore instance drafts', (
    tester,
  ) async {
    const oas1 = '/instances/oas1/argsview/daily';
    const oas2 = '/instances/oas2/argsview/daily';
    await openApp(tester, const Size(1440, 900), initialPath: oas2);
    final router = appRouter(tester);
    expect(router.currentPath, oas2);
    expect(find.text('oas2 · 日常任务'), findsOneWidget);
    expect(find.text('OASX / OAS2 / 参数'), findsOneWidget);
    await tester.enterText(find.byType(TextFormField), 'draft for oas2');
    await tester.tap(find.text('oas1'));
    await tester.pumpAndSettle();
    expect(router.currentPath, oas2);
    await tester.tap(find.text('任务'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('日常任务'));
    await tester.pumpAndSettle();
    expect(router.currentPath, oas1);
    expect(find.text('oas1 · 日常任务'), findsOneWidget);
    expect(find.text('draft for oas2'), findsNothing);
    final app = tester.widget<MaterialApp>(find.byType(MaterialApp));
    final provider =
        app.routerConfig!.routeInformationProvider
            as AutoRouteInformationProvider;
    await provider.didPushRouteInformation(
      RouteInformation(uri: Uri.parse(oas2)),
    );
    await tester.pumpAndSettle();
    expect(router.currentPath, oas2);
    expect(find.text('draft for oas2'), findsOneWidget);
  });

  testWidgets('appearance explains when a saved theme is unavailable', (
    tester,
  ) async {
    SharedPreferences.setMockInitialValues({
      'appearance.theme_pack': 'missing-pack',
    });
    await openApp(
      tester,
      const Size(1200, 800),
      initialPath: '/settings/appearanceview',
    );
    final fallback = find.widgetWithText(ListTile, '默认玻璃');
    expect(tester.widget<ListTile>(fallback).selected, isTrue);
    expect(find.text('原主题已不可用，请重新选择或导入。'), findsOneWidget);
    await tester.tap(fallback);
    await tester.pumpAndSettle();
    expect(find.text('原主题已不可用，请重新选择或导入。'), findsNothing);
  });

  testWidgets('overview filter survives leaving its instance view', (
    tester,
  ) async {
    await openApp(tester, const Size(1440, 900));
    final router = appRouter(tester);
    final filter = find.byWidgetPredicate(
      (widget) => widget is IconButton && widget.tooltip == '只看等待中的任务',
    );
    await tester.tap(filter);
    await tester.pumpAndSettle();
    await tester.tap(find.text('oas2'));
    await tester.pumpAndSettle();
    expect(router.currentPath, '/instances/oas1/overview');
    await tester.tap(find.text('总览'));
    await tester.pumpAndSettle();
    expect(router.currentPath, '/instances/oas2/overview');
    expect(tester.widget<IconButton>(filter).isSelected, isFalse);
    await tester.tap(find.text('oas1'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('总览'));
    await tester.pumpAndSettle();
    expect(tester.widget<IconButton>(filter).isSelected, isTrue);
  });

  testWidgets('direct menu links use the home fallback on wide screens', (
    tester,
  ) async {
    await openApp(tester, const Size(1440, 900), initialPath: '/menu/settings');
    expect(appRouter(tester).currentPath, '/homeview');
  });
  testWidgets('narrow menu routes preserve the last destination', (
    tester,
  ) async {
    await openApp(tester, const Size(390, 844));
    final router = appRouter(tester);
    await router.navigatePath('/instances/oas1/argsview/daily');
    await tester.pumpAndSettle();
    final menu = find.widgetWithText(NavigationDestination, '菜单');
    await tester.tap(menu);
    await tester.pumpAndSettle();
    expect(router.currentPath, '/menu');
    expect(find.byType(BackButton), findsNothing);
    await tester.tap(
      find.descendant(
        of: find.byKey(const ValueKey('primary-menu')),
        matching: find.text('设置'),
      ),
    );
    await tester.pumpAndSettle();
    expect(router.currentPath, '/menu/settings');
    await tester.tap(find.byType(BackButton));
    await tester.pumpAndSettle();
    expect(router.currentPath, '/menu');
    await tester.tap(find.widgetWithText(NavigationDestination, '主视图'));
    await tester.pumpAndSettle();
    expect(router.currentPath, '/instances/oas1/argsview/daily');

    await router.navigatePath('/menu/settings');
    await tester.pumpAndSettle();
    tester.view.physicalSize = const Size(1440, 900);
    await tester.pumpAndSettle();
    expect(router.currentPath, '/instances/oas1/argsview/daily');
    expect(find.byType(NavigationBar), findsNothing);
  });

  testWidgets('layout selection depends on aspect ratio alone', (tester) async {
    await openApp(tester, const Size(1440, 900));
    expect(find.byTooltip('收起菜单'), findsOneWidget);

    tester.view.physicalSize = const Size(720, 450);
    await tester.pumpAndSettle();
    expect(find.byTooltip('收起菜单'), findsOneWidget);

    tester.view.physicalSize = const Size(500, 500);
    await tester.pumpAndSettle();
    expect(find.byTooltip('打开菜单抽屉'), findsOneWidget);

    tester.view.physicalSize = const Size(720, 1000);
    await tester.pumpAndSettle();
    expect(find.byType(NavigationBar), findsOneWidget);
  });

  testWidgets('wide menu toggle keeps the current destination', (tester) async {
    await openApp(tester, const Size(1440, 900));
    await tester.tap(find.byTooltip('设置'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('外观'));
    await tester.pumpAndSettle();
    await tester.tap(find.byTooltip('收起菜单'));
    await tester.pumpAndSettle();
    expect(find.byKey(const ValueKey('primary-menu')), findsNothing);
    expect(find.byKey(const ValueKey('secondary-menu')), findsNothing);
    expect(find.text('OASX · 外观'), findsOneWidget);
  });

  testWidgets('medium drawer shows both menus and closes on selection', (
    tester,
  ) async {
    await openApp(tester, const Size(820, 900));
    await tester.tap(find.byTooltip('打开菜单抽屉'));
    await tester.pumpAndSettle();
    expect(
      tester.widget<Drawer>(find.byType(Drawer)).backgroundColor,
      Colors.transparent,
    );
    expect(find.byType(LiquidSurface), findsOneWidget);
    expect(find.byKey(const ValueKey('primary-menu')), findsOneWidget);
    expect(find.byKey(const ValueKey('secondary-menu')), findsOneWidget);
    await tester.tap(
      find.descendant(
        of: find.byKey(const ValueKey('primary-menu')),
        matching: find.text('设置'),
      ),
    );
    await tester.pumpAndSettle();
    await tester.tap(find.text('连接'));
    await tester.pumpAndSettle();
    expect(find.text('OASX · 连接'), findsOneWidget);
    expect(
      tester.state<ScaffoldState>(find.byType(Scaffold)).isDrawerOpen,
      false,
    );
  });

  testWidgets('narrow menu resets to the first level after a selection', (
    tester,
  ) async {
    await openApp(tester, const Size(390, 844));
    final menu = find.widgetWithText(NavigationDestination, '菜单');
    await tester.tap(menu);
    await tester.pumpAndSettle();
    await tester.tap(find.text('设置'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('外观'));
    await tester.pumpAndSettle();
    expect(find.widgetWithText(NavigationBar, '主视图'), findsOneWidget);
    expect(find.text('OASX · 外观'), findsOneWidget);
    await tester.tap(menu);
    await tester.pumpAndSettle();
    expect(find.byKey(const ValueKey('primary-menu')), findsOneWidget);
    expect(find.byKey(const ValueKey('secondary-menu')), findsNothing);
  });

  testWidgets('swiping changes the selected panel dot', (tester) async {
    await openApp(tester, const Size(390, 844));
    await tester.drag(
      find.byKey(const ValueKey('overview-panels')),
      const Offset(-320, 0),
    );
    await tester.pumpAndSettle();
    expect(find.text('实时画面'), findsOneWidget);
    final dot = find.ancestor(
      of: find.byTooltip('面板 2 / 3'),
      matching: find.byWidgetPredicate(
        (widget) => widget is Semantics && widget.properties.selected == true,
      ),
    );
    expect(dot, findsOneWidget);

    tester.view.physicalSize = const Size(1440, 900);
    await tester.pumpAndSettle();
    tester.view.physicalSize = const Size(390, 844);
    await tester.pumpAndSettle();
    expect(dot, findsOneWidget);
  });

  testWidgets('resizing keeps the current destination and edited setting', (
    tester,
  ) async {
    await openApp(tester, const Size(1440, 900));
    await tester.tap(find.byTooltip('设置'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('外观'));
    await tester.pumpAndSettle();
    final setting = find.byType(SwitchListTile);
    await tester.tap(setting);
    await tester.pumpAndSettle();

    tester.view.physicalSize = const Size(820, 900);
    await tester.pumpAndSettle();
    expect(find.byTooltip('打开菜单抽屉'), findsOneWidget);
    expect(find.text('OASX · 外观'), findsOneWidget);
    expect(tester.widget<SwitchListTile>(setting).value, isFalse);

    tester.view.physicalSize = const Size(390, 844);
    await tester.pumpAndSettle();
    expect(
      tester.widget<NavigationBar>(find.byType(NavigationBar)).selectedIndex,
      0,
    );
    expect(find.text('OASX · 外观'), findsOneWidget);
    expect(tester.widget<SwitchListTile>(setting).value, isFalse);
  });

  testWidgets('resizing the setup page keeps the address draft', (
    tester,
  ) async {
    await openApp(
      tester,
      const Size(1440, 900),
      initialScreen: EntryScreen.setup,
    );
    const address = 'https://oas.example.test';
    await tester.enterText(find.byType(TextField), address);
    await tester.pumpAndSettle();

    tester.view.physicalSize = const Size(390, 844);
    await tester.pumpAndSettle();
    expect(find.text('首次配置'), findsOneWidget);
    expect(find.text(address), findsOneWidget);
    expect(find.byType(BackButton), findsNothing);
    expect(find.byType(NavigationBar), findsNothing);
  });

  testWidgets('independent page has no main navigation or back button', (
    tester,
  ) async {
    await openApp(
      tester,
      const Size(390, 844),
      initialScreen: EntryScreen.login,
    );
    expect(find.text('登录 OAS'), findsOneWidget);
    expect(appRouter(tester).currentPath, '/login');
    expect(find.byType(TextFormField), findsNWidgets(3));
    expect(find.byType(BackButton), findsNothing);
    expect(find.byType(NavigationBar), findsNothing);
    await tester.tap(find.text('首次配置'));
    await tester.pumpAndSettle();
    expect(find.text('首次配置'), findsOneWidget);
    expect(appRouter(tester).currentPath, '/setup');
    await tester.tap(find.text('打开演示'));
    await tester.pumpAndSettle();
    expect(appRouter(tester).currentPath, '/instances/oas1/overview');
    expect(find.byType(NavigationBar), findsOneWidget);
  });

  testWidgets('closing configuration returns to the existing home skeleton', (
    tester,
  ) async {
    await openApp(tester, const Size(1440, 900));
    await tester.tap(find.byTooltip('停止'));
    await tester.pumpAndSettle();
    await tester.tap(find.byTooltip('设置'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('连接'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('设置 OAS 地址'));
    await tester.pumpAndSettle();
    expect(find.text('首次配置'), findsOneWidget);
    expect(find.byType(BackButton), findsNothing);

    await tester.tap(find.text('完成'));
    await tester.pumpAndSettle();
    expect(find.text('OASX · 连接'), findsOneWidget);
    await tester.tap(find.text('oas1'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('总览'));
    await tester.pumpAndSettle();
    expect(find.text('已停止 · oas1'), findsOneWidget);
  });
}

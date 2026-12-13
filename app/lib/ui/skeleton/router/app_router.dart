import 'dart:async';

import 'package:auto_route/auto_route.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/state/instance_state.dart';
import 'package:oasx/state/navigation_state.dart';
import 'package:oasx/ui/common/navigator/menu_destination.dart';
import 'package:oasx/ui/common/navigator/menu_view.dart';
import 'package:oasx/ui/config/args_view.dart';
import 'package:oasx/ui/connection/login_page.dart';
import 'package:oasx/ui/home/home_view.dart';
import 'package:oasx/ui/home/notification_test_view.dart';
import 'package:oasx/ui/home/tool_view.dart';
import 'package:oasx/ui/home/updater_view.dart';
import 'package:oasx/ui/notifications/notifications_view.dart';
import 'package:oasx/ui/onboarding/setup_page.dart';
import 'package:oasx/ui/overview/overview_view.dart';
import 'package:oasx/ui/settings/appearance_page.dart';
import 'package:oasx/ui/settings/connection_settings_page.dart';
import 'package:oasx/ui/settings/settings_view.dart';
import 'package:oasx/ui/skeleton/router/app_router.gr.dart';
import 'package:oasx/ui/skeleton/skeleton.dart';

final appRouterProvider = Provider.autoDispose<AppRouter>((ref) {
  final router = AppRouter();
  void syncNavigation() {
    scheduleMicrotask(() {
      if (!ref.mounted) return;
      final location = router.urlState;
      final match = location.topMatch;
      if (match == null) return;
      if (match.name == LoginRoute.name) {
        ref.invalidate(navigationProvider);
        ref.invalidate(instanceOverviewProvider);
        ref.invalidate(taskArgsProvider);
        return;
      }
      final navigation = ref.read(navigationProvider.notifier);
      if (match.name == MenuRoute.name || match.name == SubmenuRoute.name) {
        navigation.browse(match.params.optString('section'));
        return;
      }
      final destination =
          match.meta[MainDestination.metaKey] as MainDestination?;
      if (destination == null) return;
      final instanceId = match.params.optString('instanceId');
      final taskId = match.params.optString('taskId');
      final primaryMenuId = instanceId ?? destination.primaryMenuId;
      if (primaryMenuId == null) return;
      navigation.showDestination((
        path: location.uri.toString(),
        primaryMenuId: primaryMenuId,
        secondaryMenuId: taskId ?? destination.id,
        title: destination.title ?? destination.label,
        instanceId: instanceId,
        taskId: taskId,
      ));
    });
  }

  router.navigationHistory.addListener(syncNavigation);
  ref.onDispose(() {
    router.navigationHistory.removeListener(syncNavigation);
    router.dispose();
  });
  return router;
});

@AutoRouterConfig()
class AppRouter extends RootStackRouter {
  @override
  List<AutoRoute> get routes => [
    AutoRoute(
      path: Skeleton.path,
      page: SkeletonRoute.page,
      children: [
        RedirectRoute(path: '', redirectTo: 'instances/oas1/overview'),
        AutoRoute(
          path: OverviewView.path,
          page: OverviewRoute.page,
          meta: OverviewView.routeMeta,
          usesPathAsKey: true,
        ),
        AutoRoute(
          path: ArgsView.path,
          page: ArgsRoute.page,
          meta: ArgsView.routeMeta,
          usesPathAsKey: true,
        ),
        AutoRoute(
          path: HomeView.path,
          page: HomeRoute.page,
          meta: HomeView.routeMeta,
        ),
        AutoRoute(
          path: NotificationTestView.path,
          page: NotificationTestRoute.page,
          meta: NotificationTestView.routeMeta,
        ),
        AutoRoute(
          path: NotificationsView.path,
          page: NotificationsRoute.page,
          meta: NotificationsView.routeMeta,
        ),
        AutoRoute(
          path: ToolView.path,
          page: ToolRoute.page,
          meta: ToolView.routeMeta,
        ),
        AutoRoute(
          path: UpdaterView.path,
          page: UpdaterRoute.page,
          meta: UpdaterView.routeMeta,
        ),
        AutoRoute(
          path: SettingsView.path,
          page: SettingsRoute.page,
          meta: SettingsView.routeMeta,
        ),
        AutoRoute(
          path: AppearancePage.path,
          page: AppearanceRoute.page,
          meta: AppearancePage.routeMeta,
        ),
        AutoRoute(
          path: ConnectionSettingsPage.path,
          page: ConnectionSettingsRoute.page,
          meta: ConnectionSettingsPage.routeMeta,
        ),
        AutoRoute(path: MenuPage.path, page: MenuRoute.page),
        AutoRoute(
          path: SubmenuPage.path,
          page: SubmenuRoute.page,
          usesPathAsKey: true,
        ),
      ],
    ),
    AutoRoute(path: SetupPage.path, page: SetupRoute.page),
    AutoRoute(path: LoginPage.path, page: LoginRoute.page),
  ];
}

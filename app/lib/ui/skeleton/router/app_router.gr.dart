// dart format width=80
// GENERATED CODE - DO NOT MODIFY BY HAND

// **************************************************************************
// AutoRouterGenerator
// **************************************************************************

// ignore_for_file: type=lint
// coverage:ignore-file

// ignore_for_file: no_leading_underscores_for_library_prefixes

import 'package:auto_route/auto_route.dart' as _i15;
import 'package:flutter/material.dart' as _i16;
import 'package:oasx/ui/common/navigator/menu_view.dart' as _i6;
import 'package:oasx/ui/config/args_view.dart' as _i2;
import 'package:oasx/ui/connection/login_page.dart' as _i5;
import 'package:oasx/ui/home/home_view.dart' as _i4;
import 'package:oasx/ui/home/notification_test_view.dart' as _i7;
import 'package:oasx/ui/home/tool_view.dart' as _i13;
import 'package:oasx/ui/home/updater_view.dart' as _i14;
import 'package:oasx/ui/notifications/notifications_view.dart' as _i8;
import 'package:oasx/ui/onboarding/setup_page.dart' as _i11;
import 'package:oasx/ui/overview/overview_view.dart' as _i9;
import 'package:oasx/ui/settings/appearance_page.dart' as _i1;
import 'package:oasx/ui/settings/connection_settings_page.dart' as _i3;
import 'package:oasx/ui/settings/settings_view.dart' as _i10;
import 'package:oasx/ui/skeleton/skeleton.dart' as _i12;

/// generated route for
/// [_i1.AppearancePage]
class AppearanceRoute extends _i15.PageRouteInfo<void> {
  const AppearanceRoute({List<_i15.PageRouteInfo>? children})
    : super(AppearanceRoute.name, initialChildren: children);

  static const String name = 'AppearanceRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i1.AppearancePage();
    },
  );
}

/// generated route for
/// [_i2.ArgsView]
class ArgsRoute extends _i15.PageRouteInfo<void> {
  const ArgsRoute({List<_i15.PageRouteInfo>? children})
    : super(ArgsRoute.name, initialChildren: children);

  static const String name = 'ArgsRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i2.ArgsView();
    },
  );
}

/// generated route for
/// [_i3.ConnectionSettingsPage]
class ConnectionSettingsRoute extends _i15.PageRouteInfo<void> {
  const ConnectionSettingsRoute({List<_i15.PageRouteInfo>? children})
    : super(ConnectionSettingsRoute.name, initialChildren: children);

  static const String name = 'ConnectionSettingsRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i3.ConnectionSettingsPage();
    },
  );
}

/// generated route for
/// [_i4.HomeView]
class HomeRoute extends _i15.PageRouteInfo<void> {
  const HomeRoute({List<_i15.PageRouteInfo>? children})
    : super(HomeRoute.name, initialChildren: children);

  static const String name = 'HomeRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i4.HomeView();
    },
  );
}

/// generated route for
/// [_i5.LoginPage]
class LoginRoute extends _i15.PageRouteInfo<void> {
  const LoginRoute({List<_i15.PageRouteInfo>? children})
    : super(LoginRoute.name, initialChildren: children);

  static const String name = 'LoginRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i5.LoginPage();
    },
  );
}

/// generated route for
/// [_i6.MenuPage]
class MenuRoute extends _i15.PageRouteInfo<void> {
  const MenuRoute({List<_i15.PageRouteInfo>? children})
    : super(MenuRoute.name, initialChildren: children);

  static const String name = 'MenuRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i6.MenuPage();
    },
  );
}

/// generated route for
/// [_i7.NotificationTestView]
class NotificationTestRoute extends _i15.PageRouteInfo<void> {
  const NotificationTestRoute({List<_i15.PageRouteInfo>? children})
    : super(NotificationTestRoute.name, initialChildren: children);

  static const String name = 'NotificationTestRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i7.NotificationTestView();
    },
  );
}

/// generated route for
/// [_i8.NotificationsView]
class NotificationsRoute extends _i15.PageRouteInfo<void> {
  const NotificationsRoute({List<_i15.PageRouteInfo>? children})
    : super(NotificationsRoute.name, initialChildren: children);

  static const String name = 'NotificationsRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i8.NotificationsView();
    },
  );
}

/// generated route for
/// [_i9.OverviewView]
class OverviewRoute extends _i15.PageRouteInfo<void> {
  const OverviewRoute({List<_i15.PageRouteInfo>? children})
    : super(OverviewRoute.name, initialChildren: children);

  static const String name = 'OverviewRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i9.OverviewView();
    },
  );
}

/// generated route for
/// [_i10.SettingsView]
class SettingsRoute extends _i15.PageRouteInfo<void> {
  const SettingsRoute({List<_i15.PageRouteInfo>? children})
    : super(SettingsRoute.name, initialChildren: children);

  static const String name = 'SettingsRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i10.SettingsView();
    },
  );
}

/// generated route for
/// [_i11.SetupPage]
class SetupRoute extends _i15.PageRouteInfo<SetupRouteArgs> {
  SetupRoute({
    _i16.Key? key,
    bool fromConnection = false,
    List<_i15.PageRouteInfo>? children,
  }) : super(
         SetupRoute.name,
         args: SetupRouteArgs(key: key, fromConnection: fromConnection),
         initialChildren: children,
       );

  static const String name = 'SetupRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      final args = data.argsAs<SetupRouteArgs>(
        orElse: () => const SetupRouteArgs(),
      );
      return _i11.SetupPage(key: args.key, fromConnection: args.fromConnection);
    },
  );
}

class SetupRouteArgs {
  const SetupRouteArgs({this.key, this.fromConnection = false});

  final _i16.Key? key;

  final bool fromConnection;

  @override
  String toString() {
    return 'SetupRouteArgs{key: $key, fromConnection: $fromConnection}';
  }

  @override
  bool operator ==(Object other) {
    if (identical(this, other)) return true;
    if (other is! SetupRouteArgs) return false;
    return key == other.key && fromConnection == other.fromConnection;
  }

  @override
  int get hashCode => key.hashCode ^ fromConnection.hashCode;
}

/// generated route for
/// [_i12.Skeleton]
class SkeletonRoute extends _i15.PageRouteInfo<void> {
  const SkeletonRoute({List<_i15.PageRouteInfo>? children})
    : super(SkeletonRoute.name, initialChildren: children);

  static const String name = 'SkeletonRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i12.Skeleton();
    },
  );
}

/// generated route for
/// [_i6.SubmenuPage]
class SubmenuRoute extends _i15.PageRouteInfo<SubmenuRouteArgs> {
  SubmenuRoute({
    _i16.Key? key,
    required String section,
    List<_i15.PageRouteInfo>? children,
  }) : super(
         SubmenuRoute.name,
         args: SubmenuRouteArgs(key: key, section: section),
         rawPathParams: {'section': section},
         initialChildren: children,
       );

  static const String name = 'SubmenuRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      final pathParams = data.inheritedPathParams;
      final args = data.argsAs<SubmenuRouteArgs>(
        orElse: () =>
            SubmenuRouteArgs(section: pathParams.getString('section')),
      );
      return _i6.SubmenuPage(key: args.key, section: args.section);
    },
  );
}

class SubmenuRouteArgs {
  const SubmenuRouteArgs({this.key, required this.section});

  final _i16.Key? key;

  final String section;

  @override
  String toString() {
    return 'SubmenuRouteArgs{key: $key, section: $section}';
  }

  @override
  bool operator ==(Object other) {
    if (identical(this, other)) return true;
    if (other is! SubmenuRouteArgs) return false;
    return key == other.key && section == other.section;
  }

  @override
  int get hashCode => key.hashCode ^ section.hashCode;
}

/// generated route for
/// [_i13.ToolView]
class ToolRoute extends _i15.PageRouteInfo<void> {
  const ToolRoute({List<_i15.PageRouteInfo>? children})
    : super(ToolRoute.name, initialChildren: children);

  static const String name = 'ToolRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i13.ToolView();
    },
  );
}

/// generated route for
/// [_i14.UpdaterView]
class UpdaterRoute extends _i15.PageRouteInfo<void> {
  const UpdaterRoute({List<_i15.PageRouteInfo>? children})
    : super(UpdaterRoute.name, initialChildren: children);

  static const String name = 'UpdaterRoute';

  static _i15.PageInfo page = _i15.PageInfo(
    name,
    builder: (data) {
      return const _i14.UpdaterView();
    },
  );
}

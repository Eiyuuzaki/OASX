import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'package:oasx/state/connection_state.dart';
import 'package:oasx/ui/common/navigator/menu_destination.dart';
import 'package:oasx/ui/skeleton/router/app_router.gr.dart';

@RoutePage(name: 'ConnectionSettingsRoute')
class ConnectionSettingsPage extends ConsumerWidget {
  const ConnectionSettingsPage({super.key});

  static const path = 'settings/connectionview';
  static const routeMeta = {
    MainDestination.metaKey: MainDestination(
      primaryMenuId: 'settings',
      id: 'connection',
      label: '连接',
    ),
  };

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final address = ref.watch(connectionAddressProvider);
    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        ListTile(
          leading: const Icon(Icons.dns_outlined),
          title: const Text('设置 OAS 地址'),
          subtitle: Text(address.isEmpty ? '未设置' : address),
          onTap: () =>
              context.router.root.push(SetupRoute(fromConnection: true)),
          trailing: const Icon(Icons.chevron_right),
        ),
      ],
    );
  }
}

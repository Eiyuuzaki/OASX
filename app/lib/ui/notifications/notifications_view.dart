import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/notices/notice.dart';
import 'package:oasx/state/notifications/notifications_state.dart';
import 'package:oasx/ui/common/navigator/menu_destination.dart';

@RoutePage(name: 'NotificationsRoute')
class NotificationsView extends ConsumerWidget {
  const NotificationsView({super.key});

  static const path = 'notificationsview';
  static const routeMeta = {
    MainDestination.metaKey: MainDestination(
      primaryMenuId: 'home',
      id: 'notifications',
      label: '通知',
      title: '通知',
    ),
  };

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final entries =
        ref.watch(notificationsProvider).asData?.value.entries ?? [];
    final notices = entries.reversed.toList(growable: false);
    if (notices.isEmpty) {
      return const Center(child: Text('暂无通知'));
    }
    return ListView.builder(
      itemCount: notices.length,
      itemBuilder: (context, index) {
        final entry = notices[index];
        return ListTile(
          leading: Icon(
            entry.unread
                ? Icons.notifications_active
                : Icons.notifications_none,
          ),
          title: Text(entry.notice.title),
          subtitle: Text(entry.notice.body),
          trailing: entry.unread ? const Text('未读') : null,
          onTap: () => _open(context, ref, entry.notice),
        );
      },
    );
  }

  Future<void> _open(BuildContext context, WidgetRef ref, Notice notice) async {
    ref.read(notificationsProvider.notifier).acknowledge(notice.identity);
    final route = notice.route;
    if (route == null) return;
    await context.router.navigatePath(
      '/instances/${Uri.encodeComponent(route.hostId)}/overview',
    );
  }
}

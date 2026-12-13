import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/notices/modal_gate.dart';
import 'package:oasx/notices/notice.dart';
import 'package:oasx/state/notifications/notifications_state.dart';
import 'package:oasx/ui/common/feedback.dart';
import 'package:oasx/ui/common/navigator/menu_destination.dart';

@RoutePage(name: 'NotificationTestRoute')
class NotificationTestView extends ConsumerStatefulWidget {
  const NotificationTestView({super.key});

  static const path = 'notificationtestview';
  static const routeMeta = {
    MainDestination.metaKey: MainDestination(
      primaryMenuId: 'home',
      id: 'notification_test',
      label: '通知测试',
      title: '通知测试',
    ),
  };

  @override
  ConsumerState<NotificationTestView> createState() =>
      _NotificationTestViewState();
}

class _NotificationTestViewState extends ConsumerState<NotificationTestView> {
  bool _viewingTarget = false;
  bool _backgroundDelivery = false;
  int _nextId = 0;
  final _owner = 'notification-test-${DateTime.now().microsecondsSinceEpoch}';
  bool _disposed = false;
  ModalGate? _gate;

  Future<void> _send(NoticeKind kind) async {
    final id = 'manual-${kind.name}-${_nextId++}';
    final notice = Notice(
      id: id,
      kind: kind,
      title: switch (kind) {
        NoticeKind.complete => '任务已完成',
        NoticeKind.failure => '任务失败',
        NoticeKind.approval => '等待确认',
        NoticeKind.question => 'OAS 有问题要问',
        NoticeKind.announcement => '系统公告',
        NoticeKind.host => '宿主事件',
      },
      body: '这是通知测试视图触发的临时提醒。',
      createdAt: DateTime.now(),
      hostId: 'oas1',
      sessionId: 'notification-test',
      route: const NoticeRoute(hostId: 'oas1', sessionId: 'notification-test'),
      accountId: 'notification-test-$_owner',
    );
    final delivery = await ref
        .read(notificationsProvider.notifier)
        .receive(notice);
    if (mounted && delivery.degradedReason != null) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(content: Text('系统通知不可用：${delivery.degradedReason}')),
      );
    }
  }

  void _syncVisibility() {
    ref
        .read(notificationsProvider.notifier)
        .setVisibility(
          foreground: !_backgroundDelivery,
          hostId: _backgroundDelivery || !_viewingTarget ? null : 'oas1',
          sessionId: _backgroundDelivery || !_viewingTarget
              ? null
              : 'notification-test',
        );
  }

  Future<void> _showModal() async {
    ref.read(notificationsProvider.notifier).setVisibility(foreground: true);
    final ModalGate gate = ref.read(modalGateProvider);
    _gate = gate;
    ModalPermit? permit;
    try {
      permit = await gate.acquire(_owner);
      if (!mounted || _disposed) return;
      await showDialog<void>(
        context: context,
        builder: (context) => AlertDialog(
          title: const Text('模态许可测试'),
          content: const Text('当前许可由通知测试页持有。'),
          actions: [
            TextButton(
              onPressed: () => Navigator.of(context).pop(),
              child: const Text('关闭'),
            ),
          ],
        ),
      );
    } on ModalCancelled {
      // 页面关闭时，等待请求由 dispose 取消。
    } finally {
      if (permit != null) gate.release(permit);
      if (mounted) _syncVisibility();
    }
  }

  @override
  void dispose() {
    _disposed = true;
    _gate?.cancel(_owner);
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final notices = ref.watch(notificationsProvider).asData?.value;
    return Material(
      type: MaterialType.transparency,
      child: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          SwitchListTile(
            title: const Text('模拟正在查看目标会话'),
            subtitle: const Text('打开时事件应被抑制，切到别的页面时显示应用内横幅。'),
            value: _viewingTarget,
            onChanged: (value) {
              setState(() => _viewingTarget = value);
              _syncVisibility();
            },
          ),
          SwitchListTile(
            title: const Text('模拟后台接收提醒'),
            subtitle: const Text('事件会请求系统通知，便于验证点击和撤回。'),
            value: _backgroundDelivery,
            onChanged: (value) {
              setState(() => _backgroundDelivery = value);
              _syncVisibility();
            },
          ),
          for (final kind in NoticeKind.values)
            ListTile(
              title: Text('触发${_label(kind)}'),
              trailing: const Icon(Icons.notifications_active_outlined),
              onTap: () => _send(kind),
            ),
          ListTile(
            title: const Text('触发操作轻提示'),
            onTap: () => showFeedback(context, '操作已保存'),
          ),
          ListTile(title: const Text('申请模态许可'), onTap: _showModal),
          ListTile(
            title: Text('当前未读：${notices?.unreadCount ?? 0}'),
            trailing: TextButton(
              onPressed: () {
                for (final entry in notices?.entries ?? const <NoticeEntry>[]) {
                  if (entry.unread) {
                    ref
                        .read(notificationsProvider.notifier)
                        .acknowledge(entry.notice.identity);
                  }
                }
              },
              child: const Text('全部已读'),
            ),
          ),
        ],
      ),
    );
  }

  String _label(NoticeKind kind) => switch (kind) {
    NoticeKind.complete => '任务完成',
    NoticeKind.failure => '任务失败',
    NoticeKind.approval => '待审批',
    NoticeKind.question => '提问',
    NoticeKind.announcement => '公告',
    NoticeKind.host => '宿主事件',
  };
}

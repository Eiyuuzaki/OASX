import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'package:oasx/state/instance_state.dart';

typedef PrimaryMenuItem = ({
  String id,
  String label,
  IconData icon,
  bool pinned,
});
typedef SecondaryMenuItem = ({String id, String label, String path});
typedef MenuBranch = ({String label, List<SecondaryMenuItem> items});

final primaryMenuProvider = Provider<List<PrimaryMenuItem>>(
  (ref) => [
    (id: 'home', label: '主页', icon: Icons.home_rounded, pinned: false),
    for (final id in instanceTasks.keys)
      (id: id, label: id, icon: Icons.play_circle, pinned: false),
    (id: 'settings', label: '设置', icon: Icons.settings, pinned: true),
  ],
);

final secondaryMenuProvider = Provider.autoDispose
    .family<List<MenuBranch>, String>((ref, primaryMenuId) {
      switch (primaryMenuId) {
        case 'home':
          return const [
            (
              label: '',
              items: [
                (id: 'home', label: '主页', path: '/homeview'),
                (id: 'updater', label: '更新器', path: '/updaterview'),
                (id: 'tools', label: '工具', path: '/toolview'),
                (
                  id: 'notification_test',
                  label: '通知测试',
                  path: '/notificationtestview',
                ),
                (id: 'notifications', label: '通知', path: '/notificationsview'),
              ],
            ),
          ];
        case 'settings':
          return const [
            (
              label: '',
              items: [
                (id: 'general', label: '常规', path: '/settingsview'),
                (
                  id: 'appearance',
                  label: '外观',
                  path: '/settings/appearanceview',
                ),
                (
                  id: 'connection',
                  label: '连接',
                  path: '/settings/connectionview',
                ),
              ],
            ),
          ];
      }
      final tasks = instanceTasks[primaryMenuId];
      if (tasks == null) return const [];
      final base = '/instances/${Uri.encodeComponent(primaryMenuId)}';
      return [
        (
          label: '',
          items: [(id: 'overview', label: '总览', path: '$base/overview')],
        ),
        (
          label: '任务',
          items: [
            for (final task in tasks.entries)
              (
                id: task.key,
                label: task.value,
                path: '$base/argsview/${Uri.encodeComponent(task.key)}',
              ),
          ],
        ),
      ];
    });

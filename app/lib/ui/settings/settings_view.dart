import 'package:auto_route/auto_route.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/logs/app_log.dart';
import 'package:oasx/notices/notice_preferences.dart';
import 'package:oasx/state/notifications/notifications_state.dart';
import 'package:oasx/state/tray/tray_state.dart';
import 'package:oasx/ui/common/navigator/menu_destination.dart';

@RoutePage(name: 'SettingsRoute')
class SettingsView extends ConsumerStatefulWidget {
  const SettingsView({super.key});

  static const path = 'settingsview';
  static const routeMeta = {
    MainDestination.metaKey: MainDestination(
      primaryMenuId: 'settings',
      id: 'general',
      label: '常规',
      title: '设置',
    ),
  };

  @override
  ConsumerState<SettingsView> createState() => _SettingsViewState();
}

class _SettingsViewState extends ConsumerState<SettingsView> {
  bool _exporting = false;

  Future<void> _export(AppLog log) async {
    setState(() => _exporting = true);
    try {
      final result = await log.export();
      if (!mounted) return;
      switch (result) {
        case LogExport.saved:
          _showMessage('应用日志已保存');
        case LogExport.savedFromMemory:
          _showMessage('已保存当前会话的内存日志');
        case LogExport.downloadRequested:
          _showMessage('已请求下载应用日志');
        case LogExport.cancelled:
          break;
      }
    } on Exception {
      if (mounted) _showMessage('导出应用日志失败，请重试');
    } finally {
      if (mounted) setState(() => _exporting = false);
    }
  }

  void _showMessage(String text) {
    ScaffoldMessenger.of(context)
      ..hideCurrentSnackBar()
      ..showSnackBar(SnackBar(content: Text(text)));
  }

  @override
  Widget build(BuildContext context) {
    final log = ref.watch(appLogProvider);
    final noticeState = ref.watch(notificationsProvider).asData?.value;
    final trayState = ref.watch(traySettingsProvider).asData?.value;
    final isDesktop =
        !kIsWeb &&
        switch (defaultTargetPlatform) {
          TargetPlatform.windows ||
          TargetPlatform.macOS ||
          TargetPlatform.linux => true,
          _ => false,
        };
    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        ValueListenableBuilder<bool>(
          valueListenable: log.fileFailed,
          builder: (context, failed, child) => ListTile(
            leading: const Icon(Icons.file_download_outlined),
            title: const Text('导出应用日志'),
            subtitle: failed ? const Text('应用日志写入文件失败') : null,
            onTap: _exporting ? null : () => _export(log),
          ),
        ),
        const Divider(),
        Text('通知', style: Theme.of(context).textTheme.titleMedium),
        SwitchListTile(
          title: const Text('允许通知'),
          value: noticeState?.preferences.enabled ?? true,
          onChanged: noticeState == null
              ? null
              : (value) => _setNoticePreferences(
                  context,
                  ref,
                  (prefs) => prefs.copyWith(enabled: value),
                ),
        ),
        for (final item
            in <
              ({
                String title,
                bool Function(NoticePreferences) read,
                NoticePreferences Function(NoticePreferences, bool) update,
              })
            >[
              (
                title: '一轮完成',
                read: (prefs) => prefs.complete,
                update: (prefs, value) => prefs.copyWith(complete: value),
              ),
              (
                title: '出错或被停下',
                read: (prefs) => prefs.failure,
                update: (prefs, value) => prefs.copyWith(failure: value),
              ),
              (
                title: '等你确认',
                read: (prefs) => prefs.approval,
                update: (prefs, value) => prefs.copyWith(approval: value),
              ),
              (
                title: '向你提问',
                read: (prefs) => prefs.question,
                update: (prefs, value) => prefs.copyWith(question: value),
              ),
            ])
          SwitchListTile(
            title: Text(item.title),
            value: item.read(
              noticeState?.preferences ?? const NoticePreferences(),
            ),
            onChanged: noticeState == null
                ? null
                : (value) => _setNoticePreferences(
                    context,
                    ref,
                    (prefs) => item.update(prefs, value),
                  ),
          ),
        ListTile(
          title: const Text('系统通知权限'),
          subtitle: const Text('选择后由系统询问；拒绝后可在系统设置中重新开启。'),
          trailing: const Icon(Icons.open_in_new),
          onTap: noticeState == null
              ? null
              : () async {
                  final granted = await ref
                      .read(notificationsProvider.notifier)
                      .requestSystemPermission();
                  if (context.mounted) {
                    _showMessage(granted ? '系统通知已启用' : '系统未授权通知，请在系统设置中允许');
                  }
                },
        ),
        if (isDesktop) ...[
          const Divider(),
          Text('桌面托盘', style: Theme.of(context).textTheme.titleMedium),
          SwitchListTile(
            title: const Text('未读提醒时托盘图标闪烁'),
            value: trayState?.unreadIndicator ?? true,
            onChanged: trayState == null
                ? null
                : (value) => _saveTraySetting(
                    () => ref
                        .read(traySettingsProvider.notifier)
                        .setUnreadIndicator(value),
                  ),
          ),
          SwitchListTile(
            title: const Text('点击窗口关闭按钮时隐藏到托盘'),
            subtitle: Text(
              trayState?.available == true
                  ? '关闭窗口后 OASX 继续运行，可从托盘恢复。'
                  : '默认退出应用；托盘可用时才可隐藏窗口。',
            ),
            value: trayState?.closeToTray ?? false,
            onChanged: trayState == null
                ? null
                : (value) => _saveTraySetting(
                    () => ref
                        .read(traySettingsProvider.notifier)
                        .setCloseToTray(value),
                  ),
          ),
          if (trayState?.available == false)
            const ListTile(
              leading: Icon(Icons.info_outline),
              title: Text('当前桌面环境未提供托盘，隐藏到托盘不会生效。'),
            ),
        ],
      ],
    );
  }

  Future<void> _saveTraySetting(Future<void> Function() save) async {
    try {
      await save();
    } on Exception {
      if (mounted) _showMessage('保存托盘设置失败，请重试');
    }
  }

  Future<void> _setNoticePreferences(
    BuildContext context,
    WidgetRef ref,
    NoticePreferences Function(NoticePreferences) change,
  ) async {
    try {
      await ref.read(notificationsProvider.notifier).updatePreferences(change);
    } on Exception {
      if (context.mounted) _showMessage('保存通知设置失败，请重试');
    }
  }
}

import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/logs/app_log.dart';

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
      ],
    );
  }
}

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:oasx/state/instance_state.dart';
import 'package:oasx/ui/common/surfaces/theme_surface.dart';
import 'package:oasx/ui/themes/semantic_colors.dart';

typedef _LogEntry = ({String level, String time, String message});

class OverviewLogPanel extends StatefulWidget {
  const OverviewLogPanel({
    super.key,
    required this.instanceId,
    required this.overview,
    required this.actions,
  });

  final String instanceId;
  final OverviewState overview;
  final InstanceOverview actions;

  @override
  State<OverviewLogPanel> createState() => _OverviewLogPanelState();
}

class _OverviewLogPanelState extends State<OverviewLogPanel> {
  final _scrollController = ScrollController();
  int _entryCount = 0;

  @override
  void initState() {
    super.initState();
    _entryCount = _entries.length;
  }

  @override
  void didUpdateWidget(OverviewLogPanel oldWidget) {
    super.didUpdateWidget(oldWidget);
    final count = _entries.length;
    final changed = count != _entryCount;
    _entryCount = count;
    if (widget.overview.followLogs &&
        (changed ||
            oldWidget.overview.running != widget.overview.running ||
            oldWidget.instanceId != widget.instanceId)) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _scrollToEnd();
      });
    }
  }

  @override
  void dispose() {
    _scrollController.dispose();
    super.dispose();
  }

  List<_LogEntry> get _entries {
    if (widget.overview.logsCleared) return const [];
    return [
      (level: 'INFO', time: '10:47:51.833', message: '正在检查可用设备'),
      (level: 'INFO', time: '10:47:51.835', message: 'emulator-5554'),
      (level: 'INFO', time: '10:47:51.836', message: '已读取实例配置'),
      (
        level: 'INFO',
        time: '10:47:51.840',
        message: '127.0.0.1:16384 (offline)',
      ),
      (
        level: 'ERROR',
        time: '10:47:51.840',
        message: 'AdbError: device offline',
      ),
      (level: 'INFO', time: '10:47:54.842', message: '设备已断开，等待重新连接'),
      (level: 'INFO', time: '10:47:56.120', message: '已加载任务计划'),
      (level: 'INFO', time: '10:47:58.432', message: '正在重新检测设备'),
      (level: 'INFO', time: '10:47:59.041', message: '已找到 emulator-5554'),
      for (final (index, task)
          in (instanceTasks[widget.instanceId]?.values ?? const <String>[])
              .indexed)
        (
          level: 'INFO',
          time: '10:48:${(index + 1).toString().padLeft(2, '0')}.120',
          message: '调度器已登记 · $task',
        ),
      (level: 'INFO', time: '10:48:18.002', message: '正在更新任务队列'),
      (level: 'INFO', time: '10:48:18.087', message: '实时日志订阅已建立'),
      (level: 'INFO', time: '10:48:18.188', message: '任务状态已同步'),
      (level: 'INFO', time: '10:48:18.310', message: '调度器已就绪'),
      (level: 'INFO', time: '10:48:18.380', message: '正在检查下一项任务'),
      (level: 'INFO', time: '10:48:18.422', message: '状态面板已刷新'),
      (
        level: 'INFO',
        time: '10:48:18.462',
        message: '当前实例 · ${widget.instanceId}',
      ),
      (
        level: 'INFO',
        time: '10:48:18.594',
        message: widget.overview.running ? '调度器运行中' : '调度器已停止',
      ),
    ];
  }

  void _toggleFollow() {
    if (!widget.overview.followLogs) _scrollToEnd();
    widget.actions.toggleFollowLogs();
  }

  void _scrollToEnd() {
    if (!mounted) return;
    if (_scrollController.hasClients) {
      _scrollController.jumpTo(_scrollController.position.maxScrollExtent);
    }
  }

  @override
  Widget build(BuildContext context) {
    final entries = _entries;
    final style = Theme.of(context).textTheme.bodyMedium
        ?.copyWith(fontFeatures: const [FontFeature.tabularFigures()]);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        ThemeSurface(
          margin: const EdgeInsets.only(bottom: 10),
          child: SizedBox(
            height: 48,
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 8),
              child: Row(
                children: [
                  Expanded(
                    child: Text(
                      '日志',
                      style: Theme.of(context).textTheme.titleMedium,
                    ),
                  ),
                  IconButton(
                    tooltip: '自动滚动',
                    iconSize: 20,
                    isSelected: widget.overview.followLogs,
                    icon: const Icon(Icons.flash_off),
                    selectedIcon: const Icon(Icons.flash_on),
                    onPressed: _toggleFollow,
                  ),
                  IconButton(
                    tooltip: '复制日志',
                    iconSize: 18,
                    icon: const Icon(Icons.content_copy_rounded),
                    onPressed: entries.isEmpty
                        ? null
                        : () => Clipboard.setData(
                            ClipboardData(
                              text: entries
                                  .map(
                                    (line) =>
                                        '${line.level} | ${line.time} | ${line.message}',
                                  )
                                  .join('\n'),
                            ),
                          ),
                  ),
                  IconButton(
                    tooltip: '清空日志',
                    iconSize: 20,
                    icon: const Icon(Icons.delete_outlined),
                    onPressed: entries.isEmpty
                        ? null
                        : widget.actions.clearLogs,
                  ),
                ],
              ),
            ),
          ),
        ),
        Expanded(
          child: ThemeSurface(
            margin: EdgeInsets.zero,
            child: entries.isEmpty
                ? const Center(child: Text('暂无日志'))
                : SelectionArea(
                    child: ListView.builder(
                      key: const ValueKey('overview-logs'),
                      controller: _scrollController,
                      padding: const EdgeInsets.all(10),
                      itemExtent: 22,
                      itemCount: entries.length,
                      itemBuilder: (context, index) {
                        final line = entries[index];
                        return Text.rich(
                          TextSpan(
                            children: [
                              WidgetSpan(
                                alignment: PlaceholderAlignment.baseline,
                                baseline: TextBaseline.alphabetic,
                                child: SizedBox(
                                  width: 66,
                                  child: Text(
                                    line.level,
                                    style: style?.copyWith(
                                      color: line.level == 'INFO'
                                          ? OasxColors.of(context).info
                                          : OasxColors.of(context).danger,
                                    ),
                                  ),
                                ),
                              ),
                              const TextSpan(text: '| '),
                              TextSpan(
                                text: line.time,
                                style: TextStyle(
                                  color: Theme.of(context).colorScheme.primary,
                                ),
                              ),
                              TextSpan(text: ' | ${line.message}'),
                            ],
                          ),
                          style: style,
                          overflow: TextOverflow.ellipsis,
                          maxLines: 1,
                        );
                      },
                    ),
                  ),
          ),
        ),
      ],
    );
  }
}

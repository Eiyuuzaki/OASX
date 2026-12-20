import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:oasx/state/instance_state.dart';
import 'package:oasx/ui/common/surfaces/theme_surface.dart';

class OverviewTaskPanel extends StatelessWidget {
  const OverviewTaskPanel({
    super.key,
    required this.instanceId,
    required this.tasks,
    required this.overview,
    required this.actions,
  });

  final String instanceId;
  final Map<String, String> tasks;
  final OverviewState overview;
  final InstanceOverview actions;

  static const _queued = {
    'patrol': '10:46:29',
    'bounty': '08:00:00',
    'cat': '08:00:00',
    'dispatch': '08:00:00',
  };
  static const _waiting = {
    'realm': '11:25:22',
    'realmGift': '16:34:26',
    'encounter': '17:30:00',
    'hunt': '19:00:00',
    'breakthrough': '21:00:00',
    'guild': '21:00:00',
    'explore': '21:24:39',
  };

  Widget _task(BuildContext context, String id, String time) {
    final text = Theme.of(context).textTheme;
    final label = tasks[id];
    if (label == null) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(bottom: 10),
      child: Row(
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(label, style: text.labelLarge),
                Text('2026-12-06 $time', style: text.labelMedium),
              ],
            ),
          ),
          SizedBox(
            height: 30,
            child: OutlinedButton(
              style: OutlinedButton.styleFrom(
                fixedSize: const Size(56, 30),
                visualDensity: VisualDensity.standard,
                padding: const EdgeInsets.symmetric(horizontal: 8),
                tapTargetSize: MaterialTapTargetSize.shrinkWrap,
                shape: RoundedRectangleBorder(
                  borderRadius: BorderRadius.circular(10),
                ),
              ),
              onPressed: () => context.router.replacePath(
                'instances/${Uri.encodeComponent(instanceId)}/argsview/${Uri.encodeComponent(id)}',
              ),
              child: Text('设置', style: text.bodySmall),
            ),
          ),
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final running = overview.running;
    final String? current = tasks.containsKey('restart')
        ? 'restart'
        : tasks.containsKey('daily')
        ? 'daily'
        : null;
    return ListView(
      key: const ValueKey('overview-tasks'),
      padding: EdgeInsets.zero,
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
                      '调度器',
                      style: Theme.of(context).textTheme.titleMedium,
                    ),
                  ),
                  Tooltip(
                    message: running
                        ? '运行中 · $instanceId'
                        : '已停止 · $instanceId',
                    child: Icon(
                      running ? Icons.circle : Icons.donut_large,
                      color: running
                          ? const Color(0xffffb55a)
                          : Theme.of(context).colorScheme.outline,
                      size: 26,
                    ),
                  ),
                  IconButton(
                    tooltip: running ? '停止' : '启动',
                    onPressed: actions.toggleRunning,
                    icon: const Icon(Icons.power_settings_new_rounded),
                  ),
                ],
              ),
            ),
          ),
        ),
        if (!overview.pendingOnly) ...[
          _TaskGroup(
            title: '运行中',
            children: [
              if (running && current != null)
                _task(context, current, '10:46:31')
              else if (running)
                const Padding(
                  padding: EdgeInsets.only(bottom: 10),
                  child: Text('暂无任务'),
                )
              else
                Padding(
                  padding: const EdgeInsets.only(bottom: 10),
                  child: Text('已停止 · $instanceId'),
                ),
            ],
          ),
          _TaskGroup(
            title: '队列中',
            children: [
              for (final entry in _queued.entries)
                if (tasks.containsKey(entry.key))
                  _task(context, entry.key, entry.value),
            ],
          ),
        ],
        _TaskGroup(
          title: '等待中',
          action: IconButton(
            tooltip: '只看等待中的任务',
            isSelected: overview.pendingOnly,
            onPressed: () => actions.filterPending(!overview.pendingOnly),
            icon: const Icon(Icons.filter_list, size: 18),
          ),
          children: [
            for (final entry in _waiting.entries)
              if (tasks.containsKey(entry.key))
                _task(context, entry.key, entry.value),
            if (!tasks.keys.any(_waiting.containsKey))
              if (tasks.containsKey('daily'))
                _task(context, 'daily', '11:25:22')
              else
                const Padding(
                  padding: EdgeInsets.only(bottom: 10),
                  child: Text('暂无等待中的任务'),
                ),
          ],
        ),
      ],
    );
  }
}

class _TaskGroup extends StatelessWidget {
  const _TaskGroup({required this.title, required this.children, this.action});

  final String title;
  final List<Widget> children;
  final Widget? action;

  @override
  Widget build(BuildContext context) => ThemeSurface(
    margin: const EdgeInsets.only(bottom: 10),
    child: Padding(
      padding: const EdgeInsets.fromLTRB(8, 8, 8, 0),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SizedBox(
            height: 26,
            child: Row(
              children: [
                Expanded(
                  child: Text(
                    title,
                    style: Theme.of(context).textTheme.titleMedium,
                  ),
                ),
                if (action != null) SizedBox(width: 30, child: action),
              ],
            ),
          ),
          const Divider(height: 12),
          ...children,
        ],
      ),
    ),
  );
}

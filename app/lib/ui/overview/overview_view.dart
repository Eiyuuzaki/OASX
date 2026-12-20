import 'dart:math' as math;

import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/state/instance_state.dart';
import 'package:oasx/ui/common/layout/window_layout.dart';
import 'package:oasx/ui/common/navigator/menu_destination.dart';
import 'package:oasx/ui/common/surfaces/theme_surface.dart';
import 'package:oasx/ui/overview/overview_log_panel.dart';
import 'package:oasx/ui/overview/overview_task_panel.dart';

@RoutePage(name: 'OverviewRoute')
class OverviewView extends ConsumerWidget {
  const OverviewView({super.key});

  static const path = 'instances/:instanceId/overview';
  static const routeMeta = {
    MainDestination.metaKey: MainDestination(id: 'overview', label: '总览'),
  };

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final instanceId = context.routeData.params.getString('instanceId');
    final tasks = instanceTasks[instanceId];
    if (tasks == null) return const Center(child: Text('找不到此实例'));

    final provider = instanceOverviewProvider(instanceId);
    final overview = ref.watch(provider);
    final actions = ref.read(provider.notifier);
    final taskPanel = OverviewTaskPanel(
      instanceId: instanceId,
      tasks: tasks,
      overview: overview,
      actions: actions,
    );
    final logs = OverviewLogPanel(
      instanceId: instanceId,
      overview: overview,
      actions: actions,
    );
    if (WindowLayout.forSize(MediaQuery.sizeOf(context)) ==
        WindowLayout.narrow) {
      return _PanelPager(
        initialPanel: overview.panel,
        onChanged: actions.selectPanel,
        panels: [
          taskPanel,
          const ThemeSurface(
            margin: EdgeInsets.zero,
            child: Column(
              children: [
                Padding(padding: EdgeInsets.all(8), child: Text('实时画面')),
                Expanded(
                  child: Center(
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        Icon(Icons.videocam_off_outlined, size: 32),
                        SizedBox(height: 8),
                        Text('无画面信号'),
                      ],
                    ),
                  ),
                ),
              ],
            ),
          ),
          logs,
        ],
      );
    }

    return LayoutBuilder(
      builder: (context, constraints) {
        return Padding(
          padding: const EdgeInsets.fromLTRB(10, 0, 10, 10),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              SizedBox(
                width: math.min(
                  280,
                  math.max(0, (constraints.maxWidth - 30) * .46),
                ),
                child: taskPanel,
              ),
              const SizedBox(width: 10),
              Expanded(child: logs),
            ],
          ),
        );
      },
    );
  }
}

class _PanelPager extends StatefulWidget {
  const _PanelPager({
    required this.initialPanel,
    required this.onChanged,
    required this.panels,
  });

  final int initialPanel;
  final ValueChanged<int> onChanged;
  final List<Widget> panels;

  @override
  State<_PanelPager> createState() => _PanelPagerState();
}

class _PanelPagerState extends State<_PanelPager> {
  late final PageController _controller = PageController(
    initialPage: widget.initialPanel,
  );

  @override
  void didUpdateWidget(_PanelPager oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (widget.initialPanel == oldWidget.initialPanel ||
        !_controller.hasClients) {
      return;
    }
    final page = _controller.page?.round();
    if (page != null && page != widget.initialPanel) {
      _controller.jumpToPage(
        widget.initialPanel.clamp(0, widget.panels.length - 1).toInt(),
      );
    }
  }

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    return Column(
      children: [
        Row(
          mainAxisAlignment: MainAxisAlignment.center,
          children: [
            for (var i = 0; i < widget.panels.length; i++)
              Semantics(
                selected: i == widget.initialPanel,
                child: IconButton(
                  tooltip: '面板 ${i + 1} / ${widget.panels.length}',
                  onPressed: () => _controller.jumpToPage(i),
                  icon: Icon(
                    Icons.circle,
                    size: 8,
                    color: i == widget.initialPanel
                        ? colors.primary
                        : colors.outlineVariant,
                  ),
                ),
              ),
          ],
        ),
        Expanded(
          child: PageView.builder(
            key: const ValueKey('overview-panels'),
            controller: _controller,
            onPageChanged: widget.onChanged,
            itemCount: widget.panels.length,
            itemBuilder: (context, index) => Padding(
              padding: const EdgeInsets.fromLTRB(8, 0, 8, 10),
              child: widget.panels[index],
            ),
          ),
        ),
      ],
    );
  }
}

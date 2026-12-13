import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/notices/notice.dart';
import 'package:oasx/state/notifications/notifications_state.dart';

class NoticeHost extends ConsumerStatefulWidget {
  const NoticeHost({required this.child, required this.onRoute, super.key});

  final Widget child;
  final Future<void> Function(NoticeRoute route) onRoute;

  @override
  ConsumerState<NoticeHost> createState() => _NoticeHostState();
}

class _NoticeHostState extends ConsumerState<NoticeHost> {
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) {
        ref.read(notificationsProvider.notifier).markInitialStateReady();
      }
    });
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(notificationsProvider, (previous, next) {
      final route = next.asData?.value.pendingRoute;
      if (route == null) return;
      unawaited(widget.onRoute(route));
      ref.read(notificationsProvider.notifier).clearPendingRoute();
    });
    final banners =
        ref.watch(notificationsProvider).asData?.value.banners ?? [];
    return Stack(
      fit: StackFit.expand,
      children: [
        widget.child,
        Positioned(
          top: MediaQuery.paddingOf(context).top + 12,
          left: 12,
          right: 12,
          child: SafeArea(
            bottom: false,
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                for (final entry in banners.take(3))
                  _NoticeBanner(
                    key: ValueKey(entry.notice.identity),
                    title: entry.notice.title,
                    body: entry.notice.body,
                    tone: entry.notice.tone,
                    duration: entry.notice.requiresAttention
                        ? const Duration(seconds: 15)
                        : const Duration(seconds: 6),
                    onTap: () => _activate(entry.notice),
                    onDismiss: () => ref
                        .read(notificationsProvider.notifier)
                        .dismiss(entry.notice.identity),
                    onExpire: () => ref
                        .read(notificationsProvider.notifier)
                        .expire(entry.notice.identity),
                  ),
              ],
            ),
          ),
        ),
      ],
    );
  }

  Future<void> _activate(Notice notice) async {
    final controller = ref.read(notificationsProvider.notifier);
    controller.acknowledge(notice.identity);
    final route = notice.route;
    if (route == null) return;
    await widget.onRoute(route);
  }
}

class _NoticeBanner extends StatefulWidget {
  const _NoticeBanner({
    required this.title,
    required this.body,
    required this.tone,
    required this.duration,
    required this.onTap,
    required this.onDismiss,
    required this.onExpire,
    super.key,
  });

  final String title;
  final String body;
  final NoticeTone tone;
  final Duration duration;
  final VoidCallback onTap;
  final VoidCallback onDismiss;
  final VoidCallback onExpire;

  @override
  State<_NoticeBanner> createState() => _NoticeBannerState();
}

class _NoticeBannerState extends State<_NoticeBanner> {
  Timer? _timer;

  @override
  void initState() {
    super.initState();
    _startTimer();
  }

  @override
  void didUpdateWidget(covariant _NoticeBanner oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.body != widget.body) _startTimer();
  }

  void _startTimer() {
    _timer?.cancel();
    _timer = Timer(widget.duration, widget.onExpire);
  }

  @override
  void dispose() {
    _timer?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Card(
    child: ListTile(
      leading: Icon(switch (widget.tone) {
        NoticeTone.success => Icons.check_circle_outline,
        NoticeTone.warning => Icons.warning_amber_rounded,
        NoticeTone.danger => Icons.error_outline,
        _ => Icons.info_outline,
      }),
      title: Text(widget.title),
      subtitle: Text(widget.body),
      onTap: widget.onTap,
      trailing: SizedBox(
        width: 48,
        child: IconButton(
          icon: const Icon(Icons.close),
          onPressed: widget.onDismiss,
        ),
      ),
    ),
  );
}

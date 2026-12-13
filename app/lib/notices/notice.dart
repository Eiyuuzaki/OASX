import 'dart:convert';

enum NoticeKind { complete, failure, approval, question, announcement, host }

enum NoticeTone { info, success, warning, danger }

final class NoticeRoute {
  const NoticeRoute({required this.hostId, this.sessionId});

  final String hostId;
  final String? sessionId;
}

final class Notice {
  const Notice({
    required this.id,
    required this.kind,
    required this.title,
    required this.body,
    required this.createdAt,
    this.hostId,
    this.sessionId,
    this.route,
    this.accountId,
  });

  final String id;
  final NoticeKind kind;
  final String title;
  final String body;
  final DateTime createdAt;
  final String? hostId;
  final String? sessionId;
  final NoticeRoute? route;
  final String? accountId;

  String get identity => jsonEncode([accountId, hostId, id]);

  NoticeTone get tone => switch (kind) {
    NoticeKind.complete => NoticeTone.success,
    NoticeKind.failure => NoticeTone.danger,
    NoticeKind.approval || NoticeKind.question => NoticeTone.warning,
    NoticeKind.announcement || NoticeKind.host => NoticeTone.info,
  };

  bool get requiresAttention =>
      kind == NoticeKind.approval || kind == NoticeKind.question;
}

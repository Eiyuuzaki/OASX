import 'package:oasx/notices/notice.dart';

final class NoticePreferences {
  const NoticePreferences({
    this.enabled = true,
    this.complete = true,
    this.failure = true,
    this.approval = true,
    this.question = true,
  });

  final bool enabled;
  final bool complete;
  final bool failure;
  final bool approval;
  final bool question;

  bool allows(NoticeKind kind) {
    if (!enabled) return false;
    return switch (kind) {
      NoticeKind.complete => complete,
      NoticeKind.failure => failure,
      NoticeKind.approval => approval,
      NoticeKind.question => question,
      NoticeKind.announcement || NoticeKind.host => true,
    };
  }

  NoticePreferences copyWith({
    bool? enabled,
    bool? complete,
    bool? failure,
    bool? approval,
    bool? question,
  }) => NoticePreferences(
    enabled: enabled ?? this.enabled,
    complete: complete ?? this.complete,
    failure: failure ?? this.failure,
    approval: approval ?? this.approval,
    question: question ?? this.question,
  );

  Map<String, Object?> toJson() => {
    'version': 1,
    'enabled': enabled,
    'complete': complete,
    'failure': failure,
    'approval': approval,
    'question': question,
  };

  factory NoticePreferences.fromJson(Map<String, Object?> json) =>
      NoticePreferences(
        enabled: json['enabled'] as bool? ?? true,
        complete: json['complete'] as bool? ?? true,
        failure: json['failure'] as bool? ?? true,
        approval: json['approval'] as bool? ?? true,
        question: json['question'] as bool? ?? true,
      );

  static const storageKey = 'oasx.notice.preferences';
}

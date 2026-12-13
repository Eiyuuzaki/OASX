import 'package:oasx/notices/notice.dart';
import 'package:oasx/notices/notice_preferences.dart';

enum NoticeTarget { none, inApp, system }

final class NoticeDecision {
  const NoticeDecision(this.notice, this.target, {this.reason});

  final Notice notice;
  final NoticeTarget target;
  final String? reason;
}

final class NoticeDelivery {
  const NoticeDelivery({required this.target, this.degradedReason});

  final NoticeTarget target;
  final String? degradedReason;
}

final class NoticeDecider {
  NoticeDecision decide({
    required Notice notice,
    required NoticePreferences preferences,
    required bool foreground,
    required String? viewedHostId,
    required String? viewedSessionId,
    required Set<String> seen,
  }) {
    if (!preferences.allows(notice.kind)) {
      return NoticeDecision(notice, NoticeTarget.none, reason: 'disabled');
    }
    if (!seen.add(notice.identity)) {
      return NoticeDecision(notice, NoticeTarget.none, reason: 'duplicate');
    }
    if (foreground &&
        notice.sessionId != null &&
        notice.hostId == viewedHostId &&
        notice.sessionId == viewedSessionId) {
      return NoticeDecision(notice, NoticeTarget.none, reason: 'viewed');
    }
    return NoticeDecision(
      notice,
      foreground ? NoticeTarget.inApp : NoticeTarget.system,
    );
  }
}

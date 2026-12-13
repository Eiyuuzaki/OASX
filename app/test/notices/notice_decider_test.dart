import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/notices/notice.dart';
import 'package:oasx/notices/notice_decider.dart';
import 'package:oasx/notices/notice_preferences.dart';

void main() {
  Notice notice({String host = 'oas1', String id = 'event'}) => Notice(
    id: id,
    kind: NoticeKind.complete,
    title: '完成',
    body: '完成',
    hostId: host,
    sessionId: 'session',
    createdAt: DateTime.utc(2026),
  );

  test('关闭开关时不分派并且不占用去重身份', () {
    final seen = <String>{};
    final decider = NoticeDecider();
    final disabled = decider.decide(
      notice: notice(),
      preferences: const NoticePreferences(enabled: false),
      foreground: false,
      viewedHostId: null,
      viewedSessionId: null,
      seen: seen,
    );
    expect(disabled.target, NoticeTarget.none);
    expect(seen, isEmpty);
    final enabled = decider.decide(
      notice: notice(),
      preferences: const NoticePreferences(),
      foreground: false,
      viewedHostId: null,
      viewedSessionId: null,
      seen: seen,
    );
    expect(enabled.target, NoticeTarget.system);
  });

  test('前台查看目标时抑制，查看其他内容时只走应用内', () {
    final decider = NoticeDecider();
    final viewed = decider.decide(
      notice: notice(),
      preferences: const NoticePreferences(),
      foreground: true,
      viewedHostId: 'oas1',
      viewedSessionId: 'session',
      seen: <String>{},
    );
    expect(viewed.target, NoticeTarget.none);
    final elsewhere = decider.decide(
      notice: notice(id: 'other'),
      preferences: const NoticePreferences(),
      foreground: true,
      viewedHostId: 'oas1',
      viewedSessionId: 'different',
      seen: <String>{},
    );
    expect(elsewhere.target, NoticeTarget.inApp);
  });

  test('不同主机的同名事件有不同身份', () {
    expect(notice(host: 'oas1').identity, isNot(notice(host: 'oas2').identity));
  });

  test('偏好序列化恢复所有开关', () {
    const preferences = NoticePreferences(
      enabled: false,
      complete: false,
      failure: true,
      approval: false,
      question: true,
    );
    expect(
      NoticePreferences.fromJson(preferences.toJson()).toJson(),
      preferences.toJson(),
    );
  });
}

import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/state/tray/tray_blink.dart';

void main() {
  test('有未读且偏好打开时闪烁，未读清零后停止', () {
    final blink = TrayBlink();
    expect(blink.shouldBlink(enabled: true, unreadCount: 2), isTrue);
    expect(blink.shouldBlink(enabled: false, unreadCount: 2), isFalse);
    expect(blink.shouldBlink(enabled: true, unreadCount: 0), isFalse);
  });

  test('点过托盘后停止，未读数量不变时保持安静', () {
    final blink = TrayBlink();
    expect(blink.shouldBlink(enabled: true, unreadCount: 3), isTrue);
    blink.silence(3);
    expect(blink.shouldBlink(enabled: true, unreadCount: 3), isFalse);
  });

  test('静音期间读到一部分仍安静，来了新提醒重新闪烁', () {
    final blink = TrayBlink();
    blink.silence(3);
    expect(blink.shouldBlink(enabled: true, unreadCount: 2), isFalse);
    expect(blink.shouldBlink(enabled: true, unreadCount: 3), isTrue);
    // 重新闪烁后读到一条，不应该因为数量回落又安静。
    expect(blink.shouldBlink(enabled: true, unreadCount: 2), isTrue);
  });

  test('未读清零后解除静音，下一条提醒照常闪烁', () {
    final blink = TrayBlink();
    blink.silence(2);
    expect(blink.shouldBlink(enabled: true, unreadCount: 0), isFalse);
    expect(blink.shouldBlink(enabled: true, unreadCount: 1), isTrue);
  });

  test('偏好重新打开后解除静音', () {
    final blink = TrayBlink();
    blink.silence(2);
    expect(blink.shouldBlink(enabled: true, unreadCount: 2), isFalse);
    blink.allow();
    expect(blink.shouldBlink(enabled: true, unreadCount: 2), isTrue);
  });
}

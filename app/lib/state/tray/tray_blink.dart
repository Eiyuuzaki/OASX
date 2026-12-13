/// 未读闪烁规则：有未读时闪烁；用户点过托盘图标后停下这一轮，直到未读数量
/// 再增长（来了新提醒）或清零、偏好重新打开。
final class TrayBlink {
  /// 静音时的未读数量，-1 表示没有静音。
  int _silencedAt = -1;

  /// 用户点了托盘图标：停掉当前这轮闪烁。
  void silence(int unreadCount) => _silencedAt = unreadCount;

  /// 偏好重新打开：不再继承之前的静音。
  void allow() => _silencedAt = -1;

  bool shouldBlink({required bool enabled, required int unreadCount}) {
    if (unreadCount <= 0) {
      _silencedAt = -1;
      return false;
    }
    if (_silencedAt == -1) return enabled;
    if (unreadCount > _silencedAt) {
      _silencedAt = -1;
      return enabled;
    }
    // 静音期间读到一部分也保持安静，但要跟着下调，避免新提醒正好回到原数量时被吞掉。
    if (unreadCount < _silencedAt) _silencedAt = unreadCount;
    return false;
  }
}

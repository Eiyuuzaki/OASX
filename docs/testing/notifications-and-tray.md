# Notifications and tray validation

Date: 2026-12-13. Worktree: `D:/Project/OASX-notifications`.

## Automated checks

| Check | Result |
|---|---|
| `dart format --output=none --set-exit-if-changed lib test` | Passed, 156 files unchanged |
| `dart run tool/check_store_boundary.dart` | Passed |
| `flutter test test/arch` | Passed (15 tests) |
| `flutter test` | 301 tests passed |
| `flutter analyze --no-fatal-infos` | Exit 0, 9 pre-existing info diagnostics |
| `oas_platform: dart analyze` | No issues |
| `oas_platform: flutter test` | 3 tests passed |
| `flutter build windows` | Passed |
| `flutter build apk --debug` | Passed |
| `flutter build web --base-href="/OASX/"` | Passed |
| Both OpenSpec strict validations | Passed (`npx @fission-ai/openspec@latest validate <change> --strict`, run from `docs/`) |
| `git diff --check` | Passed |

## Platform records

- [Windows](notifications-windows.md)
- [Android](notifications-android.md)
- [Web](notifications-web.md)
- [macOS](notifications-macos.md)
- [Linux](notifications-linux.md)
- [iOS](notifications-ios.md)

## Implementation notes

The repository has no live OAS event subscription yet. The home test view sends temporary account-scoped events through the same decision and delivery path. These records exist only in runtime memory and clear when the app exits. They update unread state so the test view can exercise tray integration. Android 17 emulator testing granted system notification permission, displayed a test notification, and verified tapping it routes to the OASX overview and clears it.

Only preferences persist through the store facade. Notification identity is scoped by account and host. A cold-start tap with no current matching event is discarded. System notification text remains generic.

Exit goes through the tray first: the App disposes the tray, then cancels the close hook and destroys the window, so the icon is removed before the process ends. Tray icon writes are serialized and the blink timer is stopped before the normal icon write, so clearing unread or quitting cannot leave a queued attention icon blinking. Preference saves are serialized and diffed against the current state, so two quick toggles do not overwrite each other.

The tray icons are generated at 64×64 ([tray_icon.dart](../../app/lib/platform/tray/tray_icon.dart)): a normal icon and a fully transparent one. Unread blinking alternates the two every 700 ms, so the tray icon appears and disappears instead of showing a red badge; the first frame stays visible and clearing unread or quitting always writes the normal icon back. `app/test/platform/tray_icon_test.dart` checks the blank frame is fully transparent and the same size as the normal icon, and the `oas_platform` tests check the blink cannot end on the blank frame when a write is still in flight.

Blinking stops and returns to the normal icon when:

- the unread count reaches zero (tapping a banner body, tapping an entry in the notification list, tapping a system notification, or 全部已读);
- the 「未读提醒时托盘图标闪烁」 preference is turned off;
- the user left- or right-clicks the tray icon: that stops the current round without marking anything read, and the next new notice starts blinking again ([tray_blink.dart](../../app/lib/state/tray/tray_blink.dart));
- the tray is disposed on exit, or the tray failed to initialize.

A banner timing out, dismissing a banner with its ×, or the business resolving a notice does not mark it read, so those keep the icon blinking until the notice is read in the app.

The platform dependencies are `flutter_local_notifications` 23.0.4 and `tray_manager` 0.5.3. The newer tray_manager release requires `process ^5`, which conflicts with the app's existing `process ^4` dependency.
# Android · notifications

- Date: 2026-12-13
- Device and environment: Android Emulator, Android 17 (API 37), x86_64, debug

## What ran

1. Built with `flutter build apk --debug`.
2. Installed the APK with `adb install -r` and opened `/notificationtestview` through the Android activity route.
3. Granted notification permission from the settings page.
4. Enabled the test view's simulated-background switch, sent a completion event, opened the system notification shade, and tapped the public OASX notification.
5. In an earlier debug run, hot-restarted the app and checked Dart runtime errors.

## Result

The APK build, app launch, and hot restart passed. The latest hot restart reported no Dart runtime errors. Android displayed the public system notification. Tapping it returned the running app to the event's OASX overview route, marked the event read, and removed the notification.

![OASX notification test view on the Android 17 emulator](notifications-android.png)

## Not covered

The test view simulates background dispatch while its Activity remains visible. Actual Activity background delivery, deny/re-enable, and cold-start identity behavior were not manually exercised. iOS was not available on this Windows host.

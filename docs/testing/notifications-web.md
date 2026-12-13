# Web · notifications

- Date: 2026-12-13
- Device and environment: Windows 11, Chrome build target

## What ran

1. Built with `flutter build web --base-href="/OASX/"`.
2. Confirmed the generated service worker and application bundle are present.
3. Ran widget tests for banner display, timeout, dispatch filtering, and modal visibility.

## Result

The Web build and widget tests passed. Flutter's Wasm dry run reports existing JS interop checks in `lib/store/blob_store/blob_store_web.dart`.

## Not covered

Browser permission grant/deny, service-worker notification display and click, mobile browser support, and cold-start identity mapping were not manually exercised.

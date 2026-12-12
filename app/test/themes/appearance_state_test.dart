import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/logs/app_log.dart';
import 'package:oasx/state/appearance_state.dart';
import 'package:oasx/state/settings_state.dart';
import 'package:oasx/store/store.dart';
import 'package:oasx/themes/accent.dart';
import 'package:oasx/themes/appearance_preferences.dart';
import 'package:oasx/themes/theme_pack.dart';

import '../store/support/storage_test_support.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  late ({StructuredStore store, Future<void> Function() close}) database;

  setUp(() {
    database = openTestStructuredStore();
  });
  tearDown(() => database.close());

  /// 同一个内存库跨两个容器，等价于重启后读回同一份数据。
  ProviderContainer container() {
    final container = ProviderContainer(
      overrides: [structuredStoreProvider.overrideWithValue(database.store)],
    );
    addTearDown(container.dispose);
    return container;
  }

  test(
    'pack owns colors and exiting restores the saved custom selection',
    () async {
      final c = container();
      final a = c.read(appearanceProvider.notifier);
      await a.selectCustom(0xff22aa44);
      final original = c.read(accentProvider);
      await a.selectThemePack('paper');
      expect(c.read(appearanceProvider).customColor, 0xff22aa44);
      expect(c.read(activeThemePackProvider), ThemePack.paper);
      expect(c.read(accentProvider).seed, const Color(0xffa14732));
      await a.selectThemePack(null);
      expect(c.read(accentProvider).seed, original.seed);
      await a.selectThemePack('paper');
      await a.selectPreset('daiqing');
      expect(c.read(activeThemePackProvider), isNull);
      expect(c.read(accentProvider), AppAccent.daiqing);
      await pumpEventQueue();
      final second = container();
      second.read(appearanceProvider);
      await pumpEventQueue();
      expect(second.read(appearanceProvider).presetId, 'daiqing');
      expect(second.read(appearanceProvider).loaded, isTrue);
    },
  );

  test('mode persists independently from theme pack choice', () async {
    final c = container();
    await c.read(settingsProvider.notifier).setThemeMode(ThemeMode.dark);
    await c.read(appearanceProvider.notifier).selectThemePack('paper');
    expect(c.read(settingsProvider).themeMode, ThemeMode.dark);
    await pumpEventQueue();
    final second = container();
    second.read(settingsProvider);
    await pumpEventQueue();
    expect(second.read(settingsProvider).themeMode, ThemeMode.dark);
  });

  test('restores appearance through storage and records the read', () async {
    await database.store.write(
      AppearancePreferences.appearance,
      '{"presetId":"daiqing"}',
      domain: AppearancePreferences.domain,
      destroyKey: AppearancePreferences.version,
    );
    final lines = <String>[];
    final c = ProviderContainer(
      overrides: [
        structuredStoreProvider.overrideWithValue(database.store),
        appLogProvider.overrideWithValue(AppLog(console: lines.add)),
      ],
    );
    addTearDown(c.dispose);
    c.read(appearanceProvider);
    await pumpEventQueue();

    expect(c.read(appearanceProvider).presetId, 'daiqing');
    expect(c.read(appearanceProvider).loaded, isTrue);
    expect(lines.single, contains('appearanceLoaded'));
  });

  test(
    'malformed stored appearance logs safely and finishes restoration',
    () async {
      const source = '{"value":"fixture-disallowed-plaintext",}';
      await database.store.write(
        AppearancePreferences.appearance,
        source,
        domain: AppearancePreferences.domain,
        destroyKey: AppearancePreferences.version,
      );
      final lines = <String>[];
      final c = ProviderContainer(
        overrides: [
          structuredStoreProvider.overrideWithValue(database.store),
          appLogProvider.overrideWithValue(AppLog(console: lines.add)),
        ],
      );
      addTearDown(c.dispose);
      c.read(appearanceProvider);
      await pumpEventQueue();

      expect(c.read(appearanceProvider).loaded, isTrue);
      expect(c.read(appearanceProvider).presetId, 'mist');
      expect(lines.single, contains('appearanceReadFailed'));
      expect(lines.single, isNot(contains('fixture-disallowed-plaintext')));
    },
  );
}

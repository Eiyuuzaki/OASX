import 'dart:convert';
import 'dart:typed_data';

import 'package:archive/archive.dart';
import 'package:auto_route/auto_route.dart';
import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/state/appearance_state.dart';
import 'package:oasx/state/settings_state.dart';
import 'package:oasx/themes/accent.dart';
import 'package:oasx/themes/theme_library.dart';
import 'package:oasx/themes/theme_pack.dart';
import 'package:oasx/themes/theme_pack_validator.dart';
import 'package:oasx/ui/common/app_overlay.dart';
import 'package:oasx/ui/common/navigator/menu_destination.dart';
import 'package:oasx/ui/themes/theme_reveal.dart';

@RoutePage(name: 'AppearanceRoute')
class AppearancePage extends ConsumerWidget {
  const AppearancePage({super.key});

  static const path = 'settings/appearanceview';
  static const routeMeta = {
    MainDestination.metaKey: MainDestination(
      primaryMenuId: 'settings',
      id: 'appearance',
      label: '外观',
    ),
  };

  Future<void> _run(
    BuildContext context,
    Future<void> Function() action,
  ) async {
    try {
      await action();
    } on Object catch (e) {
      if (context.mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text('操作失败：$e')));
      }
    }
  }

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final appearance = ref.watch(appearanceProvider);
    final actions = ref.read(appearanceProvider.notifier);
    final mode = ref.watch(settingsProvider).themeMode;
    final installed = ref.watch(userThemesProvider);
    final wallpaperAvailable = ref.watch(wallpaperAccentProvider).value != null;
    final selectedId = appearance.themePackId;
    final selectedPack = selectedId == null
        ? null
        : ref.watch(themePackByIdProvider(selectedId));
    final unavailable =
        selectedPack is AsyncData<ThemePack?> && selectedPack.value == null;
    final activePack = ref.watch(activeThemePackProvider);
    Future<void> selectThemePack(String? id) => _run(
      context,
      () => ThemeRevealHost.run(context, () => actions.selectThemePack(id)),
    );
    final container = ProviderScope.containerOf(context);
    Future<void> refreshLibrary() async {
      container.invalidate(userThemesProvider);
      final id = container.read(appearanceProvider).themePackId;
      if (id != null) {
        container.invalidate(themePackByIdProvider(id));
        container.invalidate(themeLoadedFontsProvider(id));
      }
    }

    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        SwitchListTile(
          title: const Text('显示状态标签'),
          value: ref.watch(showStatusTagProvider),
          onChanged: ref.read(showStatusTagProvider.notifier).setVisible,
        ),
        ListTile(
          title: const Text('外观模式'),
          subtitle: Text(switch (mode) {
            ThemeMode.system => '跟随系统',
            ThemeMode.light => '浅色',
            ThemeMode.dark => '深色',
          }),
          onTap: () => _run(context, () async {
            final selected = await showAppMenu<ThemeMode>(
              context: context,
              items: const [
                ('跟随系统', ThemeMode.system),
                ('浅色', ThemeMode.light),
                ('深色', ThemeMode.dark),
              ],
            );
            if (selected != null && context.mounted) {
              final settings = ref.read(settingsProvider.notifier);
              await ThemeRevealHost.run(
                context,
                () => settings.setThemeMode(selected),
              );
            }
          }),
        ),
        ListTile(
          title: const Text('配色'),
          subtitle: Text(
            activePack == null
                ? switch (appearance.source) {
                    AccentSource.preset => AppAccent.preset(
                      appearance.presetId,
                    ).label,
                    AccentSource.custom => '自定义色相',
                    AccentSource.wallpaper => '壁纸取色',
                  }
                : ref.watch(accentProvider).label,
          ),
          onTap: () => _run(context, () async {
            final selected = await showAppMenu<String>(
              context: context,
              items: [
                for (final accent in AppAccent.presets)
                  (accent.label, accent.id),
                ('自定义色相', 'custom'),
                if (wallpaperAvailable) ('壁纸取色', 'wallpaper'),
              ],
            );
            if (selected == null) return;
            if (!context.mounted) return;
            if (selected == 'custom') {
              await actions.selectCustom();
            } else if (selected == 'wallpaper') {
              await actions.selectWallpaper();
            } else {
              await actions.selectPreset(selected);
            }
          }),
        ),
        if (appearance.source == AccentSource.custom &&
            appearance.themePackId == null)
          Slider(
            value: HSVColor.fromColor(Color(appearance.customColor)).hue,
            min: 0,
            max: 360,
            divisions: 360,
            onChanged: (hue) => _run(
              context,
              () => actions.selectCustom(
                HSVColor.fromAHSV(1, hue, .5, .65).toColor().toARGB32(),
              ),
            ),
          ),
        const SizedBox(height: 24),
        Text('主题包', style: Theme.of(context).textTheme.titleMedium),
        ListTile(
          title: const Text('默认玻璃'),
          subtitle: unavailable ? const Text('原主题已不可用，请重新选择或导入。') : null,
          selected: selectedId == null || unavailable,
          onTap: () => selectThemePack(null),
        ),
        for (final pack in ThemePack.builtIns)
          ListTile(
            title: Text(
              pack.displayName(Localizations.localeOf(context).languageCode),
            ),
            selected: appearance.themePackId == pack.id,
            onTap: () => selectThemePack(pack.id),
          ),
        ...installed.when(
          loading: () => [const LinearProgressIndicator()],
          error: (error, _) => [
            ListTile(
              title: Text('主题加载失败：$error'),
              trailing: TextButton(
                onPressed: () => ref.invalidate(userThemesProvider),
                child: const Text('重试'),
              ),
            ),
          ],
          data: (packs) => [
            for (final pack in packs)
              ListTile(
                title: Text(
                  pack.displayName(
                    Localizations.localeOf(context).languageCode,
                  ),
                ),
                selected: appearance.themePackId == pack.id,
                onTap: () => selectThemePack(pack.id),
                trailing: IconButton(
                  tooltip: '删除主题',
                  icon: const Icon(Icons.delete_outlined),
                  onPressed: () => _run(context, () async {
                    try {
                      await ref.read(themeLibraryProvider).remove(pack.id);
                      if (container.read(appearanceProvider).themePackId ==
                          pack.id) {
                        await container
                            .read(appearanceProvider.notifier)
                            .selectThemePack(null);
                      }
                    } finally {
                      await refreshLibrary();
                    }
                  }),
                ),
              ),
          ],
        ),
        Wrap(
          spacing: 8,
          children: [
            OutlinedButton.icon(
              icon: const Icon(Icons.file_open_outlined),
              label: const Text('导入主题'),
              onPressed: () => _run(context, () async {
                final file = await FilePicker.pickFile(
                  type: FileType.custom,
                  allowedExtensions: ['zip'],
                );
                if (file == null || !context.mounted) return;
                final declared = file.lengthSync() ?? await file.length();
                if (declared != null && declared > themeArchiveByteCap) {
                  throw StateError(
                    '主题包超过上限（${themeArchiveByteCap ~/ (1024 * 1024)} MiB）',
                  );
                }
                if (!context.mounted) return;
                final bytes = await _readThemeArchive(file);
                if (!context.mounted) return;
                try {
                  final saved = await ref
                      .read(themeLibraryProvider)
                      .installBytes(bytes);
                  if (context.mounted) {
                    await actions.selectThemePack(saved.id);
                  }
                } finally {
                  await refreshLibrary();
                }
              }),
            ),
            OutlinedButton.icon(
              icon: const Icon(Icons.file_download_outlined),
              label: const Text('导出主题'),
              onPressed: () => _run(context, () async {
                final library = ref.read(themeLibraryProvider);
                final id = ref.read(appearanceProvider).themePackId;
                final Uint8List bytes;
                if (id != null) {
                  bytes = await library.exportBytes(id);
                } else {
                  final accent = ref.read(accentProvider);
                  final pack = ThemePack(
                    id: 'default-glass',
                    name: 'OASX',
                    palette: ThemePaletteSpec(
                      seed: accent.seed.toARGB32(),
                      seedDark: accent.seedDark.toARGB32(),
                      tintHue: accent.tintHue,
                      tintChroma: accent.tintChroma,
                    ),
                  );
                  final archive = Archive()
                    ..add(
                      ArchiveFile.bytes(
                        'theme.json',
                        utf8.encode(jsonEncode(pack.toJson())),
                      ),
                    );
                  bytes = Uint8List.fromList(ZipEncoder().encode(archive));
                }
                if (!context.mounted) return;
                await FilePicker.saveFile(
                  fileName: '${id ?? 'default-glass'}.zip',
                  allowedExtensions: ['zip'],
                  mimeType: 'application/zip',
                  bytes: bytes,
                );
              }),
            ),
          ],
        ),
      ],
    );
  }
}

Future<Uint8List> _readThemeArchive(PlatformFile file) async {
  final output = BytesBuilder(copy: false);
  var total = 0;
  await for (final chunk in file.readAsByteStream()) {
    output.add(chunk);
    total += chunk.length;
    if (total > themeArchiveByteCap) {
      throw StateError('主题包超过上限（${themeArchiveByteCap ~/ (1024 * 1024)} MiB）');
    }
  }
  return output.takeBytes();
}

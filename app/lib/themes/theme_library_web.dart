import 'dart:convert';

import 'package:archive/archive.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/store/store.dart';
import 'package:oasx/themes/theme_assets_web.dart';
import 'package:oasx/themes/theme_pack.dart';
import 'package:oasx/themes/theme_pack_validator.dart';

bool _isPlainUserThemeId(String id) =>
    isUserThemeId(id) && isValidThemeId(publicThemeIdFor(id));

final themeLibraryProvider = Provider<ThemeLibrary>(
  (ref) => ThemeLibrary(ref.watch(blobStoreProvider)),
);
final userThemesProvider = FutureProvider<List<ThemePack>>(
  (ref) => ref.watch(themeLibraryProvider).list(),
);
final themePackByIdProvider = FutureProvider.family<ThemePack?, String?>((
  ref,
  id,
) async {
  if (id == null || id.isEmpty) return null;
  final builtIn = ThemePack.builtInById(id);
  if (builtIn != null) return builtIn;
  if (!isUserThemeId(id)) return null;
  try {
    return await ref.watch(themeLibraryProvider).load(id);
  } on Object {
    return null;
  }
});
final themeLoadedFontsProvider =
    FutureProvider.family<Map<String, String>, String?>((ref, id) async {
      return ThemeFonts.instance.loadFor(
        await ref.watch(themePackByIdProvider(id).future),
      );
    });

class ThemeFonts {
  ThemeFonts._();
  static final instance = ThemeFonts._();
  final Map<String, String> _loaded = {};
  void forget(String themeId) =>
      _loaded.removeWhere((key, _) => key.startsWith('$themeId::'));
  Future<Map<String, String>> loadFor(ThemePack? pack) async {
    if (pack == null || pack.folderPath == null) return const {};
    final result = <String, String>{};
    for (final name in pack.referencedFonts) {
      final key = '${pack.id}::${pack.assetRevision}::$name';
      final existing = _loaded[key];
      if (existing != null) {
        result[name] = existing;
        continue;
      }
      try {
        final bytes = await readThemeAssetBytes('${pack.folderPath}/$name');
        if (!isValidThemeFontBytes(bytes)) continue;
        final family = 'oasx-theme-${pack.id}-${pack.assetRevision}-$name';
        await (FontLoader(
          family,
        )..addFont(Future.value(ByteData.sublistView(bytes)))).load();
        _loaded[key] = family;
        result[name] = family;
      } on Object {
        // docs/openspec/changes/theme/code-structure.md：字体角色回退。
      }
    }
    return Map.unmodifiable(result);
  }
}

/// Web 主题库：包目录 = BlobStore 的 `themes/<id>/`，不再把整包 base64 写进
/// `SharedPreferences`，见
/// `docs/openspec/changes/storage-architecture/design.md`「Blob migration」。
class ThemeLibrary {
  ThemeLibrary(this._blobs) {
    bindThemeBlobStore(_blobs);
  }

  final BlobStore _blobs;
  Future<void> _queue = Future.value();
  Future<T> _exclusive<T>(Future<T> Function() body) {
    final run = _queue.then((_) => body());
    _queue = run.then((_) {}, onError: (_) {});
    return run;
  }

  Future<List<ThemePack>> list() => _exclusive(() async {
    await migrateLegacyWebThemes(_blobs);
    final ids = <String>{};
    for (final entry in await _blobs.list('themes')) {
      final parts = entry.path.split('/');
      if (parts.length > 2 && _isPlainUserThemeId(parts[1])) ids.add(parts[1]);
    }
    final packs = <ThemePack>[];
    for (final id in ids) {
      try {
        packs.add(await _load(id));
      } on Object {
        // 损坏包不列入可用主题，见 docs/openspec/changes/theme/code-structure.md。
      }
    }
    return packs;
  });

  Future<ThemePack> load(String id) => _exclusive(() async {
    final builtIn = ThemePack.builtInById(id);
    if (builtIn != null) return builtIn;
    return _load(id);
  });

  Future<ThemePack> _load(String id) async {
    if (!_isPlainUserThemeId(id)) throw const FormatException('theme.json');
    final folder = 'themes/$id';
    final bytes = await _blobs.read('$folder/theme.json');
    final json = jsonDecode(utf8.decode(bytes));
    if (json is! Map<String, Object?>)
      throw const FormatException('theme.json');
    final normalized = {...json, 'id': publicThemeIdFor(id)};
    final present = {
      for (final entry in await _blobs.list(folder))
        entry.path.substring(folder.length + 1),
    };
    final pack = ThemePack.parse(
      Map<String, Object?>.from(normalized),
      folderPath: folder,
    ).copyWith(id: id, assetRevision: _revisionOf(bytes));
    for (final asset in <String>{
      ...pack.referencedImages,
      ...pack.referencedFonts,
    }) {
      if (!present.contains(asset)) {
        throw const FormatException('theme.json: missing asset');
      }
    }
    return pack;
  }

  Future<({String id, bool replaced})> installBytes(
    Uint8List bytes, {
    bool replaceExisting = false,
  }) => _exclusive(() async {
    final checked = ThemePackValidator.validateArchive(bytes);
    final id = userThemeIdFor(checked.pack.id);
    final replaced = await _exists(id);
    if (replaced && !replaceExisting) {
      throw const FormatException('theme_exists');
    }
    await _write(id, checked);
    return (id: id, replaced: replaced);
  });

  Future<ThemePack> saveCustom(
    ThemePack pack, {
    Map<String, Uint8List> assets = const {},
    bool allowOverwrite = true,
    String? editingLocalId,
  }) => _exclusive(() async {
    final publicId = editingLocalId != null
        ? publicThemeIdFor(editingLocalId)
        : pack.publicId;
    final id = userThemeIdFor(publicId);
    if (!allowOverwrite && await _exists(id)) {
      throw const FormatException('theme_exists');
    }
    final merged = <String, Uint8List>{...assets};
    for (final name in {...pack.referencedImages, ...pack.referencedFonts}) {
      if (merged.containsKey(name)) continue;
      final folder = pack.folderPath ?? 'themes/$id';
      try {
        merged[name] = await _blobs.read('$folder/$name');
      } on BlobMissing {
        // 素材缺失交给下面的校验报错。
      }
    }
    final checked = ThemePackValidator.validateParts({
      ...pack.toJson(),
      'id': publicId,
    }, merged);
    await _write(id, checked);
    return _load(id);
  });

  Future<Uint8List> exportBytes(String id) async {
    final pack = await load(id);
    final archive = Archive()
      ..add(
        ArchiveFile.bytes(
          'theme.json',
          utf8.encode(jsonEncode({...pack.toJson(), 'id': pack.publicId})),
        ),
      );
    for (final name in {...pack.referencedImages, ...pack.referencedFonts}) {
      archive.add(
        ArchiveFile.bytes(name, await _blobs.read('${pack.folderPath}/$name')),
      );
    }
    final bytes = Uint8List.fromList(ZipEncoder().encode(archive));
    ThemePackValidator.validateArchive(bytes);
    return bytes;
  }

  Future<void> remove(String id) => _exclusive(() async {
    if (!_isPlainUserThemeId(id)) return;
    await _blobs.delete('themes/$id');
    ThemeFonts.instance.forget(id);
  });

  Future<bool> _exists(String id) async {
    if (!_isPlainUserThemeId(id)) return false;
    try {
      await _blobs.read('themes/$id/theme.json');
      return true;
    } on BlobMissing {
      return false;
    }
  }

  Future<void> _write(String id, ValidatedThemePack checked) async {
    if (!_isPlainUserThemeId(id)) throw const FormatException('theme.json');
    final files = <String, Uint8List>{
      ...checked.assets,
      'theme.json': Uint8List.fromList(utf8.encode(jsonEncode(checked.json))),
    };
    await _blobs.writeFolder('themes/$id', files);
    ThemeFonts.instance.forget(id);
  }
}

/// 内容哈希：同一份 theme.json 得到同一个 revision，替换后自动失效。
int _revisionOf(Uint8List bytes) {
  var hash = 0x811c9dc5;
  for (final byte in bytes) {
    hash ^= byte;
    hash = (hash * 0x01000193) & 0xffffffff;
  }
  return hash;
}

const themeAvatarDecodeWidth = 96;

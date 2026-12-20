import 'dart:io';
import 'dart:typed_data';

import 'package:oasx/store/blob_store/blob_store.dart';
import 'package:oasx/store/common/storage_paths.dart';
import 'package:path/path.dart' as path;

/// 原生 Blob 实现：`StoragePaths.blobsDir()` 下按逻辑路径建目录与文件，
/// 写入走临时文件 + rename，见
/// `docs/openspec/changes/storage-architecture/design.md`「BlobStore」。
BlobStore createBlobStore() => IoBlobStore();

Future<String> nativeBlobRootPath() async =>
    (await StoragePaths.blobsDir()).path;

final class IoBlobStore implements BlobStore {
  IoBlobStore({this.root});

  /// 测试和备份可以指向别的根；正常运行用 `StoragePaths.blobsDir()`。
  final Future<Directory> Function()? root;

  Future<Directory> _root() async => root?.call() ?? StoragePaths.blobsDir();

  @override
  Future<List<BlobEntry>> list(String dir) async {
    final base = await _root();
    final target = Directory(_path(base, dir));
    if (!await target.exists()) return const [];
    final entries = <BlobEntry>[];
    await for (final entity in target.list(recursive: true)) {
      if (entity is! File) continue;
      final relative = path.split(path.relative(entity.path, from: base.path));
      // 目录级提交的临时目录不是数据，见 design.md「BlobStore」。
      if (relative.first.startsWith('.oasx-')) continue;
      entries.add(
        BlobEntry(path: relative.join('/'), size: await entity.length()),
      );
    }
    entries.sort((a, b) => a.path.compareTo(b.path));
    return entries;
  }

  @override
  Future<Uint8List> read(String blobPath) async {
    final file = File(_path(await _root(), blobPath));
    if (!await file.exists()) throw BlobMissing(blobPath);
    return file.readAsBytes();
  }

  @override
  Future<void> writeAtomic(String blobPath, Uint8List bytes) async {
    final target = File(_path(await _root(), blobPath));
    await target.parent.create(recursive: true);
    final temporary = File(
      '${target.path}.tmp-${DateTime.now().microsecondsSinceEpoch}',
    );
    try {
      await temporary.writeAsBytes(bytes, flush: true);
      await temporary.rename(target.path);
    } on Object {
      if (await temporary.exists()) await temporary.delete();
      rethrow;
    }
  }

  @override
  Future<void> writeFolder(String dir, Map<String, Uint8List> files) async {
    if (dir.isEmpty) {
      throw ArgumentError.value(dir, 'dir', '目录级提交需要非空路径');
    }
    final base = await _root();
    final target = Directory(_path(base, dir));
    // 先校验全部 key，避免写到一半才发现非法路径。
    final staged = <String, List<String>>{
      for (final entry in files.entries) entry.key: _segments(entry.key),
    };
    await target.parent.create(recursive: true);
    final stamp = DateTime.now().microsecondsSinceEpoch;
    final staging = Directory(path.join(base.path, '.oasx-staging-$stamp'));
    await staging.create(recursive: true);
    try {
      for (final entry in files.entries) {
        final file = File(path.joinAll([staging.path, ...staged[entry.key]!]));
        await file.parent.create(recursive: true);
        await file.writeAsBytes(entry.value, flush: true);
      }
      final old = Directory(path.join(base.path, '.oasx-old-$stamp'));
      final replaced = await target.exists();
      if (replaced) await target.rename(old.path);
      try {
        await staging.rename(target.path);
      } on FileSystemException {
        if (replaced) await old.rename(target.path);
        rethrow;
      }
      if (replaced) await old.delete(recursive: true);
    } finally {
      if (await staging.exists()) await staging.delete(recursive: true);
    }
  }

  @override
  Future<void> delete(String blobPath) async {
    final base = await _root();
    if (blobPath.isEmpty) {
      if (!await base.exists()) return;
      for (final entity in await base.list().toList()) {
        await entity.delete(recursive: true);
      }
      return;
    }
    final target = FileSystemEntity.typeSync(_path(base, blobPath));
    switch (target) {
      case FileSystemEntityType.directory:
        // 先整体改名再删，外部不会看到「删了一半」的目录。
        final trash = path.join(
          base.path,
          '.oasx-trash-${DateTime.now().microsecondsSinceEpoch}',
        );
        final directory = Directory(_path(base, blobPath));
        await directory.rename(trash);
        await Directory(trash).delete(recursive: true);
      case FileSystemEntityType.file:
        await File(_path(base, blobPath)).delete();
      default:
        return;
    }
  }

  @override
  Future<({int used, int? quota})> usage() async {
    final base = await _root();
    if (!await base.exists()) return (used: 0, quota: null);
    var used = 0;
    await for (final entity in base.list(recursive: true)) {
      if (entity is File) used += await entity.length();
    }
    return (used: used, quota: null);
  }

  /// 只接受相对路径，拒绝跳出存储根；空串表示存储根本身。
  String _path(Directory base, String blobPath) {
    final segments = _segments(blobPath);
    if (segments.isEmpty) return base.path;
    final normalizedBase = path.normalize(base.path);
    final joined = path.normalize(path.joinAll([base.path, ...segments]));
    if (!path.isWithin(normalizedBase, joined)) {
      throw ArgumentError.value(blobPath, 'path', '不合法的 Blob 路径');
    }
    return joined;
  }

  List<String> _segments(String blobPath) {
    if (blobPath.isEmpty) return const [];
    final segments = blobPath.split('/');
    if (segments.any(
      (segment) =>
          segment.isEmpty ||
          segment == '..' ||
          segment == '.' ||
          segment.contains(r'\') ||
          RegExp(r'^[A-Za-z]:').hasMatch(segment),
    )) {
      throw ArgumentError.value(blobPath, 'path', '不合法的 Blob 路径');
    }
    return segments;
  }
}

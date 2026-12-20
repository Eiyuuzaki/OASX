import 'dart:convert';
import 'dart:typed_data';

import 'package:archive/archive.dart';
import 'package:oasx/store/blob_store/blob_store.dart';
import 'package:oasx/store/structured_store/structured_store.dart';

/// 备份包格式版本，见
/// `docs/openspec/changes/storage-architecture/design.md`「Backup and restore」。
const backupFormat = 1;

/// 恢复结果：写入了多少，哪些没对上。
final class BackupRestoreReport {
  const BackupRestoreReport({
    required this.kvRecords,
    required this.blobs,
    required this.problems,
  });

  final int kvRecords;
  final int blobs;
  final List<String> problems;
}

/// 顶层备份服务：唯一允许同时编排结构化域和 Blob 域的地方。
///
/// 包内容固定为 `manifest.json`、`structured.json` 与 `blobs/<逻辑路径>`；
/// 凭据秘密值不在这里，也就不可能进包。
final class BackupService {
  BackupService({required this.structured, required this.blobs});

  final StructuredStore structured;
  final BlobStore blobs;

  Future<Uint8List> export() async {
    final snapshot = await structured.snapshot();
    final archive = Archive();
    archive.addFile(
      ArchiveFile.string(
        'manifest.json',
        jsonEncode({
          'format': backupFormat,
          'schemaVersion': await structured.schemaVersion(),
          'createdAt': DateTime.now().toUtc().toIso8601String(),
        }),
      ),
    );
    archive.addFile(
      ArchiveFile.string('structured.json', jsonEncode(snapshot)),
    );
    for (final entry in await blobs.list('')) {
      archive.addFile(
        ArchiveFile.bytes('blobs/${entry.path}', await blobs.read(entry.path)),
      );
    }
    return Uint8List.fromList(ZipEncoder().encode(archive));
  }

  Future<BackupRestoreReport> restore(Uint8List data) async {
    final Archive archive;
    try {
      archive = ZipDecoder().decodeBytes(data);
    } on Object {
      throw const FormatException('备份包不是有效的 ZIP');
    }
    final manifest = _jsonEntry(archive, 'manifest.json');
    if (manifest['format'] != backupFormat) {
      throw FormatException('不支持的备份格式 ${manifest['format']}');
    }
    final problems = <String>[];
    final schemaVersion = manifest['schemaVersion'];
    final current = await structured.schemaVersion();
    if (schemaVersion is! int) {
      throw const FormatException('manifest.json 缺少 schemaVersion');
    }
    if (schemaVersion > current) {
      throw FormatException('备份来自更新的 schema 版本 $schemaVersion');
    }
    if (schemaVersion < current) {
      // 目前只有 v1；升级 schema 时在这里按版本补字段迁移。
      problems.add('备份 schema $schemaVersion 低于当前 $current，未做字段迁移');
    }

    final snapshot = _jsonEntry(archive, 'structured.json');
    final kvRecords = (snapshot['kv'] as List?)?.length ?? 0;

    final restored = <String, Uint8List>{};
    for (final file in archive.files) {
      if (!file.isFile || !file.name.startsWith('blobs/')) continue;
      final path = file.name.substring('blobs/'.length);
      if (path.isEmpty) continue;
      if (restored.containsKey(path)) {
        problems.add('备份包里有重复的 Blob：$path');
      }
      restored[path] = file.readBytes() ?? Uint8List(0);
    }
    for (final path in restored.keys) {
      _validateBlobPath(path);
    }

    final oldSnapshot = await structured.snapshot();
    final existingPaths = {
      for (final entry in await blobs.list('')) entry.path,
    };
    final oldBlobs = <String, Uint8List>{};
    for (final path in restored.keys) {
      if (existingPaths.contains(path)) {
        oldBlobs[path] = await blobs.read(path);
      }
    }

    final written = <String>[];
    var structuredAttempted = false;
    try {
      for (final entry in restored.entries) {
        await blobs.writeAtomic(entry.key, entry.value);
        written.add(entry.key);
      }
      structuredAttempted = true;
      await structured.restore(snapshot);
    } on Object {
      for (final path in written) {
        try {
          final oldBytes = oldBlobs[path];
          if (oldBytes != null) {
            await blobs.writeAtomic(path, oldBytes);
          } else {
            await blobs.delete(path);
          }
        } on Object {
          // 回滚失败时继续恢复其余内容。
        }
      }
      if (structuredAttempted) {
        try {
          await structured.restore(oldSnapshot);
        } on Object {
          // 回滚失败时保留原始错误。
        }
      }
      rethrow;
    }

    // 写完之后按目录对账：索引里有的必须读得到，大小要和包里一致。
    final onDisk = {
      for (final entry in await blobs.list('')) entry.path: entry.size,
    };
    for (final path in restored.keys) {
      final size = onDisk[path];
      if (size == null) {
        problems.add('恢复后找不到 Blob：$path');
        continue;
      }
      final archived = _find(archive, 'blobs/$path');
      if (archived != null && size != archived.size) {
        problems.add('Blob 大小不一致：$path');
      }
    }
    for (final path in onDisk.keys) {
      if (!restored.containsKey(path)) problems.add('介质里有备份包之外的 Blob：$path');
    }

    return BackupRestoreReport(
      kvRecords: kvRecords,
      blobs: restored.length,
      problems: problems,
    );
  }

  void _validateBlobPath(String path) {
    // 与 BlobStore 分段规则保持一致，见 docs/openspec/changes/storage-architecture/design.md「BlobStore」。
    for (final segment in path.split('/')) {
      if (segment.isEmpty ||
          segment == '.' ||
          segment == '..' ||
          segment.contains(r'\') ||
          RegExp(r'^[A-Za-z]:').hasMatch(segment)) {
        throw ArgumentError.value(path, 'path', '非法 Blob 路径');
      }
    }
  }

  Map<String, Object?> _jsonEntry(Archive archive, String name) {
    final file = _find(archive, name);
    if (file == null) throw FormatException('备份包缺少 $name');
    final decoded = jsonDecode(utf8.decode(file.readBytes() ?? const []));
    if (decoded is! Map) throw FormatException('$name 不是对象');
    return decoded.map((key, value) => MapEntry('$key', value));
  }

  ArchiveFile? _find(Archive archive, String name) {
    for (final file in archive.files) {
      if (file.name == name) return file;
    }
    return null;
  }
}

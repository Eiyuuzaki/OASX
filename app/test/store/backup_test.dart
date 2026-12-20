import 'dart:io';
import 'dart:typed_data';

import 'package:archive/archive.dart';
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/store/backup.dart';
import 'package:oasx/store/blob_store/blob_store.dart';
import 'package:oasx/store/blob_store/blob_store_io.dart';
import 'package:oasx/store/structured_store/database.dart';
import 'package:oasx/store/structured_store/drift_store.dart';
import 'package:oasx/store/structured_store/structured_store.dart';

/// 备份与恢复：包结构、版本、对账，见
/// `docs/openspec/changes/storage-architecture/tasks.md` 第 5 节。
void main() {
  late Directory root;
  late OasxDatabase database;
  late DriftStructuredStore store;
  late IoBlobStore blobs;
  late BackupService backup;

  setUp(() {
    root = Directory.systemTemp.createTempSync('oasx-backup');
    database = OasxDatabase(NativeDatabase.memory());
    store = DriftStructuredStore(database);
    blobs = IoBlobStore(root: () async => root);
    backup = BackupService(structured: store, blobs: blobs);
  });
  tearDown(() async {
    await database.close();
    root.deleteSync(recursive: true);
  });

  test('导出包含 manifest、结构化快照和 Blob 字节', () async {
    await store.write('ui.theme_mode', 'dark', domain: 'ui', destroyKey: '1');
    await blobs.writeAtomic('themes/a.txt', Uint8List.fromList([1, 2]));
    final archive = ZipDecoder().decodeBytes(await backup.export());
    expect(archive.files.map((file) => file.name), [
      'manifest.json',
      'structured.json',
      'blobs/themes/a.txt',
    ]);
  });

  test('恢复写回偏好与 Blob，报告无问题', () async {
    await store.write('ui.theme_mode', 'dark', domain: 'ui');
    await blobs.writeAtomic('themes/a.txt', Uint8List.fromList([1, 2]));
    final bytes = await backup.export();

    await store.delete('ui.theme_mode');
    await blobs.delete('themes/a.txt');
    final report = await backup.restore(bytes);

    expect((await store.read('ui.theme_mode'))!.valueJson, 'dark');
    expect(await blobs.read('themes/a.txt'), [1, 2]);
    expect(report.kvRecords, 1);
    expect(report.blobs, 1);
    expect(report.problems, isEmpty);
  });

  test('介质里多出来的 Blob 记成问题，不删除', () async {
    final bytes = await backup.export();
    await blobs.writeAtomic('themes/extra.txt', Uint8List.fromList([3]));
    final report = await backup.restore(bytes);
    expect(report.problems, contains('介质里有备份包之外的 Blob：themes/extra.txt'));
    expect(await blobs.read('themes/extra.txt'), [3]);
  });

  test('非法 Blob 路径时恢复不改变原状态', () async {
    await store.write('ui.theme_mode', '"light"', domain: 'ui');
    await blobs.writeAtomic('themes/a.txt', Uint8List.fromList([9]));
    final archive = Archive()
      ..addFile(
        ArchiveFile.string('manifest.json', '{"format":1,"schemaVersion":1}'),
      )
      ..addFile(
        ArchiveFile.string(
          'structured.json',
          '{"version":1,"kv":[{"key":"ui.theme_mode","valueJson":"\\"dark\\"","domain":"ui","destroyKey":null,"expireAt":null,"updatedAt":"2024-01-01T00:00:00.000Z"}]}',
        ),
      )
      ..addFile(ArchiveFile.bytes('blobs/themes/a.txt', [1]))
      ..addFile(ArchiveFile.bytes('blobs/../../escape', [2]));

    await expectLater(
      backup.restore(Uint8List.fromList(ZipEncoder().encode(archive))),
      throwsArgumentError,
    );
    expect((await store.read('ui.theme_mode'))!.valueJson, '"light"');
    expect(await blobs.read('themes/a.txt'), [9]);
    expect((await blobs.list('')).map((entry) => entry.path), ['themes/a.txt']);
  });

  test('ADS 与保留名 Blob 路径时恢复不改变原状态', () async {
    await blobs.writeAtomic('themes/a.txt', Uint8List.fromList([9]));
    for (final badPath in ['themes/foo:stream', 'themes/con.txt']) {
      final archive = Archive()
        ..addFile(
          ArchiveFile.string('manifest.json', '{"format":1,"schemaVersion":1}'),
        )
        ..addFile(
          ArchiveFile.string('structured.json', '{"version":1,"kv":[]}'),
        )
        ..addFile(ArchiveFile.bytes('blobs/$badPath', [2]));
      await expectLater(
        backup.restore(Uint8List.fromList(ZipEncoder().encode(archive))),
        throwsArgumentError,
        reason: badPath,
      );
    }
    expect(await blobs.read('themes/a.txt'), [9]);
    expect((await blobs.list('')).map((entry) => entry.path), ['themes/a.txt']);
  });

  test('Blob 中途写失败时回滚已写内容与结构化数据', () async {
    await store.write('ui.theme_mode', '"light"', domain: 'ui');
    await blobs.writeAtomic('themes/a.txt', Uint8List.fromList([9]));
    final archive = Archive()
      ..addFile(
        ArchiveFile.string('manifest.json', '{"format":1,"schemaVersion":1}'),
      )
      ..addFile(
        ArchiveFile.string(
          'structured.json',
          '{"version":1,"kv":[{"key":"ui.theme_mode","valueJson":"\\"dark\\"","domain":"ui","destroyKey":null,"expireAt":null,"updatedAt":"2024-01-01T00:00:00.000Z"}]}',
        ),
      )
      ..addFile(ArchiveFile.bytes('blobs/themes/a.txt', [1]))
      ..addFile(ArchiveFile.bytes('blobs/themes/c.txt', [3]))
      ..addFile(ArchiveFile.bytes('blobs/themes/b.txt', [2]));
    final failingBackup = BackupService(
      structured: store,
      blobs: _FailingBlobStore(blobs),
    );

    await expectLater(
      failingBackup.restore(Uint8List.fromList(ZipEncoder().encode(archive))),
      throwsStateError,
    );
    expect((await store.read('ui.theme_mode'))!.valueJson, '"light"');
    expect(await blobs.read('themes/a.txt'), [9]);
    expect((await blobs.list('')).map((entry) => entry.path), ['themes/a.txt']);
  });

  test('回滚也失败时抛 BackupRestoreException 并携带回滚问题', () async {
    await store.write('ui.theme_mode', '"light"', domain: 'ui');
    await blobs.writeAtomic('themes/a.txt', Uint8List.fromList([9]));
    final archive = Archive()
      ..addFile(
        ArchiveFile.string('manifest.json', '{"format":1,"schemaVersion":1}'),
      )
      ..addFile(
        ArchiveFile.string(
          'structured.json',
          '{"version":1,"kv":[{"key":"ui.theme_mode","valueJson":"\\"dark\\"","domain":"ui","destroyKey":null,"expireAt":null,"updatedAt":"2024-01-01T00:00:00.000Z"}]}',
        ),
      )
      ..addFile(ArchiveFile.bytes('blobs/themes/a.txt', [1]))
      ..addFile(ArchiveFile.bytes('blobs/themes/c.txt', [3]))
      ..addFile(ArchiveFile.bytes('blobs/themes/b.txt', [2]));
    final failingBackup = BackupService(
      structured: store,
      blobs: _RollbackFailingBlobStore(blobs),
    );

    BackupRestoreException? caught;
    try {
      await failingBackup.restore(
        Uint8List.fromList(ZipEncoder().encode(archive)),
      );
    } on BackupRestoreException catch (error) {
      caught = error;
    }
    expect(caught, isNotNull);
    expect(caught!.cause, isA<StateError>());
    expect(caught.rollbackProblems, hasLength(2));
    expect(
      caught.rollbackProblems,
      contains(allOf(contains('themes/c.txt'), contains('回滚删除失败'))),
    );
    expect(
      caught.rollbackProblems,
      contains(allOf(contains('themes/a.txt'), contains('回滚写入失败'))),
    );
    expect(caught.toString(), contains('写入失败'));
  });

  test('结构化回滚失败时同样携带回滚问题', () async {
    await store.write('ui.theme_mode', '"light"', domain: 'ui');
    await blobs.writeAtomic('themes/a.txt', Uint8List.fromList([9]));
    final bytes = await backup.export();
    final failingBackup = BackupService(
      structured: _FailingStructuredStore(store),
      blobs: blobs,
    );

    BackupRestoreException? caught;
    try {
      await failingBackup.restore(bytes);
    } on BackupRestoreException catch (error) {
      caught = error;
    }
    expect(caught, isNotNull);
    expect(caught!.cause, isA<StateError>());
    expect(caught.rollbackProblems, hasLength(1));
    expect(caught.rollbackProblems.single, contains('Structured rollback'));
    expect(await blobs.read('themes/a.txt'), [9]);
  });

  test('缺 manifest.json 或格式不认识时明确失败', () async {
    final empty = Archive()
      ..addFile(ArchiveFile.string('structured.json', '{}'));
    expect(
      () => backup.restore(Uint8List.fromList(ZipEncoder().encode(empty))),
      throwsFormatException,
    );
    final wrongFormat = Archive()
      ..addFile(
        ArchiveFile.string('manifest.json', '{"format":99,"schemaVersion":1}'),
      )
      ..addFile(ArchiveFile.string('structured.json', '{}'));
    expect(
      () =>
          backup.restore(Uint8List.fromList(ZipEncoder().encode(wrongFormat))),
      throwsFormatException,
    );
  });

  test('备份来自更新的 schema 版本时拒绝导入', () async {
    final bytes = await backup.export();
    final archive = ZipDecoder().decodeBytes(bytes);
    archive.addFile(
      ArchiveFile.string('manifest.json', '{"format":1,"schemaVersion":99}'),
    );
    expect(
      () => backup.restore(Uint8List.fromList(ZipEncoder().encode(archive))),
      throwsFormatException,
    );
  });
}

final class _FailingBlobStore implements BlobStore {
  _FailingBlobStore(this.delegate);

  final BlobStore delegate;

  @override
  Future<List<BlobEntry>> list(String dir) => delegate.list(dir);

  @override
  Future<Uint8List> read(String path) => delegate.read(path);

  @override
  Future<void> writeAtomic(String path, Uint8List bytes) async {
    if (path == 'themes/b.txt') {
      throw StateError('写入失败');
    }
    await delegate.writeAtomic(path, bytes);
  }

  @override
  Future<void> writeFolder(String dir, Map<String, Uint8List> files) =>
      delegate.writeFolder(dir, files);

  @override
  Future<void> delete(String path) => delegate.delete(path);

  @override
  Future<({int used, int? quota})> usage() => delegate.usage();
}

/// 写入在 b.txt 失败；回滚时删除 c.txt 与重写 a.txt 也失败。
final class _RollbackFailingBlobStore implements BlobStore {
  _RollbackFailingBlobStore(this.delegate);

  final BlobStore delegate;
  var _aWrites = 0;

  @override
  Future<List<BlobEntry>> list(String dir) => delegate.list(dir);

  @override
  Future<Uint8List> read(String path) => delegate.read(path);

  @override
  Future<void> writeAtomic(String path, Uint8List bytes) async {
    if (path == 'themes/b.txt') {
      throw StateError('写入失败');
    }
    if (path == 'themes/a.txt' && ++_aWrites > 1) {
      throw StateError('回滚写入失败');
    }
    await delegate.writeAtomic(path, bytes);
  }

  @override
  Future<void> writeFolder(String dir, Map<String, Uint8List> files) =>
      delegate.writeFolder(dir, files);

  @override
  Future<void> delete(String path) async {
    if (path == 'themes/c.txt') {
      throw StateError('回滚删除失败');
    }
    await delegate.delete(path);
  }

  @override
  Future<({int used, int? quota})> usage() => delegate.usage();
}

/// 结构化 restore 恒失败：主恢复与回滚恢复都失败。
final class _FailingStructuredStore implements StructuredStore {
  _FailingStructuredStore(this.delegate);

  final StructuredStore delegate;

  @override
  Future<KvRecord?> read(String key) => delegate.read(key);

  @override
  Future<void> write(
    String key,
    String valueJson, {
    required String domain,
    String? destroyKey,
    DateTime? expireAt,
  }) => delegate.write(
    key,
    valueJson,
    domain: domain,
    destroyKey: destroyKey,
    expireAt: expireAt,
  );

  @override
  Future<void> delete(String key) => delegate.delete(key);

  @override
  Future<List<KvRecord>> readDomain(String domain) =>
      delegate.readDomain(domain);

  @override
  Stream<List<KvRecord>> watchDomain(String domain) =>
      delegate.watchDomain(domain);

  @override
  Future<int> schemaVersion() => delegate.schemaVersion();

  @override
  Future<void> migrate(int toVersion) => delegate.migrate(toVersion);

  @override
  Future<({int used, int? quota})> usage() => delegate.usage();

  @override
  Future<Map<String, Object?>> snapshot() => delegate.snapshot();

  @override
  Future<void> restore(Map<String, Object?> snapshot) async {
    throw StateError('结构化恢复失败');
  }

  @override
  Future<void> deleteExpired() => delegate.deleteExpired();
}

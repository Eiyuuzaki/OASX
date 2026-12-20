import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/store/backup.dart';
import 'package:oasx/store/blob_store/blob.dart';
import 'package:oasx/store/blob_store/blob_store.dart';
import 'package:oasx/store/credential_store/credential_store.dart';
import 'package:oasx/store/structured_store/database.dart';
import 'package:oasx/store/structured_store/drift_store.dart';
import 'package:oasx/store/structured_store/riverpod_storage.dart';
import 'package:oasx/store/structured_store/structured_store.dart';
import 'package:riverpod/experimental/persist.dart';

export 'backup.dart'
    show BackupRestoreException, BackupRestoreReport, BackupService;
export 'blob_store/blob.dart' show createBlobStore, nativeBlobRootPath;
export 'blob_store/blob_store.dart' show BlobEntry, BlobMissing, BlobStore;
export 'cache/memory_cache.dart' show MemoryCache;
export 'credential_store/credential_store.dart' show CredentialStore;
export 'structured_store/structured_store.dart'
    show KvRecord, StorageUnavailable, StructuredStore;

final structuredStoreProvider = Provider<StructuredStore>((ref) {
  final database = OasxDatabase();
  ref.onDispose(database.closeDatabase);
  return DriftStructuredStore(database);
});

/// 大容量素材。原生走文件系统，Web 走 OPFS / IndexedDB，由 `blob.dart` 条件出口
/// 选实现。
final blobStoreProvider = Provider<BlobStore>((ref) => createBlobStore());

/// 秘密值，和结构化存储互不相干。
final credentialStoreProvider = Provider<CredentialStore>(
  (ref) => PlatformCredentialStore(),
);

/// 备份与恢复：这里是唯一同时看结构化域和 Blob 域的地方。
final backupServiceProvider = Provider<BackupService>(
  (ref) => BackupService(
    structured: ref.watch(structuredStoreProvider),
    blobs: ref.watch(blobStoreProvider),
  ),
);

/// Riverpod `persist` 用的存储，映射到 `kv` 表。给 Future 是有意的：`persist`
/// 的首次读取必须排在启动迁移之后，否则会读到迁移前的记录。
final jsonSqlStorageProvider = Provider<Future<Storage<String, String>>>(
  (ref) => ref.watch(storageReadyProvider.future).then(JsonSqlStorage.new),
);

final storageMigrationProvider =
    Provider<Future<void> Function(StructuredStore)?>((ref) => null);

/// 启动门闩：打开数据库、执行调用方提供的迁移、清理过期 KV。失败由 UI 提供重试入口，
/// 见 `docs/openspec/changes/storage-architecture/specs/storage-architecture/spec.md`
/// 「结构化读写必须异步且可失败」。
final storageReadyProvider = FutureProvider<StructuredStore>((ref) async {
  final store = ref.watch(structuredStoreProvider);
  final migrate = ref.watch(storageMigrationProvider);
  await store.schemaVersion();
  await migrate?.call(store);
  await store.deleteExpired();
  return store;
});

import 'dart:async';
import 'dart:js_interop';
import 'dart:js_interop_unsafe';
import 'dart:typed_data';

import 'package:oasx/store/blob_store/blob_store.dart';
import 'package:web/web.dart' as web;

/// Web Blob 实现：优先 OPFS，拿不到时退到 IndexedDB，见
/// `docs/openspec/changes/storage-architecture/design.md`「BlobStore」。
///
/// OPFS 的 `createWritable` 先写临时文件、`close` 时才替换目标，本身就有原子
/// 提交语义；IndexedDB 一条记录一个路径，供不支持 OPFS 的浏览器兜底。
BlobStore createBlobStore() => WebBlobStore();

Future<String> nativeBlobRootPath() async =>
    throw UnsupportedError('当前平台没有原生 Blob 路径');

final class WebBlobStore implements BlobStore {
  Future<_WebBackend>? _backend;

  Future<_WebBackend> _pick() {
    return _backend ??= () async {
      try {
        final root = await web.window.navigator.storage.getDirectory().toDart;
        // OPFS 的目录级提交依赖非标准的 FileSystemHandle.move()；不支持时整块
        // 退到 IndexedDB，否则同一个 BlobStore 会在两个后端之间分裂。
        if (await _supportsFolderCommit(root)) return _OpfsBackend(root);
      } on Object {
        // 落到 IndexedDB。
      }
      return _IndexedDbBackend(await _openDatabase());
    }();
  }

  @override
  Future<List<BlobEntry>> list(String dir) async => (await _pick()).list(dir);

  @override
  Future<Uint8List> read(String path) async => (await _pick()).read(path);

  @override
  Future<void> writeAtomic(String path, Uint8List bytes) async =>
      (await _pick()).write(path, bytes);

  @override
  Future<void> writeFolder(String dir, Map<String, Uint8List> files) async =>
      (await _pick()).writeFolder(dir, files);

  @override
  Future<void> delete(String path) async => (await _pick()).delete(path);

  @override
  Future<({int used, int? quota})> usage() async {
    final estimate = await web.window.navigator.storage.estimate().toDart;
    return (used: estimate.usage, quota: estimate.quota);
  }
}

abstract interface class _WebBackend {
  Future<List<BlobEntry>> list(String dir);
  Future<Uint8List> read(String path);
  Future<void> write(String path, Uint8List bytes);
  Future<void> writeFolder(String dir, Map<String, Uint8List> files);
  Future<void> delete(String path);
}

/// 目录提交能力探针：建一个临时目录，改名成功再删掉。
Future<bool> _supportsFolderCommit(web.FileSystemDirectoryHandle root) async {
  final stamp = DateTime.now().microsecondsSinceEpoch;
  final probe = '.oasx-probe-$stamp';
  final moved = '.oasx-probe-moved-$stamp';
  var created = false;
  try {
    final handle = await root
        .getDirectoryHandle(
          probe,
          web.FileSystemGetDirectoryOptions(create: true),
        )
        .toDart;
    created = true;
    await _moveDirectory(handle, moved);
    await root
        .removeEntry(moved, web.FileSystemRemoveOptions(recursive: true))
        .toDart;
    return true;
  } on Object {
    return false;
  } finally {
    if (created) {
      try {
        await root
            .removeEntry(probe, web.FileSystemRemoveOptions(recursive: true))
            .toDart;
      } on Object {
        // 探针清理失败不影响主流程。
      }
    }
  }
}

/// OPFS 的目录改名（Chromium 的 FileSystemHandle.move）。
Future<void> _moveDirectory(
  web.FileSystemDirectoryHandle handle,
  String name,
) async {
  await (handle as JSObject)
      .callMethod<JSPromise<JSAny?>>('move'.toJS, name.toJS)
      .toDart;
}

/// 分段校验：只收相对路径，拒绝跳出存储根。
List<String> _segments(String blobPath) {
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

final class _OpfsBackend implements _WebBackend {
  _OpfsBackend(this.root);

  final web.FileSystemDirectoryHandle root;

  @override
  Future<List<BlobEntry>> list(String dir) async {
    final target = dir.isEmpty ? root : await _directory(dir, create: false);
    if (target == null) return const [];
    final entries = <BlobEntry>[];
    await _walk(target, dir, entries);
    entries.sort((a, b) => a.path.compareTo(b.path));
    return entries;
  }

  Future<void> _walk(
    web.FileSystemDirectoryHandle dir,
    String prefix,
    List<BlobEntry> entries,
  ) async {
    // package:web 没有暴露目录遍历，只能走 JS 的 entries() 异步迭代器。
    final iterator = (dir as JSObject).callMethod<JSObject>('entries'.toJS);
    while (true) {
      final step =
          (await iterator.callMethod<JSPromise<JSAny?>>('next'.toJS).toDart)!
              as JSObject;
      if (step.getProperty<JSBoolean>('done'.toJS).toDart) break;
      final pair = step.getProperty<JSArray<JSAny?>>('value'.toJS);
      final name = (pair[0] as JSString).toDart;
      final handle = pair[1] as JSObject;
      final childPath = prefix.isEmpty ? name : '$prefix/$name';
      // 目录级提交的临时目录不是数据，见 design.md「BlobStore」。
      if (name.startsWith('.oasx-')) continue;
      if (handle.getProperty<JSString>('kind'.toJS).toDart == 'directory') {
        await _walk(
          handle as web.FileSystemDirectoryHandle,
          childPath,
          entries,
        );
        continue;
      }
      final file = await (handle as web.FileSystemFileHandle).getFile().toDart;
      entries.add(BlobEntry(path: childPath, size: file.size));
    }
  }

  @override
  Future<Uint8List> read(String path) async {
    final handle = await _file(path, create: false);
    if (handle == null) throw BlobMissing(path);
    final file = await handle.getFile().toDart;
    return (await file.arrayBuffer().toDart).toDart.asUint8List();
  }

  @override
  Future<void> write(String path, Uint8List bytes) async {
    final handle = (await _file(path, create: true))!;
    final writable = await handle.createWritable().toDart;
    await writable.write(bytes.toJS).toDart;
    await writable.close().toDart;
  }

  @override
  Future<void> writeFolder(String dir, Map<String, Uint8List> files) async {
    if (dir.isEmpty) {
      throw ArgumentError.value(dir, 'dir', '目录级提交需要非空路径');
    }
    final segments = _segments(dir);
    final parent = (await _directory(
      segments.sublist(0, segments.length - 1).join('/'),
      create: true,
    ))!;
    final name = segments.last;
    final stamp = DateTime.now().microsecondsSinceEpoch;
    final stagingName = '.oasx-staging-$stamp';
    final staging = await parent
        .getDirectoryHandle(
          stagingName,
          web.FileSystemGetDirectoryOptions(create: true),
        )
        .toDart;
    try {
      for (final entry in files.entries) {
        final fileSegments = _segments(entry.key);
        var directory = staging;
        for (final segment in fileSegments.sublist(
          0,
          fileSegments.length - 1,
        )) {
          directory = await directory
              .getDirectoryHandle(
                segment,
                web.FileSystemGetDirectoryOptions(create: true),
              )
              .toDart;
        }
        final handle = await directory
            .getFileHandle(
              fileSegments.last,
              web.FileSystemGetFileOptions(create: true),
            )
            .toDart;
        final writable = await handle.createWritable().toDart;
        await writable.write(entry.value.toJS).toDart;
        await writable.close().toDart;
      }
      final replaced = await _directory(dir, create: false) != null;
      final oldName = '.oasx-old-$stamp';
      if (replaced) {
        final existing = await parent.getDirectoryHandle(name).toDart;
        await _moveDirectory(existing, oldName);
      }
      try {
        await _moveDirectory(staging, name);
      } on Object {
        if (replaced) {
          final old = await parent.getDirectoryHandle(oldName).toDart;
          await _moveDirectory(old, name);
        }
        rethrow;
      }
      if (replaced) {
        await parent
            .removeEntry(oldName, web.FileSystemRemoveOptions(recursive: true))
            .toDart;
      }
    } finally {
      try {
        await parent
            .removeEntry(
              stagingName,
              web.FileSystemRemoveOptions(recursive: true),
            )
            .toDart;
      } on Object {
        // 提交成功后 staging 已经改名，清理失败可以忽略。
      }
    }
  }

  @override
  Future<void> delete(String path) async {
    if (path.isEmpty) {
      final names = <String>[];
      final iterator = (root as JSObject).callMethod<JSObject>('entries'.toJS);
      while (true) {
        final step =
            (await iterator.callMethod<JSPromise<JSAny?>>('next'.toJS).toDart)!
                as JSObject;
        if (step.getProperty<JSBoolean>('done'.toJS).toDart) break;
        final pair = step.getProperty<JSArray<JSAny?>>('value'.toJS);
        names.add((pair[0] as JSString).toDart);
      }
      for (final name in names) {
        await root
            .removeEntry(name, web.FileSystemRemoveOptions(recursive: true))
            .toDart;
      }
      return;
    }
    final segments = _segments(path);
    final parent = await _directory(
      segments.sublist(0, segments.length - 1).join('/'),
      create: false,
    );
    if (parent == null) return;
    final name = segments.last;
    // 目录先整体改名再删，外部看不到「删了一半」的目录。
    try {
      final directory = await parent.getDirectoryHandle(name).toDart;
      final trash = '.oasx-trash-${DateTime.now().microsecondsSinceEpoch}';
      await _moveDirectory(directory, trash);
      await parent
          .removeEntry(trash, web.FileSystemRemoveOptions(recursive: true))
          .toDart;
      return;
    } on Object {
      // 不是目录，按文件处理。
    }
    try {
      await parent
          .removeEntry(name, web.FileSystemRemoveOptions(recursive: true))
          .toDart;
    } on Object catch (error) {
      // 已经不存在：删除是幂等的；其它失败照常抛。
      if ('$error'.contains('NotFoundError')) return;
      rethrow;
    }
  }

  Future<web.FileSystemFileHandle?> _file(
    String blobPath, {
    required bool create,
  }) async {
    final segments = _segments(blobPath);
    final parent = await _directory(
      segments.sublist(0, segments.length - 1).join('/'),
      create: create,
    );
    if (parent == null) return null;
    if (!create) {
      try {
        return await parent.getFileHandle(segments.last).toDart;
      } on Object {
        return null;
      }
    }
    return parent
        .getFileHandle(
          segments.last,
          web.FileSystemGetFileOptions(create: true),
        )
        .toDart;
  }

  Future<web.FileSystemDirectoryHandle?> _directory(
    String dir, {
    required bool create,
  }) async {
    if (dir.isEmpty) return root;
    var handle = root;
    for (final segment in _segments(dir)) {
      try {
        handle = await handle
            .getDirectoryHandle(
              segment,
              web.FileSystemGetDirectoryOptions(create: create),
            )
            .toDart;
      } on Object {
        if (!create) return null;
        rethrow;
      }
    }
    return handle;
  }
}

final class _IndexedDbBackend implements _WebBackend {
  _IndexedDbBackend(this.database);

  final web.IDBDatabase database;

  static const _store = 'blobs';

  @override
  Future<List<BlobEntry>> list(String dir) async {
    final store = database
        .transaction('blobs'.toJS, 'readonly')
        .objectStore(_store);
    final keys = (await _result(store.getAllKeys()))!;
    final values = (await _result(store.getAll()))!;
    final entries = <BlobEntry>[];
    final keyList = (keys as JSArray<JSAny?>).toDart;
    final valueList = (values as JSArray<JSAny?>).toDart;
    for (var index = 0; index < keyList.length; index++) {
      final key = keyList[index];
      if (key is! JSString) continue;
      final path = key.toDart;
      if (dir.isNotEmpty && !path.startsWith('$dir/')) continue;
      final value = valueList[index];
      if (value is! JSUint8Array) continue;
      entries.add(BlobEntry(path: path, size: value.toDart.length));
    }
    entries.sort((a, b) => a.path.compareTo(b.path));
    return entries;
  }

  @override
  Future<Uint8List> read(String path) async {
    _segments(path);
    final store = database
        .transaction('blobs'.toJS, 'readonly')
        .objectStore(_store);
    final value = await _result(store.get(path.toJS));
    if (value is! JSUint8Array) throw BlobMissing(path);
    return value.toDart;
  }

  @override
  Future<void> write(String path, Uint8List bytes) async {
    _segments(path);
    final store = database
        .transaction('blobs'.toJS, 'readwrite')
        .objectStore(_store);
    await _result(store.put(bytes.toJS, path.toJS));
  }

  @override
  Future<void> writeFolder(String dir, Map<String, Uint8List> files) async {
    if (dir.isEmpty) {
      throw ArgumentError.value(dir, 'dir', '目录级提交需要非空路径');
    }
    _segments(dir);
    for (final name in files.keys) {
      _segments(name);
    }
    final prefix = '$dir/';
    final existing = await _keys();
    // 目录内文件与旧版本 key 的删除放在同一个事务里，提交即整目录生效。
    final transaction = database.transaction('blobs'.toJS, 'readwrite');
    final store = transaction.objectStore(_store);
    for (final key in existing) {
      if (key == dir || key.startsWith(prefix)) store.delete(key.toJS);
    }
    for (final entry in files.entries) {
      store.put(entry.value.toJS, '$dir/${entry.key}'.toJS);
    }
    await _transactionDone(transaction);
  }

  Future<List<String>> _keys() async {
    final store = database
        .transaction('blobs'.toJS, 'readonly')
        .objectStore(_store);
    final keys = (await _result(store.getAllKeys()))!;
    return [
      for (final key in (keys as JSArray<JSAny?>).toDart)
        if (key is JSString) key.toDart,
    ];
  }

  @override
  Future<void> delete(String path) async {
    final store = database
        .transaction('blobs'.toJS, 'readwrite')
        .objectStore(_store);
    if (path.isEmpty) {
      await _result(store.clear());
      return;
    }
    _segments(path);
    final keys = (await _result(store.getAllKeys()))!;
    for (final key in (keys as JSArray<JSAny?>).toDart) {
      if (key is! JSString) continue;
      final candidate = key.toDart;
      if (candidate == path || candidate.startsWith('$path/')) {
        await _result(store.delete(candidate.toJS));
      }
    }
  }
}

Future<web.IDBDatabase> _openDatabase() {
  final request = web.window.indexedDB.open('oasx_blobs', 1);
  request.addEventListener(
    'upgradeneeded',
    (web.Event _) {
      (request.result as web.IDBDatabase).createObjectStore('blobs');
    }.toJS,
  );
  return _result(request).then((value) => value! as web.IDBDatabase);
}

/// IndexedDB 事务的提交/失败结果转成 Future。
Future<void> _transactionDone(web.IDBTransaction transaction) {
  final completer = Completer<void>();
  transaction.addEventListener(
    'complete',
    (web.Event _) {
      if (!completer.isCompleted) completer.complete();
    }.toJS,
  );
  void fail(web.Event _) {
    if (!completer.isCompleted) {
      completer.completeError(StateError('IndexedDB 事务失败'));
    }
  }

  transaction.addEventListener('error', fail.toJS);
  transaction.addEventListener('abort', fail.toJS);
  return completer.future;
}

/// IndexedDB 的请求结果转成 Future。
Future<JSAny?> _result(web.IDBRequest request) {
  final completer = Completer<JSAny?>();
  request.addEventListener(
    'success',
    (web.Event _) {
      if (!completer.isCompleted) completer.complete(request.result);
    }.toJS,
  );
  request.addEventListener(
    'error',
    (web.Event _) {
      if (!completer.isCompleted) {
        completer.completeError(StateError('IndexedDB 请求失败'));
      }
    }.toJS,
  );
  return completer.future;
}

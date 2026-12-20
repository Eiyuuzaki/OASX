import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/store/blob_store/blob_path_segment.dart';
import 'package:oasx/store/blob_store/blob_store.dart';
import 'package:oasx/store/blob_store/blob_store_io.dart';

/// 原生 BlobStore：临时写入、原子提交、目录语义与路径校验，见
/// `docs/openspec/changes/storage-architecture/tasks.md` 6.1。
void main() {
  late Directory root;
  late IoBlobStore blobs;

  setUp(() {
    root = Directory.systemTemp.createTempSync('oasx-blobs');
    blobs = IoBlobStore(root: () async => root);
  });
  tearDown(() => root.deleteSync(recursive: true));

  test('写入后可读，list 报出路径和大小', () async {
    await blobs.writeAtomic(
      'themes/user-a/theme.json',
      Uint8List.fromList([1, 2, 3]),
    );
    await blobs.writeAtomic('wallpaper/a.png', Uint8List.fromList([9, 9]));
    expect(await blobs.read('themes/user-a/theme.json'), [1, 2, 3]);
    final entries = await blobs.list('');
    expect(entries.map((e) => e.path), [
      'themes/user-a/theme.json',
      'wallpaper/a.png',
    ]);
    expect(entries.first.size, 3);
    expect(
      (await blobs.list('themes')).single.path,
      'themes/user-a/theme.json',
    );
    expect(await blobs.list('missing'), isEmpty);
  });

  test('丢弃旧的字节，不留下临时文件', () async {
    await blobs.writeAtomic('a.bin', Uint8List.fromList([1]));
    await blobs.writeAtomic('a.bin', Uint8List.fromList([2, 2]));
    expect(await blobs.read('a.bin'), [2, 2]);
    expect(_names(root), ['a.bin']);
  });

  test('delete 幂等，支持整个目录', () async {
    await blobs.writeAtomic('themes/a/x', Uint8List.fromList([1]));
    await blobs.writeAtomic('themes/a/y', Uint8List.fromList([1]));
    await blobs.delete('themes/a');
    expect(await blobs.list('themes'), isEmpty);
    await blobs.delete('themes/a');
  });

  test('读不存在的 Blob 抛 BlobMissing', () async {
    expect(() => blobs.read('nope'), throwsA(isA<BlobMissing>()));
  });

  test('拒绝跳出存储根的路径', () async {
    expect(
      () => blobs.writeAtomic('../escape', Uint8List(1)),
      throwsArgumentError,
    );
    expect(() => blobs.read('a/../../b'), throwsArgumentError);
  });

  test('拒绝反斜杠与盘符路径', () async {
    for (final path in [
      r'..\..\outside',
      r'a\b',
      r'C:\evil',
      'C:/evil',
      'a/C:/b',
    ]) {
      await expectLater(
        blobs.writeAtomic(path, Uint8List(1)),
        throwsArgumentError,
      );
      await expectLater(blobs.read(path), throwsArgumentError);
      expect(_names(root), isEmpty);
    }
  });

  test('拒绝 ADS、保留名与尾部点空格路径', () async {
    for (final path in [
      'themes/foo:stream',
      'a:b:c',
      'con',
      'themes/con.txt',
      'PRN.log',
      'aux',
      'nul.dat',
      r'CLOCK$',
      'COM1',
      'com0.txt',
      'lpt9.log',
      'name.',
      'themes/name ',
    ]) {
      await expectLater(
        blobs.writeAtomic(path, Uint8List(1)),
        throwsArgumentError,
        reason: path,
      );
      expect(_names(root), isEmpty, reason: path);
    }
  });

  test('分段规则不误伤普通名称', () {
    for (final segment in ['a.b', 'com10', 'auxiliary', 'a b', '.hidden']) {
      expect(isValidBlobPathSegment(segment), isTrue, reason: segment);
    }
    for (final segment in ['', '.', '..', r'a\b', 'foo:stream']) {
      expect(isValidBlobPathSegment(segment), isFalse, reason: segment);
    }
  });

  test('usage 汇总已用字节', () async {
    await blobs.writeAtomic('a', Uint8List(10));
    await blobs.writeAtomic('b/c', Uint8List(5));
    final usage = await blobs.usage();
    expect(usage.used, 15);
    expect(usage.quota, isNull);
  });

  test('writeFolder 整目录提交，替换旧版本且不留临时目录', () async {
    await blobs.writeFolder('themes/user-a', {
      'theme.json': Uint8List.fromList([1]),
      'assets/logo.png': Uint8List.fromList([2, 2]),
    });
    expect(await blobs.read('themes/user-a/theme.json'), [1]);
    expect(await blobs.read('themes/user-a/assets/logo.png'), [2, 2]);

    await blobs.writeFolder('themes/user-a', {
      'theme.json': Uint8List.fromList([3]),
    });
    expect(await blobs.read('themes/user-a/theme.json'), [3]);
    expect(
      () => blobs.read('themes/user-a/assets/logo.png'),
      throwsA(isA<BlobMissing>()),
    );
    expect(_names(root), ['themes']);
  });

  test('writeFolder 失败时旧版本保持完整', () async {
    await blobs.writeFolder('themes/user-a', {
      'theme.json': Uint8List.fromList([1]),
    });
    await expectLater(
      blobs.writeFolder('themes/user-a', {
        'theme.json': Uint8List.fromList([2]),
        '../escape': Uint8List.fromList([3]),
      }),
      throwsArgumentError,
    );
    expect(await blobs.read('themes/user-a/theme.json'), [1]);
    expect(_names(root), ['themes']);
  });

  test('writeFolder 拒绝空目录与非法子路径', () async {
    expect(
      () => blobs.writeFolder('', {'a': Uint8List(1)}),
      throwsArgumentError,
    );
    expect(
      () => blobs.writeFolder('themes/a', {'x/../../y': Uint8List(1)}),
      throwsArgumentError,
    );
    expect(await blobs.list('themes'), isEmpty);
  });

  test('目录级提交的临时目录不出现在 list 里', () async {
    await blobs.writeFolder('themes/a', {'theme.json': Uint8List(1)});
    Directory('${root.path}/.oasx-staging-1').createSync(recursive: true);
    File('${root.path}/.oasx-staging-1/x').writeAsBytesSync([1]);
    expect((await blobs.list('')).map((entry) => entry.path), [
      'themes/a/theme.json',
    ]);
  });
}

List<String> _names(Directory root) => root
    .listSync()
    .map(
      (entity) => entity.uri.pathSegments.where((part) => part.isNotEmpty).last,
    )
    .toList();

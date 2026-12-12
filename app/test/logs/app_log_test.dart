import 'dart:convert';
import 'dart:io';

import 'package:flutter/foundation.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/logs/app_log.dart';
import 'package:oasx/logs/native_log_files.dart';
import 'package:path/path.dart' as p;

void main() {
  late Directory directory;
  late AppLogFiles files;
  final now = DateTime.utc(2026, 12, 12);

  setUp(() async {
    directory = await Directory.systemTemp.createTemp('oasx-log');
    files = AppLogFiles(directory: () async => directory);
  });
  tearDown(() => directory.delete(recursive: true));

  test(
    'settings source and credentials stay out of every log output',
    () async {
      final console = <String>[];
      var exported = '';
      final log = AppLog(
        files: files,
        clock: () => now,
        console: console.add,
        save: (name, bytes) async {
          expect(name, 'oasx-2026-12-12.txt');
          exported = utf8.decode(bytes);
          return Uri.file(name);
        },
      );
      const source = '{"value":"fixture-disallowed-plaintext",}';
      log.record(
        AppEvent.appearanceReadFailed,
        error: const FormatException('Unexpected character', source, 39),
        stack: StackTrace.fromString('first\nsecond'),
      );
      log.record(
        AppEvent.frameworkError,
        error: StateError('Authorization: Bearer fake-credential\npassword=42'),
        stack: StackTrace.fromString('first\r\nsecond'),
      );

      expect(await log.export(), LogExport.saved);
      final stored = await File(p.join(directory.path, '2026-12-12.txt'))
          .readAsString();
      expect(exported, stored);
      expect(const LineSplitter().convert(exported), console);
      expect(console, hasLength(2));
      expect(console.first, contains('error=FormatException'));
      expect(console.first, contains('offset=39'));
      expect(console.last, contains(r'first\nsecond'));
      expect(console.last, contains('Bearer •••'));
      expect(console.last, contains('password=•••'));
      expect(stored, isNot(contains('fixture-disallowed-plaintext')));
      expect(stored, isNot(contains('fake-credential')));
    },
  );

  test(
    'bounds multibyte records and masks a PEM block cut off by the limit',
    () async {
      final console = <String>[];
      final log = AppLog(files: files, clock: () => now, console: console.add);
      log.record(
        AppEvent.frameworkError,
        error: StateError(
          'before\n-----BEGIN PRIVATE KEY-----\n${'秘密' * 9000}',
        ),
        stack: StackTrace.fromString(List.filled(4, '🙂' * 950).join('\n')),
      );
      await files.read();
      final line = console.single;
      expect(line, contains('before'));
      expect(line, isNot(contains('秘密')));
      expect(line, contains('<私钥已隐藏>'));
      expect(line, endsWith('…'));
      expect(
        utf8.encode('$line\n').length,
        lessThanOrEqualTo(AppLog.maxRecordBytes),
      );
      expect(utf8.decode(utf8.encode(line)), line);
    },
  );

  test(
    'original Flutter and platform handlers run if logging throws or reenters',
    () async {
      final dispatcher = PlatformDispatcher.instance;
      final oldFlutter = FlutterError.onError;
      final oldPlatform = dispatcher.onError;
      addTearDown(() {
        FlutterError.onError = oldFlutter;
        dispatcher.onError = oldPlatform;
      });
      final seen = <FlutterErrorDetails>[];
      final nested = FlutterErrorDetails(
        exception: StateError('nested fixture'),
      );
      final error = _BrokenDescription(() => FlutterError.onError!(nested));
      final stack = StackTrace.current;
      final outer = FlutterErrorDetails(exception: error, stack: stack);
      var returnValue = false;

      FlutterError.onError = seen.add;
      dispatcher.onError = (received, trace) {
        expect(received, same(error));
        expect(trace, same(stack));
        return returnValue;
      };
      AppLog(
        files: files,
        clock: () => now,
        console: (_) => throw StateError('console fixture unavailable'),
      ).installErrorHandlers();

      FlutterError.onError!(outer);
      expect(seen, [same(nested), same(outer)]);
      expect(dispatcher.onError!(error, stack), isFalse);
      returnValue = true;
      expect(dispatcher.onError!(error, stack), isTrue);
      await files.read();
    },
  );

  test(
    'latest unpersisted error survives normal writes and the memory limit',
    () async {
      var unavailable = true;
      files = AppLogFiles(
        directory: () async {
          if (unavailable) throw const FileSystemException('offline fixture');
          return directory;
        },
      );
      var exported = '';
      final log = AppLog(
        files: files,
        clock: () => now,
        console: (_) {},
        save: (name, bytes) async {
          expect(name, 'oasx-2026-12-12-session.txt');
          exported = utf8.decode(bytes);
          return Uri.file(name);
        },
      );
      log.record(AppEvent.platformError, error: StateError('current fault'));
      await files.read();
      expect(log.fileFailed.value, isTrue);
      unavailable = false;
      for (var i = 0; i <= AppLog.historyLimit; i++) {
        log.record(AppEvent.appearanceLoaded);
      }
      expect(await log.export(), LogExport.savedFromMemory);
      expect(log.fileFailed.value, isFalse);
      expect(exported, contains('current fault'));
      expect(
        const LineSplitter().convert(exported),
        hasLength(AppLog.historyLimit),
      );
    },
  );
}

class _BrokenDescription implements Exception {
  const _BrokenDescription(this.report);
  final void Function() report;

  @override
  String toString() {
    report();
    throw StateError('description fixture unavailable');
  }
}

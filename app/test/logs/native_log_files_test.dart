import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/logs/native_log_files.dart';
import 'package:path/path.dart' as p;

void main() {
  late Directory directory;
  late AppLogFiles files;
  final day = DateTime.utc(2026, 12, 12);
  const action = '2026-12-12T00:00:00.000Z info startupStarted';
  const warning =
      '2026-12-12T00:01:00.000Z warning appearanceReadFailed | error=FormatException';
  const failure =
      '2026-12-12T00:02:00.000Z error platformError | error=StateError';

  setUp(() async {
    directory = await Directory.systemTemp.createTemp('oasx-log-files');
    files = AppLogFiles(directory: () async => directory);
  });
  tearDown(() => directory.delete(recursive: true));

  test(
    'removes dates strictly older than seven days on start and rollover',
    () async {
      final expired = File(p.join(directory.path, '2026-12-04.txt'));
      final boundary = File(p.join(directory.path, '2026-12-05.txt'));
      final other = File(p.join(directory.path, 'unrelated.txt'));
      for (final file in [expired, boundary, other]) {
        await file.writeAsString('$action\n');
      }
      expect(await files.write(day, warning), isTrue);
      expect(expired.existsSync(), isFalse);
      expect(boundary.existsSync(), isTrue);
      expect(
        await files.write(day.add(const Duration(days: 1)), action),
        isTrue,
      );
      expect(boundary.existsSync(), isFalse);
      expect(other.existsSync(), isTrue);
    },
  );

  test('exports the complete latest fault day even after restarting on a newer day', () async {
    await files.write(day, action);
    await files.write(day, warning);
    files = AppLogFiles(directory: () async => directory);
    await files.write(day.add(const Duration(days: 1)), action);
    final exported = await files.read();
    expect(exported?.day, '2026-12-12');
    expect(utf8.decode(exported!.bytes), '$action\n$warning\n');
    await files.write(day.add(const Duration(days: 1)), failure);
    expect((await files.read())?.day, '2026-12-13');
  });

  test('exports the newest nonempty file when no error was written', () async {
    await files.write(day, action);
    await File(p.join(directory.path, '2026-12-13.txt')).create();
    expect((await files.read())?.day, '2026-12-12');
  });

  test(
    'exports complete records from a fault file with an interrupted append',
    () async {
      final faultFile = File(p.join(directory.path, '2026-12-12.txt'));
      final records = utf8.encode('$action\n$failure\n');
      await faultFile.writeAsBytes([...records, ...utf8.encode('未').take(2)]);
      await files.write(day.add(const Duration(days: 1)), action);

      final exported = await files.read();
      expect(exported?.day, '2026-12-12');
      expect(exported?.bytes, records);
    },
  );

  test('caps the file, retains the latest error and replaces it with a newer error', () async {
    final file = File(p.join(directory.path, '2026-12-12.txt'));
    final padding = '日' * 5000;
    final fillers = List.filled(69, padding).join('\n');
    await file.writeAsString('$warning\n$fillers\n');
    expect(await files.write(day, action), isTrue);
    expect(await file.length(), lessThanOrEqualTo(AppLogFiles.maxFileBytes));
    expect((await file.readAsLines()).first, warning);
    expect((await file.readAsLines()).last, action);
    expect(await files.write(day, failure), isTrue);
    await files.write(day, padding);
    final lines = await file.readAsLines();
    expect(lines, contains(failure));
    expect(lines, isNot(contains(warning)));
    expect(await file.length(), lessThanOrEqualTo(AppLogFiles.maxFileBytes));
  });
}

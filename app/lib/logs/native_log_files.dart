import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:path/path.dart' as p;
import 'package:path_provider/path_provider.dart';

typedef LogFile = ({String day, Uint8List bytes});

class AppLogFiles {
  AppLogFiles({Future<Directory> Function()? directory})
    : _directory = directory ?? _defaultDirectory;

  static const maxFileBytes = 1024 * 1024;
  static final _fileName = RegExp(r'^(\d{4}-\d{2}-\d{2})\.txt$');
  static final _errorLine = RegExp(
    r'^\S+ (warning|error) \w+ \| error=',
    multiLine: true,
  );

  final Future<Directory> Function() _directory;
  Future<void> _tail = Future<void>.value();
  int _pending = 0;
  String? _lastDay;

  Future<bool> write(DateTime time, String line) async {
    if (_pending == 256) return false;
    _pending++;
    try {
      await _serialize(() async {
        final directory = await _directory();
        await directory.create(recursive: true);
        final day = _day(time);
        final newDay = _lastDay != day;
        if (newDay) {
          final cutoff = _day(time.subtract(const Duration(days: 7)));
          await for (final file in _files(directory)) {
            if (p.basenameWithoutExtension(file.path).compareTo(cutoff) < 0) {
              await file.delete();
            }
          }
        }
        final file = File(p.join(directory.path, '$day.txt'));
        final bytes = utf8.encode('$line\n');
        final size = await file.exists() ? await file.length() : 0;
        if (size == 0 || (!newDay && size + bytes.length <= maxFileBytes)) {
          await file.writeAsBytes(bytes, mode: FileMode.append, flush: true);
        } else {
          await _appendOrTrim(file, size, line, bytes);
        }
        _lastDay = day;
      });
      return true;
    } on Exception {
      _lastDay = null;
      return false;
    } finally {
      _pending--;
    }
  }

  Future<LogFile?> read() => _serialize(() async {
    try {
      final directory = await _directory();
      if (!await directory.exists()) return null;
      final files = await _files(directory).toList();
      files.sort((a, b) => p.basename(b.path).compareTo(p.basename(a.path)));
      LogFile? latest;
      for (final file in files) {
        try {
          if (await file.length() > maxFileBytes) continue;
          final bytes = await file.readAsBytes();
          final end = bytes.lastIndexOf(0x0A) + 1;
          if (end == 0) continue;
          final complete = Uint8List.sublistView(bytes, 0, end);
          final result = (
            day: p.basenameWithoutExtension(file.path),
            bytes: complete,
          );
          if (_errorLine.hasMatch(
            utf8.decode(complete, allowMalformed: true),
          )) {
            return result;
          }
          latest ??= result;
        } on FileSystemException {
          continue;
        }
      }
      return latest;
    } on Exception {
      return null;
    }
  });

  Future<T> _serialize<T>(Future<T> Function() operation) {
    final result = _tail.then((_) => operation());
    _tail = result.then<void>((_) {}, onError: (Object _, StackTrace _) {});
    return result;
  }

  Stream<File> _files(Directory directory) => directory
      .list(followLinks: false)
      .where(
        (item) => item is File && _fileName.hasMatch(p.basename(item.path)),
      )
      .cast<File>();

  static String _day(DateTime time) =>
      time.toUtc().toIso8601String().split('T').first;

  static Future<Directory> _defaultDirectory() async => Directory(
    p.join((await getApplicationSupportDirectory()).path, 'app-logs'),
  );

  static Future<void> _appendOrTrim(
    File file,
    int size,
    String line,
    Uint8List bytes,
  ) async {
    final original = utf8.decode(
      await file.readAsBytes(),
      allowMalformed: true,
    );
    if (original.endsWith('\n') && size + bytes.length <= maxFileBytes) {
      await file.writeAsBytes(bytes, mode: FileMode.append, flush: true);
      return;
    }
    final lines = original.split('\n')..removeLast();
    final keepError = _errorLine.hasMatch(line)
        ? -1
        : lines.lastIndexWhere(_errorLine.hasMatch);
    var remaining = maxFileBytes - bytes.length;
    if (keepError >= 0) remaining -= utf8.encode(lines[keepError]).length + 1;
    final recent = <String>[];
    var first = lines.length;
    for (var i = lines.length - 1; i >= 0; i--) {
      if (i == keepError) {
        recent.add(lines[i]);
        first = i;
        continue;
      }
      final lineBytes = utf8.encode(lines[i]).length + 1;
      if (lineBytes > remaining) break;
      recent.add(lines[i]);
      first = i;
      remaining -= lineBytes;
    }
    final kept = [
      if (keepError >= 0 && keepError < first) lines[keepError],
      ...recent.reversed,
      line,
    ];
    final temporary = File('${file.path}.tmp');
    await temporary.writeAsString('${kept.join('\n')}\n', flush: true);
    await temporary.rename(file.path);
  }
}

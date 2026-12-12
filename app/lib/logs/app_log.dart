import 'dart:async';
import 'dart:collection';
import 'dart:convert';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/logs/log_redaction.dart';
import 'package:oasx/logs/native_log_files.dart'
    if (dart.library.js_interop) 'package:oasx/logs/web_log_files.dart';

final appLogProvider = Provider<AppLog>((ref) => AppLog());

enum AppLogLevel { info, warning, error }

enum AppEvent {
  startupStarted(AppLogLevel.info),
  startupInitialized(AppLogLevel.info),
  appearanceLoaded(AppLogLevel.info),
  appearanceReadFailed(AppLogLevel.warning),
  frameworkError(AppLogLevel.error),
  platformError(AppLogLevel.error);

  const AppEvent(this.level);
  final AppLogLevel level;
}

enum LogExport { saved, savedFromMemory, downloadRequested, cancelled }

class AppLog {
  AppLog({
    AppLogFiles? files,
    DateTime Function()? clock,
    void Function(String)? console,
    Future<Uri?> Function(String, Uint8List)? save,
  }) : _files = files ?? AppLogFiles(),
       _clock = clock ?? DateTime.now,
       _console = console ?? debugPrint,
       _save = save ?? _saveFile;

  static const historyLimit = 256;
  static const maxRecordBytes = 16 * 1024;
  static final _privateKey = RegExp(
    r'-----BEGIN [^-\r\n]*PRIVATE KEY-----[\s\S]*?'
    r'(?:-----END [^-\r\n]*PRIVATE KEY-----|$)',
  );
  static final _ansi = RegExp(r'\x1B\[[0-9;?]*[ -/]*[@-~]');

  final AppLogFiles _files;
  final DateTime Function() _clock;
  final void Function(String) _console;
  final Future<Uri?> Function(String, Uint8List) _save;
  final _history = ListQueue<String>();
  final _fileFailed = ValueNotifier(false);
  String? _pendingError;
  bool _recording = false;

  ValueListenable<bool> get fileFailed => _fileFailed;

  void installErrorHandlers() {
    final flutter = FlutterError.onError;
    FlutterError.onError = (details) {
      record(
        AppEvent.frameworkError,
        error: details.exception,
        stack: details.stack,
      );
      flutter?.call(details);
    };
    final dispatcher = PlatformDispatcher.instance;
    final platform = dispatcher.onError;
    dispatcher.onError = (error, stack) {
      record(AppEvent.platformError, error: error, stack: stack);
      return platform?.call(error, stack) ?? false;
    };
  }

  void record(AppEvent event, {Object? error, StackTrace? stack}) {
    if (_recording) return;
    _recording = true;
    try {
      final now = _clock().toUtc();
      final text = StringBuffer(
        '${now.toIso8601String()} ${event.level.name} ${event.name}',
      );
      if (error != null) {
        final type = _field(() => error.runtimeType.toString(), 128);
        final message = event == AppEvent.appearanceReadFailed
            ? '外观设置读取失败${error is FormatException && error.offset != null ? ' (offset=${error.offset})' : ''}'
            : _field(error.toString, 4 * 1024);
        text.write(' | error=$type | message=$message');
        if (stack != null) {
          text.write(' | stack=${_field(stack.toString, 11 * 1024)}');
        }
      }
      final line = text.toString();
      if (!kIsWeb && error != null) _pendingError = line;
      if (_history.length == historyLimit) {
        if (identical(_history.first, _pendingError)) {
          final pinned = _history.removeFirst();
          _history
            ..removeFirst()
            ..addFirst(pinned);
        } else {
          _history.removeFirst();
        }
      }
      _history.addLast(line);
      if (!kIsWeb) unawaited(_persist(now, line));
      _console(line);
      // 日志失败时，继续执行原错误处理器。
      // ignore: avoid_catching_errors
    } on Object {
      return;
    } finally {
      _recording = false;
    }
  }

  Future<void> _persist(DateTime now, String line) async {
    try {
      final written = await _files.write(now, line);
      if (written && identical(_pendingError, line)) _pendingError = null;
      _fileFailed.value = !written;
      // ignore: avoid_catching_errors
    } on Object {
      _fileFailed.value = true;
    }
  }

  Future<LogExport> export() async {
    final file = kIsWeb ? null : await _files.read();
    final useMemory = file == null || _pendingError != null;
    final day = _clock().toUtc().toIso8601String().split('T').first;
    final name = useMemory ? 'oasx-$day-session.txt' : 'oasx-${file.day}.txt';
    final bytes = useMemory
        ? utf8.encode(_history.map((line) => '$line\n').join())
        : file.bytes;
    final result = await _save(name, bytes);
    if (kIsWeb) return LogExport.downloadRequested;
    if (result == null) return LogExport.cancelled;
    return useMemory ? LogExport.savedFromMemory : LogExport.saved;
  }

  static Future<Uri?> _saveFile(String name, Uint8List bytes) =>
      FilePicker.saveFile(fileName: name, bytes: bytes, mimeType: 'text/plain');

  static String _field(String Function() describe, int maxBytes) {
    String source;
    try {
      source = describe();
      // ignore: avoid_catching_errors
    } on Object {
      return '<无法生成描述>';
    }
    if (source.length > 16000) {
      final end = source.lastIndexOf('\n', 15999);
      source = end < 0 ? '<内容过长>' : '${source.substring(0, end)}\n<内容过长>';
    }
    final lines = source
        .replaceAll(_ansi, '')
        .replaceAll('\r\n', '\n')
        .replaceAll('\r', '\n')
        .replaceAll(_privateKey, '<私钥已隐藏>')
        .split('\n')
        .map((line) => line.length > maxLineLength ? '<行过长>' : line);
    final safe = redactDiagnostics(lines.join('\n'))
        .replaceAll(r'\', r'\\')
        .replaceAll('\n', r'\n')
        .replaceAll('\u0085', r'\u0085')
        .replaceAll('\u2028', r'\u2028')
        .replaceAll('\u2029', r'\u2029');
    if (utf8.encode(safe).length <= maxBytes) return safe;
    final truncated = StringBuffer();
    var available = maxBytes - 3;
    for (final rune in safe.runes) {
      final char = String.fromCharCode(rune);
      available -= utf8.encode(char).length;
      if (available < 0) break;
      truncated.write(char);
    }
    return '$truncated…';
  }
}

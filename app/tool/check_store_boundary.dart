import 'dart:io';

import 'package:analyzer/dart/analysis/utilities.dart';
import 'package:analyzer/dart/ast/ast.dart';
import 'package:path/path.dart' as p;

const _facade = 'lib/store/store.dart';
const _facadeUri = 'package:oasx/store/store.dart';
const _storePrefix = 'lib/store/';
const _storeDependencies = {
  'archive',
  'drift',
  'drift_flutter',
  'flutter_riverpod',
  'flutter_secure_storage',
  'path',
  'path_provider',
  'riverpod',
  'web',
};
const _driftFiles = {
  'lib/store/structured_store/database.dart',
  'lib/store/structured_store/database.g.dart',
  'lib/store/structured_store/drift_store.dart',
  'lib/store/structured_store/tables.dart',
};

void main() {
  final app = Directory.fromUri(Platform.script.resolve('../')).absolute;
  final pubspec = File(p.join(app.path, 'pubspec.yaml'));
  if (!pubspec.existsSync()) {
    stderr.writeln('Expected app pubspec at ${pubspec.path}');
    exitCode = 1;
    return;
  }
  final violations = checkStoreBoundary(app);
  for (final violation in violations) {
    stderr.writeln(violation);
  }
  if (violations.isNotEmpty) exitCode = 1;
}

List<String> checkStoreBoundary(Directory app) {
  final violations = <String>[];
  for (final area in ['lib', 'test', 'tool', 'web']) {
    final directory = Directory(p.join(app.path, area));
    if (!directory.existsSync()) {
      violations.add('$area missing_scan_dir');
      continue;
    }
    for (final file
        in directory
            .listSync(recursive: true, followLinks: false)
            .whereType<File>()
            .where((file) => file.path.endsWith('.dart'))) {
      final from = p.split(p.relative(file.path, from: app.path)).join('/');
      final parsed = parseString(
        content: file.readAsStringSync(),
        path: file.path,
        throwIfDiagnostics: false,
      );
      for (final error in parsed.errors) {
        final line = parsed.lineInfo.getLocation(error.offset).lineNumber;
        violations.add('$from:$line parse_error ${error.message}');
      }
      for (final directive in parsed.unit.directives) {
        if (from == _facade &&
            directive is ExportDirective &&
            !directive.combinators.any(
              (combinator) => combinator is ShowCombinator,
            )) {
          final line = parsed.lineInfo.getLocation(directive.offset).lineNumber;
          violations.add(
            '$from:$line store_explicit_export ${directive.toSource()}',
          );
        }
        for (final literal in _uris(directive)) {
          final value = literal.stringValue;
          final uri = value == null ? null : Uri.tryParse(value);
          if (uri == null) continue;
          final rule = _checkDirective(app, file, from, directive, uri);
          if (rule == null) continue;
          final line = parsed.lineInfo.getLocation(literal.offset).lineNumber;
          violations.add('$from:$line $rule $value');
        }
      }
    }
  }
  return violations..sort();
}

Iterable<StringLiteral> _uris(Directive directive) sync* {
  if (directive is NamespaceDirective) {
    yield directive.uri;
    for (final branch in directive.configurations) {
      yield branch.uri;
    }
  } else if (directive is PartDirective) {
    yield directive.uri;
  } else if (directive is PartOfDirective && directive.uri != null) {
    yield directive.uri!;
  }
}

String? _checkDirective(
  Directory app,
  File file,
  String from,
  Directive directive,
  Uri uri,
) {
  final fromStore = from.startsWith(_storePrefix);
  if (uri.scheme == 'dart') return null;

  if (uri.scheme == 'package' && uri.pathSegments.firstOrNull != 'oasx') {
    final package = uri.pathSegments.firstOrNull;
    if (fromStore && !_storeDependencies.contains(package)) {
      return 'store_dependency';
    }
    if (from.startsWith('lib/') &&
        (package == 'drift' || package == 'drift_flutter') &&
        !_driftFiles.contains(from)) {
      return 'store_drift_internal';
    }
    return null;
  }

  final String to;
  if (uri.scheme == 'package') {
    to = p.posix.normalize('lib/${uri.pathSegments.skip(1).join('/')}');
  } else {
    final target = file.absolute.uri.resolveUri(uri);
    if (target.scheme != 'file') {
      return fromStore ? 'store_dependency' : null;
    }
    to = p
        .split(p.relative(target.toFilePath(), from: app.absolute.path))
        .join('/');
  }

  final toStore = to.startsWith(_storePrefix);
  if (fromStore) {
    if (!toStore) return 'store_dependency';
    final fromDomain = _domain(from);
    final toDomain = _domain(to);
    if (fromDomain != null &&
        fromDomain != toDomain &&
        (fromDomain == 'common' || toDomain != 'common')) {
      return 'store_internal_dependency';
    }
  } else if (toStore) {
    if (directive is ImportDirective &&
        (uri.toString() == _facadeUri || from.startsWith('test/store/'))) {
      return null;
    }
    return 'store_facade_import';
  }
  return null;
}

String? _domain(String file) {
  final parts = file.substring(_storePrefix.length).split('/');
  return parts.length > 1 ? parts.first : null;
}

import 'dart:io';
import 'dart:isolate';

Future<void> main() async {
  final app = Directory.fromUri(Platform.script.resolve('../')).absolute;
  final web = Directory('${app.path}/web')..createSync(recursive: true);
  final library = await Isolate.resolvePackageUri(
    Uri.parse('package:drift/drift.dart'),
  );
  if (library == null) {
    throw StateError('请先运行 flutter pub get');
  }
  final drift = library.resolve('../');
  final sources = [
    drift.resolve('drift_worker.js'),
    drift.resolve('extension/devtools/build/sqlite3.wasm'),
  ];
  final destinations = ['drift_worker.js', 'sqlite3.wasm'];
  for (var i = 0; i < sources.length; i++) {
    final source = File.fromUri(sources[i]);
    if (!source.existsSync()) {
      throw StateError('Missing source file: ${source.path}');
    }
    await source.copy('${web.path}/${destinations[i]}');
  }
}

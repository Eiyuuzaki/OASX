import 'dart:typed_data';

typedef LogFile = ({String day, Uint8List bytes});

class AppLogFiles {
  Future<bool> write(DateTime time, String line) async => false;

  Future<LogFile?> read() async => null;
}

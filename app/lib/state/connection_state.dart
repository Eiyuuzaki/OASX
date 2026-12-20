import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:oasx/store/store.dart';
import 'package:riverpod/experimental/persist.dart';

/// OAS 地址。通过 Riverpod `persist` 持久化，恢复前默认为空。
class ConnectionController extends Notifier<String> {
  @override
  String build() {
    persist(
      ref.watch(jsonSqlStorageProvider),
      key: 'connection.oas_address',
      encode: (address) => address,
      decode: (encoded) => encoded,
      options: const StorageOptions(destroyKey: '1'),
    );
    return '';
  }

  Future<void> setAddress(String address) async {
    state = address.trim();
  }
}

final connectionAddressProvider =
    NotifierProvider<ConnectionController, String>(ConnectionController.new);

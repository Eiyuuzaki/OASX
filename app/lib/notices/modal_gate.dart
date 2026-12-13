import 'dart:async';

final class ModalCancelled implements Exception {
  const ModalCancelled();
}

final class ModalPermit {
  const ModalPermit(this.owner, this._token);

  final String owner;
  final Object _token;
}

final class ModalGate {
  ModalPermit? _held;
  final List<_Waiter> _queue = [];

  Future<ModalPermit> acquire(String owner) {
    if (_held?.owner == owner ||
        _queue.any((waiter) => waiter.owner == owner)) {
      throw StateError('该 owner 已有模态许可请求');
    }
    if (_held == null) {
      final permit = ModalPermit(owner, Object());
      _held = permit;
      return Future.value(permit);
    }
    final waiter = _Waiter(owner);
    _queue.add(waiter);
    return waiter.completer.future;
  }

  void cancel(String owner) {
    final index = _queue.indexWhere((waiter) => waiter.owner == owner);
    if (index == -1) return;
    _queue.removeAt(index).completer.completeError(const ModalCancelled());
  }

  void release(ModalPermit permit) {
    if (!identical(_held?._token, permit._token)) return;
    if (_queue.isEmpty) {
      _held = null;
      return;
    }
    final waiter = _queue.removeAt(0);
    final next = ModalPermit(waiter.owner, Object());
    _held = next;
    waiter.completer.complete(next);
  }
}

final class _Waiter {
  _Waiter(this.owner);

  final String owner;
  final completer = Completer<ModalPermit>();
}

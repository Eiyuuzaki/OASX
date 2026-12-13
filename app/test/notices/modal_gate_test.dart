import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:oasx/notices/modal_gate.dart';

void main() {
  test('授予后 await 恢复前 owner 退出，finally 释放许可供下一位使用', () async {
    final gate = ModalGate();
    final first = await gate.acquire('first');
    var alive = true;
    var shown = false;
    Future<void> waitAndShow() async {
      final permit = await gate.acquire('leaving');
      try {
        if (!alive) return;
        shown = true;
      } finally {
        gate.release(permit);
      }
    }

    final waiting = waitAndShow();
    final next = gate.acquire('next');
    gate.release(first);
    alive = false;
    gate.cancel('leaving');
    await waiting;
    expect(shown, isFalse);
    final permit = await next;
    expect(permit.owner, 'next');
    gate.release(permit);
  });

  test('许可按 FIFO 顺序交接', () async {
    final gate = ModalGate();
    final a = await gate.acquire('a');
    final bFuture = gate.acquire('b');
    final cFuture = gate.acquire('c');
    gate.release(a);
    final b = await bFuture;
    expect(b.owner, 'b');
    gate.release(b);
    final c = await cFuture;
    expect(c.owner, 'c');
    gate.release(c);
  });

  test('取消等待者后继续授予队首，旧许可不能释放新许可', () async {
    final gate = ModalGate();
    final a = await gate.acquire('a');
    final cancelled = gate.acquire('cancelled');
    final bFuture = gate.acquire('b');
    gate.cancel('cancelled');
    await expectLater(cancelled, throwsA(isA<ModalCancelled>()));
    gate.release(a);
    final b = await bFuture;
    gate.release(a);
    final cFuture = gate.acquire('c');
    var completed = false;
    unawaited(cFuture.then((_) => completed = true));
    await Future<void>.delayed(Duration.zero);
    expect(completed, isFalse);
    gate.release(b);
    expect((await cFuture).owner, 'c');
  });

  test('owner 不能重复申请，异常 finally 释放后队首继续', () async {
    final gate = ModalGate();
    final first = await gate.acquire('first');
    expect(() => gate.acquire('first'), throwsStateError);
    final waiting = gate.acquire('waiting');

    Future<void> failWhileHolding() async {
      try {
        await Future<void>.error(StateError('dialog failed'));
      } finally {
        gate.release(first);
      }
    }

    await expectLater(failWhileHolding(), throwsStateError);

    final permit = await waiting;
    expect(permit.owner, 'waiting');
    gate.release(permit);
  });
}

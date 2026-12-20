import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'package:oasx/state/connection_state.dart';
import 'package:oasx/ui/common/layout/independent_layout.dart';

@RoutePage()
class SetupPage extends ConsumerStatefulWidget {
  const SetupPage({super.key, this.fromConnection = false});

  static const path = '/setup';

  final bool fromConnection;

  @override
  ConsumerState<SetupPage> createState() => _SetupPageState();
}

class _SetupPageState extends ConsumerState<SetupPage> {
  final _form = GlobalKey<FormState>();
  late final TextEditingController _address;
  bool _edited = false;

  @override
  void initState() {
    super.initState();
    _address = TextEditingController(text: ref.read(connectionAddressProvider));
  }

  @override
  void dispose() {
    _address.dispose();
    super.dispose();
  }

  Future<void> _complete() async {
    if (!_form.currentState!.validate()) return;
    final text = _address.text.trim();
    if (text.isNotEmpty) {
      await ref.read(connectionAddressProvider.notifier).setAddress(text);
    }
    if (!mounted) return;
    final router = context.router.root;
    if (widget.fromConnection && router.canPop()) {
      router.pop();
    } else {
      router.replacePath('/');
    }
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(connectionAddressProvider, (_, address) {
      if (!_edited && _address.text != address) {
        _address.text = address;
      }
    });
    return IndependentLayout(
      title: '首次配置',
      content: Form(
        key: _form,
        child: TextFormField(
          controller: _address,
          keyboardType: TextInputType.url,
          onChanged: (_) => _edited = true,
          onFieldSubmitted: (_) => _complete(),
          validator: (value) =>
              widget.fromConnection && (value == null || value.trim().isEmpty)
              ? '请输入 OAS 地址'
              : null,
          decoration: const InputDecoration(
            labelText: 'OAS 地址',
            border: OutlineInputBorder(),
          ),
        ),
      ),
      action: FilledButton(
        onPressed: _complete,
        child: Text(widget.fromConnection ? '完成' : '打开演示'),
      ),
    );
  }
}

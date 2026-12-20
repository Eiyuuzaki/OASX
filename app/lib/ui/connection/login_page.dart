import 'package:auto_route/auto_route.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'package:oasx/state/connection_state.dart';
import 'package:oasx/ui/common/layout/independent_layout.dart';

@RoutePage()
class LoginPage extends ConsumerStatefulWidget {
  const LoginPage({super.key});

  static const path = '/login';

  @override
  ConsumerState<LoginPage> createState() => _LoginPageState();
}

class _LoginPageState extends ConsumerState<LoginPage> {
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

  Future<void> _submit() async {
    if (!_form.currentState!.validate()) return;
    await ref
        .read(connectionAddressProvider.notifier)
        .setAddress(_address.text);
    if (!mounted) return;
    ScaffoldMessenger.of(context)
        .showSnackBar(const SnackBar(content: Text('尚未接入 OAS 登录服务。')));
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(connectionAddressProvider, (_, address) {
      if (!_edited && _address.text != address) {
        _address.text = address;
      }
    });
    return IndependentLayout(
      title: '登录 OAS',
      content: Form(
        key: _form,
        child: Column(
          children: [
            TextFormField(
              controller: _address,
              keyboardType: TextInputType.url,
              onChanged: (_) => _edited = true,
              decoration: const InputDecoration(labelText: '服务器地址'),
              validator: (value) =>
                  value == null || value.trim().isEmpty ? '请输入服务器地址' : null,
            ),
            const SizedBox(height: 20),
            TextFormField(
              autofillHints: const [AutofillHints.username],
              decoration: const InputDecoration(labelText: '用户名'),
            ),
            const SizedBox(height: 20),
            TextFormField(
              autofillHints: const [AutofillHints.password],
              obscureText: true,
              onFieldSubmitted: (_) => _submit(),
              decoration: const InputDecoration(labelText: '密码'),
            ),
          ],
        ),
      ),
      action: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          FilledButton(onPressed: _submit, child: const Text('登录')),
          TextButton(
            onPressed: () => context.router.replacePath('/setup'),
            child: const Text('首次配置'),
          ),
        ],
      ),
    );
  }
}

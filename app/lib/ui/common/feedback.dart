import 'package:flutter/material.dart';

/// 见 docs/openspec/changes/add-notification-system/design.md「轻提示独立入口」。
void showFeedback(BuildContext context, String message) {
  ScaffoldMessenger.of(context)
    ..hideCurrentSnackBar()
    ..showSnackBar(SnackBar(content: Text(message)));
}

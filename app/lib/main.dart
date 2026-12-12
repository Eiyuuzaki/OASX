import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:liquid_glass_widgets/liquid_glass_widgets.dart';
import 'package:material_ui/material_ui.dart' show Theme;
import 'package:oasx/app.dart';
import 'package:oasx/logs/app_log.dart';
import 'package:oasx/store/store.dart';
import 'package:oasx/themes/legacy_preferences.dart';
import 'package:oasx/themes/theme_migration.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  final log = AppLog()..installErrorHandlers();
  log.record(AppEvent.startupStarted);
  await LiquidGlassWidgets.initialize();
  log.record(AppEvent.startupInitialized);
  runApp(
    LiquidGlassWidgets.wrap(
      brightnessResolver: Theme.maybeBrightnessOf,
      child: ProviderScope(
        overrides: [
          appLogProvider.overrideWithValue(log),
          storageMigrationProvider.overrideWithValue((store) async {
            await migrateLegacyPreferences(store);
            await migrateThemeFolders();
          }),
        ],
        child: const OasxApp(),
      ),
    ),
  );
}

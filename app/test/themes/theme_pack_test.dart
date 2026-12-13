import 'dart:convert';
import 'dart:typed_data';

import 'package:archive/archive.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:image/image.dart' as image;
import 'package:oasx/state/appearance_state.dart';
import 'package:oasx/store/store.dart';
import 'package:oasx/themes/appearance_preferences.dart';
import 'package:oasx/themes/theme_pack_validator.dart';
import 'package:oasx/ui/themes/legacy_theme.dart';
import 'package:oasx/ui/themes/platform_fonts.dart';
import 'package:oasx/ui/themes/theme.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../store/support/storage_test_support.dart';

Uint8List workshopPng(int width, int height) => Uint8List.fromList(
  image.encodePng(image.Image(width: width, height: height)),
);

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  setUp(() => SharedPreferences.setMockInitialValues({}));

  test('legacy pages keep baseline sizes and use the platform font', () {
    const pack = ThemePack(
      id: 'custom-font',
      name: 'Custom font',
      typography: ThemeTypographySpec(uiFont: 'mono'),
    );
    final base = legacyPageTheme(buildLightTheme()).textTheme;
    final themed = legacyPageTheme(buildLightTheme(themePack: pack)).textTheme;
    final platform = AppPlatformFonts.current;
    expect(themed.bodyMedium!.fontFamily, platform.uiFamily);
    expect(themed.bodyMedium!.fontFamilyFallback, platform.cjkFallback);
    expect(themed.bodyMedium!.fontSize, base.bodyMedium!.fontSize);
    expect(themed.headlineMedium!.fontSize, base.headlineMedium!.fontSize);
  });

  test('legacy pages only request the 400 and 700 weights', () {
    final text = legacyPageTheme(buildLightTheme()).textTheme;
    for (final style in [
      text.displayLarge,
      text.headlineMedium,
      text.titleLarge,
      text.titleMedium,
      text.bodyLarge,
      text.bodyMedium,
      text.labelLarge,
      text.labelSmall,
    ]) {
      expect(
        style!.fontWeight,
        anyOf(isNull, FontWeight.w400, FontWeight.w700),
        reason: '${style.fontSize}',
      );
    }
  });

  test(
    'retired typography tokens are ignored on import and dropped on export',
    () {
      final pack = ThemePack.parse(const <String, Object?>{
        'schema': 1,
        'id': 'retired',
        'name': 'Retired',
        'typography': <String, Object?>{
          'readingFont': 'serif',
          'readingLineHeight': 1.68,
          'headingWeight': 700,
          'codeScale': 0.9,
        },
      });
      expect(pack.typography.readingFont, 'serif');
      expect(pack.typography.toJson(), {'readingFont': 'serif'});
    },
  );

  testWidgets('legacy text buttons use the same font as body text', (
    tester,
  ) async {
    TextTheme? textTheme;
    ButtonStyle? buttonStyle;
    await tester.pumpWidget(
      MaterialApp(
        theme: legacyPageTheme(buildLightTheme()),
        home: Builder(
          builder: (context) {
            final theme = Theme.of(context);
            textTheme = theme.textTheme;
            buttonStyle = theme.textButtonTheme.style;
            return Center(
              child: TextButton(onPressed: () {}, child: const Text('重启')),
            );
          },
        ),
      ),
    );
    final style = buttonStyle!.textStyle!.resolve({})!;
    expect(style.fontFamily, textTheme!.bodyMedium!.fontFamily);
    expect(style.fontFamilyFallback, textTheme!.bodyMedium!.fontFamilyFallback);
    expect(style.fontSize, textTheme!.labelLarge!.fontSize);
  });

  test('built-in theme packs round-trip through JSON and project distinct theme styles', () {
    expect(ThemePack.builtIns.map((p) => p.id), [
      'paper',
      'bamboo-celadon',
      'terminal-noir',
      'sakura-card',
      'amber-cafe',
    ]);
    for (final pack in ThemePack.builtIns) {
      final parsed = ThemePack.parse(pack.toJson());
      expect(parsed, pack);
      final light = buildLightTheme(
        accent: AppAccent.fromThemePack(pack),
        themePack: pack,
      );
      final dark = buildDarkTheme(
        accent: AppAccent.fromThemePack(pack),
        themePack: pack,
      );
      expect(light.extension<OasxThemeStyle>()?.pack, pack);
      expect(dark.extension<OasxThemeStyle>()?.pack, pack);
    }

    final paperLight = buildLightTheme(
      accent: AppAccent.fromThemePack(ThemePack.paper),
      themePack: ThemePack.paper,
    );
    final paperSurfaces = paperLight.extension<OasxSurfaces>()!;
    expect(paperSurfaces.glowPrimary, Colors.transparent);
    expect(paperSurfaces.chrome.blurs, isFalse);
    expect(paperSurfaces.userBubble, const Color(0xFFEAE3D4));
    final paperStyle = paperLight.extension<OasxThemeStyle>()!;
    expect(paperStyle.components.headerStyle, ThemeHeaderStyle.ghost);
    expect(paperStyle.components.sendButtonStyle, ThemeSendButtonStyle.ink);
    expect(paperStyle.emptyState.heroStyle, ThemeHeroStyle.seal);
  });

  Map<String, Object?> seamManifest([
    Map<String, Object?> overrides = const {},
  ]) => {'schema': 1, 'id': 'seams', 'name': 'Seams', ...overrides};

  test(
    'seam fields round-trip through JSON and reject out-of-range values',
    () {
      final manifest = seamManifest({
        'palette': {
          'seed': '#2B6A58',
          'light': {
            'link': '#1A5FB4',
            'rule': '#802B6A58',
            'patternInk': '#14322A',
          },
          'dark': {
            'sendButton': '#7FC7B0',
            'onSendButton': '#0E1315',
            'cardFill': '#CC1A2521',
            'danger': '#FF6B6B',
            'syntaxKeyword': '#E0A458',
            'syntaxString': '#9CCB8B',
            'syntaxNumber': '#F2B880',
            'syntaxComment': '#997F8A80',
            'syntaxFunction': '#8FB8DE',
            'syntaxType': '#7FC7B0',
          },
        },
        'surfaces': {
          'preset': 'paper',
          'pattern': 'grid',
          'patternOpacity': 0.1,
          'patternScale': 1.5,
          'glowLayout': 'top',
          'backdropImage': 'rain.gif',
          'backdropBlur': 40,
          'backdropAlign': 'bottom',
          'backdropAnimate': false,
        },
        'typography': {'uiFont': 'serif'},
        'shapes': {
          'cornerStyle': 'bevel',
          'bubbleCorners': 'tail',
          'bubbleRadius': 20,
          'cardRadius': 0,
          'codeRadius': 6,
          'composerRadius': 36,
          'bubblePadH': 18,
          'bubblePadV': 10,
        },
        'components': {
          'assistantStyle': 'quote',
          'sendButtonStyle': 'outlined',
          'sendButtonShape': 'square',
          'codeHeaderStyle': 'plain',
          'turnDivider': 'dashed',
          'headingStyle': 'marker',
          'bulletStyle': 'diamond',
          'headerTitleFont': 'heading',
          'userLabel': {'zh': '我', 'en': 'Me'},
          'assistantLabel': {'en': 'Reply'},
          'assistantAvatar': 'bot.webp',
          'userAvatar': 'me.png',
          'composerHint': {'zh': '写点什么'},
        },
        'emptyState': {
          'heroStyle': 'seal',
          'heroGlyph': '竹韵',
          'heroScale': 1.4,
          'greeting': {'zh': '见字如面'},
          'subtitle': {'zh': '慢慢写', 'en': 'Take your time'},
        },
      });
      final pack = ThemePack.parse(manifest);
      expect(pack.palette.light.link, 0xFF1A5FB4);
      expect(pack.palette.light.rule, 0x802B6A58);
      expect(pack.surfaces.pattern, ThemeBackdropPattern.grid);
      expect(pack.typography.uiFont, 'serif');
      expect(pack.shapes.cardRadius, 0);
      expect(pack.components.turnDivider, ThemeTurnDivider.dashed);
      expect(pack.emptyState.heroGlyph, '竹韵');
      expect(pack.palette.dark.cardFill, 0xCC1A2521);
      expect(
        [
          for (final role in const [
            'Keyword',
            'String',
            'Number',
            'Comment',
            'Function',
            'Type',
          ])
            pack.palette.dark['syntax$role'],
        ],
        [
          0xFFE0A458,
          0xFF9CCB8B,
          0xFFF2B880,
          0x997F8A80,
          0xFF8FB8DE,
          0xFF7FC7B0,
        ],
      );
      expect(pack.surfaces.backdropAnimate, isFalse);
      expect(pack.referencedImages, {'rain.gif', 'bot.webp', 'me.png'});
      expect(
        ThemePack.parse(
          jsonDecode(jsonEncode(pack.toJson())) as Map<String, Object?>,
        ),
        pack,
      );
      expect(
        pack.shapes.copyWith(bubbleRadius: () => null, bubblePadH: 12),
        ThemeShapeSpec.parse({
          ...manifest['shapes']! as Map,
          'bubbleRadius': null,
          'bubblePadH': 12,
        }),
      );

      // One distinct value per token proves the key list, getters and constructor stay aligned.
      for (final (index, key) in ThemeColorOverrides.tokenKeys.indexed) {
        final one = const ThemeColorOverrides().withToken(
          key,
          0xFF000000 + index,
        );
        expect(one[key], 0xFF000000 + index);
        expect(one.toJson().keys, [key]);
        expect(one.withToken(key, null).isEmpty, isTrue);
      }

      for (final bad in <Map<String, Object?>>[
        {
          'surfaces': {'patternScale': 3.5},
        },
        {
          'surfaces': {'pattern': 'stripes'},
        },
        {
          'surfaces': {'backdropBlur': 41},
        },
        {
          'surfaces': {'backdropImage': 'photo.jpg'},
        },
        {
          'typography': {'uiFont': 12},
        },
        {
          'shapes': {'bubbleRadius': 37},
        },
        {
          'components': {'bulletStyle': 'star'},
        },
        {
          'components': {
            'userLabel': {'zh': '字' * 17},
          },
        },
        {
          'components': {
            'userLabel': {'ja': 'わたし'},
          },
        },
        {
          'emptyState': {'heroScale': 0.5},
        },
        {
          'palette': {
            'light': {'link': 'blue'},
          },
        },
      ]) {
        expect(
          () => ThemePack.parse(seamManifest(bad)),
          throwsFormatException,
          reason: '$bad',
        );
      }
    },
  );

  test('glyph and seal heroes require a 1 to 4 character heroGlyph', () {
    ThemePack parse(Map<String, Object?> emptyState) =>
        ThemePack.parse(seamManifest({'emptyState': emptyState}));
    expect(
      parse({'heroStyle': 'glyph', 'heroGlyph': '墨'}).emptyState.heroStyle,
      ThemeHeroStyle.glyph,
    );
    expect(parse({'heroGlyph': '😀a文b'}).emptyState.heroGlyph, '😀a文b');
    expect(() => parse({'heroStyle': 'glyph'}), throwsFormatException);
    expect(() => parse({'heroStyle': 'seal'}), throwsFormatException);
    expect(
      () => parse({'heroStyle': 'seal', 'heroGlyph': '一二三四五'}),
      throwsFormatException,
    );
    expect(
      () => parse({'heroStyle': 'seal', 'heroGlyph': ' '}),
      throwsFormatException,
    );
  });

  test('extends inherits a built-in look, overrides it, and drops keys set to null', () {
    final pack = ThemePack.parse(
      seamManifest({
        'extends': 'paper',
        'palette': {
          'light': {'link': '#112233', 'userBubble': null},
        },
        'components': {'assistantStyle': 'quote', 'sendButtonStyle': null},
        'typography': null,
      }),
    );
    expect(pack.id, 'seams');
    expect(pack.name, 'Seams');
    expect(pack.description, isEmpty);
    expect(pack.palette.seed, ThemePack.paper.palette.seed);
    expect(pack.palette.dark, ThemePack.paper.palette.dark);
    expect(
      pack.palette.light,
      ThemePack.paper.palette.light
          .withToken('link', 0xFF112233)
          .withToken('userBubble', null),
    );
    expect(
      pack.components,
      ThemePack.paper.components.copyWith(
        assistantStyle: ThemeAssistantStyle.quote,
        sendButtonStyle: ThemeSendButtonStyle.primary,
      ),
    );
    expect(pack.typography, const ThemeTypographySpec());
    expect(pack.emptyState, ThemePack.paper.emptyState);
    expect(pack.toJson().containsKey('extends'), isFalse);
    expect(ThemePack.parse(pack.toJson()), pack);
    expect(
      () => ThemePack.parse(seamManifest({'extends': 'not-a-built-in'})),
      throwsFormatException,
    );
  });

  test(
    'localized text prefers the matching language and falls back to the other',
    () {
      const both = ThemeLocalizedText(zh: '你好', en: 'Hello');
      expect(both.resolve('en'), 'Hello');
      expect(both.resolve('zh'), '你好');
      expect(both.resolve('ja'), '你好');
      expect(both.resolve(null), '你好');
      expect(const ThemeLocalizedText(zh: '你好').resolve('en'), '你好');
      expect(const ThemeLocalizedText(en: 'Hello').resolve('zh'), 'Hello');
    },
  );

  test('validator accepts WebP and GIF images only when the header matches the extension', () {
    final manifest = seamManifest({
      'surfaces': {'backdropImage': 'rain.gif'},
      'components': {'assistantAvatar': 'bot.webp', 'userAvatar': 'me.png'},
    });
    // Header, logical screen, a graphic control extension, then the first frame's descriptor.
    Uint8List gifOf(int screen, int frame) => Uint8List.fromList([
      ...'GIF89a'.codeUnits,
      screen & 0xFF,
      screen >> 8,
      screen & 0xFF,
      screen >> 8,
      0,
      0,
      0, //
      0x21, 0xF9, 4, 0, 0, 0, 0, 0,
      0x2C,
      0,
      0,
      0,
      0,
      frame & 0xFF,
      frame >> 8,
      frame & 0xFF,
      frame >> 8,
      0,
      2,
      2,
      0x4C,
      0x01,
      0,
      0x3B,
    ]);
    final gif = gifOf(1, 1);
    Uint8List webpOf(int w, int h) => Uint8List.fromList([
      ...'RIFF'.codeUnits,
      22,
      0,
      0,
      0,
      ...'WEBP'.codeUnits,
      ...'VP8X'.codeUnits,
      10,
      0,
      0,
      0,
      0,
      0,
      0,
      0,
      (w - 1) & 0xFF,
      ((w - 1) >> 8) & 0xFF,
      0,
      (h - 1) & 0xFF,
      ((h - 1) >> 8) & 0xFF,
      0, //
    ]);
    final webp = webpOf(64, 64);
    final png = workshopPng(8, 8);
    final validated = ThemePackValidator.validateParts(manifest, {
      'rain.gif': gif,
      'bot.webp': webp,
      'me.png': png,
    });
    expect(validated.assets.keys.toSet(), {'rain.gif', 'bot.webp', 'me.png'});

    for (final renamed in [
      {'rain.gif': webp, 'bot.webp': webp, 'me.png': png},
      {'rain.gif': gif, 'bot.webp': png, 'me.png': png},
      {'rain.gif': gif, 'bot.webp': webp, 'me.png': gif},
      // A canvas past the PNG limits, declared by a few bytes of header.
      {'rain.gif': gif, 'bot.webp': webpOf(5000, 16), 'me.png': png},
      {'rain.gif': gifOf(4096 + 1, 1), 'bot.webp': webp, 'me.png': png},
      // A first frame larger than the screen it declares: the decoder grows the canvas to fit.
      {'rain.gif': gifOf(1, 8192), 'bot.webp': webp, 'me.png': png},
      // No frame at all.
      {
        'rain.gif': Uint8List.fromList([
          ...'GIF89a'.codeUnits,
          1,
          0,
          1,
          0,
          0,
          0,
          0,
          0x3B,
        ]),
        'bot.webp': webp,
        'me.png': png,
      },
    ]) {
      expect(
        () => ThemePackValidator.validateParts(manifest, renamed),
        throwsA(isA<ThemeValidationException>()),
      );
    }
  });

  test('validator checks referenced PNGs and OTF/TTF fonts and rejects invalid archives', () {
    final pngBytes = workshopPng(8, 8);
    final fontBytes = Uint8List.fromList([
      0x4F, 0x54, 0x54, 0x4F, // 'OTTO'
      0, 1, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4,
    ]);
    final manifest = {
      'schema': 1,
      'id': 'ink-scroll',
      'name': '墨卷',
      'title': {'zh': '墨卷', 'en': 'Ink Scroll'},
      'description': 'Custom font and hero illustration theme.',
      'tags': ['墨卷', 'serif'],
      'author': 'Author',
      'license': 'CC0-1.0',
      'source': 'https://source.example/ink-scroll',
      'palette': {
        'seed': '#8B3A2B',
        'tintHue': 68,
        'tintChroma': 0.25,
        'glowOpacity': 0.0,
      },
      'surfaces': {
        'preset': 'paper',
        'backdropImage': 'texture.png',
        'backdropOpacity': 0.24,
        'backdropRepeat': true,
      },
      'typography': {'readingFont': 'book.otf', 'readingLineHeight': 1.68},
      'shapes': {'cornerScale': 0.75, 'borderWidth': 1.0},
      'components': {
        'headerStyle': 'ghost',
        'composerStyle': 'solidPaper',
        'sendButtonStyle': 'ink',
        'assistantStyle': 'card',
        'useReadingFontForReply': true,
        'codeBlockStyle': 'outlined',
      },
      'emptyState': {
        'layout': 'editorial',
        'heroStyle': 'customImage',
        'heroImage': 'hero.png',
        'suggestionsDisplay': 'collapsible',
      },
    };

    final archive = Archive()
      ..add(ArchiveFile.bytes('theme.json', utf8.encode(jsonEncode(manifest))))
      ..add(ArchiveFile.bytes('texture.png', pngBytes))
      ..add(ArchiveFile.bytes('hero.png', pngBytes))
      ..add(ArchiveFile.bytes('book.otf', fontBytes));
    final zipBytes = Uint8List.fromList(ZipEncoder().encode(archive));

    final validated = ThemePackValidator.validateArchive(
      zipBytes,
      market: true,
    );
    expect(validated.pack.id, 'ink-scroll');
    expect(validated.pack.surfaces.backdropRepeat, isTrue);
    expect(
      validated.pack.components.codeBlockStyle,
      ThemeCodeBlockStyle.outlined,
    );
    expect(validated.assets.keys.toSet(), {
      'texture.png',
      'hero.png',
      'book.otf',
    });

    final badFontArchive = Archive()
      ..add(ArchiveFile.bytes('theme.json', utf8.encode(jsonEncode(manifest))))
      ..add(ArchiveFile.bytes('texture.png', pngBytes))
      ..add(ArchiveFile.bytes('hero.png', pngBytes))
      ..add(
        ArchiveFile.bytes(
          'book.otf',
          Uint8List.fromList([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]),
        ),
      );
    expect(
      () => ThemePackValidator.validateArchive(
        Uint8List.fromList(ZipEncoder().encode(badFontArchive)),
      ),
      throwsA(isA<ThemeValidationException>()),
    );
  });

  test('AppearanceController activates and persists theme packs and clears on preset selection', () async {
    final container = ProviderContainer(overrides: storageOverrides());
    addTearDown(container.dispose);
    final store = await container.read(storageReadyProvider.future);

    expect(container.read(activeThemePackProvider), isNull);
    await container.read(appearanceProvider.notifier).selectThemePack('paper');
    expect(container.read(activeThemePackProvider), ThemePack.paper);
    expect(container.read(accentProvider).seed, const Color(0xFFA14732));

    await pumpEventQueue();
    expect(
      jsonDecode(
        (await store.read(AppearancePreferences.appearance))!.valueJson,
      ) as Map,
      containsPair('themePackId', 'paper'),
    );

    await container.read(appearanceProvider.notifier).selectPreset('daiqing');
    expect(container.read(activeThemePackProvider), isNull);
    expect(container.read(accentProvider), AppAccent.daiqing);
    await pumpEventQueue();
    expect(
      (jsonDecode(
        (await store.read(AppearancePreferences.appearance))!.valueJson,
      ) as Map).containsKey('themePackId'),
      isFalse,
    );
  });
}

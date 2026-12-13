import 'package:flutter/material.dart';

import 'package:oasx/ui/themes/platform_fonts.dart';
import 'package:oasx/ui/themes/theme_style.dart';
import 'package:oasx/ui/themes/typography.dart';

// docs/openspec/changes/theme/legacy-baseline.md：旧业务页消费约束。
ThemeData legacyPageTheme(ThemeData theme) {
  final text = Typography.material2021(platform: theme.platform);
  final baseText =
      (theme.brightness == Brightness.dark ? text.white : text.black).apply(
        bodyColor: theme.colorScheme.onSurface,
        displayColor: theme.colorScheme.onSurface,
      );
  final style = theme.extension<OasxThemeStyle>()!;
  // 字体来源与字重规则同 app_theme：平台声明表 + 400/700 两档。
  // 见 docs/openspec/changes/theme/design.md 第 6.3、8 节。
  final textTheme = applyThemePackTypography(
    AppType.twoTierTheme(AppPlatformFonts.current.applyTo(baseText)),
    style.pack,
    style.loadedFonts,
  );
  return theme.copyWith(
    textTheme: textTheme,
    scaffoldBackgroundColor: Colors.transparent,
    iconTheme: IconThemeData(
      color: theme.colorScheme.onSurfaceVariant,
      size: 24,
    ),
    cardTheme: theme.cardTheme.copyWith(
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
    ),
    navigationRailTheme: theme.navigationRailTheme.copyWith(
      backgroundColor: Colors.transparent,
    ),
    textButtonTheme: _rebuildTextButton(theme.textButtonTheme, textTheme),
    filledButtonTheme: _rebuildFilledButton(theme.filledButtonTheme, textTheme),
    elevatedButtonTheme: _rebuildElevatedButton(
      theme.elevatedButtonTheme,
      textTheme,
    ),
    outlinedButtonTheme: _rebuildOutlinedButton(
      theme.outlinedButtonTheme,
      textTheme,
    ),
    snackBarTheme: _rebuildSnackBar(theme.snackBarTheme, textTheme),
    tooltipTheme: _rebuildTooltip(theme.tooltipTheme, textTheme),
    badgeTheme: _rebuildBadge(theme.badgeTheme, textTheme),
  );
}

/// 组件样式里的字体在 [buildLightTheme] 时被抄成了快照，替换 `textTheme` 后
/// 不会跟随，界面因此出现两套字体（例如子菜单与正文不一致）。
/// 这里用新的 [TextTheme] 重建字体属性，保留原有的字号、颜色与几何设置。
/// 见 docs/openspec/changes/theme/design.md 第 9 节。
TextStyle _retarget(TextStyle source, TextStyle? was) {
  if (was == null) return source;
  return source.copyWith(
    fontSize: was.fontSize,
    height: was.height,
    letterSpacing: was.letterSpacing,
    color: was.color,
    fontFeatures: was.fontFeatures,
  );
}

WidgetStateProperty<TextStyle?>? _retargeted(
  WidgetStateProperty<TextStyle?>? was,
  TextStyle? source,
) {
  final resolved = was?.resolve({});
  if (source == null || resolved == null) return was;
  return WidgetStatePropertyAll(_retarget(source, resolved));
}

TextButtonThemeData _rebuildTextButton(
  TextButtonThemeData was,
  TextTheme text,
) => TextButtonThemeData(
  style: was.style?.copyWith(
    textStyle: _retargeted(was.style?.textStyle, text.labelLarge),
  ),
);

FilledButtonThemeData _rebuildFilledButton(
  FilledButtonThemeData was,
  TextTheme text,
) => FilledButtonThemeData(
  style: was.style?.copyWith(
    textStyle: _retargeted(was.style?.textStyle, text.labelLarge),
  ),
);

ElevatedButtonThemeData _rebuildElevatedButton(
  ElevatedButtonThemeData was,
  TextTheme text,
) => ElevatedButtonThemeData(
  style: was.style?.copyWith(
    textStyle: _retargeted(was.style?.textStyle, text.labelLarge),
  ),
);

OutlinedButtonThemeData _rebuildOutlinedButton(
  OutlinedButtonThemeData was,
  TextTheme text,
) => OutlinedButtonThemeData(
  style: was.style?.copyWith(
    textStyle: _retargeted(was.style?.textStyle, text.labelLarge),
  ),
);

SnackBarThemeData _rebuildSnackBar(SnackBarThemeData was, TextTheme text) =>
    was.copyWith(
      contentTextStyle: was.contentTextStyle == null
          ? text.bodyMedium
          : _retarget(text.bodyMedium!, was.contentTextStyle),
    );

TooltipThemeData _rebuildTooltip(TooltipThemeData was, TextTheme text) =>
    was.copyWith(
      textStyle: was.textStyle == null
          ? text.bodySmall
          : _retarget(text.bodySmall!, was.textStyle),
    );

BadgeThemeData _rebuildBadge(BadgeThemeData was, TextTheme text) =>
    was.copyWith(
      textStyle: was.textStyle == null
          ? text.labelSmall
          : _retarget(text.labelSmall!, was.textStyle),
    );

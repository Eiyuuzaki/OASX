# Windows · 主题

- 日期：2026-12-06
- 环境：Flutter 3.50.1 debug，Windows 原生运行器，Impeller OpenGLESSDF；检查的是 `D:/Project/OASX/app/build/windows/x64/runner/Debug/oasx.exe`，未操作另一个已安装版本。

## 结果

`flutter run -d windows` 构建成功，液态玻璃库初始化成功；热重载执行成功。使用 computer-use 查看总览、外观页和配色菜单，确认原生菜单有半透明填充、模糊及亮边，普通总览卡片未使用折射玻璃。

本地此前保存的是琥珀预设，修改默认值不会覆盖保存的选择。通过外观页切回雾蓝，窗口即时显示雾蓝背景与蓝色控件。

## 待处理与没覆盖

冷启动后的路由交互仍出现 Flutter 原生无障碍桥日志：`Failed to update ui::AXTree`（节点 74 不在树中）。窗口可以通过坐标继续操作，但部分 UI Automation 元素索引失效，尚未确定原因；Windows 验证不标记为全部通过。

未验证 Windows 窄屏底栏、主题包文件选择与字体包；macOS、Linux、Android、iOS 本轮未运行，当前没有对应执行环境或设备。

## 2026-12-08 复制迁移复测

在 Flutter 3.50.1 debug 下重新执行 `flutter run -d windows --no-pub`。原生窗口启动成功，渲染后端为 Impeller OpenGLESSDF。普通卡片材质、外观切换和主题字体接入后的代码均执行了热重载。此次记录覆盖启动及热重载，旧版截图对照、实际主题文件导入和系统壁纸变化仍待验证。

## 2026-12-13 中文字重修复

环境同上，`flutter run -d windows`（Impeller OpenGLESSDF），分支 `fix/windows-chinese-font-weight`。

问题：旧页中文在 w500 上被渲染成粗体，和 w700 看不出差别。

定位：微软雅黑只有 Regular 与 Bold 两个 face。实测在显式回退到 `Microsoft YaHei` 时，w400/w500 同一档、w600/w700 同一档；`FontVariation('wght', …)` 加不加数值完全一致，不是原因。差异来自回退链：`legacy_theme.dart` 的基底没有中文回退，`wide.dart` 又把它锁成 `['sans-serif']`，中文落到 Skia 平台回退，w500 被当成粗体处理。旧版 `config/theme.dart` 用 `useSystemChineseFont` 带上了系统中文链，所以正常。

改动：`legacy_theme.dart` 的基底补 `SystemChineseFont.fontFamilyFallback`（Web 仍用 `sans-serif`）；`wide.dart` 去掉 `['sans-serif']` 覆盖和多余的 `useSystemChineseFont`。验证：probe 墨量对比，修复前 bodyLarge 9.90 / titleMedium 13.51，修复后 11.48 / 11.36，w500 与 w400 回到同一档，w700 单独变粗。

`flutter analyze`（两文件）无告警，`flutter test` 268 项通过。截图为最大化窗口下侧栏、调度器与日志页人工比对。未验证深色主题、窄屏与 Android / Web。

## 2026-12-13 字体实施（design.md 第 6–9 节）

环境同上。改动：`ThemeTypographySpec` 收窄到 4 个选字角色、旧包的 7 个数值键按退役键跳过；新增 `platform_fonts.dart` 声明六平台族名与回退链；`applyThemePackTypography` 直通不应用；字重统一吸附到 400/700；组件主题按最终 `textTheme` 重建字体；删除 `themed_content.dart` 与 `codeTextStyle`／`readingTextStyle`／`headingTextStyle`；`pubspec.yaml` 移除 `LatoLato` 声明（`assets/Lato-Regular.ttf` 文件保留，未打包）。

验证：`flutter analyze` 仅 9 条既有 info（改动文件无告警）；`flutter test` 271 项通过，其中新增 4 项：旧页字号基线、400/700 字重、退役键忽略与导出丢弃、`TextButton` 字体同源于 `textTheme`。`flutter run -d windows` 启动正常，界面为系统字体（Segoe UI + 微软雅黑）。

未验证：子菜单展开态的实际观感（本次启动时一级菜单收起，未用坐标点击展开）、深色主题、窄屏、Android／iOS／Linux／Web。字体族可用性只以注册表安装记录为准，未做渲染截图比对。

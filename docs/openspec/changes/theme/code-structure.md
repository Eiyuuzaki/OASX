# 主题代码结构方案

## 迁移方式

直接复制 `D:/Project/dsh-Go/app/lib/` 中的主题实现，修改 OASX 命名、导入路径、品牌内容及必要的平台接口。不按字段表或功能描述重写。复制范围内暂未使用的类、状态、字段、函数、枚举、背景和渲染部件先保留，不以暂无引用为理由删除。

不使用 Mix。迁移时移除现有 Mix 依赖、mix_lint 配置、MixScope、Mix 令牌及 Styler 接入，用复制来的实现替换；本次文档更新不执行代码或依赖删除。不要将“移除 OASX 现有 Mix 实现”误解为“裁剪复制来的 dsh-go 能力”。

## 复制范围与命名

| dsh-go 来源 | OASX 落点与规则 |
|---|---|
| `themes/theme_pack.dart` | 同职责文件完整复制，包含六个 Spec、ThemeColorOverrides、ThemeLocalizedText、辅助函数、枚举和内置主题；不另拆一套简化模型 |
| `themes/theme_pack_validator.dart`、`theme_library.dart` | 复制校验、安装、加载、导出、素材与字体处理；存储接口适配六平台 |
| `state/appearance_state.dart` | 保留 AppearanceSettings、AppearanceController、AccentSource 及主题包、字体、壁纸和配色 providers 的字段与切换行为 |
| `state/settings_state.dart` 等主题相关状态 | 保留明暗模式、主题动效和透明效果等相关状态及更新行为；不搬入无关业务状态 |
| `ui/theme/` | 迁入 OASX 现有 `ui/themes/`，保持源文件职责与组织，不新增一套 Mix 映射层 |
| `ui/common/` 中主题依赖的通用部件 | 随相关渲染实现复制，接入 OASX 路由和本地化；不搬入 dsh 的业务页面 |

`DshPalette`、`DshColors`、`DshSurfaces`、`DshThemeStyle` 等品牌类名前缀统一改为 `Oasx`，同步所有引用；ThemePack、ThemePaletteSpec、AppearanceSettings 等通用名称保留。应用品牌文字和素材换为 OASX，不因替换品牌删除原有枚举项或函数。保留源文件的版权和许可声明。

当前落点和逐文件依赖见[主题文件与依赖报告](file-dependencies.md)。`appearance_state.dart` 用到的强调色及其配色、OKLCH、表面扩展依赖直接放在 `lib/themes/`，`ui/themes/` 下同名文件导出这些实现。上游主题库依赖的三个 `workshop_*.dart` 文件沿用 `lib/workshop/`。

ThemeColorOverrides 的 48 个颜色字段保留 `int?` ARGB 类型及 tokenKeys、operator []、isEmpty、withToken、parse、toJson、operator ==、hashCode。六个 Spec 保留非空字段的默认值及 copyWith 的可空字段清除语义。ThemePack 保留元数据、资源引用、运行时资源版本、内置主题查询和继承展开；逐字段、逐函数核对，不能只验证 JSON 能往返。

## 目录与数据流

```text
app/lib/
  themes/
    theme_pack.dart             完整模型、枚举、解析、复制、相等判断与内置主题
    theme_pack_validator.dart   主题包与素材校验
    theme_library.dart          安装、加载、导出及字体处理
  state/
    appearance_state.dart       配色来源、主题包、壁纸及生效配色状态
    settings_state.dart         接入现有设置的主题相关状态
  ui/
    themes/                     复制 dsh-go ui/theme 的文件组织
      app_theme.dart            明暗 ThemeData 装配
      accent.dart               预设、自定义色与主题包强调色
      palette.dart              明暗配色
      oklch.dart                色彩计算与对比度处理
      semantic_colors.dart      OasxColors
      surfaces.dart             GlassStyle 与 OasxSurfaces 材质参数
      theme_style.dart          OasxThemeStyle 与主题包视觉应用
      typography.dart           字体与排版
      shapes.dart / squircle.dart
      backdrop.dart / glass.dart
      …                         其余主题文件按源实现保留
    common/                     复制来的通用部件及 OASX 弹层适配
      surfaces/liquid_surface.dart
      app_overlay.dart
    skeleton/                   保留 OASX 骨架；窄屏底栏接入液态玻璃
    settings/appearance/        外观与主题包管理，不提供主题编辑器
```

数据流：`主题相关状态 + ThemePack → 强调色与明暗视觉计算 → ThemeData / ThemeExtension → 页面和部件`。默认玻璃沿用 dsh-go 的未选择主题包状态，不通过额外的 default 主题包替代其原有语义。

排版字段退役、字体应用暂停及两档字重按 [design.md](design.md) 第 6–9 节执行。其余保留 buildLightTheme、buildDarkTheme、applyThemePackScheme、applyThemePackColors、applyThemePackSurfaces、applyThemePackTypography 和 buildDshThemeStyle 的计算及调用关系；含品牌名的函数对应改为 OASX 命名。页面和弹层通过当前 Theme 及扩展读取结果，不再并行维护另一套配色和默认值。

## 允许的适配

- 平台通道名、系统取色、本地化、素材加载与文件存储接到 OASX；原生与 Web 的接口差异按平台处理，保持主题行为。主题库的底层介质说明与后续更新入口见 `docs/architecture.md`「主题存储的底层机制与后续更新入口」：原生用真实文件夹，Web 用 SharedPreferences 存整包 JSON + base64 素材，入口是 `theme_library.dart` 与 `theme_assets.dart` 的条件导出。
- 旧页布局、间距、卡片圆角、字号层级和图标在对应页面与部件接入处保留，不把模型字段改成 null，也不改写其解析与默认值。
- 保留复制来的玻璃及背景渲染能力；液态玻璃只替换所有弹层容器与窄屏底栏的材质，不自动应用到普通控件。
- 暂未使用的聊天、空态及其他主题能力仍留在对应源文件，不另建待用目录，也不增加新的业务或编辑器入口。

## 液态玻璃接入

已接入 pub.dev 的 liquid_glass_widgets 1.16.1，源码参考仍为本地仓库。只通过库的公共入口绘制。支持 Impeller 的后端使用 AdaptiveGlass premium；Web／Skia 使用公开的 LightweightLiquidGlass，并显式绑定页面背景采样键。高对比度请求交由 AdaptiveGlass 使用库的无障碍降级。

该库没有 Material／Cupertino 设计系统切换开关。Material 集成是亮度桥接（brightnessResolver: Theme.maybeBrightnessOf）及 Material 祖先支持，不会把 Glass 控件改成 Material 外观。GlassSurfaceStyle.solid 仅改变表面材质，也不是 Material 模式。

| 能力 | 对 OASX 的用法 |
|---|---|
| AdaptiveGlass：自定义形状、颜色、厚度、折射、模糊、高光与饱和度 | 作为弹层与底栏的材质表面，内部沿用复制来的组件样式及 OASX 原有图标 |
| GlassThemeData／GlassThemeSettings：明暗参数、色彩、圆角和交互设置 | 从 OASX 主题映射，避免库默认苹果蓝、字号与圆角成为第二套主题 |
| GlassDialog、GlassModalSheet、GlassPopover、GlassMenu | 评估其弹层行为和现有路由的适配；默认尺寸不满足旧版要求时使用自定义内容和容器 |
| GlassTabBar、GlassScaffold：底栏、合成次序、安全区和边缘渐隐 | 仅在窄屏底栏评估；不得因此改动现有菜单目的地或桌面布局 |
| quality minimal／standard／premium 与自适应、无障碍控制 | 利用库内已有渲染选择，不另建质量状态机；premium 依赖 Impeller，Skia／Web 使用轻量路径 |
| 液态形变、弹簧、交互高光与过渡 | 只在允许区域采用，遵守减少动画；不默认启用整套苹果转场 |

每个 Layout 实例持有自己的 LiquidGlassScope，ThemeBody 只采样页面背景和正文，排除底栏及弹层。不同保留路由不得共用一个采样键。showAppDialog／showAppSheet 在打开前获取页面采样键，显式传给弹层，避免 Navigator 的 Overlay 丢失局部 scope。浅色玻璃使用 clear 色彩模式保留雾蓝底色，避免库默认亮度归一化造成灰色实心观感。主题解析结果变化时重建轻量采样实例，防止底栏保留上一套明暗背景；滚动与动图的持续采样仍需单独验证。

库还提供按钮、输入框、开关、列表和导航栈，但本项目不全面替换这些控件。应用初始化与全局玻璃配置在 App 入口完成，材质参数来自 surfaces.dart；弹层入口和窄屏底栏挂载材质，普通内容不会因位于全局配置下自动变玻璃。保留 skeleton 的路由和布局职责，不为接入材质直接替换整个骨架。

库技能已复制至 `.agents/skills/liquid-glass-widgets/`。其中推荐的玻璃按钮、顶栏等使用场景不扩展本项目范围：仍仅允许弹层和窄屏底栏；不嵌套折射玻璃。技能原文保留，项目边界以本设计及用户要求为准。


## 依赖方向（硬规则）

页面 → 部件 → 样式 → 令牌，依赖只能从上往下，反向一条都不许。

## 样式与部件复用

沿用复制来的 ThemeData、主题扩展、字体、形状和材质定义；这里的令牌指这些语义值，不是 Mix Token。共享部件放 ui/common，主题参数与计算放 ui/themes，业务布局留在所属页面。不强制每个业务域建立 style.dart，不为替代 Mix 再造样式框架。既有复制文件先保留，不能借整理目录删掉暂未使用的能力。

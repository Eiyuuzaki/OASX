# Design

## Context

直接从 `D:/Project/dsh-Go` 复制主题系统源码并改为 OASX 命名，包括模型、主题相关状态、视觉计算和渲染部件；不参照需求重新实现。不使用 Mix。复制实现作为迁移起点，后续按 OASX 的产品职责逐步调整字段与行为。本次排版调整以第 6–9 节为准。保留旧 OASX 几何与图标、限制液态玻璃区域及不提供主题编辑器，仍是明确的产品约束。

## Goals / Non-Goals

建立可切换、可导入主题的统一样式系统。保留现有骨架和 Material 输入、焦点、无障碍行为；不做主题编辑器，不复制 dsh-go 的页面布局。

## Decisions

### 1. 视觉依据

[polish-guide.md](polish-guide.md) 定义 OASX 打磨规范，沿用 dsh-go 的具体配色推导与视觉原则；旧页布局、间距、字号、图标及卡片圆角以 [legacy-baseline.md](legacy-baseline.md) 为准。复制范围、命名规则、代码目录和渲染接入见 [code-structure.md](code-structure.md)。

### 2. 能力范围

| 分区 | 内容 |
|---|---|
| 配色 | 明暗／系统；预设／自定义色相／壁纸取色；强调色与中性色推导、对比度约束 |
| 语义色 | 正文、次要文字、边框、链接、成功、警告、危险、信息；气泡、输入框、代码块及语法高亮 |
| 材质 | glass、paper、flat、outlined；透明度、模糊、描边、高光和阴影 |
| 背景 | 图片、动图、渐变、光晕、程序化纹理；仅作主题参数，不另建背景子系统 |
| 排版与形状 | UI／阅读／标题／代码字体，圆角与角型；旧页默认字号层级与几何值保持基线 |
| 组件 | 顶栏、卡片、状态标签、任务、日志、表单、图表；聊天气泡、输入框、发送键、代码块、角色标签 |
| 空态与动效 | 新对话主视觉、问候与建议卡；按压、切换、展开、转场，遵循系统减少动画设置 |

普通 glass 是磨砂材质，不是液态玻璃。液态玻璃只作用于所有弹层的容器表面和窄屏底部导航栏，弹层中的每个按钮不再各套一层。普通页面、任务卡、日志、桌面导航等不得使用液态玻璃。玻璃参数随同一主题配色变化，避免另起一套颜色与字号。

### 3. 配色与覆盖顺序

默认使用 dsh-go 雾蓝：浅色主色 `#4B67B4`、背景 `#EBF1FE → #F6F7FC`、面色 `#F0F4FD`；深色主色 `#97B1F0`。默认模式跟随系统，旧版紫色不作为新版默认。

沿用 dsh-go 的生效顺序：

- 未启用主题包时，使用当前选择的预设、自定义色或壁纸色。
- 启用主题包后，由包内配色、材质及其缺省规则决定外观；上一次普通配色、自定义色和壁纸色均不参与包的解析。同一个包不能因启用前选了不同配色而产生不同结果。
- 启用主题包时保留上一次普通配色的设置，供退出包后恢复；保留设置不等于让它继续生效。选择预设、自定义色或壁纸色时退出主题包。
- 明暗模式独立于上述选择；普通材质设置不能覆盖已启用包的材质。

六套预设使用 dsh-go 的具体色阶；主题包按其种子色、显式覆盖及推导规则生成颜色，不能只搬显式颜色而遗漏缺省推导。对比度调整沿用 dsh-go 的 OKLCH 规则；正文与底面至少 4.5:1，强调色／必要控件边界与底面至少 3:1，透明表面验证合成色。具体规则见 polish-guide.md。

主题包不得覆盖旧页布局尺寸、间距和默认字号层级。字体家族可变，但需要核对换行与内容密度；新聊天页面的排版参数不强套到旧业务页。旧页卡片圆角同样保持基线；主题圆角参数只用于没有旧版约束的部件。颜色和材质可由主题控制。图标保留旧映射。

### 4. 主题包与外观设置

采用 dsh-go schema 1 的配色、表面、排版、形状、组件、空态六分区，字段类型、枚举、默认值、函数签名与解析行为以原实现为起点，排版分区按第 7 节收窄。保留纸墨书卷、竹韵青瓷、极夜终端、落樱手账、琥珀咖啡馆，以及默认玻璃主题。品牌内容替换为 OASX，旧页几何与文字层级遵守前述基线。

主题包包含配置与引用的图片／字体。字段、枚举、数值范围、素材规则与包结构按 dsh-go 校验，禁止路径穿越。安装完成后才切换；失败保留当前主题并显示原因。只允许继承内置主题，导出时展开继承。OASX 新增业务令牌独立声明；旧页几何字段不得通过包覆盖。

外观设置提供模式、配色、材质和主题包选择及导入导出。壁纸取色只在平台提供系统强调色时出现，系统颜色变化后刷新。不做 JSON 编辑、字段编辑或主题制作工作室。

### 5. 复制与保留规则

复制范围内的类、主题相关状态、字段、枚举、函数及默认行为原则上保留，包括暂时没有调用的部分。已明确的 OASX 产品决策可以调整复制实现，本次例外为第 7 节的字段退役与字体应用暂停，以及第 8 节的两档字重。不得以没有主题编辑器、聊天页未实现或当前只需部分颜色为理由删减模型、元数据、复制方法、颜色令牌 API、相等判断、序列化或渲染能力。

不提供主题编辑器入口，不代表删除主题系统里可供编辑器使用的通用能力。品牌文字和素材改为 OASX；旧页几何约束在对应页面和部件消费处落实，不通过改变模型类型、默认值或解析规则实现。必要的平台适配保持原功能语义，具体落点见 code-structure.md。

### 6. 字体的平台差异

#### 6.1 背景：旧实现把字体交给了系统

旧实现在 `lib-bak/config/theme.dart:38-51` 用一份**全空的** `TextTheme`，只 `.apply(fontFamily: 'LatoLato')`，再交给 `useSystemChineseFont(brightness)`。展开后是"Material 2021 字阶 + Lato 负责拉丁 + 系统负责中文"：字号字重全部来自 Material 默认，字体家族只覆盖了拉丁，中文落到 `chinese_font_library` 的回退链（`system-font` → `sans-serif` → 苹果系 → 小米系 → `Microsoft YaHei`）。

当时观感没问题，是因为它**没有要求统一**：Lato 只有 Regular 一档，中文由各平台自己给，差异被"反正每台机器都长自己那样"掩盖掉了。代价则是：界面上从来没有一个确定的字体，同一份代码在 Windows 是雅黑、在 MIUI 是 MiSans、在 Mac 是苹方，没人能说出"OASX 用的是哪套字"。

迁移到主题包后，这个隐式链暴露成缺陷：`legacy_theme.dart` 建基底时没有中文回退链，`wide.dart` 又把它覆盖成 `['sans-serif']`，中文于是落到 Skia 的平台兜底。子菜单与正文不一致还涉及第 9 节的组件字体快照，具体字重匹配需用渲染结果核验。

#### 6.2 现象：`system` 不指向同一个字体

`system` 的含义是"让平台自己挑"，六端挑出来的结果不同：

| 平台 | UI 正文字体 | 中文 |
|---|---|---|
| Windows | Segoe UI | Microsoft YaHei；受系统语言影响，日文环境可能取 Meiryo／Yu Gothic |
| macOS | SF Pro（San Francisco） | PingFang SC |
| iOS | SF Pro | PingFang SC |
| Android | Roboto | AOSP 为 Noto Sans CJK SC；国产 ROM 换成 MiSans／OPPO Sans／vivo Sans／HarmonyOS Sans |
| Linux | 由 fontconfig 决定，常见 DejaVu Sans／Cantarell／Ubuntu | Noto Sans CJK；未安装时中文显示为方框 |
| Web | Flutter 引擎自带 Roboto，不跟随操作系统 | 由 Flutter Web 引擎的字体回退服务选择并加载中文字体 |

由此产生三条约束：

- **同主题不可能各端同观感。** 字面大小、行高、可用字重都不同，某一端的截图不能当作其他端的验收依据；平台验证按各端分别记录。
- **字体可用字重随平台与字体而变。** 本次由应用主动统一到 400／700 两档，规则见第 8 节。Flutter 可以表达其他字重，最终字形取决于字体资源及后端匹配。
- **Web 使用引擎字体回退。** 默认 Roboto 与中文回退字体由 Flutter Web 的字体加载机制处理，需要单独验证资源请求与离线行为。

因为目标是"OASX 有自己的字体"，而不是"各处跟随系统"，这个现象本身就是待解决的问题，不是可以接受的前提。

#### 6.3 决策：六端显式声明

六端全部显式声明族名，不依赖 `system` 的隐式解析；声明后系统缺失该族时才走回退链。

| 平台 | UI 族 | 中文回退链 | 等宽链 |
|---|---|---|---|
| Windows | `Segoe UI` | `Microsoft YaHei UI` → `Microsoft YaHei` → `SimSun` | `JetBrainsMono` → `Consolas` → `Microsoft YaHei` |
| macOS | `CupertinoSystemText` | `PingFang SC` → `Hiragino Sans GB` → `Songti SC` | `JetBrainsMono` → `Menlo` → `PingFang SC` |
| iOS | `CupertinoSystemText` | `PingFang SC` → `Hiragino Sans GB` | `JetBrainsMono` → `Menlo` → `PingFang SC` |
| Android | `Roboto` | `Noto Sans CJK SC` → `Source Han Sans SC` → `sans-serif` | `JetBrainsMono` → `monospace` |
| Linux | `sans-serif` | `Noto Sans CJK SC` → `WenQuanYi Zen Hei` → `sans-serif` | `JetBrainsMono` → `DejaVu Sans Mono` |
| Web | `Roboto` | 使用 Flutter Web 引擎默认中文回退 | 打包的 `JetBrainsMono`，中文使用引擎回退 |

几点说明：

- **Apple 用官方别名。** Flutter 引擎把 `CupertinoSystemText`／`CupertinoSystemDisplay` 解析为 SF，这是框架自己用的名字（`packages/flutter/lib/src/cupertino/text_theme.dart`），比 `.AppleSystemUIFont`、`SF Pro Text` 这类随版本变化的名字可靠。
- **Linux 的 UI 族写 `sans-serif`。** 它是 fontconfig 的通用别名，一定可解析；具体落到 Cantarell／Ubuntu／DejaVu 由发行版决定，这已经是 Linux 上能拿到的最稳定结果。
- **Web 的 UI 族写 `Roboto`。** Flutter Web 自带 Roboto，不依赖本机字体。
- **原生端中文显式声明。** 只有显式声明，才能让有 Noto／苹方／雅黑的机器统一到同一套字形；未声明时中文落到浏览器或 ROM 的默认，跨设备就不一致。厂商自带字体不参与判断：是否"更好看"是口味问题，但让它决定字形就等于放弃统一，与本节目标冲突。

**声明不等于保证。** 族名不存在时系统静默回退，所以这张表的实际效果是"在具备该字体的设备上统一"。要做到设备无关的统一，只有随包字体一条路：中文每个字重 10–20 MB，这是独立决策，不在本次范围。

Web 不把本机族名当作已加载字体。本阶段使用引擎默认中文回退，不新增中文字体包。验收记录首次中文渲染的字体请求，以及资源已缓存和未缓存时的离线结果。

#### 6.4 Windows 字体安装记录（2026-12-13）

从注册表 `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts` 读取已安装族：

- 存在 `Segoe UI`、`Microsoft YaHei`、`Microsoft YaHei UI`、`Consolas`。
- 缺失 `Roboto`、`Noto Sans CJK SC`、`PingFang SC`、`Menlo`。

注册表记录只证明字体安装情况。应用仅请求 Regular（400）与 Bold（700），实际中文渲染效果在 Windows 运行验收。
iOS、Android、Linux、Web 未实测；Android 可用本机 MuMu 模拟器（x86 镜像）补一次，iOS／macOS 无环境。

### 7. 令牌范围：11 → 4

#### 7.1 背景：这 11 个字段原本为谁设计

dsh-go 的主题包里，排版是 4 个选字角色加 7 个数值令牌：`readingScale`、`readingLineHeight`、`headingScale`、`readingLetterSpacing`、`headingLetterSpacing`、`headingWeight`、`codeScale`。

这套设计服务于它自己的场景：**以长文聊天为主的产品**。倍率、行高、字距直接影响长时间阅读的舒适度，而 dsh-go 没有独立的"阅读设置"面板，所以这些参数被放进主题包，让一套主题同时表达配色和阅读手感。

OASX 的情况不同：页面是任务台、日志、表单和列表，主要动作是扫读和操作，不是连续阅读；字号层级另有约束——`legacy-baseline.md` 规定旧业务页保持既有字号，主题不得改动。换句话说，这套系统里"怎么排版"已经有人负责了。

#### 7.2 问题：7 个数值令牌在本仓库没有落点

复制过来之后，这 7 个字段处于三种无效状态：

1. **没有消费者。** 全仓只有 `themed_content.dart` 的三个示例组件读 `readingScale`／`readingLineHeight`／`codeScale`，而这三个组件没有任何业务页面引用。等于定义了、也解析了，但界面上没人用。
2. **一旦接入就违反基线。** 若把它们映射进全局 `TextTheme`，旧页字号、行高立刻改变，正是 `legacy-baseline.md` 禁止的。
3. **与统一字重策略重复。** `headingWeight` 允许 300–900，本次应用统一只使用 400／700，标题层级由字阶负责。

本次将数值排版职责收回应用字阶，移除主题包中的对应参数。

#### 7.3 决策：只保留 4 个选字角色

`ThemeTypographySpec` 只保留 4 个选字字段：

| 字段 | 默认 | 说明 |
|---|---|---|
| `uiFont` | `system` | 整个界面的默认字体 |
| `readingFont` | `system` | 正文、聊天内容 |
| `headingFont` | `system` | 标题 |
| `codeFont` | `JetBrainsMono` | 代码 |

以下 7 个字段从模型、序列化与校验中全部移除：`readingScale`、`readingLineHeight`、`headingScale`、`readingLetterSpacing`、`headingLetterSpacing`、`headingWeight`、`codeScale`。

排版职责划分如下。

| 问题 | 由谁回答 |
|---|---|
| 这套主题用哪套字？ | 主题包（4 个选字角色） |
| 这一层文字多大、行距多少？ | 字阶与 `legacy-baseline.md`（基线） |
| 聊天页想调大字号、放松行距？ | 后续的阅读偏好设置，不进主题包 |

最后一条是明确的边界：阅读舒适度是**用户偏好**，同一个人换主题时不该重置它；而主题是**外观选择**。dsh-go 把两者塞进同一个包，是因为它没有单独的偏好入口；OASX 有外观设置，就应该分开。等聊天页真正需要时再加"阅读"分组，用设置项表达，改 schema 不会重来。

这是 OASX 逐步调整 dsh-go schema 的第一步。第 4、5 节的复制保留规则对本节明确列出的调整让位，后续字段变化逐项说明用途、兼容行为与消费者迁移。

#### 7.4 后果与兼容

- **旧包能读。** 已导出的 JSON 仍带那 7 个键，解析时列入"已退役键"跳过，其余未知键仍按原规则报错；导出不再写入，也不做反向补写。旧包导入后按统一字阶渲染，再导出时丢弃退役参数。原先受标题倍率、字距或字重影响的外观允许随此决策变化。
- **阶段内不应用。** 4 个选字字段照常解析、随包存取，但当前不参与渲染：`applyThemePackTypography` 保留签名、直接返回入参，界面字体由 6.3 的平台表提供，包括旧页、弹层、阅读与代码样式。后续启用字体角色时，统一修改各角色消费者并验证。
- **内置主题需要清理。** `paper` 的 `headingWeight: 600`、`amber-cafe` 的 700 等取值随字段一起删除；所有引用退役字段的样式计算、示例组件和测试同步移除对应读取，删除后标题使用基底字阶及第 8 节的字重规则。

### 8. 两档字重

全应用只有 400 与 700 两个可用档位，吸附规则：**500 及以下归 400，600 及以上归 700**。

600 是应用选择的分界，用于保留原有常规与强调文字的分组。此规则独立于具体字体的中间字重匹配。

吸附统一各平台请求的字重，具体视觉粗细仍受字体影响。Segoe UI 等多字重字体也只请求 400／700。

实施覆盖 `TextTheme`、组件主题、`AppType` 样式工厂及业务中显式指定的静态字重。只变换根 `TextTheme` 无法覆盖局部 `TextStyle`，需搜索并同步替换局部 100–900 档位。保留原本未指定的字重以继续继承。主题切换动画中的字重插值沿用 Flutter 行为。

副作用需要接受：Material 2021 的 display／headline 默认是 w400，吸附后标题不会自动变粗，层级只靠字号与颜色——与旧版观感一致。若要求标题统一变粗，在 `app_theme.dart` 给 display／headline 显式写 `w700`，不改吸附规则。

### 9. 组件主题中的字体快照

`app_theme.dart` 在构建主题时把 `textTheme.labelLarge` 等**值**写入 `textButtonTheme`、`snackBarTheme`、`tooltipTheme`、`badgeTheme`、`elevatedButtonTheme`、`filledButtonTheme` 的 `textStyle`。`legacyPageTheme` 之后替换 `textTheme` 时，这些快照不会跟随，导致同一界面出现两套字体：子菜单（`TextButton`）与相邻正文不一致。

组件允许继承默认字体时，移除组件主题里重复设置的字体属性。需要自定义字号等参数时，在最终页面主题的 `textTheme` 确定后重建对应组件样式，并保留颜色、状态与几何设置。普通 `TextStyle` 和 `WidgetStateProperty` 无法自动读取后来替换的 `ThemeData.textTheme`。核对所有显式 `textStyle` 与 `titleTextStyle`，包括 outlinedButton 和 appBar。

测试通过实际组件验证普通页与旧页中的字体族、回退链及最终字重，并覆盖明暗切换和主题包切换。保留必要的自定义字号，防止修复字体来源时改变旧页密度。

## Risks / Trade-offs

- 液态玻璃在不同渲染后端表现不同：六平台分别验证；不支持的渲染路径使用同配色的普通磨砂表面，保留可用操作。
- 透明度影响可读性：校验实际合成色，文字阅读区优先保证对比度。
- 主题包涉及文件与字体：先校验后安装；Web 使用浏览器存储，不复用 dart:io 路径。

## Migration Plan

先复制 dsh-go 主题系统并完成命名及必要平台适配，再替换现有主题实现和 Mix 接入，最后接入页面、液态玻璃并核对旧版基线。暂未接入的聊天样式与空态等主题实现完整保留，不在本变更实现聊天业务。原有验证只说明旧实现的结果，不能作为复制迁移已经完成的证据。

## 已知偏差

当前代码仍含 Mix 接入和自行重写的模型、状态及配色实现；字段类型、默认值、函数与 dsh-go 尚有差异，不能视为已完成复制迁移。

**主题包没有完全接管渲染来源，尚未与 dsh-go 对齐。** dsh-go 在选包时也保留普通配色设置，区别在于有效配色优先从包生成。OASX 当前仍向主题解析传入普通配色与壁纸色：壁纸色可以覆盖包的种子色，未指定种子色的包会使用先前预设兜底，中性色另有与预设及包 id 耦合的特判。界面还继续显示普通材质设置，不能据此判断包当前生效的材质。

修复应隔离普通主题与主题包的生效来源，并保留普通选择的恢复能力；不能通过清空历史选择代替。对照依据为 dsh-go 的 `AppearanceController.selectThemePack`、`accentProvider` 和 `AppAccent.fromThemePack`；对应代码位置及实施方案维护在 code-structure.md。此处记录的是未修复的实现偏差，不是允许偏离 dsh-go 的设计决定。

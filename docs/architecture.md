# OASX 架构与代码地图

> 给要改这个仓库的人（或 AI）：§0 看全局，§1 找目录，§2–§5 看各层（原生在 §3，包在 §4，资产在 §6），
> §8 按「要改什么」找入口和检查，§9 查专题文档，§10 查验证命令。
> 代码是事实来源；本文与源码冲突时以源码为准，发现过时请直接改这里。
>
> **状态标记**：`现有` 表示代码已存在；`待建` 表示描述的是目标形态。2026-12-05 清空 `app/lib` 之后，
> 除 `packages/code_editor` 与各平台运行器外，`app/lib` 下的一切都是 `待建`。

## 0. 一页全貌

OASX 是 OAS 的跨平台 Flutter 客户端。**OAS 是服务端，OASX 是客户端**——OAS 执行与调度任务、持有任务/配置/队列/运行状态，OASX 只负责显示、操作与宿主管理。

```text
┌──────────────── OASX 客户端（一套 Flutter 代码，六端产物）────────────────┐
│                                                                          │
│   ui/            界面：页面、布局、组件、主题                              │
│        │ 读数据视图、发动作                                               │
│   state/         跨域运行时状态：当前主机、连接状态、布局模式              │
│        │                                                                 │
│   ws/            连接：主题订阅、数据镜像、动作、画面流                    │
│   host/          宿主：安装、启动、探活、守护                              │
│   platform/      平台桥：能力表、通道、原生对接                            │
│   store/         通用存储：结构化读写、Blob、凭据、缓存                    │
└──────────────────────────────┬───────────────────────────────────────────┘
                               │ ① ws  /api/ws       主题事件 + 动作
                               │ ② ws  /api/preview  裸二进制帧（独立连接）
                               │ ③ http /api/auth/*  登录与续期
                               ▼
┌──────────────── OAS 后端（Python，FastAPI + uvicorn，默认 :22888）────────┐
│   Supervisor ──spawn──▶ Backend 进程 ──spawn──▶ Worker × N（每配置一个）   │
│                                                                          │
│   /api/ws 上挂 15 个主题：ConnState（默认订阅）· ModList · ModHistory       │
│   ConfigScan · ConfigNav · ConfigArg · Worker · TaskRunning · TaskQueue     │
│   TaskQueueI18n · Restart · Update · Log · Dashboard · DevAssetsManager     │
└──────────────────────────────┬───────────────────────────────────────────┘
                               │ ADB
                               ▼
                     安卓模拟器 / 真机
```

技术栈：

| 层 | 选型 | 说明 |
|---|---|---|
| UI | Flutter 3.50.1（Dart 3.14）+ GetX | 三套布局；状态管理待定（Riverpod 未落地） |
| 连接 | `web_socket_channel` | 协议见 §5；不自造 RPC 框架 |
| 宿主 | `process_run` + `dart:io` + `path_provider` | 桌面纯 Dart，不写原生 |
| 平台 | `window_manager`、`file_picker` 等经 `platform/` 统一封装 | 见 §2.4、§3 |
| 后端 | OAS `solana` 分支 | 不在本仓库 |

五条主线：

| 主线 | 一句话 | 入口 |
|---|---|---|
| 连接 | 一条 ws 订阅主题，后端推全量与增量 | `ws/` |
| 动作 | 主题下的远程调用，回执不带业务数据 | `ws/rpc.dart` |
| 托管 | 桌面装 OAS 并起进程，Android 随包内嵌 | `host/` |
| 平台 | 六端能力不同，缺失即显式失败 | `platform/` |
| 界面 | 三套布局，域之间不互相引用 | `ui/` |

## 1. 仓库地图

| 路径 | 是什么 | 关键入口 | 状态 | 备注 |
|---|---|---|---|---|
| `app/` | Flutter 工程 | `lib/main.dart` | 现有 | 本仓库主体 |
| `app/lib/` | 新实现，当前只有空的 `main.dart` | `main.dart` | 待建 | 2026-12-05 起清空重建 |
| `app/lib-bak/` | 旧实现：`views/` `controller/` `service/` `api/` `model/` `config/` `component/` `utils/` | 旧 `main.dart` | 现有 | 随仓库同步；不参与分析；迁移完成后删除 |
| `app/test/` | 测试，结构镜像 `lib/` | `arch/import_direction_test.dart` | 待建 | 5 个旧文件仍 import 旧路径，待随新实现重建 |
| `app/tool/` | 应用级脚本 | `import_graph.dart`（待建） | 部分 | `release_windows.py` 现有 |
| `packages/code_editor/` | vendored 编辑器（原 `app/third_party/`） | `lib/code_editor.dart` | 现有 | 路径依赖 `../packages/code_editor` |
| `packages/oas_client/` | 连接层抽包（纯 Dart，不依赖 Flutter） | — | 待建 | 见 §4 |
| `packages/oas_platform/` | 通知与托盘通用平台接口 | `lib/oas_platform.dart` | 现有 | App 适配器负责业务映射 |
| `script/` | 发布说明提取 | `extract_changelog.py` | 现有 | 读 `docs/changelog.md` |
| `docs/` | 文档本体 | `architecture.md`（本文） | 现有 | 索引见 §9 |
| `docs/openspec/` | 规范驱动开发 | `规划/`、`specs/`、`changes/` | 现有 | 根目录 `openspec` 是指向它的软链接 |
| `.agents/skills/` | 流程技能 | `pr`、`review`、`audit`、`bug`、`vuln-check` | 现有 | `openspec-*` 由 CLI 生成，不要手改 |
| `.agents/rules/` | 早期 Flutter 通用规则 | `rule.md` | 现有 | 与 `AGENTS.md` 冲突时以 `AGENTS.md` 为准 |
| `.github/workflows/` | CI 与发布 | `ci.yml`、`release-*.yml` | 现有 | 发布按 `v*` 标签触发；门禁现状见 §10 |

## 2. App 的 Dart 层

### 2.1 启动与骨架

```text
main.dart (ProviderScope)
    └─> app.dart (MaterialApp)
          └─> RootGate (ui/skeleton/)
                ├─ 首次引导 → 引导页
                ├─ 尚未选择主机 → 主机选择页
                └─ 已选择主机 → HomeSkeleton
                                  └─ 导航 + 内容区 + 侧栏／抽屉
```

| 入口 | 职责 |
|---|---|
| `app/lib/main.dart` | 初始化客户端资料与应用级错误出口，在根部装配 Riverpod 的 `ProviderScope`。 |
| `app/lib/app.dart` | 装配应用根、主题、语言与路由。 |
| `app/lib/ui/skeleton/` | 根据当前接入状态展示引导、主机选择或主界面，装配导航、内容区和侧栏。 |
| `app/lib/ui/skeleton/layout/` | `layout.dart` 按窗口宽高比选择 `wide.dart`、`medium.dart` 或 `narrow.dart`。`independent_layout.dart` 接收独立页的标题、正文和操作。 |

### 2.2 界面目录

`app/lib/ui/` 的页面、弹层和专用组件按职责归组。完整功能清单见[功能结构树](openspec/规划/功能结构树.md)。

| 分组 | 目录 | 说明 |
|---|---|---|
| 骨架与布局 | `skeleton/` `skeleton/layout/` `onboarding/` | 启动与首次引导、导航与抽屉、窗口与系统栏、跨端布局 |
| 安装与接入 | `install/` `update/` `connection/` `hosts/` `engine/` `devices/` `remote/` | 安装与更新、登录与连接、主机切换、后端管理与救援、设备探测、远程配对与备份 |
| 任务与执行 | `overview/` `tasks/` `config/` | 总览负责当前运行、任务启停、队列调整、优先级、中断与续跑、实时画面和日志。任务与实例管理归 `tasks/`，参数与计划归 `config/`。 |
| 运行观测 | `statistics/` `audit/` `monitor/` | 运行统计、审计时间线、设备与环境状态 |
| 会话与回放 | `sessions/` `replay/` | 会话列表、详情与产物、归档导出、运行回放与续跑 |
| AI 与桌宠 | `chat/` `assistant/` `pets/` | AI 对话、全局助手、媒体与语音、桌宠与悬浮窗 |
| 文件与工具 | `files/` `devtools/` `diagnostics/` | 文件与工作区、资源与识别调试、插件、自检、诊断与恢复 |
| 通知与社区 | `notifications/` `share/` `community/` | 通知与公告、分享码与托管、活动日历、社区与 Star 提醒 |
| 设置与平台 | `settings/` `platform/` | 应用设置、搜索与关于、各操作系统专属界面 |
| 通用界面 | `themes/` `common/` | 品牌与主题、字体与动效、跨页复用的控件、反馈与弹层 |

**加新页面**

- 先找用户从哪里进入、要完成什么，归到已有的 `ui/<域>/`。一个域可以有多个页面，面板、弹层和专用控件也跟着所属页面。形成独立使用场景时再新增一级目录，并更新上表。
- 新增总览的执行控制、实时画面或日志时，放 `ui/overview/`。手机上的画面全屏页也放这里。文件增多时再在域内加子目录。
- `ui/` 下的业务子域各自维护页面、组件和逻辑，禁止直接导入其他业务子域的实现。跨域共用的组件、数据类型、窗口断点和独立页布局放在 `ui/common/`，骨架自身的布局留在 `ui/skeleton/layout/`。各端专属界面按上表归入 `ui/platform/`。
- 主视图导航负责切换主视区的业务目的地。`/menu` 和 `/menu/<分组>` 是窄屏专用路由。一级菜单无左上角返回按钮，二级菜单左上角返回 `/menu`，底栏左侧回到最近选中的业务目的地。独立页通过整页跳转打开，完成后回到发起跳转的目的地，主界面按当前窗口宽高比排布。采用 `auto_route`，详见 [骨架设计 · 路由方案](openspec/changes/skeleton/design.md#21-路由方案auto_route)。
- 一级菜单、二级菜单及目的地分组放在 `ui/common/navigator/`。每个主视图在自己的文件声明菜单分组、菜单文案和可选标题。总路由表引用该页的 `routeMeta`，骨架决定菜单的呈现位置。选择与返回规则见 [navigator](openspec/changes/navigator/design.md)。
- 页面组件、`@RoutePage()`、路径和该页的路由入口放在同一个源文件。先有页面，再登记路由。`ui/skeleton/router/app_router.dart` 负责导入、注册和组织路由层级。表单、按钮以及页面专属的返回处理归页面文件。共享跳转规则归路由层，页面用生成的类型化入口或回调衔接。
- 应用内跳转优先使用已登记的路径。当前页可以被替换时优先用 `replacePath`。目标页完成后需要返回原页时用 `pushPath`。
- 挂载到 `main_area` 的业务主视图，组件类名以 `View` 结尾，文件名以 `_view.dart` 结尾，路由路径末段直接拼接 `view`，无需连字符。业务名已以 `view` 结尾时沿用原名，例如 `/overview`。菜单页、独立页、骨架和面板沿用各自的命名。例如 `OverviewView` 对应 `overview_view.dart` 和 `/overview`。

### 2.3 `state/` 状态约定

- 新增状态时，先看有哪些页面要读。只有一个页面用的状态留在对应的 `ui/` 目录，多个页面共用的 Riverpod provider 放到 `state/`。
- `state/` 按业务域建子目录，与 `ui/` 的域一一对应：`state/<域>/` 放该域的 provider 与状态类，文件名用 `<域>_state.dart`。
- `state/` 各域之间禁止相互 import；跨域共用的状态、provider 和类型放到 `state/common/`，由各域引用。这条与 `ui/` 的"业务域之间不直接互引、跨域复用放 `ui/common/`"一致，由 §2.5 的依赖守卫覆盖。
- 同一份状态只有一个写入方。界面订阅状态，修改时调用所属 provider 的公开方法。
- 展示同一份数据的页面共用同一来源。已有状态直接订阅，派生值按需计算，避免另存副本。

### 2.4 其余业务目录（app/lib）

| 位置 | 职责 |
|---|---|
| `app/lib/platform/` | App 侧平台装配入口。平台专属页面放 `ui/platform/`，能力实现由 `oas_platform` 提供。 |
| `app/lib/store/` | 通用结构化读写、Blob、凭据与缓存。存储的业务数据由各功能定义。OAS 任务、配置、日志和队列以当前连接为准。 |
| `app/lib/logs/` | OASX 客户端自身的日志。新增客户端诊断日志时，统一通过这里的日志入口记录。OAS 推送的实时日志由 `oas_client` 接收，在 `ui/overview/` 展示。 |
| `app/lib/l10n/` | 本地化文案与翻译资源。新增界面文案时，在这里补对应词条。 |

### 2.5 依赖方向与守卫

`ui/` 内部分三层：`skeleton/` 在顶层，业务域在中间，`common/` 和 `themes/` 在最底层。上层可以引下层，下层不能引上层；`common/` 可以引用 `themes/`，`themes/` 不得引用渲染部件；业务域之间不直接互引，跨域复用放进 `ui/common/`。

| 调用方 | 允许引用 |
|---|---|
| `main.dart`、`app.dart` | 任何目录（App 装配入口） |
| `ui/skeleton/` | ui 内任意层，以及 `ui/` 外的目录 |
| `ui/<域>/` | 本域、`ui/common/`、`ui/themes/`，以及 `ui/` 外的目录 |
| `ui/common/` | 本目录、`ui/themes/`，以及 `ui/` 外的目录 |
| `ui/themes/` | 本目录及 `ui/` 外的目录，不引用 `common/` 或业务部件 |
| `ui/` 以外 | 只能引 `ui/` 以外的目录；`main.dart`、`app.dart` 例外 |

禁止用只有 `export` 语句的转发文件充当一个目录层：实现放在最终目录，调用方直接 import 实现文件。

守卫：`app/test/arch/import_direction_test.dart`。它扫描 `lib/` 的相对路径、`package:oasx/` 路径、条件导入和导出，覆盖 ui 分层、`ui/` 不引用 `dart:io`、`state/` 域间不互引，以及禁止纯 `export` 转发文件（统一出口白名单只减不增）。

```bash
cd app && flutter test test/arch/import_direction_test.dart
```

- 生成物（`*.gr.dart`、`*.g.dart`、`*.freezed.dart`）不参与分层判断：`app_router.gr.dart` 需要引用所有页面。
- `ui/` 的一级目录就是层。新增业务域自动纳入规则，不用登记清单；`ui/` 根下的散文件不参与分层。
- `_allowedExternal` 只记录已经存在的反向边，只减不增。import 消失后要同步删掉，否则测试会报"这条边已经不存在"。
- 现状：`skeleton/`、`common/` 和 `config/`、`connection/`、`home/`、`onboarding/`、`overview/`、`settings/` 已落地。主题模型与分平台存储在 `lib/themes/`，ZIP 校验依赖放在 `lib/pets/`，主题文案放在 `lib/l10n/`。状态层所需的强调色及其计算依赖直接放在 `lib/themes/`。`lib/workshop/` 保留从 dsh-go 搬入的导出、包模型与安装收据代码。`ui/themes/` 装配 ThemeData、语义色和渲染部件。

#### `store/` 门面

应用、启动入口、工具和业务测试通过 `import 'package:oasx/store/store.dart';` 使用存储。门面用 `export ... show ...` 逐项公开存储契约和通用类型，默认实现由门面内的 provider 创建。外部代码通过 provider 覆盖替换实现。直接验证存储实现的白盒测试和其测试装配位于 `app/test/store/`。

| 来源 | 允许的存储依赖 |
| --- | --- |
| `store/` 顶层 | 其下各域、`common/`、Dart SDK 和 lint 登记的第三方存储依赖 |
| `store/<域>/` | 本域、`store/common/`、Dart SDK 和登记的第三方存储依赖 |
| `store/common/` | 本目录、Dart SDK 和登记的第三方存储依赖 |
| 应用中 `store/` 之外的文件 | 通过包 URI 导入 `store.dart` |
| `app/test/store/` | 白盒测试可直接导入内部实现 |

`store/` 管介质根目录、读写、原子提交、数据库 schema、容量和通用备份。业务类型、键、版本、逻辑路径、序列化格式和业务迁移由使用它的功能负责。启动入口注册迁移回调，存储就绪流程按打开数据库、执行回调、清理过期记录的顺序运行。

`StoragePaths` 是原生内部实现。Blob 工厂在门面内部按平台选择实现。原生主题库仍需本地文件路径，通过门面的 `nativeBlobRootPath()` 取得 Blob 根路径，再由主题模块拼出子目录。该 API 只供原生调用方使用，平台类型 `Directory` 留在实现内。Drift 的数据库、表和适配器留在结构化存储域。

`dart run tool/check_store_boundary.dart` 扫描 `app/lib/`、`app/test/`、`app/tool/` 和 `app/web/`。它按 Dart 语法检查 `import`、`export`、`part`、带 URI 的 `part of` 和每个条件分支，违规时打印文件、行号和规则名并退出失败。`flutter test test/arch` 验证规则的正反例与真实目录。CI 运行这两项检查。Web 启动或构建前，在 `app/` 运行 `dart run tool/prepare_web_storage.dart`，从已解析的 Drift 包准备 worker 和 SQLite Wasm。

验收时用 AI 审阅整个 `store/` 的改动和 `store.dart` 的公开接口。新增接口要有实际调用方，入参、返回值、实现和注释中的业务语义都由对应功能持有。数据库、平台实现和测试夹具通过各自边界使用。本次门面约束的适用范围是 `store/`。

### 主题存储的底层机制与后续更新入口

主题库同一套 API（`list` / `load` / `install` / `exportBytes` / `remove`）在两端落在不同介质上，由 `lib/themes/theme_library.dart` 条件导出实现：

- 原生：`theme_library_native.dart` 用 `path_provider` 拿应用支持目录，主题包是真实文件夹（`theme.json` + 图片 + 字体），ZIP 解压在 isolate 里跑。
- Web：`theme_library_web.dart` 没有文件系统，整个主题包 `jsonEncode` 成一条 `shared_preferences` 记录（键 `oasx.theme.web.<id>`），图片和字体 `base64Encode` 存进去，`folderPath` 是伪 URI `theme://<id>`。
- 素材读取统一走 `theme_assets.dart` 条件导出的 `readThemeAssetBytes(path)`：原生按文件路径读文件，Web 解析伪 URI 后从那条记录里 `base64Decode`。

结构上一定要有"入口 + 两套实现"的原因是 `dart:io` 在 Web 编译期不存在；换第三方存储库只能替换 Web 那套的介质（Hive、IndexedDB 等），消不掉条件导出。要彻底合成一套，就得让原生也不用文件系统、统一用 KV 存字节，代价是失去文件夹结构和 isolate 解压。

**后续更新存储相关实现时，回到本节和 `docs/openspec/changes/theme/code-structure.md` 的"允许的适配"核对，改完同步更新这里的两套介质说明与 `docs/openspec/changes/theme/file-dependencies.md` 的路径表。**`ui/common/surfaces/` 将材质接到既有页面，弹层通过 `ui/common/app_overlay.dart` 取得背景采样。液态玻璃用于弹层容器和窄屏底栏。见[主题文件与依赖报告](openspec/changes/theme/file-dependencies.md)。
- 跨包规则（`oas_client`、`oas_platform`、`oas_runtime` 之间不得反转、不得引 `lib/src/`）等包落地后并入同一个守卫。

#### 平台包依赖边界

`oas_platform` 不依赖 OASX 应用：通用通知请求、能力和平台点击事件归平台包；业务 `Notice`、`NoticeSink`、主机/会话目标及路由归 App。App 的平台适配器实现 `NoticeSink` 并转换通用请求，平台包不反向实现 App 接口。通道常量只在平台包定义。

`app/test/arch/platform_dependency_test.dart` 检查平台包 `lib/`、`test/`、`tool/`、`example/` 的 import、export、part、URI 型 part of 和条件分支，拒绝引用 `package:oasx/` 或解析到 `app/` 的文件路径；同时检查 pubspec 的依赖、开发依赖和覆盖声明，拒绝应用包名与指向应用的 path。实际扫描 packages/oas_platform，并用临时目录正反例验证扫描器。运行 `cd app && flutter test test/arch`。

## 3. 原生层

### 3.1 现状

| 端 | 原生代码 | 状态 | 说明 |
|---|---|---|---|
| Android | `app/android/app/src/main/kotlin/` | 现有（旧实现） | 待按新结构重建：前台服务、通知、权限、内嵌后端 |
| iOS | `app/ios/Runner/` | 现有（模板） | 只需通知、权限、后台；无窗口与托盘 |
| Windows / macOS / Linux | 无自写原生 | — | 窗口与托盘由 `window_manager` 等封装，`platform/desktop/` 只包接口 |
| Web | 无 | — | 只有下载与存储配额 |

**桌面端不写原生代码**是刻意决定：`process_run` 起进程、`dart:io` 探端口、`path_provider` 定位目录，三件事 Dart 都能做。写原生意味着 Windows/macOS/Linux 三套代码与三套进程信号处理。

### 3.2 通道对照表

Dart 侧 `xxx_bridge.dart` 对应原生侧同名类，通道名 `oasx/platform/xxx`，常量集中在 `platform/channel.dart`。

| 能力 | Dart | Android | iOS | 桌面 |
|---|---|---|---|---|
| 前台服务 | `mobile/foreground_bridge.dart` | `ForegroundBridge.kt` | 不支持 | 不适用 |
| 通知 | `mobile/notify_bridge.dart` | `NotifyBridge.kt` | `NotifyBridge.swift` | 独立 `SystemNotificationClient`，不支持则显式失败 |
| 权限 | `mobile/permission_bridge.dart` | `PermissionBridge.kt` | `PermissionBridge.swift` | 不适用 |
| 分享 | `mobile/share_bridge.dart` | `ShareBridge.kt` | `ShareBridge.swift` | 不适用 |
| 窗口 | `desktop/window_bridge.dart` | 不适用 | 不适用 | 由 `window_manager` 实现 |
| 托盘 | `desktop/tray_bridge.dart` | 不适用 | 不适用 | 待定实现 |
| 文件选择 | `desktop/dialog_bridge.dart` | 移动端用系统选择器 | 同左 | `file_picker` |

`不适用` 表示该端根本不存在这个能力，调用必须抛 `CapabilityMissing`，不返回 `false`、不静默空操作。

## 4. 包

### 4.1 `packages/oas_client`（待建）

连接层抽包的唯一理由：**强制它不依赖 Flutter**。这样协议、数据树、重连语义可以用 `dart test` 单测，不必起 widget 测试；同时 pubspec 会替我们拦住「`ws/` 反向依赖界面」这类错误。

抽取时机：`ws/` 稳定之后（协议结构、订阅、动作、重连都写完并有测试）。抽取时 `app/lib/ws/` 只留一层再导出，不保留两份实现。

### 4.2 `packages/oas_platform`

平台桥抽包，理由同上：让能力表与通道定义与 Flutter 应用解耦，各端实现作为 plugin 挂在包下。

`host/` 暂不抽包。它依赖 `path_provider`、`process_run` 与前台服务，抽包收益小于前两个；等它稳定再评估。

## 5. 协议与数据流

### 5.1 一条连接承载全部业务

`/api/ws` 是唯一业务通道。**数据只从主题流出，动作只从主题流进**，没有第二套业务接口。

### 5.2 订阅

客户端发 `{t:"Log"}`（`o` 省略即 `sub`），后端立即回一条全量，之后推增量：

| 字段 | 含义 |
|---|---|
| `t` | 主题名 |
| `o` | `full` 全量 · `add` 新增 · `set` 改写 · `del` 删除 |
| `k` | 数据根下的路径，省略表示在根上操作 |
| `v` | 值；`del` 时不带 |

客户端按 `o`/`k`/`v` 维护一棵数据树：`full` 整棵替换，`add`/`set` 按路径写入，`del` 按路径删除或整棵清空。

`ConnState` 是默认订阅，连接建立即自动订上，不能手动 `sub` 或 `unsub`。

### 5.3 动作

```text
客户端  {t:"TaskQueue", o:"rpc", f:"start", v:{...}, i:"abc"}
后端    {t:"TaskQueue", i:"abc"}                 成功：不带 v
后端    {t:"TaskQueue", i:"abc", v:"错误信息"}    失败：v 是错误串
```

**动作不回业务数据。** 成功只表示服务端收到了；真实结果通过该主题的订阅推送到达。所以业务代码的写法是「订阅 + 发动作 + 等数据变化」，不是「调接口取返回值」。

必须先 `sub` 才能 `rpc`，否则服务端返回 `Cannot do RPC before subscribing topic`。

### 5.4 画面流

`/api/preview` 是第二条 WebSocket，**不是主题协议**：帧是裸二进制，前 7 字节为帧头（`Preview_` / `PreviewS`，对应 normal / realtime 两种速度）。

- 每个连接只缓存最新一帧（丢帧不排队）。
- **订阅不等于开流**：先 `sub Preview`，再 `rpc preview_start`；`preview_stop` 或取消订阅才停。不开始就收不到任何帧，后端也不编码。
- 离开需要画面的界面必须停止，否则后端持续截图耗 CPU。

### 5.5 重连与续期

| 场景 | 行为 |
|---|---|
| 普通断线（网络、后端重启） | 退避重连；断开期间保留数据并标记陈旧；**重连成功后先清空该主机全部主题数据，再按活跃订阅重发** |
| 关闭码 4001 + 原因 `alasio:auth-failed` | 凭据被拒，停止重试，转「已拒绝」 |
| 关闭码 4001 但原因不符 | 只当作这条连接被拒，重连；不跳登录 |
| 关闭码 4002 | 令牌轮换，直接重连 |
| 服务端关闭 1001 | 后端退出，按普通断线处理 |

心跳：服务端空闲 30 秒发 `ping`，客户端必须 15 秒内回 `pong`，否则被服务端断开。心跳消息是裸字符串，不是 JSON。

续期：令牌轮换后，客户端 `POST /api/ws/renew` 换一次性凭据，再在连接上发 `{o:"auth", v:code}` 续期。失败不影响连接存活。

### 5.6 一条「开始任务」的完整链路

```text
1. 进入任务页 → sub TaskQueue、sub Worker、sub ConnState（默认已有）
2. 页面读到 TaskQueue 的全量，渲染列表
3. 用户点开始 → rpc TaskQueue.start {configId}，带 i
4. 后端执行 → 改内部状态
5. 后端推 Worker add/set，TaskQueue 的项状态变化
6. 客户端按路径更新数据树，界面跟着变
7. 后端回 {i} → 客户端把按钮的 pending 状态清掉（不带业务数据）
```

## 6. 资产与生成物

| 位置 | 用途 |
|---|---|
| `docs/assets/` | 资产真源，包括图标、字体与许可、宠物包、主题、模板、设计稿及 `goldens/<域>/`。 |
| `app/assets/` | Flutter 打包资源，由真源同步或生成，应可完整重建。 |
| 各端运行器的资源目录 | 平台要求的资源，由对应工具生成，例如应用图标。 |

- 目前 `app/assets/` 中的真源待迁。应用图标用 `dart run flutter_launcher_icons` 生成，已跟踪的产物和输入一并提交，构建产物留在 Git 之外。
- 生成物通过修改输入后重生成维护。资产路径检查待接入 `app/tool/check_assets.py`，已跟踪产物在 CI 重生成后用 `git diff --exit-code` 校验。

## 7. 关键约束速查

- 新增主视图时在对应 `_view.dart` 声明 `@RoutePage`、`path` 和 `routeMeta`，并在 `Skeleton` 子路由注册一次，实例和任务复用带稳定 ID 的路径模板。
1. **状态单一写入方**。跨页状态归 `state/`，页面共用同一数据来源。见 §2.3。
2. **生成物从输入更新**。修改真源，重跑生成器。见 §6。
3. **依赖方向**。`ui/` 内按 skeleton → 业务域 → `common`/`themes` 单向引用；`ui/` 外只允许 App 入口引用 `ui/`。守卫见 §2.5。
4. **敏感操作**。进程控制以托管归属为准，服务端操作以 OAS 的授权与回执为准。失败须显式报告。见 §3、§5。
5. **协议改动**。同步核对 OAS `solana` 契约、客户端调用方和兼容性。业务状态以主题推送为准。见 §5。
6. **平台能力**。在装配入口选择实现，缺失能力抛 `CapabilityMissing`。见 §3。
7. **验证边界**。进程、窗口、权限和后台行为在受影响平台实跑，记录实际验证范围。见 §10。

## 8. 改哪儿：任务导航

新目录尚未落地，下表「主要文件」列的是目标位置。落地前实际改动只能落在 `lib-bak/` 之外的现有文件上。

| 要改什么 | 先读 | 主要文件 | 检查 |
|---|---|---|---|
| 新增一个页面 | §2.2、§2.5 | `ui/<域>/<域>_page.dart` | `flutter analyze`；进 CI 的依赖守卫必须过 |
| 新增一个界面域 | §2.2、§2.5 | `ui/<域>/`、本节表格 | 一级目录即层，守卫自动纳入；本表格与守卫规则保持一致 |
| 新增一个订阅 | §5.2 | `ws/event.dart`、`ws/topic.dart` | 主题名与后端注册名逐字一致；单测用后端夹具 |
| 新增一个动作 | §5.3 | `ws/rpc.dart` | 单测覆盖成功、超时、服务端错误三种结果 |
| 重连 / 断线行为 | §5.5 | `ws/client.dart` | 手动断网、重启后端各一次 |
| 画面流 | §5.4 | `ws/preview.dart` | 只订阅不开始 → 无帧；离开界面 → 后端停止编码 |
| 安装与环境检测 | §2.4、§3.1 | `host/local/detect.dart`、`installer.dart` | 有/无 Python 环境各跑一次 |
| 进程启动与守护 | §3.1 | `host/local/launcher.dart`、`supervisor.dart` | 端口占用、启动即退出、连续崩溃三种情形 |
| 新增平台能力 | §3.2 | `platform/*/xxx_bridge.dart`、`platform/channel.dart` | 四端能力表单测；不支持端抛 `CapabilityMissing` |
| 存储门面 | §2.5 | `tool/check_store_boundary.dart`、`test/arch/store_direction_test.dart` | `cd app && dart run tool/check_store_boundary.dart && flutter test test/arch` |
| 新增资产 | §6 | `docs/assets/`（真源）、`app/assets/`（产物） | `app/tool/check_assets.py`；真源与产物同一个提交 |
| 依赖方向 | §2.5 | `test/arch/import_direction_test.dart` | `cd app && flutter test test/arch` |
| CI | §10 | `.github/workflows/ci.yml` | 本地无法完整验证，写「交给 CI」 |
| 发布 | §10 | `.github/workflows/release-*.yml` | 本地无法完整验证，写「未运行」 |

## 9. 文档索引（docs/）

```text
docs/
├─ architecture.md              本文：代码地图、约定、验证矩阵
├─ changelog.md                 按版本记录改动，发版时取对应版本正文
├─ release.md / roadmap.md      空占位，首次发版/排期前补
├─ testing/                     人工平台验证记录，一平台一份
├─ research/                    调研与复盘，随仓库入库
└─ openspec/                    OpenSpec 文件本体（根目录 openspec 是它的软链接）
   ├─ config.yaml
   ├─ 规划/                     功能结构树、基建结构树、capability 清单、目标目录结构、开发方式
   ├─ specs/                    已归档的能力要求与验收场景（只由 archive 写入）
   └─ changes/                  进行中的变更 + archive/
```

| 位置 | 什么时候读 |
|---|---|
| `docs/testing/` | 查哪个提交在哪个设备验过、做了什么、哪些没验和原因 |
| `docs/research/` | 查临时调研；正式结论归入本文或相应规范 |
| `docs/openspec/规划/` | 从《开发方式》了解改动流程，从功能树与能力清单查归属 |
| `docs/openspec/specs/` | 查能力**当前**应有的行为与验收场景 |
| `docs/openspec/changes/` | 查某次变更为什么做、怎么做、做到哪 |
| `AGENTS.md` | 硬规则：分支、提交粒度、红线 |
| `CONTRIBUTING.md` | 外部贡献者入口、环境准备与常用命令 |
| `.agents/skills/review/references/` | 审查时的契约门禁、红线、验证映射 |
| `.agents/rules/rule.md` | 早期通用规则，只作参考；冲突时以 `AGENTS.md` 为准 |

OpenSpec 的进行中变更一般含 `proposal.md`、`specs/<capability>/spec.md`、`design.md`、`tasks.md`。归档时差异合并进 `specs/`，整份变更移入 `changes/archive/`。变更 ID 用英文动词短语，能力 ID 用英文名词短语，统一连字符分词。

**本文与变更的分工**：目录、规则、协议、验证命令写在本文；变更只写「为什么改、验收什么」，引用本文的章节号，不复述规则。两边冲突时以本文为准。

## 10. 验证与 CI

按 `AGENTS.md` 的验证矩阵选最小充分集。应用检查在 `app/` 运行，只记录真实执行的命令与退出码。

| 改动面 | 命令 |
|---|---|
| 应用代码 | `cd app && flutter pub get && dart format --output=none --set-exit-if-changed lib test && flutter test test/arch && flutter analyze --no-fatal-infos && flutter test` |
| 依赖方向 | `cd app && flutter test test/arch` |
| 存储门面 lint | `cd app && dart run tool/check_store_boundary.dart` |
| 格式 | `cd app && dart format --output=none --set-exit-if-changed lib test` |
| lint | `cd app && flutter analyze --no-fatal-infos`（`analysis_options.yaml` 中提升为 error 的规则会阻断） |
| 桌面构建 | `cd app && flutter build windows`（另 macos / linux） |
| 移动构建 | `cd app && flutter build apk --release`（iOS 需 macOS） |
| Web 构建 | `cd app && dart run tool/prepare_web_storage.dart && flutter build web --base-href="/OASX/"` |

**CI 门禁**：`.github/workflows/ci.yml` 的 `ci-ok` job 汇总 `changes`、`analyze`、`test`。应用改动要求格式、结构守卫、lint 与静态分析、测试全部成功；纯文档改动要求这些 job 正确跳过；范围判定失败或必跑检查异常则汇总失败。`CI OK` 需由维护者在 GitHub 登记为 `solana` 的 PR 必需检查，登记前 CI 只是报告。

引用基线时必须说明口径，不能把「其余通过」写成「测试通过」。


### 通知与桌面托盘实现

- `app/lib/notices/`：事件、偏好、纯决策、NoticeSink 与 FIFO 模态许可。
- `app/lib/state/notifications/`：运行期记录、未读、前后台迁移、点击匹配；仅偏好经 store 门面持久化。
- `app/lib/ui/notifications/`：横幅和通知中心；`ui/home/notification_test_view.dart` 经真实分派链提供演示入口。
- `app/lib/state/tray/`：托盘偏好与可用性；`platform/tray/`：图标和业务菜单适配。
- `app/lib/app.dart`：连接两个独立状态域，未读驱动托盘闪烁；窗口关闭偏好位于设置页，默认退出。
- `packages/oas_platform/lib/src/`：系统通知和托盘客户端。依赖方向为 App → 平台包 → 第三方插件，平台包不导入 App。

当前尚无真实 OAS 事件订阅接入；通知测试入口不代表远程推送已可用。平台验收状态见 [通知与托盘验证](testing/notifications-and-tray.md)。

# OASX 应用日志系统调研

调研日期：2026-12-08。本文是实施前调研与建议，不代表日志系统已经实现或库选型已经批准。

2026-12-12 修订后的依赖、保存方式和保留策略见 [OpenSpec 设计](../openspec/changes/logging-diagnostics/design.md)。本文中的旧版本与方案保留为调研记录。

## 1. 范围与结论

本次研究 OASX 客户端自己产生的日志：启动、设置读写、主题加载、客户端连接生命周期、平台调用、应用异常及诊断导出。OAS 推送的任务日志、OAS 子进程 stdout/stderr、设备执行日志不进入这条日志流；即使由 OASX 托管或转发，其生产者仍是后端。连接失败的客户端事件属于本范围，服务端返回的整段任务输出不属于。

库选型已定：不用任何日志库（含项目已有的 `logger`），采集、抓错误、脱敏、格式化和写文件全部自己写，控制台用 `debugPrint`。日志文件用普通 txt，一行一条。关键是日志拿来排错，所以直接在同一个文件里写两类内容——平时记关键动作，出错时记错误类型、消息和堆栈，按时间顺序混排，打开一个文件就能看到前因后果。

脱敏照抄 dsh-go 按密钥前缀逐一识别的完整方案（`sk-`、`ghp_`、`AIza`、私钥块、JWT、URL 密码等），把它从 Flutter UI 代码里剥出来单独放，测试一起带走。导出原生端用 `file_picker` 的 `saveFile()`、Web 用浏览器下载：当前锁定的 8.3.7 在五个原生端都支持 saveFile，Web 下载用手写的 Blob 即可，不追求保存对话框。

从 dsh-go 借鉴：包住原有错误处理器、保留有界快照、完整脱敏。不复制它的双份存储（内存存正文、落盘只留元数据）、诊断 ZIP、查看页和发布流程——那些是为"把包发给不在现场的开发者"设计的。导出也不用它的系统分享／存 Downloads，那套覆盖不了六端。

版本现状与后续：`app/pubspec.yaml` 当前锁的 `file_picker 8.3.7`（2025-02）和 `package_info_plus 8.3.1`（2025-08）都落后于稳定版（13.6.1 / 10.2.2）。本次决定把这两个包升到最新，但作为独立的依赖升级变更，不混在日志实现里，放在后面单独做。日志方案不依赖这次升级：当前 8.3.7 已覆盖五个原生端的 `saveFile()`，Web 走浏览器下载。升级时要注意 file_picker v12 起的破坏性 API 改动，现有 `pickFiles()` 等调用点需一并回归。

## 2. 调研基线与资料

所有仓库文件变更只发生在本次 worktree：

```text
C:\Users\neptine\.codex\worktrees\oasx-logging-research\OASX
```

- OASX：从最新 `origin/solana` 创建，基线 `b213ab3ef41d87a5c286cc4fc013a071eb1043c2`。
- dsh-go：只读检查本地 `D:\Project\dsh-Go`，HEAD `3b9fbbbb5953ad1afc383ddec16bd63bc02c3442`。该目录另有未提交内容，本文只对实际读取的日志相关源码作结论，没有同步或修改该仓库。
- Obsidian：通过 CLI 读取 `source/_posts/class/flutter/flutter-log.md`，库目录是 `C:\Users\neptine\Documents\Obsidian Vault`；未修改笔记。
- 当前包元数据来自 pub.dev 官方 API，上游能力来自官方 README。浏览工具连续返回 HTTP 400，改用 PowerShell HTTPS 请求核对，未下载依赖或修改 lockfile。

## 3. OASX 当前实际状态

### 新实现

[`app/lib/main.dart`](../../app/lib/main.dart) 已有初始化和 Riverpod 根组件，并非架构文档部分旧描述中的空文件。它依次初始化 Flutter binding、LiquidGlassWidgets 并启动应用，目前未接入应用日志、`FlutterError.onError` 或 `PlatformDispatcher.instance.onError`。

`app/pubspec.yaml` 已声明 `logger: ^2.6.2`，当前 `app/pubspec.lock` 实际解析为 `2.7.0`。新方案不依赖任何日志库，改造时移除该声明；`logger` 目前仅用于控制台打印，去掉后用 `debugPrint` 替代。其余依赖不动。

[`overview_log_panel.dart`](../../app/lib/ui/overview/overview_log_panel.dart) 是实例总览中的模拟任务日志，当前数据来自硬编码记录。它不是应用自身日志入口，也不能作为本次日志查看器直接接上应用日志。

### 旧实现可利用的部分

[`app/lib-bak/utils/logger.dart`](../../app/lib-bak/utils/logger.dart) 已实现：

- Web 使用控制台；非 Web 使用文件与控制台双输出。
- `ProductionFilter`、`SimplePrinter(printTime: true)`、UTF-8 文件输出。
- Windows debug 写到工作目录的 `.dart_tool/oasx-logs/logs`；其他非 Web 平台使用应用缓存目录下的 `logs`。
- 初始化时按日期建立 `yyyy-MM-dd.txt`，清理文件名日期早于 30 天的日志。

不能原样恢复为完整方案：

- 文件名日期只在初始化时计算，长时间运行跨日不会自行换文件。
- 仅按保留天数清理，没有单文件和总空间上限。
- 此入口没有有界内存历史、统一脱敏或 Flutter/平台未捕获错误挂钩。
- 目录操作含同步 I/O，清理异步任务没有等待完成；写入失败和退出 flush 的产品行为尚未形成统一约定。
- 文件无 ANSI、Web 条件导入、异常原样保留堆栈等仍需实际验证，不能把 `kIsWeb` 分支当成 Web 可用性的证明。

旧 `main.dart` 确实在服务初始化前调用 `initLogger()`；旧服务中的 GetX `printInfo/printError` 也不能未经核实就认定都已经进入此 logger 的文件输出。

## 4. dsh-go 的应用日志链路

以下源码路径均相对 `D:\Project\dsh-Go`，不是 OASX 的实现。

### 4.1 入口与错误捕获

`app/lib/main.dart` 的 `_startApp()` 在 binding 初始化后、语言与启动状态等异步初始化前调用 `appErrorCapture.install()`。

`app/lib/diagnostics/app_error_log.dart` 中：

- `AppErrorSource` 分为 `flutter`、`platform`、`session`。
- `AppErrorCapture` 包装 `FlutterError.onError` 与 `PlatformDispatcher.instance.onError`，先记录，再调用之前的 handler。
- 平台 handler 保留前一个回调的布尔返回值；没有前一个回调时返回 false，不把“记录过”伪装成“已处理”。
- 没有为了捕获错误新增 zone。卸载只恢复自己仍持有的注册，避免覆盖后装的处理器。
- `state/chat_state.dart` 对部分会话错误显式调用 `appErrorLog.record`；因此不是只靠全局钩子。

限制：这是主 isolate 的应用错误路径，不等于捕获所有 isolate、原生 crash 或进程被杀，也不是通用 info/debug 操作日志系统。

### 4.2 有界内存与先脱敏

`AppErrorLog` 用 Queue 保存最近 40 条记录，每条包含时间、来源、脱敏消息、脱敏堆栈。消息最多 4000 字符，堆栈最多 8000 字符；输入还另有 16000 字符上限，超长行、截断私钥等有专门处理。

记录时完成脱敏，然后才进入队列与持久化分支。`snapshot()` 返回不可修改的快照；变更通知用 microtask 合并，避免错误风暴连续刷新或监听器错误递归唤醒。记录过程也处理了异常对象 `toString()` 自身失败或重入的情况。

`diagnostics/redact.dart` 负责 ANSI、Bearer/Basic、口令字段、token、私钥、URL 凭据和已知密钥格式等处理，还依赖 `ui/chat/secret_mask.dart`。照抄时不能只搬 `redact.dart` 一个文件，要把 `secret_mask.dart` 的扫描逻辑一起剥出来，测试也带走；OASX 若有额外凭据形态再往前缀表里加。

这些复杂分支在 dsh-go 的测试中有具体触发条件。按最新决定，脱敏照抄这套按密钥前缀逐一识别的方案，测试一起带走；OASX 自己的凭据形态若有新增，再往前缀表里加。

### 4.3 持久化只留错误元数据

完整脱敏消息和堆栈保留在应用进程内存中。`AppErrorLog._persist()` 经 `DiagnosticsChannel.recordAppError()` 发送的是：

- 错误来源。
- 白名单错误类型，不认识的归为 `OtherError`。
- 最多 6 个允许的 package 源码位置，不发送异常正文。

Android 的 `DiagnosticsPlugin.kt` → `DiagnosticsEvidence.kt` → `EvidenceStore.kt` 将这类信息写入私有 `noBackupFilesDir/diagnostic-evidence`。后台单写入线程和容量 64 的队列承担 I/O；写入失败或队列满会报告不可用，后续成功写入可清除此失败状态。

`EvidenceStore` 每类最多 40 条、单文件最多 24 KiB，以临时文件、sync 和原子替换写入；对外汇总声明 64 KiB 上限。它不是按天追加的完整应用日志文件。OHOS 也有 `DiagnosticsPlugin.ets` 接口实现；本次没有完整核对其落盘细节，不能把 Android 行为推广为全平台承诺。Dart 通道在缺少插件时不会得到同等持久化能力。

### 4.4 导出与引擎日志分离

`diagnostics/diagnostics_bundle.dart` 从快照生成 ZIP：

| 条目 | 内容 | 对 OASX 的参考价值 |
|---|---|---|
| `app-errors.json` | 当前进程的脱敏应用错误，非空才加入 | 可借鉴 |
| `app-evidence.json` | 原生侧保留的有界故障元数据 | 后续确需重启后证据时再考虑 |
| `engine.log` / `failure.log` | 引擎输出及故障附近输出 | 不进入本次应用日志流 |
| `summary.json` / `settings.json` | 诊断摘要，敏感设置转为是否已配置等信息 | 可借鉴按白名单导出 |

导出再次处理脱敏。设置诊断页、`automatic_diagnostics.dart` 等负责更大的诊断与发布工作流，本次不建议迁入 OASX。库本身也没有替应用决定自动上传行为。

### 4.5 已有测试证据

`app/test/diagnostics/app_error_log_test.dart` 覆盖有界记录、不可变快照、脱敏、截断、重入、通知合并、旧 handler 返回值与异常传播、卸载不覆盖后来处理器、root-zone 异步错误及诊断包收录。

本次只阅读了测试，没有运行 dsh-go 测试，因此这些是测试覆盖范围的源码证据，不是本次执行通过的结果。

### 4.6 代码地图（照抄用）

本节是照着 dsh-go 抄时的定位清单。路径均相对 `D:\Project\dsh-Go`。所有文件路径、类名、依赖均来自 2026-12-12 实读源码。

#### 一条错误从发生到落盘的完整流程

```text
App 抛异常
→ lib/main.dart:27  appErrorCapture.install() 提前挂上 FlutterError.onError / PlatformDispatcher.onError
→ AppErrorCapture 先调 log.record(...)，再原样调回旧 handler、返回旧值（不吞错）
→ AppErrorLog.record()  生成 AppErrorRecord → _text() 脱敏 → 进 40 条有界队列 → 异步 _persist()
→ _persist()  从堆栈抠出白名单错误类型 + 最多 6 个 package: 源码位置（正文不落盘）
→ DiagnosticsChannel.recordAppError()  MethodChannel('dsh/diagnostics') 发过去
→ DiagnosticsPlugin.onMethodCall  "recordAppError" 分支
→ DiagnosticsEvidence.record()  sanitize 校验 → 单线程队列排队
→ EvidenceStore.append()  临时文件 + fsync + 原子替换到 noBackupFilesDir/diagnostic-evidence/appErrors.json（24 KiB / 40 条）
```

导出是另一条线：用户点导出 → `collectDiagnostics()` 汇总内存快照 + 原生 evidence + 引擎日志 → `DiagnosticsBundle.build()` 打成 ZIP，所有字符串过一遍 `redactJson`。dsh-go 交付 ZIP 走 `DiagnosticsExporter`：`share()` 用 share_plus 弹系统分享面板，`saveToDownloads()` 走原生 channel 存到手机 Download 目录。这是手机端玩法，桌面和 Web 覆盖不了，OASX 不抄这部分。

#### 要出哪些文件（结构树）

```text
D:/Project/dsh-Go/app/
├── lib/main.dart
├── lib/diagnostics/
│   ├── app_error_log.dart
│   ├── redact.dart
│   ├── ansi.dart
│   ├── diagnostics_channel.dart
│   ├── diagnostics_bundle.dart
│   └── zip_writer.dart
├── lib/ui/chat/secret_mask.dart
├── lib/state/chat_state.dart
└── android/app/src/main/kotlin/io/github/ccch1mneyyy/dsh_app/diagnostics/
    ├── DiagnosticsPlugin.kt
    ├── DiagnosticsEvidence.kt
    └── EvidenceStore.kt
```

#### 每个文件的类、含义与文件依赖

| 文件 | 重要类 / 入口 | 一句话职责 | import 依赖 |
|---|---|---|---|
| `lib/main.dart` | `main()` / `_startApp()` | binding 初始化后立刻装错误捕获 | `app_error_log.dart`、`app.dart` |
| `lib/diagnostics/app_error_log.dart` | `AppErrorLog`、`AppErrorRecord`、`AppErrorCapture`、单例 `appErrorLog`/`appErrorCapture` | 抓错误、脱敏、有界内存、异步落盘元数据 | `diagnostics_channel.dart`、`redact.dart`、`dart:ui`、`flutter/foundation` |
| `lib/diagnostics/redact.dart` | `redactDiagnostics`、`redactLines`、`redactJson` | 脱敏总入口：去 ANSI、按密钥格式遮盖、赋值项遮盖 | `ansi.dart`、`../ui/chat/secret_mask.dart`(`findSecrets`) |
| `lib/diagnostics/ansi.dart` | `stripAnsi` | 去掉颜色转义序列 | 无 |
| `lib/ui/chat/secret_mask.dart` | `SecretSpan`、`findSecrets`、`maskSecrets` | 线性扫描识别 sk-/ghp_/JWT/私钥块/URL 密码等凭据 | Flutter material/rendering、l10n、theme（抄的时候依赖最重，需把扫描逻辑剥出来） |
| `lib/diagnostics/diagnostics_channel.dart` | `DiagnosticsChannel`、`NativeDiagnostics`、错误类型白名单 | Dart↔原生通道，原生返回值再过一道白名单过滤 | `flutter/services`、`flutter_riverpod`、`system_ime_evidence.dart`、`state/android_features.dart` |
| `lib/diagnostics/diagnostics_bundle.dart` | `DiagnosticsSnapshot`、`DiagnosticsBundle`、`collectDiagnostics` | 汇总快照、打成诊断 ZIP | `app_error_log.dart`、`redact.dart`、`diagnostics_channel.dart`、`zip_writer.dart`、多个 state provider |
| `lib/state/chat_state.dart` | `appErrorLog.record(AppErrorSource.session, ...)` 在 830/930/1721 行 | 业务层显式记录会话错误，不只靠全局钩子 | `app_error_log.dart` |
| `.../diagnostics/DiagnosticsPlugin.kt` | `DiagnosticsPlugin` | MethodChannel `dsh/diagnostics` 的原生入口，后台线程干活 | `DiagnosticsEvidence.kt`、VoiceDiagnostics、RuntimeManifest |
| `.../diagnostics/DiagnosticsEvidence.kt` | `DiagnosticsEvidence` | 校验字段、单线程队列、失败状态、汇总快照 | `EvidenceStore.kt` |
| `.../diagnostics/EvidenceStore.kt` | `EvidenceStore` | 真正写盘：临时文件 + fsync + 原子替换、有界清理 | 纯 Java IO + org.json |
| `lib/diagnostics/zip_writer.dart` | `ZipEntry`、`buildZip` | 打 ZIP（导出用） | 无 |

#### 类与类之间的耦合接口（谁调谁、传什么）

- `AppErrorCapture` → `AppErrorLog.record(source, error, stack)`；捕获后调旧 handler 传原始 `FlutterErrorDetails` / `(error, stack)`。
- `AppErrorLog._persist()` → `DiagnosticsChannel.recordAppError(source, errorType, stack)`；传的是类型和源码位置，不是正文。
- `DiagnosticsChannel._record()` → `MethodChannel.invokeMethod('recordAppError', fields)`；`MissingPluginException`/`PlatformException` 都吞掉，不影响原错误链。
- `DiagnosticsPlugin` → `DiagnosticsEvidence.record(context, kind, raw, result)`；`kind` 只接受 `appErrors`/`voiceStages`。
- `DiagnosticsEvidence` → `EvidenceStore.sanitize(kind, fields, at)` 先校验 → `append(kind, fields, at)` 写盘。
- `DiagnosticsBundle.build()` → `collectDiagnostics(ref, at)` 取快照；`appErrors` 来自 `appErrorLog.snapshot()`。

#### 测试位置（抄的时候一起带走）

- `app/test/diagnostics/app_error_log_test.dart` — 有界、脱敏、截断、重入、旧 handler 返回值、卸载不覆盖后来者。
- `app/test/diagnostics/redact_test.dart`、`quoted_secret_redaction_test.dart`、`diagnostics_pem_redaction_test.dart`、`shared_redaction_test.dart` — 脱敏各种边界。
- `app/android/app/src/test/kotlin/.../diagnostics/EvidenceStoreTest.kt` — 单文件 24 KiB、40 条、原子替换。

#### 抄写取舍

核心必抄：`app_error_log.dart` + `redact.dart` + `ansi.dart` + `secret_mask.dart` 的扫描逻辑（错误捕获、脱敏、有界快照）。脱敏按完整方案抄，`secret_mask.dart` 的前缀表和 `_Scanner` 整套拿过来；它拖着 Flutter UI 依赖，不能整个文件搬，把扫描逻辑剥出来单独放，配套的脱敏测试也一起带。

不抄：三个 Kotlin 文件（`DiagnosticsPlugin` / `DiagnosticsEvidence` / `EvidenceStore`）——它们落盘的是"错误类型 + 源码位置"元数据，与本变更"完整正文写进按天 txt"的方案对不上，原生落盘用 Dart 的 `dart:io` 自己写，不走 MethodChannel。`diagnostics_bundle.dart`/`zip_writer.dart`/`diagnostics_export.dart` 那套诊断 ZIP 与分享／存 Downloads 的交付也不抄——六端用不了，OASX 导出原生端走 `file_picker`、Web 走浏览器下载。

## 5. 日志库怎么选

结论：**不引入任何日志库，连项目里已有的 `logger` 也去掉。**

原因是这套日志真正要做的事——抓未捕获错误、按密钥前缀脱敏、写按天的 txt、从文件里挑出故障文件导出——没有任何库能包办。库最多只能帮上"格式化 + 打印控制台"这一小段。既然抓错误和脱敏本来就得自己写，文件格式也是自己定的普通 txt，再把记录交给一个库去打印纯属绕一圈。所以自己拼一行文本、用 `debugPrint` 输出到控制台，写文件和脱敏也自己来，不养一个只干打印的库。

各候选为什么都不选：

- **logger**：项目里已装，但它在这里只剩"打个控制台"的作用，不值得为这一句话留一个依赖。改造时移除。
- **talker**：送一个应用内查看页，但当前不做查看页，为了用不上功能引入一串依赖不划算。以后真要查看页再单独评估。
- **logging**：只生成日志事件，写文件照样自己接，等于多一层空壳。
- **logger_easier、f_logs**：前者带一堆用不上的依赖，后者跟项目 Dart 版本对不上。

去掉 `logger` 后：`Level` 级别枚举换成自己的（info/warning/error），控制台输出改为自己拼一行、用 `debugPrint`，生产构建只输出 info 及以上。日志行的格式、脱敏、写盘都不变。

下面是调研时查到的各库版本，留作核对，不是升级建议：

| 候选 | 核实到的版本 | 判断 |
|---|---|---|
| [logger](https://pub.dev/packages/logger) | 2.8.0 | 项目已有，但只剩打印控制台的作用，移除 |
| [talker](https://pub.dev/packages/talker) + [talker_flutter](https://pub.dev/packages/talker_flutter) | 5.3.0 | 想要 App 内查看页时再说 |
| [logging](https://pub.dev/packages/logging) | 1.3.0 | 只给零件，不划算 |
| [logger_easier](https://pub.dev/packages/logger_easier) | 0.0.3+1 | 用不上的依赖，排除 |
| [f_logs](https://pub.dev/packages/f_logs) | 2.0.1 | Dart 版本对不上，排除 |

以上是调研时查到的版本，留作核对，不是升级建议；本变更不引入其中任何一个。

上游来源：[logger README](https://github.com/SourceHorizon/logger/blob/main/README.md)、[Talker README](https://github.com/Frezyx/talker/blob/master/README.md)、[logging README](https://github.com/dart-lang/core/blob/main/pkgs/logging/README.md)。精确 SDK 与依赖声明可核对各包的 `https://pub.dev/api/packages/<包名>`。当前 README 可能随上游变化，具体实现以选定版本的 API 为准。

## 6. 建议的最小 OASX 方案

### 6.1 单一入口与数据流

```text
关键动作（启动 / 设置 / 连接）─┐
Flutter 未捕获错误 ───────────┼→ 应用日志入口（自己写）→ 完整脱敏 → 有界记录
平台未捕获错误 ──────────────┘                         ├→ 控制台
                                                      ├→ 同一个 txt 文件
                                                      └→ 手动导出（file_picker，六端）

OAS 任务推送 / 后端进程输出 → 各自的后端日志路径
```

两类记录按时间顺序写进同一个 txt 文件：平时是关键动作，出错时多一条带错误类型、消息和堆栈的记录。落点为 `app/lib/logs/`。不预先创建抽象包、后台 isolate 或独立状态机；业务只调用一个入口，Riverpod 负责提供实例。

记录字段：UTC 时间、级别、事件或消息；错误记录另带类型、消息和堆栈。写入前按 dsh-go 的完整方案脱敏：按密钥前缀逐一识别（sk-、ghp_、AIza、私钥块、JWT、URL 密码等），扫描逻辑从 Flutter UI 代码里剥出来单独放，测试一起带走。不收集设置全文或 OAS 任务输出。

接管框架和平台错误时延续已有 handler 语义——先记一条再原样交给原处理器，不改返回值；初始化发生在可能失败的启动工作之前。首次文件输出尚未就绪时，先保留有限内存与控制台记录。

### 6.2 输出与平台差异

| 平台 | 首轮建议 | 需要真实验证的点 |
|---|---|---|
| Windows / Linux / macOS | 控制台、有界内存、应用私有目录下按天的文件（保留一周）、file_picker 保存框导出 | 目录权限、长时间运行、退出 flush、文件被占用与空间不足 |
| Android / iOS | 有界内存与应用私有按天文件（保留一周）、file_picker 保存导出 | 暂停与恢复、文件路径、保存能力、系统杀进程后的尾部丢失 |
| Web | 浏览器控制台、有界内存、浏览器下载 | 文件适配条件导入、release 构建、浏览器下载；不承诺常驻本地文件 |

日志文件用普通 txt，一行一条记录，带时间、级别和事件，不带 ANSI、边框和装饰横线。控制台可用简短文本格式。stdout 与文件分别格式化，但都接收已经脱敏的记录。

按 UTC 日期一天一个文件，只保留最近七天，超过一周的删除；不设大小上限，单日文件可能较大。内存条数和单条长度也必须有限。

不用任何日志库：格式化、抓错误、脱敏、写盘全是自己写的逻辑，控制台用 `debugPrint` 输出，脱敏照抄 dsh-go 的扫描方案。文件失败保留控制台/内存并显示可诊断状态，不能递归写入同一个失败输出或无限重试；导出失败明确返回失败结果。

导出按平台走：桌面与移动端用 `file_picker` 的 `saveFile()` 弹系统保存框（当前 8.3.7 这五端都支持）；Web 用浏览器下载即可，不追求保存对话框——它对日志导出没什么用，用户要的只是把文件拿到手。dsh-go 的 share_plus 系统分享和原生存 Downloads 只适合手机，覆盖不了六端，不抄。Web 那份手写 Blob 下载保留，file_picker 只用在原生端。

### 6.3 dsh-go 的取舍

直接借鉴：应用/后端分流、早期错误挂钩、保留原 handler、有界快照、按密钥前缀逐一识别的完整脱敏（连测试一起抄）。

不迁入：双份存储（内存存正文、落盘只留元数据）及其三个 Kotlin 落盘文件（原生改用自己的 `dart:io` 写按天 txt）、诊断 ZIP 与分享／存 Downloads 的交付、重启后错误摘要、原生 crash/进程退出证据、聊天 session 字段、语音阶段枚举、原生 IME 采集、引擎恢复状态、AI 自动诊断、自动发布及远程遥测。这些服务于"导出包给远程开发者"，且分享／存 Downloads 覆盖不了六端。

## 7. 后续实施顺序与验证

1. 不用任何日志库，自己实现单一应用入口、照抄 dsh-go 的完整脱敏与有界记录，接入早期 Flutter/平台错误及关键客户端事件；改造时移除 `logger` 依赖。
2. 关键动作与错误正文写进同一天的 txt 文件，非 Web 按天一个文件、保留一周；手动导出原生端用 file_picker、Web 用浏览器下载（当前 8.3.7 就够，Web 下载维持手写 Blob）。

5. 另开一条把 file_picker、package_info_plus 升到最新稳定版，回归受影响的选择文件调用点；与日志实现解耦，不互为前提。
3. 按验证矩阵跑测试与各平台实际运行，记录结果。
4. 若日后确有远程排查需要，再单独评估诊断包，不复制 dsh-go 全套。

行为测试应覆盖：过滤在 release 策略下不误丢 error、敏感信息在所有输出前去除、记录与内存上限、跨日切换与超过一周清理、原 handler 语义、文件失败可恢复且不递归、Web 不触达 dart:io 路径、导出只含应用日志且能选中已落盘错误所在文件。平台验证应实际运行相关平台；没有设备就明确写未运行，不能以桌面替代移动端。

本次仅新增本文；已执行基线 fetch/一致性检查、源码与笔记核对、官方包元数据核对及 `git diff --check`。Flutter analyze/test、应用运行、日志文件轮转及各平台导出均未运行，原因是本次没有实现或修改运行时代码。

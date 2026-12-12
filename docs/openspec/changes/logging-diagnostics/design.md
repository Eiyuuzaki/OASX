## Context

[日志调研](../../../research/oasx-app-logging.md)记录了旧版输出的局限。现有入口在初始化 Liquid Glass 前可以安装 Flutter 与平台错误处理器。客户端日志目录遵循架构文档的 `app/lib/logs/`。

## Goals / Non-Goals

同一份日志包含关键动作的时间线和出错时的错误正文。首轮覆盖启动、外观配置解析失败和未捕获异常。原生端重启后仍可从常规设置导出最近一次已落盘错误所在的文件。Web 不做跨重启排查：没有本地日志文件可回读，只能导出当前会话的内存记录，这是接受的边界。

不做：应用内实时查看页、历史文件打包、遥测、原生崩溃采集。dsh-go 那套双份存储（内存存正文、落盘只留元数据）及其三个 Kotlin 落盘文件都不迁入——原生落盘用 `dart:io` 自己写按天 txt，不走 MethodChannel；诊断 ZIP 和分享／存 Downloads 的交付也不迁，覆盖不了六端。脱敏则照抄它的完整方案。

## Decisions

- **不用任何日志库，含移除已有的 `logger`**：抓错误、脱敏、写文件、挑故障文件导出这整条链没有任何库能包办，库最多只帮"格式化 + 打印控制台"一小段。既然抓错误和脱敏本来就要自己写、格式也是自己定的普通 txt，就不为一个打印功能留依赖。改造时移除 `logger`：`Level` 换成自己的级别枚举（info/warning/error），控制台用 `debugPrint` 拼行输出、生产构建只输出 info 及以上。
- **一天一个 `.txt` 文件**。首轮记录启动、外观设置读取和未捕获异常。每条记录占一个物理行，固定包含 UTC 时间、级别和事件，错误记录另含错误类型、消息和堆栈。字段内换行转义成字面量 `\n`。日志写入、读取、清理和导出均使用 UTF-8 TXT，下载 MIME 类型为 `text/plain`。连接状态事件在接入实际 OAS 连接后记录。
- **先选字段，再脱敏**。外观设置解析失败使用固定错误描述和可用的数字偏移，保留错误类型及脱敏堆栈，配置源文本留在解析边界。其他错误记录使用 dsh-go 的诊断脱敏逻辑和测试，包括已知密钥、私钥块、认证头、凭据字段和 URL 密码。所有应用日志输出共用同一份脱敏记录。先安全处理超长输入和截断的私钥块，再脱敏并限制序列化字节数。原框架处理器保留其输出行为。
- **错误捕获包住原 handler**：先尝试记录，再用原始参数调用已有处理器，保留平台处理器的返回值。错误描述生成、脱敏或输出失败时也要委托原处理器。错误描述生成再次触发错误处理时，嵌套错误直接交给原处理器。
- **文件与容量**。原生端在应用支持目录通过串行有界队列写入，按 UTC 日期一天一个文件，每批 flush。一行一条，含换行的单条记录最多 16 KiB UTF-8，每日文件最多 1 MiB。达到上限时，从最旧记录开始按整行清理，为新记录腾出空间，并保留当天最近一条错误，直到有更新错误取代它。清理重写时先写好并 flush 同目录临时文件，再替换当天文件，替换失败时保留原文件。启动和跨日写入时，删除文件名日期严格早于 UTC 当天减七天的日志，恰好七天前的文件保留。Web 通过条件导入隔离 `dart:io`。
- **从常规设置导出**。原生端按记录顺序选最近一条已落盘错误所在的完整文件，外观解析失败等 warning 也按错误字段命中。没有错误时选最新非空文件。导出读取与写入串行，打开对话框前读取选定文件。当前会话最近一条错误尚未落盘时，优先导出包含它的内存记录，即使随后普通日志写入成功。内存最多保留 256 条，尚未确认落盘的最新错误占其中一条，原生端在这条错误被成功写入或被更新错误取代后解除保留。无可读文件时也使用内存快照，设置页提示来源。
- **导出范围**。首轮只提供一个导出按钮，按上述规则自动选择。落盘导出包含选中 UTC 日期的文件，默认文件名带该日期。故障跨 UTC 午夜时，前一天的上下文继续留在前一天的文件中。
- **保存与下载**。升级到 `file_picker 13.6.1` 后通过静态 `FilePicker.saveFile()` 保存有界字节。原生端以返回的 `Uri` 确认保存，以 `null` 表示取消。Web 默认发起浏览器下载，插件在该路径返回 `null`，界面显示已请求下载，实际完成状态由浏览器管理。主题导入迁移到静态 `FilePicker.pickFiles()`，按空列表处理取消。主题导出迁移到静态保存 API。新版 Windows 文件选择器需要 `win32 6.x`，所以将仅支持 `win32 5.x` 的 `package_info_plus 8.3.1` 同步升级到 `10.2.2`。 [保存 API](https://pub.dev/documentation/file_picker/13.6.1/file_picker/FilePicker/saveFile.html) · [Web 实现说明](https://pub.dev/documentation/file_picker_web/4.3.0/file_picker_web/FilePickerWeb/saveFile.html)
- 用 Riverpod 提供同一日志实例，启动时创建并传入。生产构建保留 info 及以上级别。

## 文件与接口

```text
app/lib/
├── main.dart
├── logs/
│   ├── app_log.dart
│   ├── log_redaction.dart
│   ├── native_log_files.dart
│   └── web_log_files.dart
├── state/appearance_state.dart
└── ui/settings/
    ├── appearance_page.dart
    └── settings_view.dart
```

- `main.dart` 创建 `AppLog`、安装错误处理器，并通过 Riverpod 注入实例，依赖 `app_log.dart`。
- `app_log.dart` 中的 `AppLog` 和 `AppEvent` 管理事件采集、内存记录与导出。它调用 `log_redaction.dart` 的纯 Dart 脱敏入口，通过条件导入选择文件适配器，并将导出字节交给 `file_picker` 保存或下载。
- `native_log_files.dart` 中的 `AppLogFiles` 用 `dart:io` 和 `path_provider` 写入、清理和读取文件，并向 `AppLog` 报告写入结果。进程中断造成末尾只有半条记录时，导出保留文件中所有完整记录。
- `web_log_files.dart` 提供与原生端相同的文件适配器类型，使 Web 构建避开 `dart:io`。Web 导出的字节来自 `AppLog` 的内存快照。
- `appearance_state.dart` 中的 `AppearanceController` 在设置读取失败时向 `AppLog` 传递安全字段。`settings_view.dart` 中的 `SettingsView` 调用 `AppLog.export()` 并显示结果。主题页 `appearance_page.dart` 直接调用升级后的 `file_picker` API。

## Risks / Trade-offs

启动失败或进程被强制结束时，队列中尚未写入的记录可能丢失。错误处理器按原语义继续执行，原生端重启后可以导出已落盘的记录。应用日志的脱敏覆盖已知凭据格式。Web 触发下载后由浏览器管理最终保存位置和状态。

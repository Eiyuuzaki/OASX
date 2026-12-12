# OASX 应用日志实现报告

本报告对应 `logging-diagnostics` 的当前实现。平台和命令的验证结果见 [任务清单](tasks.md)。

## 采集与脱敏

[启动入口](../../../../app/lib/main.dart) 在初始化应用前安装错误处理器，将同一个 `AppLog` 交给 Riverpod。日志模块记录启动、外观读取，以及 Flutter 和平台未捕获错误。生成错误描述、脱敏或输出失败时，原处理器仍收到原参数，平台处理器的布尔返回值保持原值。[日志入口](../../../../app/lib/logs/app_log.dart)

脱敏逻辑和测试移植自 dsh-go，来源见第三方声明。外观配置解析失败记录固定描述、错误类型、可用的数字偏移和脱敏后的堆栈。三个输出端使用同一份已脱敏文本。[脱敏实现](../../../../app/lib/logs/log_redaction.dart) · [第三方声明](../../../../THIRD_PARTY_NOTICES.md)

## 留存与导出

原生端在应用支持目录串行写入 UTF-8 TXT，按 UTC 日期分文件。单条上限 16 KiB，日文件上限 1 MiB。达到上限时按整行裁剪并保留当天最近的错误。启动和跨日写入时删除严格早于七天前的文件。[原生文件适配器](../../../../app/lib/logs/native_log_files.dart)

常规设置提供一个导出入口。原生端导出最近一次已落盘错误所在的日文件，当前会话最新错误仍未落盘时改用包含该错误的内存快照。没有错误时选最新非空日文件。Web 下载当前会话的内存记录，并提示已请求下载。[设置入口](../../../../app/lib/ui/settings/settings_view.dart)

## 文件选择器

`file_picker 13.6.1` 用于原生日志保存、Web 下载及主题 ZIP 导入和导出。Windows 文件选择器依赖 `win32 ^6.3.0`，因此 `package_info_plus` 同步升级至支持 `win32 6.x` 的 10.2.2。macOS 调试和发布配置添加了用户所选文件的写权限。[依赖配置](../../../../app/pubspec.yaml) · [主题入口](../../../../app/lib/ui/settings/appearance_page.dart)

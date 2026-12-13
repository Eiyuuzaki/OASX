# Proposal

## Why

OAS 任务在服务端执行，用户需要在客户端保持运行且连接有效时获知完成、失败及待处理事项。六端展示能力不同，需要共用提醒规则并明确平台边界，避免重复提醒和平台包反向依赖应用。

## What Changes

- 建立事件提醒、应用内轻提示及模态许可协调；业务自行构建模态界面。
- 根据前台状态和正在查看的主机、会话选择唯一提醒通道；不补发已经查看的事件，仅迁移仍待处理的审批与提问。
- 持久化通知偏好；通知身份映射只在进程内保留，冷启动点击仅匹配当前有效会话，匹配不到即丢弃。
- 桌面系统通知独立验证显示、点击、撤回和身份映射；托盘图标、菜单、闪烁及窗口关闭行为归独立的 `desktop-tray` 变更管理。
- 平台包只提供通用系统通知契约，由 App 适配器实现业务 NoticeSink；在 app/test/arch 增加反向依赖守卫。
- 模态 acquire 返回 Future<ModalPermit>，支持 FIFO 等待、取消及许可释放。
- 实时活动和节奏反馈保留后续扩展方向，第一版不向用户展示虚构的运行状态；快捷审批后续单独设计。
- 在主页增加一个手动测试视图，以按钮触发四类事件提醒、操作轻提示和模态许可申请；触发走真实决策与分派管线，便于逐端验收，不展示虚构的实时活动状态。

## Capabilities

### New Capabilities

- `notifications`: 提醒分流、偏好、去重、点击回跳、轻提示与模态协调。
- `platform-capabilities`: 通用系统通知契约、能力降级和平台包依赖边界。

### Modified Capabilities

无。当前归档规范目录为空。

## Impact

规划新增 app/lib/notices、state/notifications、ui/notifications、App 平台适配器及 packages/oas_platform；存储通过现有 store/store.dart 门面使用。运行时基础实现、平台接口与结构测试已落地；平台验收状态见 docs/testing/notifications-and-tray.md。受影响平台包括六端；后台挂起、退出后的远程推送不在本次保证范围内。

# OASX 通知系统设计

> 状态：已整理为 OpenSpec 变更 `add-notification-system`；运行时基础实现已落地，平台验收仍进行中。旧草稿的行为与目录规划以以下变更文档为准。

## 阅读入口

- [独立桌面托盘变更](../openspec/changes/desktop-tray/proposal.md)：托盘图标、菜单、闪烁和窗口入口归托盘域；系统通知未读与托盘闪烁在行为上联动。

- [提案：目标与范围](../openspec/changes/add-notification-system/proposal.md)
- [通知行为规范](../openspec/changes/add-notification-system/specs/notifications/spec.md)
- [平台能力规范](../openspec/changes/add-notification-system/specs/platform-capabilities/spec.md)
- [技术设计：依赖、生命周期与接口](../openspec/changes/add-notification-system/design.md)
- [实施任务与验证](../openspec/changes/add-notification-system/tasks.md)

## 本轮确定的调整

1. 托盘负责图标、菜单、闪烁和恢复窗口，由独立 `desktop-tray` OpenSpec 变更管理；职责拆分不代表行为隔离，桌面系统通知未读时也会驱动托盘闪烁。
2. 模态申请改为 `acquire(owner) → Future<ModalPermit>`，FIFO 等待；退出取消等待，授予后以 try/finally 释放，显示仍归业务。
3. `Notice`、`NoticeSink` 和业务目标留在 App。App 适配器转换为平台通用请求；oas_platform 不引用 App，不复制业务路由，也不反向实现 App 接口。
4. 正在查看目标时被抑制的事件不补发。切后台仅迁移尚活跃、未关闭且业务仍待处理的审批/提问；普通完成和失败不因切后台补发。
5. 只有偏好跨启动持久化。提醒和回跳映射随进程退出丢弃；冷启动点击等待当前状态就绪并匹配，找不到当前有效目标就丢弃。系统通知始终公共文案。
6. 第一版仅提供打开应用处理，快捷审批后移；实时活动和节奏反馈保留为后续方向，不向用户显示固定示例状态。
7. 仅保证客户端仍可执行、连接有效时的远程事件提醒；挂起、进程退出后的推送另行设计。轻提示仅应用内，模态许可不受通知总开关阻断。
8. 主页新增通知测试视图，按钮经真实决策与分派管线触发四类事件提醒、轻提示和模态申请，作为逐端手动验收入口；不展示虚构实时活动状态。见规范 `notifications` 的「主页手动测试入口」及 tasks 5.4。

## 已落实的结构检查

`app/test/arch/platform_dependency_test.dart` 检查平台包源码的 package URI、相对路径、file URI、条件分支、part 与 URI 型 part of，并检查 pubspec 依赖声明。规范说明见 [架构文档：平台包依赖边界](../architecture.md#平台包依赖边界)。平台包已创建，结构测试同时扫描真实包与临时目录正反例。

运行 `cd app` 后执行 `flutter test test/arch`。运行期决策已有自动化测试，各端实际通知能力尚未全部验证，不能把结构检查结果作为平台通知可用的证明。

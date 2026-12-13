# Design

## Context

动机见 proposal.md。平台包 `packages/oas_platform` 和 `app/test/arch/platform_dependency_test.dart` 已创建，结构守卫扫描真实平台包及临时目录正反例。analyzer 和 yaml 使用现有依赖。现有通知研究稿包含反向依赖、同步排队结果和未限定补发规则，本变更以两份 delta spec 作为实施契约。

## Goals / Non-Goals

**Goals:**
- 业务决策共用一份，平台包可在没有 OASX App 的情况下编译和复用。
- 普通显示与模态许可分别管理，生命周期具有可执行的收尾方式。
- 架构守卫、运行时基础实现和自动化回归测试已落地。

**Non-Goals:**
- 第一版不做快捷审批、后台推送基础设施、复杂聚合、解锁后替换正文。
- 不发布固定示例实时活动，不预先冻结声音 beat 模型；研究稿中的实时活动和节奏反馈留待真实调用方出现后设计。

## Decisions

### 1. App 适配平台接口

采用以下依赖方向，替代平台包实现 App NoticeSink 的方案：

```text
state/notifications → notices/（业务模型、决策、NoticeSink）
state/notifications → platform/notices/notice_sink_adapter.dart
platform/notices/notice_sink_adapter.dart → notices/ + oas_platform
oas_platform → Dart/Flutter SDK 和声明的第三方依赖
```

NoticeSink 和 Notice 留在 App。App 的 NoticeSinkAdapter 将 Notice 转换为平台 SystemNotificationRequest，字段仅含不透明 id、公共标题正文和通用展示参数。平台包提供 SystemNotificationClient、权限/能力、显示/取消及点击事件，不认识 host、session、NoticeRoute。通道常量只在平台包定义，App 不复制。平台包的原生桥随插件放在包内，App 仅注册和装配，不保留第二份通道处理。

`app/test/arch/platform_dependency_test.dart` 用 analyzer AST 扫描 `packages/oas_platform/{lib,test,tool,example}` 中的 import/export/part/URI 型 part of 及条件分支。它拒绝 `package:oasx/` 和解析到 `app/` 下的相对或 file URI，并检查包 pubspec 的 dependencies、dev_dependencies 和 dependency_overrides。测试同时扫描真实包及临时目录正反例。

### 2. 异步显示和可见性

dispatch 返回 Future<NoticeDelivery>，等待平台操作结果；系统发布成功仅代表已提交。NoticeHost 只消费实际 inApp 展示项，不把全部活跃记录都渲染成横幅。前台状态由应用生命周期、桌面焦点及 Web 可见性适配后统一注入；正在查看目标使用 host + sessionId，页面覆盖和模态遮挡时清除查看目标。无 session 的公告不与 null 查看目标匹配。

同一事件在异步发送期间由单一 Controller 合并；前台迁移与关闭按提醒身份串行更新，撤回也必须等待结果并报告失败。

### 3. 身份和迁移

事件身份由账号、主机和业务稳定事件 id 组成；重连全量用于恢复当前状态，不直接生成历史完成提醒。同一运行期间保留已接收身份。提醒、未读状态和身份映射都只存在内存中。退出后全部丢弃，不从前一进程恢复待处理审批或历史事件。

独立维护展示状态、已读状态和业务待处理状态。onDismiss 仅结束展示；acknowledge 仅标为已读；业务流解决审批时撤回关联展示。切后台只迁移仍活跃、未手动关闭且经业务确认待处理的审批/提问；查看时被抑制的事件不进入迁移集。桌面系统通知进入同一未读来源；托盘域订阅未读变化并按自身偏好闪烁，二者代码归属独立但用户可见行为联动。回前台不把系统通知再次响铃，打开目标时可撤回相应通知。

### 4. 偏好和启动回跳

只有用户偏好跨启动持久化。提醒、未读状态和通知身份映射均为进程内状态，退出时丢弃。系统通知点击携带不透明事件身份；启动时点击身份只可匹配本次运行中已经建立的有效事件和会话。匹配成功才回跳并标记已读。匹配失败直接丢弃，不恢复旧进程快照或旧会话。运行期间点击使用同一匹配规则；重复点击身份只处理一次。

### 5. 托盘与桌面通知的职责和联动

托盘作为独立应用域，其装配、业务状态输入和生命周期由独立变更 `desktop-tray` 管理。`TrayClient` 位于 `packages/oas_platform/lib/src/tray_client.dart`；App 使用独立 `app/lib/state/tray/` 和 `app/lib/platform/tray/`。通知域只贡献未读状态，不持有托盘、不直接修改图标。托盘图标、菜单及窗口恢复不属于本变更的通知实现任务。

托盘图标、菜单、未读闪烁、点击恢复窗口及窗口关闭行为设置均由独立 `desktop-tray` 变更定义，本变更不包含其实现任务。**职责拆分不表示行为隔离**：桌面提醒进入通知域的单一未读状态，托盘域消费未读摘要并按托盘偏好闪烁；点击系统通知并在 App 中标记已读后，托盘据同一未读来源停止闪烁。桌面与移动系统通知由 flutter_local_notifications 桥接，Web 使用其 service worker 实现；平台安装、点击和撤回按目标平台验证。Linux 按运行环境探测，不能简单把整个端标为不支持。系统通知缺失时保留应用内待查看记录，用户回前台可见，后台不声称横幅可触达。

系统通知统一公共文案。Web 区分页面通知和 service worker 展示；不把展示 worker 当作后台事件推送。首次启用由用户在前台主动申请权限，设置提供恢复入口。

### 6. 模态等待与收尾

acquire(owner) → Future<ModalPermit>；空闲立即完成，否则 FIFO 等待。cancel(owner) 取消该 owner 的等待并以明确的 ModalCancelled 结束 Future。每个 owner 同时只有一个请求；owner 使用业务实例身份。release(permit) 校验当前许可身份后交接下一位，不允许旧许可释放新持有人。

业务 await 后检查所属页面是否仍存活，并在 try/finally 中归还许可；退出时取消等待。若退出与授予同时发生，await 后的存活检查触发 finally 释放。许可不受通知开关影响，不包含 Widget、BuildContext 或业务文案。相比 queued(position)，Future 让业务直接等待最终结果，不需要轮询和另建授予流。

### 7. 轻提示独立入口

应用内反馈入口负责复制、保存及其显示期限，不走系统分派。需要撤销时由业务提供动作及有效期，轻提示不持有业务状态副本。实时活动及节奏反馈不混入当前提醒模型。

### 8. 主页手动测试视图

按现有 `ui/home/` 子视图模式新增一个测试视图，在 `routeMeta` 里以 `MainDestination(primaryMenuId: 'home', id: 'notification_test', label: '通知测试')` 注册成主页菜单项，与 tool/updater 视图并列。视图只放按钮，不承担真实业务逻辑。

按钮构造带稳定测试 id 的 Notice，经与真实事件相同的入口喂给决策与分派，不直接调 NoticeSink 或 NoticeHost——否则测不到开关过滤、可见性分流和去重，验收结果不可信。测试 Notice 的主机/会话可用固定测试值，用于覆盖"正在查看目标"与"查看其他内容"两种分流。轻提示按钮走独立反馈入口；模态按钮以视图为 owner 申请许可，拿到 `ModalPermit` 后显示一个简单对话框，关闭时在 finally 释放，作为业务收尾的示例。

不展示虚构的实时活动状态（Non-Goal）。测试事件带独立测试账号身份，经过普通未读流程，但运行记录不写入 store，退出即清空。此视图是开发验收入口，可在后续决定是否仅 debug 可见，本变更不做隐藏开关。

## Risks / Trade-offs

- [后台挂起收不到事件] → 在规格和设置明确运行与连接前提，不以本地通知桥宣称远程推送能力。
- [桌面 API 差异] → 托盘与通知分别验收，平台实跑记录不能互相代替。
- [业务事件协议尚未提供稳定身份] → 接入时明确映射，禁止用显示文案或每次随机 id 去重。
- [模态排队目标失效] → 等待取消、授予后存活检查、finally 释放；不加无限重试或超时抢锁。

## Migration Plan

本次已交付依赖守卫、App 状态和适配、平台包能力、主页测试入口及测试。偏好跨启动保存，运行期提醒数据随进程退出丢弃。回退时可撤去 App 装配和 provider，保留用户偏好，不恢复过期提醒。

## Open Questions

- 已选 `flutter_local_notifications` 23.0.4；Windows、Web 和 Android 编译通过，实际授权、显示、点击、撤回仍需逐平台手动验收。


## 实施状态（2026-12-13）

平台接口统一从 `packages/oas_platform/lib/oas_platform.dart` 导出，实现位于 `lib/src/`；App 经 `platform/notices/` 和 `platform/tray/` 适配。采用 flutter_local_notifications 23.0.4 和 tray_manager 0.5.3；后者新版依赖的 process ^5 与当前应用 process ^4 冲突，因此未升级。托盘菜单和图标模型直接由适配器提供，不另建无额外行为的模型层。

应用尚无真实 OAS 会话事件订阅。主页测试入口验证过滤、查看目标、未读分派和模态遮挡。冷启动不恢复旧通知，未匹配本次运行事件的点击会丢弃。平台构建及 Android 启动通过，通知权限、实际通知显示/撤回/点击和桌面托盘交互还未完整手测。逐平台状态见 `docs/testing/notifications-and-tray.md`。

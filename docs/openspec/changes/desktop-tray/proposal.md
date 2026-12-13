# Proposal

## Why

桌面托盘是应用级常驻入口，未来会承载窗口、未读、主机和任务操作。将它放在通知域下会让通知承担无关职责，也让其他业务围绕通知实现耦合。

## What Changes

- 建立独立桌面托盘域，第一版提供图标、菜单、未读闪烁和恢复窗口。
- 托盘与系统通知是独立的平台能力，但桌面行为联动：系统通知对应提醒未读时，托盘按用户偏好闪烁；托盘可用性不代表系统通知可用性。
- 由托盘域汇总展示状态和用户意图，业务操作仍归各业务；跨域连接由 App 装配层完成。
- 将 tray_manager 作为托盘插件候选，按 Windows、macOS、Linux 分别验证。
- 通知域只提供未读状态，不负责托盘生命周期、图标或菜单。

## Capabilities

### New Capabilities

- `desktop-tray`: 桌面托盘图标、菜单、状态提示及与窗口和业务的协调。

### Modified Capabilities

无。现有归档规范中没有相关能力。

## Impact

实现位于 `packages/oas_platform/lib/src/tray_client.dart`、`app/lib/platform/tray/`、`app/lib/state/tray/` 和 App 装配入口。涉及三个桌面平台。通知系统通过独立未读状态接口联动。运行时基础实现和自动化测试已落地，平台验收尚未全部完成。

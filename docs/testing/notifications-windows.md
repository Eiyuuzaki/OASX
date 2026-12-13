# Windows · notifications and tray

- Date: 2026-12-13
- Device and environment: Windows 11, 2560×1440 桌面会话, Visual Studio Build Tools 18, MSVC 14.52.37025, `flutter run -d windows`（debug）

## What ran

1. 用 `flutter run -d windows` 启动本轮代码的调试实例。
2. 读取 `%APPDATA%\com.oas\oasx\app-logs\2026-12-13.txt`，确认启动后没有托盘的 `platformError`（上一版这里会报 `ICO and CUR support only sizes until 256`）。
3. 用 `Shell_NotifyIconGetRect` 查询主窗口（uID=1）的托盘图标位置，确认图标已注册到外壳。
4. 隐藏窗口后向主窗口发送托盘菜单命令 `show_window`（等价于点击托盘菜单项），窗口恢复可见。
5. 隐藏窗口后发送托盘菜单命令 `open_notifications`，窗口恢复可见并进入通知入口。
6. 发送托盘菜单命令 `exit_app`，应用退出、调试会话正常结束、托盘清理完成。

## Result

托盘初始化、图标注册、恢复窗口、打开通知入口和退出清理均通过实际运行验证。托盘图标由 64×64 ICO 生成，启动日志无 ICO 尺寸错误。人工确认托盘菜单弹层与菜单项点击、关闭按钮隐藏到托盘两项均正常。

未读提示从「图标加红点」改为整枚图标闪烁：生成一张 64×64 全透明图标，未读时每 700 ms 在图标与透明帧之间切换，效果是先显示图标、再变空白、再显示，读取类操作停止闪烁时总回写常态图标。空白的 `oasx-tray-blank.ico` 解码后为 64×64 全透明。闪烁期间用左键或右键点击托盘图标即停止本轮闪烁并恢复常态图标，未读记录保留；之后来新提醒会重新闪烁。

## Not covered

- Windows 系统通知的显示、点击和撤回。调试实例没有包身份，撤回系统通知会记录 `UnsupportedError`（当前 Windows 程序无包身份，不支持撤回系统通知），需要带包身份的构建另行验证撤回。
- Release 产物启动（本次只跑 debug 实例）。
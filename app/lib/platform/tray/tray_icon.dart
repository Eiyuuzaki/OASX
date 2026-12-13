import 'package:image/image.dart' as image;

/// 托盘图标生成边长。Windows 托盘实际按 16/24 px 显示，缩小时细节会一起变小。
const trayIconSize = 64;

/// 生成常态托盘图标。
image.Image buildTrayIcon(image.Image source) =>
    image.copyResize(source, width: trayIconSize, height: trayIconSize);

/// 生成闪烁用的全透明图标：显示出来就是托盘里的空白，形成图标一隐一现的效果。
image.Image buildBlankTrayIcon() =>
    image.Image(width: trayIconSize, height: trayIconSize, numChannels: 4);

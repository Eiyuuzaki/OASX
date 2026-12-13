import 'package:flutter_test/flutter_test.dart';
import 'package:image/image.dart' as image;
import 'package:oasx/platform/tray/tray_icon.dart';

void main() {
  test('托盘图标缩放到固定边长并保留不透明像素', () {
    final icon = buildTrayIcon(image.Image(width: 512, height: 512));
    expect(icon.width, trayIconSize);
    expect(icon.height, trayIconSize);
    expect(icon.where((pixel) => pixel.a == 0), isEmpty);
  });

  test('闪烁用的空白图标与常态图标同尺寸且全透明', () {
    final blank = buildBlankTrayIcon();
    expect(blank.width, trayIconSize);
    expect(blank.height, trayIconSize);
    expect(blank.where((pixel) => pixel.a != 0), isEmpty);
  });
}

# 第三方声明

## dsh-go 主题实现

OASX 的主题模型、状态、主题库存储和渲染代码移植自 [dsh-go](https://github.com/ccch1mneyyy/dsh-go)，作者 [ccch1mneyyy](https://github.com/ccch1mneyyy) 及项目贡献者。本地迁移基准为提交 `3b9fbbbb5`。OASX 修改了命名、平台接口和页面接入。

dsh-go 移植代码沿用 [AGPL-3.0](docs/licenses/AGPL-3.0.txt)。带有 MIT 文件头的主题代码保留 `Copyright (c) 2026 CikeSeven` 及 MIT 许可。OASX 使用自己的品牌名称和页面布局。上游其他声明见 [dsh-go 的第三方声明](https://github.com/ccch1mneyyy/dsh-go/blob/main/THIRD_PARTY_NOTICES.md)。

## dsh-go 日志脱敏

`app/lib/logs/log_redaction.dart` 和相关测试移植自 [dsh-go](https://github.com/ccch1mneyyy/dsh-go) 的 diagnostics 代码（提交 `3b9fbbbb5`），沿用 [AGPL-3.0](docs/licenses/AGPL-3.0.txt)。其中凭据扫描器来自 DeepSeek Harness，Copyright (c) 2026 DeepSeek，适用下列 MIT 许可。OASX 去掉了 Flutter 渲染和显示遮挡逻辑。

## 字体及图标

- `OasxIcons.ttf` 及 Dart 字形映射包含来自 Phosphor Icons 2.1.1 的图标轮廓。Copyright (c) 2023 Phosphor Icons。适用下列 MIT 许可。
- `JetBrainsMono-*.ttf` 使用 [SIL Open Font License 1.1](docs/licenses/JetBrainsMono-OFL.txt)。Copyright 2020 The JetBrains Mono Project Authors。

## MIT License

```text
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

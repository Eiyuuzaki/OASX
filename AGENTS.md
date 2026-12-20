# 仓库指南

## 项目结构与模块组织

这是一个面向 Android、iOS、Linux、macOS、Web 和 Windows 的 Flutter 应用。Flutter 应用工程位于 `app/`。`app/lib/` 于 2026-12-05 起清空重建，当前只有空的 `main.dart`；旧实现在 `app/lib-bak/`（随仓库同步，仅作参考）：页面在 `views/`，控制器在 `controller/`，服务在 `service/`，可复用 UI 在 `component/`，模型在 `model/`，共享配置在 `config/`。测试位于 `app/test/`；JSON fixture 旧位置在 `app/lib-bak/controller/args/`。资源位于 `app/assets/`，Web 文件位于 `app/web/`，各平台运行器位于`app/` 下对应平台目录，本地包位于 `packages/`（仓库根，原 `app/third_party/`），应用脚本位于 `app/tool/`；根目录 `script/` 保留仓库级发布说明提取脚本。`docs/` 是本仓库自己的文档目录，由 website 单向镜像到站点；它不再是指向 website 的符号链接。

## 构建、测试与开发命令

请使用 Flutter 3.50.1（Dart 3.14.x；版本信息见 `README.md`、`app/.fvmrc` 和 CI 配置）。

```bash
cd app
flutter pub get                 # Install dependencies
flutter run -d windows          # Run the desktop app
dart run tool/prepare_web_storage.dart  # Prepare Web storage assets
flutter run -d chrome           # Run the web app
flutter analyze                 # Run static analysis
flutter test                    # Run all tests
flutter build windows           # Build the Windows release
flutter build web --base-href="/OASX/"
flutter build apk --release     # Build an Android release APK
```

CI 会在 `v*` 标签上构建 Windows、MSIX、Android 和 Web；发布相关的敏感配置应保存在 GitHub Secrets 中。

## 工作流

集成分支是 `solana`。半年内不合并到 `master`，所有改动落在 `solana` 上，发布标签也从这里打。

- 一次改动一个主题，提交直接进 `solana`。需要独立审查的大改动，从 `solana` 开 `feat/…`、`fix/…` 分支，完成后合回；merge commit 或 squash 都行，squash 时标题末尾带 `(#编号)`。
- 提交粒度：一个提交只做一件事，通常不超过 5 个文件；超了先拆。
- 验证按改动面选（见 `docs/architecture.md` 的验证矩阵）。提交说明或 PR 正文写实际执行的命令与结果；没跑的写“未运行”及原因，允许写“交给 CI”。
- 重构期间不动与主题无关的写死值、路径和默认文案；要改就单独开一条。
- 文档写在 `docs/`。website 只单向镜像它，**本仓库不写 `website/` 子模块**，也不提交它的指针变更。
- 不手改生成物：`app/build/`、`app/.dart_tool/`、各平台构建产物都不提交；改了输入就重新生成，别让生成结果进 diff。

## 外部 PR

- **接受外部 PR**，但 base 必须是 `solana`。指向 `master` 的请对方改；`master` 半年内冻结。
- 审查尺度与内部一致：按「代码审查原则」看，不因为作者是外部人就放宽，也不额外加码。
- 首次贡献者的 CI 需要维护者批准才跑（GitHub 对 fork 的默认行为）。不要为了先跑起来而放宽仓库权限、加 secret，或改用 `pull_request_target` 执行对方代码。
- 合并前必须看过 diff 与 CI 结果。CI 绿不等于可以合，尤其碰 `app/lib/service`、`app/lib/config`、`packages/`、发布脚本时。
- 不改写作者历史：需要调整就在分支上追加提交或请对方改，不对对方分支 force push。
- 不接受含凭据、真实会话数据、设备序列号的内容；发现泄露先私密处理，不在公开评论里复述细节。

## Git 安全

- **每次开工前先拉平基线**：`git fetch origin solana` 后把当前分支同步到最新 `origin/solana`（能快进就 `git merge --ff-only`）。不在落后 `solana` 的分支上直接叠加任务——否则容易重复实现已经修好的东西。
- 拉平前先处理未提交改动：自己的改动先备份再快进；**他人的未提交改动不得丢弃、reset、stash 或覆盖**；拉不平就停下来问。
- 需要独立审查的改动，从最新 `origin/solana` 开隔离分支或 `git worktree`，在独立目录里做，不在主工作树直接改。
- 合并后清理：确认提交已合入、没有未保存或未推送的成果，再删本次创建的临时工作树与分支；不删含未合入改动的工作树，不删别人的分支。
- **只暂存明确路径**，不用 `git add .` / `git add -A`。
- **未经要求不 commit、不 push、不打 tag、不发布**。
- 不 force push `solana` 或 `master`，不重写共享历史。

## 代码风格与命名约定

遵循 `app/analysis_options.yaml` 和 `flutter_lints` 规则。使用两个空格缩进，多行 Dart 表达式保留尾逗号；类型使用 `PascalCase`，成员和变量使用 `camelCase`，文件名使用 `snake_case.dart`（例如 `server_controller.dart`）。将各功能代码放在现有职责目录中。提交前从 `app/` 目录运行 `dart format lib test`。

说明统一写在文档中，其他文件如需添加注释，请简短注明对应的文档路径和章节。

## 测试规范

使用 `flutter_test`；Widget 测试放在 `app/test/` 中，并为 `testWidgets` 或 `test` 使用清晰的描述性名称。修改行为时应补充或更新测试，然后从 `app/` 目录运行 `flutter test` 和 `flutter analyze`。项目没有规定覆盖率阈值，应优先覆盖用户可见流程以及控制器/模型解析逻辑。

## 存储门面约束

- 应用、启动入口、工具和业务测试都通过 `package:oasx/store/store.dart` 导入存储。禁止从外部转导出门面或直接引用内部文件。`app/test/store/` 的白盒测试及其夹具可以直接导入实现。
- `app/lib/store/` 只实现通用存储，依赖限于本目录、Dart SDK 和登记的第三方依赖。业务键、路径、类型、格式、规则和迁移归对应功能。应用启动层注册需要执行的业务迁移。
- 门面用显式 `show` 公开通用接口，平台类型与数据库实现留在内部。审查 `store/` 改动时逐项核对新增公开接口的实际调用方，并检查实现、常量与注释中是否混入业务语义。
- 改动存储边界后，从 `app/` 运行 `dart run tool/check_store_boundary.dart` 和 `flutter test test/arch`，并按架构文档的验证矩阵验收。本约束适用于 `store/`。

## 平台验证

- 桌面上跑通不等于 Android / Web 跑通。涉及平台通道、文件系统、窗口、输入法与后台行为的改动，要在对应平台实际运行一次。
- 拿不到设备或环境时，在提交说明或 PR 里明确写“未运行”及原因，不要把桌面结果写成设备结果。

## 代码审查原则

审查改动时，以**不引入新 Bug、最小必要改动、保持代码简洁**为核心：

1. **防止回归**：优先检查新增 Bug、竞态、资源泄漏、性能退化、兼容性问题，特别是共享层（`app/lib/service`、`app/lib/config`、`packages/`）对既有流程的影响。
2. **避免过度设计**：识别重复实现、无必要的抽象、冗余封装和过度防御性编程；只在存在更简单等效方案时报告，不误判必要的安全校验和错误处理。
3. **严格控制范围**：改动应围绕目标，不夹带无关重构、格式化、依赖升级或其他功能修改；必要的测试和文档同步除外。
4. **保证实质价值**：关注无效代码、重复逻辑、无意义拆分和缺乏有效断言的测试；不以代码行数或提交次数判断贡献。
5. **审查必须有据**：只报告本次改动引入的实质问题，说明具体位置、触发条件和实际影响，优先给最小修复建议。

### 过度防御也是缺陷（写代码时就按这个判）

防御不是越多越好。判断只有一条：**这个分支挡住的事情，真的会发生吗。**

- 只对能说出触发条件的失败加防御；说不出触发条件的分支删掉。
- 能用类型、单点入口或既有调用顺序保证的，不加运行时校验、不加兜底重试、不加多层状态机。
- 错误处理只有两种出口：可恢复的给出可执行结果，不可恢复的明确失败。不许静默吞、不许无限重试、不许为了「更安全」把功能锁死。
- 安全边界（权限、资源收尾、外部输入校验）该严就严，但必须留恢复路径：拒绝之后用户要走得回来，不能永久卡住。
- 新增的状态标记、门禁、握手，必须写清「谁置位、谁清除、清不掉会怎样」；写不清就别加。

### 先做最短能跑通的

- 需求没写的防护不加：多层重试、兜底回退、冗余校验、层层判空、功能开关。
- 不为自己造流程：冻结清单、签名台账、状态快照、验收报告，除非用户要求。
- 不建 v1 / v2 / final 这类并行目录；直接改原文件，历史交给 git。
- 出问题先读真实输出定位根因，不靠加重试掩盖；改一处就重跑确认，通过后再跑几次看稳定。
- 本节与上面硬规则冲突时以硬规则为准（Git 安全、平台验证、生成物）。

## Commit 与 Pull Request 规范

近期提交使用简短的前缀格式，例如 `feat:`、`fix:` 和 `perf:`，发布/标签提交则使用简短说明。请遵循这一风格，例如：`fix: handle websocket reconnect`。保持每个提交关注单一目的。

需要 PR 时，base 指向 `solana`（不是 `master`），正文按 `.github/PULL_REQUEST_TEMPLATE.md` 的四段写，并用表格记录实际执行的验证。UI 变更应附截图或录屏，并注明平台和依赖变化。

## 工程文档与技能

- `CONTRIBUTING.md`：外部贡献者的入口（接受外部 PR、分支与验证要求、CI 行为）。
- `docs/architecture.md`：代码地图、约定与验证矩阵。重构期间只承诺这些；目录结构以代码为准。
- `docs/changelog.md`：版本记录，发版时取该版本正文作 Release 正文。
- `docs/testing/`：人工验证记录，一份一个平台；没验的也写。
- `.agents/skills/pr`：开 PR 的步骤与正文要求。
- `.agents/skills/review`：审查工序（先加载规则、再独立读码、最后对账）。
- `.agents/rules/rule.md`：早期 Flutter 通用规则（英文）。与本文件或 `docs/architecture.md` 冲突时，以本文件和架构文档为准。当前路由使用 `auto_route`，状态管理使用 Riverpod。
- `docs/openspec/`：规范驱动开发目录。`docs/openspec/specs/` 是已归档的能力规范（长期真相），`docs/openspec/changes/` 是进行中的变更（`proposal.md` / `specs/` / `design.md` / `tasks.md`）。用 `/openspec-propose` 起提案、`/openspec-apply-change` 实施、`/openspec-archive-change` 归档；`openspec list` 看进行中的变更。技能由 CLI 生成在 `.agents/skills/openspec-*` 与 `.codebuddy/skills/`，**不要手改**，升级后跑 `openspec update`。

## 安全与配置提示

不要提交 API 密钥、签名密码、证书或 CI Token。修改 `app/pubspec.yaml`、平台签名文件和发布脚本时请仔细检查；凭据应使用本地配置或 GitHub Secrets 管理。

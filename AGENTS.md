# APAP NEXT 开发入口

本仓库独立实现。以 [立项报告](rules/立项报告.md) 为准，[项目计划书](docs/项目计划书.md) 记录实施情况。工作前先读[开发规范与验收硬门槛](rules/立项报告.md#ai-开发规范与代码验收硬门槛)中的目录职责、九条编码红线和 C1–C10，按改动范围查对应运行约束。公开项目只用于核对可观察行为与接口。

- `src/Core` 维护通用执行、帧、导航、数据存储和工坊。系统捕获、输入与急停统一走 `src/Windows`。游戏规则在 `src/Games/AzurPromilia`，目标、进度和完成条件在各自的 `src/Plugins`。桌面与网页只做展示和命令桥接。
- 贡献者和 AI Agent 新增或修改可自动执行的模块时，必须先读[工作流接入规范](docs/工作流接入规范.md)，按表声明输入、输出和错误范围。模块只报告自身结果，由工作流按用户设置决定失败后是否继续。提交前逐项核对并说明验证结果。
- 以当前画面和实测位置判断进展。先重认、再局部修正，必要时重定位或跳过坏点。输入回执只做诊断。人工暂停、停止和急停优先。持键释放独立于帧和 UI。
- 改动前先查共享实现。按已出现的问题简化逻辑。保持 C# nullable 和 TypeScript strict。界面文案放 `web/src/*zh*.json`，游戏内文字规则放 `content/games/azur-promilia/visual/<语种>`。
- `tests/` 及前端离线测试只覆盖纯逻辑。识别、页面、输入、恢复用真实画面或授权实机验证，记录证据范围。个人路线、地图底图、截图、运行记录和账号配置不进入版本库或发布包。随库与随包内置的资源目录限于 `content/games/azur-promilia/` 下的 `visual/common/discovery/profile-v1.bin`（更新时核对来源和 `tools/verify.ps1` 的 SHA-256）、`icons/`、`kibo/v1/`、`models/zh-CN/` 和 `tools/verify.ps1` 列出的 19 条默认航线（`routes/`），用户数据目录中的同名文件优先覆盖内置资源。
- 在仓库根目录用 PowerShell 7.4+ 运行 `./tools/build.ps1 -CheckOnly`。去掉参数生成独立发布目录与 ZIP。每次合入前按 [apap-review](.agents/skills/apap-review/SKILL.md) 逐项核查，区分构建、算法、实图与实机结论。

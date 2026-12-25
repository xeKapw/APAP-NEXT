# APAP NEXT 开发入口

本仓库独立实现。以 [立项报告](rules/立项报告.md) 为准，[项目计划书](docs/项目计划书.md) 记录实施情况。工作前先读[开发规范与验收硬门槛](rules/立项报告.md#ai-开发规范与代码验收硬门槛)中的目录职责、九条编码红线和 C1–C10，按改动范围查对应运行约束。公开项目只用于核对可观察行为与接口。

- `src/Core` 维护通用执行、帧、导航、数据存储和工坊。系统捕获、输入与急停统一走 `src/Windows`。游戏规则在 `src/Games/AzurPromilia`，目标、进度和完成条件在各自的 `src/Plugins`。桌面与网页只做展示和命令桥接。
- 新增或修改工具、插件和工坊内容时先读[统一工具与插件接入规范](docs/统一工具与插件接入规范.md)，按清单说明日志、数据归属与验收结果。可自动执行的模块还须按[工作流接入规范](docs/工作流接入规范.md)声明输入、输出和错误范围。模块只报告自身结果，由工作流按用户设置决定失败后是否继续。
- 受阻处理与转向估计各只有一份：卡死检测、脱困阶梯、按时序下发按键和多帧确认在 `src/Games/AzurPromilia/Base/`，转向估计是挂在 `GameSession.Calibration` 上的 `TurnCalibration`。玩法只调用并传参，不另写一套。线路带用途：普通线路给巡航和刷闪用，刷闪S 的线路是单独一类，能否运行只在 `RoutePurpose.Accepts` 判定，前端取线路走 `routesFor`。分层见[基础模块](docs/基础模块.md)。
- 改 `GameSession`/`Positioning`/识别、输入、单位换算或任务进度之前，先查[坑点与约定](docs/坑点与约定.md)：会话的 `acceptTeleport` 与 `BlockedReason`、传送过渡与落点先验、OCR 逐帧不稳、绑定表与键名的边界、转向灵敏度冷启动、每张图各自的比例，都在那里成条。

- “今日”“次日”“隔天”和每日刷新均按北京时间（UTC+8）04:00 划分，不依赖系统时区或本机午夜。后端用 `GameDay.Of(DateTimeOffset)` 和 `GameDay.Start`，前端用 `scanStart`。巡航仅在路线开始前核对批次游戏日，跨日重开本次巡航，不重放工作流中其他任务。
- 以当前画面和实测位置判断进展。先重认、再局部修正，必要时重定位或跳过坏点。输入回执只做诊断。人工暂停、停止和急停优先。持键释放独立于帧和 UI。
- 改动前先查共享实现。按已出现的问题简化逻辑。保持 C# nullable 和 TypeScript strict。界面文案放 `web/src/*zh*.json`，游戏内文字规则放 `content/games/azur-promilia/visual/<语种>`。
- `tests/` 及前端离线测试只覆盖纯逻辑。识别、页面、输入、恢复用真实画面或授权实机验证，记录证据范围。个人路线、地图底图、截图、运行记录和账号配置不进入版本库或发布包。随库与随包内置的资源目录限于 `content/games/azur-promilia/` 下的 `visual/common/discovery/profile-v1.bin`（更新时核对来源和 `tools/verify.ps1` 的 SHA-256）、`farm_shiny/` 与 `visual/zh-CN/farm_shiny/`（刷闪S 的识别模板，不带字的两张在前者）、`icons/`、`kibo/v1/`、`models/zh-CN/` 和 `tools/verify.ps1` 列出的定位文件（`localization/`）、地形运行数据（`terrain/`）与 19 条默认航线（`routes/`）。`routes/local/` 是只随本机的线路目录，不进仓库，不要把其中的文件加进版本控制，用户数据目录中的同名线路优先覆盖内置线路。
- `terrain/` 仅收录地图 100、101 各自的地形栅格、分层和道路文件，共 6 份。更新时按地图成套核对。原始数据包、烘焙中间文件与研究样本留在本机。桌面端只读随版本发布的这套地形，不从用户目录覆盖或回退。
- 在仓库根目录用 PowerShell 7.4+ 运行 `./tools/build.ps1 -CheckOnly`。去掉参数生成独立发布目录与 ZIP。每次合入前按 [apap-review](.agents/skills/apap-review/SKILL.md) 逐项核查，区分构建、算法、实图与实机结论。

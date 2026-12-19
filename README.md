# APAP NEXT

Windows 10 / 11 x64 本地工作台。支持新芽山谷和弗利斯城邦，可编辑线路、巡航、刷闪、查看发现与轨迹，也能把磨坊、孵蛋、日常奖励和邮件附件编排到工作流。飞行采用平面定位和计时升降。各项实测范围见[交付核对表](docs/交付核对表.md)。

## 第一次使用

1. 解压完整 ZIP，打开 `APAP-NEXT\APAP-NEXT.exe`。发布包自带 .NET 桌面运行时，界面使用系统的 [WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)。若提示缺少 MSVC 运行库，可安装 [Visual C++ x64 运行库](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170)。
2. 在「插件库」启用需要的功能。「巡航」「刷闪」各有侧栏入口，四项日常操作在「实用工具」。有现成线路可直接选用，制作或修改线路进「线路编辑」。
3. 地图左上角切换区域，在线下载或导入有权使用的底图并核对标定。没有底图时可在坐标网格上编辑线路。运行前到「设置」核对游戏窗口、语言、按键和急停键（默认 **F10**）。

巡航内置 19 条默认航线，弗利斯城邦 001–010、新芽山谷 001–009，按地图内编号排列。编辑内置航线时另存为个人副本。

个人数据默认保存在 `%LOCALAPPDATA%\APAP-NEXT`。升级前退出程序并备份整个数据目录，新版另行解压。启动参数 `--data "D:\APAP-Profile"` 可指定独立目录。程序随附识别特征、双图奇波目录与头像、发现图标和简中 OCR 模型，底图、个人线路、截图和记录由用户在本机管理。

## 按需查阅

| 想做什么 | 入口 |
| --- | --- |
| 跑线路、做据点、找发现、回看轨迹或备份 | [使用与验收](docs/使用与验收.md) |
| 排查采集、输入、权限和急停 | [Windows 设备](docs/Windows设备.md) |
| 导入路线、制作或订阅内容包 | [工坊与路线格式](docs/工坊与路线格式.md) |
| 查模块分工、任务字段及失败处理 | [项目计划书](docs/项目计划书.md) · [工作流接入规范](docs/工作流接入规范.md) |
| 查验证范围、复核图像或准备发布 | [交付核对表](docs/交付核对表.md) · [识别与实测](docs/识别与实测.md) · [第三方组件](docs/第三方组件.md) |

## 从源码预览

以下命令在源码根目录运行，重开前先退出已有工作台。开发环境使用 PowerShell 7.4+、`global.json` 锁定的 .NET SDK、`.node-version` 和 `web/package.json` 指定的 Node.js 与 npm。首次安装前端依赖或锁文件变化后执行 `npm.cmd --prefix web ci --ignore-scripts`。

| 场景 | 操作 |
| --- | --- |
| 重开上次 BAT 预览 | `dotnet .\.work\desktop-preview\APAP-NEXT.dll`。需要已有预览目录和 .NET 10 桌面运行时，只加载上次生成的文件 |
| 只改了 C#，已有 `web/dist/index.html` | `dotnet run --project .\src\Desktop\Desktop.csproj -c Release` 自动增量构建并启动。此命令的输出与 BAT 预览目录分开 |
| 首次运行或改了界面、样式、文案 | 先执行 `npm.cmd --prefix web run build`，成功后执行上一行的 `dotnet run`。桌面项目会复制 `web/dist`，不会自动运行前端构建 |
| 只看界面布局 | `npm.cmd --prefix web run dev`，在 Edge 打开终端显示的地址。浏览器预览没有桌面文件对话框、真实数据和任务控制 |

本地工作区若有 `..\启动-next-ground-patrol-v2.bat`，双击即可查看最新桌面效果。它会检查单实例和前端依赖，每次构建网页，再构建桌面项目并用 `dotnet` 启动预览 DLL。日常预览无需生成 ZIP。

## 检查与打包

源码开发从 `AGENTS.md` 进入。缺少指定 SDK 时运行 `pwsh -File .\tools\sdk.ps1`，它校验并安装到 `%LOCALAPPDATA%\APAP-NEXT-SDK`。构建脚本会优先选择该目录，手动运行 `dotnet` 时需确保终端能找到对应 SDK。

```powershell
# 规则检查、前端安装与测试、前端构建、锁定还原、解决方案编译及算法检查
pwsh -File .\tools\build.ps1 -CheckOnly
# 发布时改用下列命令，包含上述检查
pwsh -File .\tools\build.ps1
```

首次还原和收集第三方声明需要联网。发布脚本在 `artifacts\<时间>\` 生成独立目录、ZIP 和 SHA-256，并校验目录与压缩包。复查指定产物用 `pwsh -File .\tools\verify.ps1 -Path <目录或ZIP路径>`。

# 奇波发现离线复核

在仓库根目录运行，使用 Windows x64 和 .NET 10。工具只读本地图片，按帧输出 JSONL。它不会连接游戏窗口、发送输入或向巡航数据库写入发现。唯一写入模式为显式指定的 `--calibrate`。

## 核查本机实图

```powershell
$models = Join-Path $env:LOCALAPPDATA 'APAP-NEXT/models'
dotnet run --project tools/DiscoveryCheck -c Release -- --models $models --input D:/frames/run01 --map D:/maps/atlas.png --map-id felis
dotnet run --project tools/DiscoveryCheck -c Release -- --models $models --input D:/frames/mini --crop --diameter 184
dotnet run --project tools/DiscoveryCheck -c Release -- --models $models --archive D:/frames/review01
```

- `--input` 接受图片、文件夹或标准输入 `-`。逐张独立分析，仅保留原始观测。实际巡航复核使用 `--archive` 检查。
- 整帧模式调用与桌面端相同的 OCR，按客户端语种（`--locale`，默认 `zh-CN`）识别页面和小地图，跳过遮挡、战斗和未知页面。默认规则目录为 `content/games/azur-promilia/visual`，可用 `--visual` 修改。可省略 `--map` 仅检测图标。传入底图时应与截图所在地图一致，`--map-id` 只用于标记输出。
- 默认底图规格为 8192 × 8192，`--meters-per-pixel` 默认为 0.256348。北朝上小地图归一到直径 184 像素，`--mini-meters-per-pixel` 默认为 0.5845。输出位置按底图左上角为原点，向右为正 X，向下为正 Y，单位为米。
- 小地图裁片用 `--crop`，需居中。完整 220 × 220 带边裁片用 `--diameter 184`。只有裁片时无法确认画面内独立的世界标识，所有 `inWorld` 均为假。

每行的 `player` 是底图定位结果。`hits` 列出小地图候选，`dx` 和 `dy` 是相对圆心的归一像素偏移，`score` 是匹配分数，`inWorld` 表示同类世界图标数量足以独立印证。一次出现两个同类候选却只找到一个世界图标时，两者暂不确认。两类标识分别为 `discovery.egg` 和 `discovery.special`。

实机巡航将同一轨迹的后续质量提升写回原记录。至少两帧同时具备世界和小地图证据，且同一目标轨迹在地图上相容，才会输出坐标。小地图边缘图标只给方向，需等目标进入内圈，或积累至少五帧、具备足够视差且误差可控的观测。飞行时世界标识的斜距不参与地面距离换算。闪光、重叠或静止贴边会导致暂时无结果。实机巡航按本地自然日、地图、类型先分组再分页。4 米内优先采用证据较强的坐标，同帧分别可见的目标独立。4 至 8 米之间的特殊奇波只在同一趟巡航中前后两段近场轨迹有连续证据时合并。不进行链式扩张。原始记录和手动标记保留。

## 巡航留图

巡航在数据目录的 `minimap-review/日期/运行号-随机标识` 下保存首帧、每累计移动指定距离后的原尺寸 JPG，以及原地复核期间的连续小地图。默认间隔 40 米，传送和重新定位不累计跨越距离。每组最多 512 张或 96 MiB，以先到者为准。工作台在次日清理索引与校验值匹配的复核 JPG，保留历史 PNG 和索引。需要查看图片时请在当天复核。

`frames.jsonl` 逐帧记录实际位置、时间、地图、哈希、小地图命中及当时的世界标识结果。它仅保留世界标识的现场判定，不包含完整游戏截图。结束时重新读取截图，校验 SHA-256，核对同种图标在两像素以内的对应关系，写入 `review.json`。只有已有现场双证据的目标可以优化位置，特殊奇波还要通过三秒复核。应用在每轮复核时把额外检出的特殊奇波和奇波蛋写入「疑似」，不增加确认数。独立检查工具仍为只读。

`--archive` 指向包含 `frames.jsonl` 的一组留图目录，可只读复核。每行给出原图校验状态 `valid`、实时图标数 `live`、重检图标数 `detected` 及有合格现场证据的匹配数 `matched`。缺失或变动的原图不会提供匹配。

## 生成本地标定文件

桌面端和工具优先读取 `<模型目录>/discovery/profile-v1.bin`。文件缺失、无法读取或格式不符时，使用 `content/games/azur-promilia/visual/common/discovery/profile-v1.bin`。默认特征包含下表四组图标的逐像素颜色中位数。仓库和安装包均不含原始截图、样本清单或个人配置。

核查工具的 `--visual` 指定包含 `common` 的视觉资源目录，适用于整帧、小地图和归档复核。标准错误输出中，`local` 表示实际使用了本机标定，`bundled` 表示使用了随包特征。核验自定义标定时请检查来源。两份都不可用时工具返回错误。

准备 UTF-8 JSON 对象，四个键分别对应下表，每个值为 3 至 256 项样本的数组。每个样本形如 `{"file":"samples/01.png","x":112,"y":91}`。路径相对清单或使用绝对路径，坐标为原图从零开始的图标中心。请选取不同背景、无重叠、无闪光且中心对齐的样本，避开图标下方的距离数字。将回放验证集与标定集分开。

| 键 | 图标位置 | 基准尺寸 | 窗口宽高 |
| --- | --- | --- | --- |
| `egg` | 小地图奇波蛋 | 小地图直径 184 像素 | 19 × 23 |
| `special` | 小地图特殊奇波 | 小地图直径 184 像素 | 21 × 23 |
| `worldEgg` | 画面中奇波蛋标识 | 画面高 1080，普通尺寸 | 24 × 30 |
| `worldSpecial` | 画面中特殊奇波标识 | 画面高 1080，普通尺寸 | 29 × 31 |

```powershell
dotnet run --project tools/DiscoveryCheck -c Release -- --calibrate D:/samples/manifest.json --models D:/samples/models
dotnet run --project tools/DiscoveryCheck -c Release -- --input D:/frames/run01 --models D:/samples/models --map D:/maps/atlas.png
```

标定按像素取各通道中位数，生成 7625 字节的文件。目标已存在时拒绝覆盖。建议先在单独的模型目录回放核验，再将通过验证的 `discovery` 文件夹放入实际模型目录。默认目录为 `%LOCALAPPDATA%/APAP-NEXT/models`。

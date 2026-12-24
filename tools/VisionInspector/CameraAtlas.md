# 小地图视野遮罩离线标定

从仓库根目录运行（使用项目指定 SDK）：

```powershell
foreach ($id in 'felis','sprout-valley') {
    $root = "$env:LOCALAPPDATA/APAP-NEXT/maps/$id"
    $active = Get-Content "$root/active.json" -Raw | ConvertFrom-Json
    dotnet run --project tools/VisionInspector -c Release -- --camera-atlas --map "$root/$($active.image)" --meters-per-pixel $active.data.metersPerPixel --mini-meters-per-pixel 0.5845 --output ".work/camera-atlas/$id" --camera-cache "$env:LOCALAPPDATA/APAP-NEXT/cache/localization"
}
```

使用真实本地地图，按 MiniSearch 的比例缩放灰度图。分别覆盖 12%、15%、18% 不透明度的白色，做 5×5 均值滤波。数字后缀代表均匀遮罩的百分比，使用 92° 扇形作为对照。

`radial` 和 `radial100` 输入相同，使用约 100° 的渐变扇形，分别测试 92°、100° 识别窗。两张同位置截图按 (+3,-3) 对齐，在两个互斥扇区 (32°,115°)、(205°,288°) 分环计算 (亮-暗)/(255-暗)，剔除任一通道 ≥232 的像素，取两个扇区各通道中位数后双向平均。按半径线性插值，5×5 范围以中心强度近似，扇形边界按覆盖面积计算。该曲线为单位置的等效白色贡献，不是引擎内部参数。两种窗宽采用同一偏移序列；对应结果不是独立实机验证。

- `separation-*.png`：逐像素评估。对 3×3 范围的九种对齐偏移，统计遮罩后亮度严格超过原图同一范围最大亮度的比例。白色表示九种均通过，最外圈无数据。独立于方向算法的门限。
- 每 16 个缩放像素取一个中心，中心从 (8,8) 开始。模拟北向为零、顺时针每 10° 一个方向，扇形宽 92°，每个方向取一种偏移，每个位置九种偏移各出现四次，并非全组合。只生成识别器读取的采样环；边缘按实际覆盖滤波。调用 `CameraBearing.Read`，匹配分数固定为 1，隔离定位质量的影响。误差按圆周最短距离 ≤5° 计正确。
- `direction-*.png`：返回正确方向的次数 / 36，未应用最终 Prior、Live 门限，但包含 Read 内部拒绝。`accepted-*.png` 为通过门限且正确的次数 / 36，`error-*.png` 为通过门限但错误的次数 / 36。两者之和的补集为拒识。图片越亮比例越高；同名 `.bin` 为逐行原始次数，每格一字节。`valid.png` 黑色为无数据，不计分。
- `summary.json`：原图摘要、尺寸、尺度及全图计数。原图像素坐标按 `floor(x * w / 原图宽 / step)` 取列，行同理。统计含水域等无法巡航区域，未按路线加权。地图或比例改变后应重新生成。

`--camera-cache` 指定数据目录下的 `cache/localization`，省略时只做离线分析。导航加载地图时按底图摘要、缩放后尺寸和算法版本读取带校验的缓存。每格记录 radial100 的正确次数，出现任一误判则记零。`nav.cameraFusion` 日志中 `cell` 大于 18 才允许视觉参与，仍须通过实时质量与历史方向检查；其余格使用鼠标推算和稳定行进方向校正。缓存缺失、损坏或不匹配时显示 `uncalibrated`，保留实时判定。更换数据目录或小地图比例后需重新标定，比例参数为设置中每米像素数的倒数。

实验不覆盖实际游戏画面中的图标、动态效果、定位失败和转向延迟，不能视为实机准确率。

## 发布内置标定与接入新地图

默认比例下的 `felis`、`sprout-valley` 各随包提供一份视野置信度和一份地形定位缓存。运行时分别优先校验本机缓存，缺失或校验失败时再读包内同名文件。两处均不匹配时，视野使用实时判定，地形在本机重建。安装目录只读，不需要预先写入用户目录。

1. 在本机安装目标地图，核对 `active.json` 的底图与米/像素。将上方命令的地图列表换成目标 ID，保留默认小地图比例 `0.5845`，将 `--camera-cache` 改为 `"content/games/azur-promilia/localization"`。工具生成 `camera-radial100-v1-*.bin` 和 `terrain-v1-*.bin`；报告和热力图仍放 `.work`。若算法变化，先更新相应缓存版本和 `.gitignore` 例外。
2. 检查 `summary.json` 的 digest、尺寸和 radial100 误判统计。使用 `Get-FileHash content/games/azur-promilia/localization/*.bin` 获取文件摘要，将两个文件名和 SHA-256 加入 `tools/verify.ps1` 的 `$profiles`。只提交对应的标定文件，不打包底图或用户数据。替换底图时同步移除过期文件与校验项。
3. 运行 `./tools/build.ps1 -LocalOnly` 校验本机版发布目录和 ZIP。用仅有地图、没有本机缓存的数据目录验证默认比例，确认地图内部 `nav.cameraFusion` 的 `cell` 为数值，并实机复核复杂地形。更换为不匹配的底图或缩放尺寸时应回退到 `uncalibrated`。

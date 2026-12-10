# PvZ2 国际版资源修改器 3.1 使用说明
此工具完全由ChatGPT6.2Sol所编写。
解压 Windows 发布包后，双击 `PvzAssetEditor.exe`。编辑独立资源时，可以把文件拖进窗口。处理 ASTC 纹理时，将 `astcenc-sse2.exe` 放在主程序同一目录。 [ASTC 编码器许可证](astcenc-LICENSE.txt)

| 要做什么 | 在哪里操作 |
| --- | --- |
| 转换一个 `.rton`、`.dat`、`.json`，或批量转换整个目录 | [RTON 互转](#rton-互转) |
| 解包官方 OBB，修改资源后回包 | [OBB 与 RSB 封包](#obb-与-rsb-封包) |
| PTX 与 PNG 互转、拆分或合回图集 | [PTX 纹理](#ptx-纹理) |
| 编辑 PAM 动画、在 PAM 与 XFL 之间转换 | [PAM 时间轴](#pam-时间轴) |
| 导出或替换声音库里的 WEM | [BNK 声音库](#bnk-声音库) |

## RTON 互转

1. 打开 **RTON 互转**，选择 **RTON → JSON** 或 **JSON → RTON**。
2. 点 **选文件** 处理单个文件，或点 **选目录** 批量处理。也可以拖入一个文件或目录。
3. 确认输出路径。单文件模式填写输出文件名，批量模式填写输出目录。
4. 点 **开始转换**。进度栏统计成功、跳过和失败，日志显示具体文件。批量转换会保留子目录。已有同名输出会跳过，可用 **取消** 停止后续转换。

使用明文 RTON v1。导出后可用文本编辑器修改 JSON，再转换回 RTON。

| 输入 | 默认输出文件名 |
| --- | --- |
| `planttypes.rton` | `planttypes.json` |
| `planttypes.json` | `planttypes.rton` |
| `pp.dat` 或 `qq.dat` | `pp.dat.json` 或 `qq.dat.json` |
| `pp.dat.json` 或 `qq.dat.json` | `pp.dat` 或 `qq.dat` |

DAT 存档须使用明文 RTON v1。国际版 Android 的常见存档路径为 `Android/data/com.ea.game.pvz2_row/files/No_Backup/pp.dat`。修改前保存一份原文件。 [国际版 RTON 存档参考](https://github.com/honestlyBroke/pvz2-save-unlocker)

## OBB 与 RSB 封包

1. 打开 **OBB / RSB 封包**，点 **选择 OBB / RSB**，再点 **解包**。选择一个上级目录存放解包工程。
2. 在工程的 `groups` 目录找到按编号和名称排列的子组。PTX 旁有同名的 `.ptx.json`，用于记录纹理格式、尺寸和行距。
3. 编辑资源后，把成品放回原子组和原路径。也可以在已有子组中增删支持的文件。备份放在 `groups` 之外，新增 PTX 时把 `.ptx.json` 一同放入子组。
4. 保留工程中的 `.rsb-index`。点 **选择解包工程**，再点 **重新封包**，将结果保存为新的 `.obb` 或 `.rsb`。

封包适用于国际版原始 RSB v4、RSG v4 和 16 字节纹理目录。国际版 13.0.1（1042）的官方大包实测约需 6 GB 解包空间，另存封包还需约 1 GB。

回包时会根据 `groups` 里的文件更新 RSG、RSB 和 PTX 目录，并同步 `__MANIFESTGROUP__/PROPERTIES/RESOURCES.RTON` 与同目录的 `RESOURCES.NEWTON`。已有资源沿用原 ID 和 `slot`。新增资源按路径和类型生成 ID，从原 `slot_count` 往后分配槽号。游戏配置或 PAM 可以用这些 ID 引用新资源。

工具在已有子组中识别新增的 `.rton`、`.pam`、`.ptx`、`.bnk`、`.wem`、`.txt`、`.ttf`、`.xml` 和 `.popfx`。自动扫描会跳过文件名中以 `.edited` 结尾的副本，例如 `plant.edited.pam`，也会跳过 PNG 和 JSON 等编辑产物。要修改资源 ID、图集引用或裁切定义，可编辑 `RESOURCES.RTON` 或使用[切图清单](#拆分和合回图集)。

## PTX 纹理

| 要做什么 | 操作 |
| --- | --- |
| 查看 PTX 或转为 PNG | **打开 PTX**，然后点 **预览** 或 **导出 PNG** |
| 用 PNG 替换已有纹理 | **打开 PTX**，点 **用 PNG 替换**，选择同尺寸 PNG |
| 从独立 PNG 生成 PTX | 设置目标格式，点 **PNG 转 PTX**。工具从 PNG 读取宽高，并输出 PTX 和 `.ptx.json` |

打开 PTX 时会自动读取旁边的 `.ptx.json`。处理独立 PTX 时，也可以用 **读取元数据** 加载 JSON，或手动填写宽、高、格式和行距。行距设为 `0` 时根据格式计算。

| 格式号 | 纹理格式 | 用途 |
| --- | --- | --- |
| `0` | RGBA8888 | 国际版 OBB 回包和独立纹理互转 |
| `147` | ETC1 + A8 | 国际版 OBB 回包和独立纹理互转 |
| `147` | ETC1 + 调色板 Alpha | 选择 **中文版调色板**，用于独立纹理互转 |
| `160`、`161`、`162` | ASTC 4×4、5×5、6×6 | 用于独立纹理互转 |

### 拆分和合回图集

- **拆分。** 打开图集 PTX，点 **从图集还原切图**。工具按 `RESOURCES.RTON` 的裁切定义导出单张 PNG 和 `atlas.json`。从 OBB 解包工程打开时会自动定位资源清单，独立 PTX 可手动选择 RTON 或解码后的 JSON。
- **合回。** 编辑切图目录中的 PNG，保持切图尺寸。打开原图集 PTX，点 **用切图合成 PTX**，选择含 `atlas.json` 和 PNG 的目录。合成后另存 PTX 和元数据。
- **更新包内裁切定义。** 将切图清单另存为 `<纹理名>.ptx.atlas.json`，放到包内对应 PTX 旁。回包时工具按 `sprites` 条目新增或更新切图定义。`ax`、`ay`、`aw`、`ah` 记录裁切矩形，`x`、`y` 记录绘制偏移。

## PAM 时间轴

支持 PAM v6。用 **打开 PAM** 加载动画。也可以用 **导出 JSON** 得到 `.pam.json`，在文本编辑器中修改后用 **打开 JSON** 重新载入。

### 编辑关键帧

1. 点 **编辑关键帧**，选择主时间轴或子动画，再选择要编辑的帧。可以点 **播放** 预览。
2. 编辑位置、仿射矩阵、RGBA 或帧标签，点 **应用关键帧**。应用的属性持续到该图层的下一个关键帧。
3. 点 **返回 PAM**，再点 **保存为 PAM**。

### PAM 与 XFL 往返

1. 打开 PAM，点 **导出 XFL 工程**。从 OBB 解包工程打开 PAM 时，工具会按图片 ID 从对应图集取图。找不到的图片使用透明占位，状态栏会显示数量。
2. 在支持 XFL 的动画编辑器里打开导出的 `.xfl`。保留同目录的 `DOMDocument.xml`、`LIBRARY`、`bin` 和 `PAM.source.json`。
3. 编辑原帧数范围内的普通关键帧、实例位置、二维变换、RGBA 乘数或帧标签。回到修改器后点 **导入 XFL 工程**，再点 **保存为 PAM**。

XFL 回导适用于本工具导出的工程。`PAM.source.json` 用来恢复原帧位置上的帧命令和停止标记。PAM 通过资源 ID 引用图片，修改 XFL 位图后可通过 [PTX 纹理](#ptx-纹理)应用到游戏图集。 [PvZ2 PAM 与图集参考](https://github.com/apples1949/PvZ2ModdingGuide/blob/master/document/chinese.md#pam)

<details>
<summary>PAM JSON 的坐标和帧标志</summary>

坐标字段使用 twips，每单位为 `1/20` 像素。直接编辑 JSON 时，新增帧操作需同步设置对应的 `flags` 位。

| 位值 | 对应字段或操作 |
| --- | --- |
| `1` | `remove` |
| `2` | `add` |
| `4` | `move` |
| `8` | `label` |
| `16` | 停止标记 |
| `32` | `commands` |

</details>

## BNK 声音库

1. 点 **打开 BNK**，选中对应的媒体 ID。
2. 点 **导出 WEM** 保存内嵌音频。要替换时，点 **替换 WEM**，选择编码、声道数及采样率与原音频一致的 WEM。
3. 另存 BNK。需要回包时，将另存后的文件放回解包工程的原路径。

替换内嵌 WEM 支持 Wwise v88、v112 和 v140。国际版 v140 回包时，工具按媒体 ID 和原大小同步匹配的关联音源。若同一媒体 ID 在多个声音库中有副本，改变字节数时要一同替换。流式预取片段、外置 WEM 和音乐裁切点按各自结构处理。 [Wwise 音源字段参考](https://github.com/bnnm/wwiser/blob/master/wwiser/parser/wparser.py#L158)

## 验证范围

- 国际版 13.0.1 OBB 实测了完整解包、原样回包，以及新增、删除资源和修改图集裁切坐标后的回包读回。
- 实测豌豆射手的 37 张切图可拆分并按原样合回。PAM 与本工具导出的 XFL 经过往返和变换编辑验证。Adobe Animate 和修改后 OBB 的游戏内加载尚未实测。
- RTON 页已验证单文件和批量双向转换、子目录保留、同名跳过和取消。`qq.dat`、`pp.dat` 路径的往返验证使用合成 DAT 样本。

<details>
<summary>国际版存档格式核对</summary>

13.0.1 的 ARM64 `libPVZ2.so` 包含 `pp.dat`、`No_Backup/`、`snapshot1.dat`、`snapshot2.dat` 和 `PlayerInfo`。`pp.dat` 字符串的 ELF 虚拟地址为 `0x0083092B`，代码引用位于 `0x01CBE8A8` 和 `0x01D1FAD8`。`PlayerInfo` 与 `PlayerInfoLocalSaveData` 的字符串地址分别为 `0x0083BF7C` 和 `0x008BB680`。这份 SO 搜索到的文件名为 `pp.dat`。贴吧帖号 `11232697237` 的正文未取得，未用于格式判断。

明文 DAT 与 RTON v1 使用同一结构。开头为 `RTON` 和小端版本号 `1`，根对象以 `FF` 结束，末尾有 `DONE`。公开的国际版 13.5.1 样本资料在 `PlayerInfo` 内将 `p` 用于记录植物 ID，将 `plis` 用于植物成长数据。编辑时按手头存档的字段和类型操作。 [公开存档格式说明](https://github.com/honestlyBroke/pvz2-save-unlocker)

</details>

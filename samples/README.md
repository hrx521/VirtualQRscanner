# 样码集（解码验收用）

这个目录放**真实拍摄的 UDI 照片**，用于验证"手机摄像头能不能顶替扫码枪"。代码不会读取你的照片做训练，只做离线识别率统计。

## 目录约定

```
samples/
└─ udi/
   ├─ manifest.json          # 清单（你要填的）
   ├─ 001_xxx.jpg            # 原图，不要压缩、不要微信传输（会被二次压缩）
   ├─ 002_xxx.jpg
   └─ ...
```

- 文件名：`三位序号_简短说明.jpg`，与 `manifest.json` 里的 `file` 完全一致。
- 格式：jpg/png 均可，**保留原图**；手机直出最好，不要截图。
- 数量：先 10 张做冒烟；后续扩到 50–100 张才能算"识别率"。

## 拍摄建议（每张都尽量标注 difficulty）

至少包含这几类，覆盖率比数量更重要：

| difficulty | 拍法 |
|---|---|
| `normal` | 正面、对焦清晰、光照均匀 |
| `glare` | 有反光点（Tyvek 袋/铝箔袋常见） |
| `curved` | 贴在圆柱/弯曲包装上斜拍 |
| `small` | 拉远拍，码在画面里占比很小 |
| `lowlight` | 关灯/暗处 |
| `tilted` | 斜 30–60° 拍 |
| `damaged` | 有折痕、污渍、部分遮挡 |

## manifest.json 字段

| 字段 | 必填 | 说明 |
|---|---|---|
| `id` | ✔ | 与文件名序号一致，如 `001` |
| `file` | ✔ | 文件名 |
| `symbology` | ✔ | `DataMatrix` / `QRCode` / `Code128` / `EAN13` … |
| `expectedCanonical` | ✔ | 用**现有扫码枪**读出来的 `(01)...(10)...(21)...` 串，逐字符照抄 |
| `expectedRawHex` | ○ | 若能拿到原始字节（现有 demo 的 rawHex），强烈建议填，用于验证 FNC1 保真 |
| `expectedDi` / `lot` / `exp` / `ser` | ○ | 人工核对用；没有空着即可 |
| `difficulty` | ✔ | 见上表 |
| `notes` | ○ | 拍摄条件/包装材质/异常现象 |

> 如果只有照片、暂时拿不到扫码枪读数：把 `expectedCanonical` 留空字符串，我们先用"能否解出 + 手动核对"的方式做冒烟，之后再补基准值。

## 我们会输出什么

```
$ dotnet run --project tests/VScan.Decoder.Bench -- samples/udi
001  DataMatrix  normal   OK   38ms  exact
002  DataMatrix  glare    OK   91ms  exact
003  DataMatrix  curved   FAIL  ---   no-decode
...
总计 10 张：成功 8，失败 2（glare ×1, curved ×1）
```

失败样本不会被丢弃——它们会变成后续调优（ROI、多帧、对焦策略）的依据。

## 隐私

照片可能带包装上的批号/厂商信息。默认只留在本机、不进公开仓库；提交前请确认 `samples/udi/*.jpg` 是否已加入 `.gitignore`。

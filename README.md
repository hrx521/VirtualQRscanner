# VScan · 虚拟扫码枪

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![Avalonia](https://img.shields.io/badge/Avalonia-12.1-8B5CF6)
![Platform](https://img.shields.io/badge/platform-Android%20%7C%20Windows-1f6feb)
[![License](https://img.shields.io/badge/license-MIT-3DA639)](LICENSE)

**把 Android 手机变成一把可用的“虚拟扫码枪”**：在手机上扫码、解析、查看并记录结果；需要时通过局域网发送到 Windows PC，由 PC 把结果作为键盘输入写入当前前台输入框——**不装驱动、不模拟 COM/USB HID、不修改目标软件**。

> **English TL;DR** — VScan turns an Android phone into a virtual barcode scanner. It decodes and parses GS1/UDI codes locally, and can forward results over a paired, TLS-secured LAN connection to a Windows PC that types them into the current foreground input field. No drivers, COM/HID emulation, or target-application changes. The detailed docs are currently in Chinese.

当前状态：Android 端与 Windows PC 端均已可用，并在 Redmi K50（Android 14 / HyperOS）与 Windows 上做过真机验证；iOS 与 BLE 传输尚未实现。当前 Android Release 包为 **40,418,998 字节（arm64-v8a、无 full AOT）**，版本 `0.1.14 / versionCode 15`，使用 release keystore 签名。预编译 Android APK 和 Windows x64 自包含包可从 [GitHub Releases](https://github.com/hrx521/VirtualQRscanner/releases) 下载。

<p align="center">
  <img src="docs/images/redmi-k50-0.1.13-no-listbox.png" alt="Android 端" width="260" />
  <img src="docs/images/pc-newest-row-selected.png" alt="Windows PC 端" width="560" />
</p>
<p align="center"><sub>左：Android 端（默认本机模式） · 右：Windows PC 端（最新扫码自动选中） · 截图使用测试环境数据</sub></p>

## 为什么是 VScan

很多医疗、制造、仓储和实验室场景中的 Windows 业务系统，只把条码枪当成键盘输入设备：焦点在哪个输入框，扫码结果就输到哪里。它们通常没有扫码 SDK，也不允许为了扫码去改系统、装驱动或更换软件。

VScan 的做法是：

1. **手机负责采集与解析**：CameraX 取帧，ML Kit / ZXing 解码，再用 GS1/UDI 解析器理解条码内容。
2. **默认只在本机工作**：手机不依赖 PC 也能扫码、解析、查看详情和保留历史。
3. **需要时再发给 PC**：手动打开“扫码时自动发送到PC端”并连接、配对后，结果经局域网 WSS/TLS 送到 Windows。
4. **PC 负责键盘注入**：PC 把结果通过 `SendInput` 输入当前前台输入框，失败或超长时回退到剪贴板，并返回回执。

它特别适合：

- 没有扫码枪接口、只接受键盘输入的 Windows 软件；
- 需要识别 GS1 / UDI 并读取批号、序列号、有效期等结构化字段的场景；
- 希望手机可脱离 PC 独立使用，或临时让多台手机接入的场景；
- 希望在本地局域网或离线环境使用，而不是把扫码内容上传到云端的场景。

它**不**做这些事：

- 不模拟真实 HID/COM 扫码枪设备，也不提供串口/驱动级接口；
- 不按进程名定位注入窗口，只把键盘事件发给当前前台焦点；
- 不是医疗器械软件或法规合规工具，UDI 解析结果请按实际业务要求核对。

## 核心能力

### 扫码与解码

- Android 端使用 **CameraX + bundled ML Kit Barcode Scanning**，支持常见一维码、QR Code、DataMatrix 等格式；ML Kit bundled 不依赖设备安装 GMS。
- 多 pass 识别回退：正常整帧、反色整帧、中心 ROI 2× 放大、中心 ROI 反色；当 ML Kit 连续无候选时，按间隔使用 ZXing Y 平面兜底。
- 手电、点击对焦、连续扫码（相机保持打开逐条处理）。
- 解码结果保留原始字节（`RawHex`）、解码文本、引擎和耗时；PC 端会基于原始字节重新解析，不只信任手机端传来的解析结果。

### GS1 / UDI 解析

- 内置 34 条常用 GS1 AI 定义，支持固定/可变长度 AI、日期校验、GTIN 校验和 GS（0x1D）分隔符处理。
- 解析保真度分为 `Exact`、`Reconstructed`、`Partial`、`Failed`；`Partial`/`Failed` 在手机端展示和警告，PC 端按非 UDI 策略处理。
- UDI 结构包含 DI/GTIN、批号、序列号、生产日期、有效期、数量与体系；详情页同时展示解码文本、GS1 规范串、UDI 字段、AI 列表、警告和原始 Hex。
- PC 端判定“完整 UDI”的条件是：GS1 保真度可注入（`Exact`/`Reconstructed`）、存在 DI（`01`），且批号、序列号、生产日期、有效期至少存在一项。数量（`30`）和其他 AI 不单独视为生产标识。

### Android 本机模式

- 默认关闭“扫码时自动发送到PC端”，此时不需要 PC、局域网或配对，扫码后只在本机处理。
- 本机历史保存完整 `ScanBody`（最多 200 条）；单次本机扫码自动打开详情，连续扫码不自动弹出，可在历史中查看。
- 历史卡片支持查看详情、复制、单条删除、全部清除；详情页展示完整解析结果，并支持复制内容、删除此条、关闭。
- 详情页支持系统返回和屏幕左/右边缘向内滑动关闭，不必只点按钮。
- 复制内容优先使用 GS1 规范串，否则使用解码原文；旧记录回退到标题。旧记录没有完整 Body 时仍可展示摘要。

### Windows PC 端

- Avalonia 桌面应用，关闭窗口后留在托盘（从托盘菜单退出）；首次启动自动在 47100 启动 WSS 服务端（TLS 不可用时降级并警告），并在 47101 响应 UDP 发现。
- 主窗口显示 6 位配对码和配对二维码，支持生成新配对码；手机可手动输入或“扫码配对”。
- 收到扫码后重新解析、按策略注入当前前台输入框，并回执：注入成功、失败、跳过都会进入 PC/手机历史。
- 可暂停注入、选择结尾键（Enter / Tab / None）；历史区显示条数，支持复制、单条删除、全部清除。
- 新扫码插入列表顶部时会自动选中并滚动到最新行；只改变选中项，不调用 `Focus()`，因此不会抢走 PC 当前前台焦点。
- 没有完整 UDI 结构时默认仍可注入（可在主窗口关闭），非 UDI 文本来源可配置。

### 结果管理与复制

- **Android**：历史卡片和详情页均可复制扫码内容；支持单条删除与全部清除，立即写入应用私有历史文件。
- **PC**：历史行支持复制和删除，标题栏支持全部清除，立即写入 `history.json`；PC 复制的是最终保存的规范串/注入文本。
- 复制内容使用系统剪贴板，可直接粘贴到其他应用。
- “全部清除”是立即执行，没有二次确认，操作前请确认目标历史。

### 连接与配对

- 6 位配对码，5 分钟有效、一次性使用；也可扫描 PC 上的配对二维码。
- 传输使用 WebSocket JSON v1：`scan` 携带 `rawHex`、文本、GS1/UDI 结构和元数据，`scan_ack` 返回注入回执；消息与错误码见 [03-通信协议](docs/03-通信协议与数据契约.md)。
- 手机可通过 UDP 广播“搜索 PC”，也可手动填写 IP、端口和 TLS 证书指纹。
- 配对成功后保存设备令牌，PC 端保存设备白名单；后续连接不必重新输入配对码。
- 默认使用 WSS/TLS 并固定证书指纹；证书/配对数据在 PC 上通过 DPAPI 保护，手机端保存在应用私有存储中。

## 工作方式

```
Android
  CameraX 取帧
    └─ ML Kit（主）/ ZXing（兜底）解码
         └─ VScan.Core：GS1 AI 解析 + UDI 结构化
              ├─ 本机历史 / 详情 / 复制 / 清除
              └─ 可选“扫码时自动发送到PC端”
                       │ WSS + TLS（默认端口 47100）
                       ▼
Windows PC
  VScan.Server 接收扫码
    └─ 用 RawHex 重新解析，执行注入策略
         └─ SendInput 注入当前前台焦点；必要时剪贴板回退
              └─ 回执 + PC 历史
```

设计上的几个取舍：

- **本机优先**：默认离线可用；只有手动开启自动发送并完成连接/配对后，扫码才依赖 PC。
- **不抢焦点**：PC 端始终注入当前前台窗口，不搜索、不激活其他窗口；注入是否成功由回执记录。
- **普通权限**：PC 端不需要安装驱动或注册系统服务，以普通用户运行即可；若目标应用以管理员身份运行，Windows UIPI 会要求 VScan 也使用相同权限。
- **共享核心**：手机和 PC 共用 `VScan.Core` 解析模型与 `VScan.Protocol` 契约，PC 端根据 `RawHex` 重新计算解析结果，避免两端版本漂移。
- **不模拟设备**：不安装驱动、不作 COM/USB HID 模拟；对只接受键盘输入的软件零改造，但不适用于要求特定扫码枪驱动的系统。
- **本地优先的数据面**：项目代码不依赖云端识别或业务服务器；扫码内容只在手机与 PC 之间通过本地网络传输。
- **不修改 Android 系统配置**：不要求 root、安装系统 CA、开启系统级 HID 或其他系统设置；只需要相机权限和本地网络权限。

## 快速开始

### 直接下载

如果不想自行构建，可在 [GitHub Releases](https://github.com/hrx521/VirtualQRscanner/releases) 下载：

- Android：`VScan-v0.1.14-android-arm64.apk` — Android 8.0+、arm64-v8a、release 签名；
- Windows：`VScan-v0.1.14-windows-x64.zip` — Windows 10/11 x64、自包含，解压后运行 `VScan.exe`。

首次扫码需要授予相机权限。`v0.1.14` 的 Android APK 使用正式 release 签名；此前的 `v0.1.13` 是 debug 签名预发布版，两者签名不同，已安装 v0.1.13 的 Android 设备不能直接覆盖升级，需要卸载重装（会清除应用私有历史）。Windows 可执行文件未做 Authenticode 签名，SmartScreen 可能提示未知发布者。

### 环境要求

| 项目 | 要求 |
|---|---|
| .NET SDK | `10.0.404`（见 `global.json`，10.0.4xx 补丁带） |
| Windows PC | Windows 10/11，用于运行 PC 端或构建整个解决方案 |
| Android 构建 | .NET Android 工作负载、Android SDK Platform 36、JDK 21、Android platform-tools（adb） |
| Android 设备 | Android 8.0+（API 26+）、arm64-v8a；首次扫码需授予相机权限 |
| 网络 | PC 模式需手机与 PC 同一局域网，并允许防火墙 TCP `47100` / UDP `47101` |

安装 Android 工作负载（如尚未安装）：

```powershell
dotnet workload install android
```

### 构建并运行 Windows PC 端

在 Windows 仓库根目录：

```powershell
dotnet build src/VScan.Desktop/VScan.Desktop.csproj -c Debug
dotnet run --project src/VScan.Desktop -c Debug
```

首次运行如出现 Windows 防火墙提示，请允许专用网络访问。主窗口会显示服务端口（默认 WSS）、配对码和二维码；关闭窗口后应用留在托盘，需从托盘菜单退出。完整解决方案可以用 `dotnet build VScan.slnx` 构建，但需要同时安装 Android 工作负载并在 Windows 上进行。

生成自包含的 Windows x64 Release 包（解压后直接运行，无需另装 .NET 运行时）：

```powershell
dotnet publish src/VScan.Desktop/VScan.Desktop.csproj -c Release -r win-x64 --self-contained true
```

### 构建并安装 Android 端

先设置本机 Android SDK 与 JDK 21 路径，再构建、安装：

```powershell
$env:ANDROID_HOME = "<Android SDK 路径>"
$env:JAVA_HOME    = "<JDK 21 路径>"

dotnet build src/VScan.Phone.Android -c Debug -f net10.0-android
adb install -r src/VScan.Phone.Android/bin/Debug/net10.0-android/com.vscan.phone-Signed.apk
```

默认发布构建（当前配置为仅 `arm64-v8a`、Release 关闭 full AOT）：

```powershell
dotnet publish src/VScan.Phone.Android -c Release -f net10.0-android
adb install -r src/VScan.Phone.Android/bin/Release/net10.0-android/com.vscan.phone-Signed.apk
```

构建与发布说明：

- GitHub Releases 提供 Android APK 和 Windows x64 自包含包；Windows 包是 zip，不是安装程序，且未做 Authenticode 签名。
- 当前 release 签名 APK 为 **40,418,998 字节**；同代码的 debug 签名包为 40,410,806 字节；Debug 构建约 154 MB 并包含仅用于调试的 `DebugBenchActivity`。
- 项目关闭了 Android assembly store，以规避 ZXing.Net 在启动阶段的兼容问题；只打包 arm64-v8a，并在 Release 关闭 full AOT 以控制体积。
- Releases 中的 Android APK 使用维护者的 release keystore 签名，证书 SHA-256 为 `C9:7D:15:E7:84:CD:AA:7F:6B:33:0A:17:FF:50:94:39:83:EC:CA:01:D5:EB:4B:69:60:AA:65:CE:4D:14:F5:97`；keystore 和密码不在仓库中，请单独保管并备份，丢失后将无法发布能覆盖升级的版本。
- 从源码直接构建时，未配置自己的 keystore 仍会使用 debug 签名；如需正式签名，可用自己的 release keystore 对构建出的未签名 `com.vscan.phone.apk` 签名（例如使用 Android SDK 的 `apksigner`）。
- 当前版本号为 `0.1.14`，`versionCode` 为 `15`。`v0.1.13`（versionCode 14）是 debug 签名预发布版，与 v0.1.14 的签名不同，已安装 v0.1.13 的设备需要先卸载再安装 v0.1.14。
- Debug 构建中的 `DebugBenchActivity` 用于读取应用外部文件目录 `files/bench/` 下的样码图并生成基准报告；Release 不包含它。

### 运行自动化测试

三个测试项目都以 .NET 可执行进程运行（xUnit v3），从仓库根目录执行：

```powershell
dotnet run --project tests/VScan.Core.Tests
dotnet run --project tests/VScan.Protocol.Tests
dotnet run --project tests/VScan.Transport.Tests
```

`VScan.Transport.Tests` 中与本机 TLS 证书环境相关的少量用例在部分环境可能显示为 skipped，其余用例会直接执行。更完整的测试方法、环境和结果见 [04-实测记录](docs/04-实测记录.md)。

## 使用指南

### 仅本机扫码（默认）

1. 安装 APK 并首次授予相机权限。
2. 保持“扫码时自动发送到PC端”关闭（默认关闭）。
3. 点击“扫码”；需要连续采集时勾选“连续扫码”。
4. 单次本机扫码会自动打开详情；也可在“最近扫码”中查看、复制、删除或全部清除。

仅本机模式不需要 PC、局域网或配对；连接 PC 的表单仍然可见，但不会发送扫码结果。

### 发送到 Windows PC

1. 启动 Windows PC 端，确认主窗口显示配对码；允许 TCP `47100` 和 UDP `47101` 通过防火墙。
2. 在手机上打开“扫码时自动发送到PC端”。该开关不会自动建立连接，仍需手动连接/配对。
3. 输入 PC 的局域网地址和端口，或点击“搜索 PC”；然后点击“连接”。
4. 输入 6 位配对码并点击“配对”，或点击“扫码配对”扫描 PC 窗口中的配对二维码。
5. 状态显示“已连接，已授权”后，回到 PC 目标输入框并保持其为前台窗口，然后在手机上点击“扫码”。
6. 结果通过 WSS 发给 PC，由 PC 注入前台输入框；手机历史会显示“已注入键盘 → 目标进程”等回执，PC 端也会记录来源、去向和注入结果。

未连接、未授权或开关打开但连接断开时，手机端扫码按钮会被禁用，避免误以为结果已发送。连接断开后可用已保存的设备令牌重新连接。

### 配对二维码

PC 端“生成新配对码”会生成：

- 一个 5 分钟有效的 6 位一次性配对码；
- 一个包含局域网地址、端口、配对码、PC 名称和 TLS 指纹（启用 TLS 时）的二维码。

手机端“扫码配对”只接受 `vscan://pair` 载荷；“搜索 PC”通过 UDP 发现同一局域网内的 PC，自动填入地址、端口和 TLS 指纹。

## 配置

### PC 注入设置

PC 端首次启动时会创建 `%LOCALAPPDATA%\VScan\settings.json`：

```json
{
  "injectNonUdi": true,
  "nonUdiTextStrategy": "canonical"
}
```

- `injectNonUdi`：没有完整 UDI 结构时是否注入，默认 `true`。主窗口“注入非 UDI 码”复选框会修改并写回这一项。
- `nonUdiTextStrategy`：
  - `canonical`（默认）：优先 GS1 规范串；没有规范串时回退解码原文；
  - `raw`：解码原文。
- 手动修改文件后需要重启 PC 程序生效。

UDI 注入规则：

- 完整 UDI 注入 GS1 规范串；
- 非 UDI 或没有完整 UDI 结构的码按 `injectNonUdi` 决定是否注入；
- 文本会去掉控制字符，CR/LF/Tab 替换为空格，空文本或超过 1024 字符会跳过；
- 文本来源和跳过的实测见 [04-实测记录](docs/04-实测记录.md) 的 A12 节。

### 数据位置与网络

- PC 端数据默认位于 `%LOCALAPPDATA%\VScan`：包括设置、历史、DPAPI 保护的配对白名单和 TLS 证书文件。
- Android 端历史和登录状态保存在应用私有目录/SharedPreferences，外部应用无法直接读取。
- 默认端口：TCP `47100`（WSS）和 UDP `47101`（发现）；手机端端口可修改。
- PC 端默认监听本机所有网络接口。请只在可信局域网使用，不要把端口直接暴露到公网。

## 项目结构

| 路径 | 说明 |
|---|---|
| `src/VScan.Core` | 无平台依赖的领域模型、GS1 解析、UDI 构建、注入策略 |
| `src/VScan.Protocol` | WS JSON 消息、版本与序列化/校验、Core 模型映射 |
| `src/VScan.Client` | WebSocket 客户端、UDP 发现、重连、离线队列 |
| `src/VScan.Server` | WebSocket 服务端、设备会话、发现响应 |
| `src/VScan.Injection` | Windows 键盘注入（SendInput/Unicode）与剪贴板回退 |
| `src/VScan.Desktop` | Windows Avalonia 应用：托盘、配对二维码、历史、设置 |
| `src/VScan.Phone.Android` | Android Avalonia 应用：CameraX/ML Kit/ZXing、配对、本机历史 |
| `src/VScan.Simulator` | 控制台模拟手机，用于协议与端到端测试 |
| `src/VScan.Spike.Injector` | 注入自检与键盘注入实验工具 |
| `src/VScan.Spike.Pipeline` | 端到端注入/时延诊断（测试文本框 + 服务端 + 客户端） |
| `tests/` | Core、Protocol、Transport 三个 xUnit v3 测试项目 |
| `docs/` | 功能规划、架构与设计、通信协议、实测记录 |
| `samples/` | UDI 样码清单与提交规范（原始样码图片默认不入库，见 [samples/README.md](samples/README.md)） |

`VScan.Core` 不引用 UI 或平台库；桌面与 Android 端都通过 Core/Protocol 共用解析和协议模型。

## 测试与诊断工具

除自动化测试外，仓库还带了几条开发期验证工具：

```powershell
# 注入自检：自动打开测试文本框、注入并回读内容
dotnet run --project src/VScan.Spike.Injector -- unicode

# 模拟手机向进程内自托管的 PC 服务端发送 3 条扫码
dotnet run --project src/VScan.Simulator -- --self-host --count 3
```

设备端的 Debug 构建还提供 `DebugBenchActivity`：它会读取应用外部文件目录 `files/bench/` 下的样码图片进行基准测试，并输出报告；该 Activity 不进入 Release 构建。

已验证范围与验证记录见 [04-实测记录](docs/04-实测记录.md)，包括：

- Redmi K50 真机上的扫码、解析、本机历史、配对、WSS/TLS 连接和 PC 模式扫码；
- Windows 端的注入、历史、配对二维码、非 UDI 策略、复制/删除/清空和最新行选择；
- APK 体积、启动、覆盖安装和历史保留情况。

## 已知限制与路线图

当前限制：

- PC 端仅支持 Windows，手机端仅支持 Android；iOS 与 BLE 传输尚未实现。
- PC 端注入依赖当前前台窗口和焦点。目标应用若以管理员权限运行，VScan 也需要相同完整性级别，否则 Windows UIPI 会阻止注入。
- 项目不模拟 COM/USB HID 设备；要求扫码枪驱动或特定设备接口的软件无法直接使用。
- TLS 证书/密钥初始化失败时，PC 端会以明文模式继续并给出警告；此时局域网内的扫码内容和配对信息不受加密保护。
- “全部清除”立即生效，没有二次确认。
- 手机端当前只支持相机取景扫码，不支持从相册选择图片。
- 离线队列在手机端客户端被手动重连/替换时可能丢失待补发条目，这是一个已知实现限制。
- 相机取景下 ZXing 兜底的实际触发与耗时仍在验证；bench 和整帧基准结果见文档。
- v0.1.13 debug 预发布包与 v0.1.14 release 签名包不能互相覆盖升级；卸载旧包会丢失应用私有历史。
- Windows 可执行文件未做 Authenticode 签名，可能触发 SmartScreen 或企业应用控制策略；如果 `VScan.exe` 被阻止，可在已安装 .NET 10 运行时的环境下于解压目录执行 `dotnet VScan.dll`。

后续方向：

- iOS 客户端；
- BLE 传输；
- 更多 UDI 编码体系（HIBC / ICCBBA / MA 等已预留）；
- 可配置的输出模板与诊断/导出能力；
- 更完整的兼容性测试、CI 与自动化发布流程。

## 贡献

欢迎提交 Issue 和 Pull Request。

提交代码前，建议：

- 运行相关的 `tests/` 测试项目；
- 解析器/协议变更同时更新对应测试与 `docs/` 中的设计/实测记录；
- 保持 `VScan.Core` 不依赖 UI 或平台库；
- 涉及扫码、注入或安全的改动，在说明中补充设备、系统、目标应用和输入法等验证条件；
- 协议变更遵循现有版本与消息契约，避免破坏旧客户端。

## 更多文档

| 文档 | 内容 |
|---|---|
| [01-功能规划](docs/01-功能规划.md) | 定位、场景、功能需求、非功能需求、里程碑与风险 |
| [02-架构与设计](docs/02-架构与设计.md) | 分层架构、领域模型、GS1/UDI 解析、手机/PC 详细设计与 ADR |
| [03-通信协议与数据契约](docs/03-通信协议与数据契约.md) | 消息信封、扫描/回执、配对与发现、TLS、错误码 |
| [04-实测记录](docs/04-实测记录.md) | 环境、方法、结果、未验证项与变更记录 |
| [样码提交规范](samples/README.md) | UDI 样码图片与清单的提交规范 |

## 许可证

本项目采用 [MIT License](LICENSE)。

## 致谢

感谢 .NET、Avalonia、AndroidX CameraX、Google ML Kit、ZXing.Net 和 xUnit 等开源项目；也感谢提供 UDI 样码用于解码验证的同事与项目。

# VScan · 虚拟扫码枪

用 Android 手机的摄像头扫描条码/二维码（重点：GS1 与 UDI 码），可在手机上解析、展示和记录；需要时经 WiFi 发送到 Windows PC，由 PC 以"模拟键盘"的方式输入到**任何**接受键盘输入的前台输入框——对目标软件零改造。

| 项 | 取值 |
|---|---|
| 运行时 | .NET 10 (LTS) / C# 14 |
| UI | Avalonia 12.1.x |
| 首期范围 | Android 手机端 + Windows PC 端，局域网 WiFi |
| 状态 | M1/M2 核心功能已在 Redmi K50 + Windows 验证；Release arm64 APK 39,960,335 字节（debug 签名）；手机默认本机扫码解析，可选发送到 PC；PC/Android 支持结果复制、单条/全部清除、Android 返回手势，PC 最新行自动选中。Android 12 行解析结果 ListBox 已按用户要求移除（见 [04-实测记录](docs/04-实测记录.md) A13–A17） |

## 文档

| 文档 | 内容 |
|---|---|
| [01-功能规划](docs/01-功能规划.md) | 定位、场景、带编号的功能需求、NFR、里程碑、风险、已确认决策 |
| [02-架构与设计](docs/02-架构与设计.md) | 分层架构、领域模型、GS1 解析算法、手机/PC 详细设计、注入策略、M0 验证清单、ADR |
| [03-通信协议](docs/03-通信协议与数据契约.md) | 消息信封、类型、状态机、幂等/离线补发、TLS 与配对、错误码 |
| [04-实测记录](docs/04-实测记录.md) | 每项技术验证的环境、方法、结果与对设计的影响 |
| [样码集](samples/README.md) | 真实 UDI 照片与清单的提交规范（解码验收用） |

## 当前进度

| 项 | 状态 |
|---|---|
| 设计文档 v0.1 | ✅ |
| `VScan.Core` GS1/UDI 解析 | ✅ 34 条 AI 表、三级保真、44 个测试 |
| `VScan.Protocol` 协议 v1 | ✅ 信封/载荷/校验/映射，29 个测试 |
| `VScan.Server` + `VScan.Client` 传输 | ✅ WS 握手、回执、幂等、离线队列、重连；配对与 UDP 发现；Transport 20 个（18 通过、2 个 TLS Skip） |
| `VScan.Injection` 键盘注入 | ✅ Unicode + 剪贴板路径通过 S4 自检；扫描码路径受输入法干扰，已降级 |
| 配对 / 白名单 / 配对二维码 / UDP 发现 | ⚠️ 已实现。0.1.13 复验：旧 PC 手动配对后手机 App 重启仍复用令牌；临时 WSS 实例配对后 PC 重启自动重连；扫码配对（用户已确认）；手机“搜索 PC”发现 PC；QR 载荷解码。默认 47100 正式实例已启动，手机保存端口已改为 47100 并于 14:03 连接成功（已连接 1 台设备；见 04-A9、A11） |
| TLS | ⚠️ 应用级验证：临时 WSS 47200 实例 + 手机证书指纹 pin 连接成功，PC 重启后令牌复用重连；`tls.pfx`（DPAPI）与 `pairing.dat` 已在本机生成；2 个 TLS 单元测试仍因环境 Skip；默认 47100 实例已启动，TLS 指纹保持 `F1B3…`，手机已通过已存令牌连接（见 04-T6、A9、A11） |
| 历史持久化 | ⚠️ 手机真实相机二维码 + 强杀重启后仍显示；PC 历史（探针行与 13:24 在线扫码行）重启后仍显示，13:24 行返回回执（非 UDI）。已知限制：离线扫码在客户端被手动重连/扫码配对替换后不补发（见 04-A6、A9） |
| ZXing.Net 兜底 | ⚠️ 已接入（ML Kit 无候选时每 2 次失败跑 Y 平面 ZXing）；0.1.13 可正常启动（关闭 assembly store；Release arm64 约 40.4MB，见 04-A14）；桌面 8 模式实验和设备端 4 pass 基准均未增加可注入 UDI 覆盖，设备端只解出 001/002 两个已被 ML Kit 覆盖的 UDI 与 006/007 非 UDI 候选；**相机取景/实际触发与耗时仍待实景复测**（见 04-A7、A8、A9、A10） |
| PC 端托盘应用（接线注入） | ✅ 基础版：托盘、配对码、历史、暂停、结尾键；S5 通过（P95 238ms，04-S5）；M2 的 WSS/TLS、配对令牌持久化、二维码载荷与历史持久化在临时 47200 实例上复验；旧进程经用户授权提权清理后，默认 47100 正式实例已启动（直接 `VScan.exe` 被 Windows 应用控制拦截，改用 `dotnet VScan.dll`；见 04-A11） |
| PC 非 UDI 注入策略 | ⚠️ 可配置文件（`%LOCALAPPDATA%\VScan\settings.json`）：`injectNonUdi` 默认 `true`，`nonUdiTextStrategy` 默认 `canonical`（可选 `raw`）；完整 UDI = GS1 保真 + DI + 至少一个 PI。主窗口有“注入非 UDI 码”复选框。默认注入和关闭跳过两条路径已端到端验证（见 04-A12） |
| Avalonia 手机端 + 相机 | ⚠️ Redmi K50 M1 真机验证：连接/配对/扫码/PC 注入通过；相机复测 006（反色）、008（中心 ROI）、007（正常回归）通过；14 张样码整图基准正常 6/14、加兜底 9/14 可注入。0.1.13 验证主界面、手电、对焦反馈、连续模式 UI、ML Kit 生命周期修复、历史/配对持久化、UDP 搜索、扫码配对；在线手机扫码→PC 回执也已复验（非 UDI 码，回执 not-injectable）；ZXing 设备端亮度平面基准已通过（见 04-A10，相机取景触发未复测）；默认 47100 实例已启动，手机保存端口已改为 47100 并于 14:03 连接成功（见 04-A9、A10、A11）；仍待相机取景 ZXing 的实际触发复测 |
| Android 本机优先 / 自动发送到 PC | ✅ 真机验证（Release arm64）：默认本机模式（无 PC 也可扫码解析/展示/记录）；顶部“扫码时自动发送到PC端”默认关，打开但未连接时禁扫，连接授权后扫 UDI 自动发送并收到注入回执；完整 ScanBody 跨重启保留，详情展示 UDI/GS1/原始字节。见 04-A13 |
| 结果管理 / 返回手势 | ✅ PC 与 Android 均支持复制（系统剪贴板）、单条删除、全部清除；Android 详情页支持系统返回/左右边缘内滑关闭；PC 收到新扫码时自动选中并滚动到最新行。Android 解析结果 ListBox 已按用户要求移除，“连接 PC”卡片恢复常显（见 04-A15–A17） |
| APK 体积 | ⚠️ 当前 Release arm64（无 AOT）39,960,335 字节；A14 测量时为 40,410,806 字节（移除解析列表后减小 450,471 字节）；同配置 AOT 版 71,623,505、Debug arm64 154,373,828（旧双 ABI Debug 约 301MB）为历史测量。只含 arm64-v8a；无 AOT Release 已真机启动/扫码验证，AOT 版本未安装对比；当前仍为 debug 签名/0.1.13(14)，对外分发前需 release 签名并递增版本（见 04-A14、A17） |
| 设备端样码基准（Debug-only） | ✅ `DebugBenchActivity` + `FramePreprocessor` + ZXing 亮度平面基准；方法与结果见 [04-实测记录](docs/04-实测记录.md) A3/A10，报告在 `docs/bench/` |

## 核心链路

```
手机：CameraX 取帧 → ML Kit/ZXing 解码 → GS1 解析 → 本机详情/历史
        │  （可选：“发送到 PC 端”开启后）WiFi / TLS / WebSocket
PC  ：WS 服务端 → 去重 → 模板 → SendInput 注入前台焦点 → 回执
```

设计要点：

- **字节保真**：传输同时携带 `rawHex` / `rawBase64` / `text`，与扫码枪 VCP 输出语义一致，解析结果可两端重算比对。
- **三级保真**：带 GS 分隔符 → 精确；丢失分隔符 → 回溯推断并标注；无解 → 只展示不注入。
- **本机优先**：手机默认离线扫码、解析并记录，不依赖 PC；只有手动开启“发送到 PC 端”并完成连接/配对后才发送和注入。
- **零安装负担**：不装驱动、不虚拟 COM/HID、不需要管理员权限；只做 Win32 `SendInput`，失败时剪贴板兜底。
- **不抢焦点**：始终输入到前台窗口的当前焦点，与人工敲键盘完全一致。

## 开发

```powershell
# 需要 .NET SDK 10.0.4xx（见 global.json）
dotnet build VScan.slnx
dotnet run --project tests/VScan.Core.Tests          # 单元测试（xUnit v3 进程内运行器）

# S4 注入自检：自动开窗、注入、回读比对、1.5s 后关闭
dotnet run --project src/VScan.Spike.Injector -- unicode    # 或 clipboard / scancode

# 端到端演示：进程内起服务端 + 模拟手机发 3 条扫码
dotnet run --project src/VScan.Simulator -- --self-host --count 3

# PC 托盘应用（启动后托盘/主窗口显示配对码；首次运行需允许 Windows 防火墙放行 47100/47101）
dotnet run --project src/VScan.Desktop -c Debug
```

**PC 非 UDI 注入设置**：首次启动会创建 `%LOCALAPPDATA%\VScan\settings.json`：

```json
{
  "injectNonUdi": true,
  "nonUdiTextStrategy": "canonical"
}
```

- `injectNonUdi`：没有完整 UDI 结构时是否也注入（默认 `true`）；主窗口的“注入非 UDI 码”复选框切换后写回此项。
- `nonUdiTextStrategy`：`canonical`（默认，优先 GS1 解析规范串，无规范串时回退解码原文）或 `raw`（解码原文）。
- 手动修改文件后重启 PC 程序生效；细节和“完整 UDI”的定义见 04-A12。

### Android 构建与安装

本机 SDK/JDK 由 VS2026 安装，未写入 PATH/环境变量；构建前显式指定（或自行设置同名环境变量）：

```powershell
$env:ANDROID_HOME = 'C:\Program Files (x86)\Android\android-sdk'
$env:JAVA_HOME    = 'C:\Program Files\Android\openjdk\jdk-21.0.8'

# 发布包（推荐，arm64-only，Release，无 full AOT）：约 40.4MB，不含 DebugBenchActivity
dotnet publish src/VScan.Phone.Android -c Release -f net10.0-android
adb install -r src/VScan.Phone.Android/bin/Release/net10.0-android/com.vscan.phone-Signed.apk

# 调试包（含 DebugBenchActivity）：arm64-only，约 154MB
dotnet build src/VScan.Phone.Android -c Debug
adb install -r src/VScan.Phone.Android/bin/Debug/net10.0-android/com.vscan.phone-Signed.apk

# 项目固定 EmbedAssembliesIntoApk=true / AndroidUseAssemblyStore=false / extractNativeLibs=false，
# 只打 arm64-v8a；Release 关闭 full AOT 以减重（AOT 版约 71.6MB，见 04-A14）。
# 关闭 assembly store 是为了规避 ZXing.Net 引入的启动崩溃（见 04-A8）。
# 旧的 Fast Deployment 空壳包需卸载；普通覆盖升级用上面的 install -r 即可。
```

仅本机模式不需要 PC 或局域网。需要发送到 PC 时，手机与 PC 需在**同一局域网**；手动打开手机
“发送到 PC 端”并输入 PC 的局域网 IP 与主窗口显示的 6 位配对码即可。
APK 使用 debug 签名（Release 发布包也一样），首次使用请手动授予相机权限。当前 Release 仍是
`0.1.13 / versionCode 14`；若对外分发，需要配置 release keystore 并递增版本号。修改 Android 打包属性后要
`dotnet clean` 或删除 `obj/bin` 再构建，避免复用旧的 fast-deploy 产物。
Debug 构建还包含一个只用于真机调试的 `DebugBenchActivity`（读取 App 外部文件目录
`files/bench/` 下的样码图并生成 `bench-report.{json,txt}`），Release 构建不包含它。
详细验证记录与未验证项见 [04-实测记录](docs/04-实测记录.md) A1–A17、T5、T6 节。

> 本机若无法访问 nuget.org，在仓库根放置 `NuGet.Config` 指向本机缓存
> （`fallbackPackageFolders`）。该文件已加入 `.gitignore`，因人而异。

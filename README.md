# VScan · 虚拟扫码枪

用 Android 手机的摄像头扫描条码/二维码（重点：GS1 与 UDI 码），经 WiFi 送到 PC，由 PC 以"模拟键盘"的方式输入到**任何**接受键盘输入的前台输入框——对目标软件零改造。

| 项 | 取值 |
|---|---|
| 运行时 | .NET 10 (LTS) / C# 14 |
| UI | Avalonia 12.1.x |
| 首期范围 | Android 手机端 + Windows PC 端，局域网 WiFi |
| 状态 | M1 真机验证通过（连接/配对/扫码/注入 + 反色/ROI 兜底）；准备进入 M2 生产化 |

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
| `VScan.Core` GS1/UDI 解析 | ✅ 34 条 AI 表、三级保真、34 个测试 |
| `VScan.Protocol` 协议 v1 | ✅ 信封/载荷/校验/映射，9 个测试 |
| `VScan.Server` + `VScan.Client` 传输 | ✅ WS 握手、回执、幂等、离线队列、重连；配对与 UDP 发现 |
| `VScan.Injection` 键盘注入 | ✅ Unicode + 剪贴板路径通过 S4 自检；扫描码路径受输入法干扰，已降级 |
| TLS + 配对 + UDP 发现 | ⚠️ 配对（6 位码、单次、5 分钟）与 UDP 发现已实现；PC 设备白名单已用 DPAPI 持久化（桌面程序待重启复验，见 04-T4）；TLS 代码就绪但本机无法握手（见 04-T2） |
| PC 端托盘应用（接线注入） | ✅ 基础版：托盘、配对码、历史、暂停、结尾键；S5 通过（P95 238ms，04-S5） |
| Avalonia 手机端 + 相机 | ✅ Redmi K50 真机验证：连接/配对/扫码/PC 注入通过；相机复测 006（反色）、008（中心 ROI）、007（正常回归）通过；14 张样码整图基准正常 6/14、加兜底 9/14 可注入（见 04-A3） |
| 设备端样码基准（Debug-only） | ✅ `DebugBenchActivity` + `FramePreprocessor`；方法与结果见 [04-实测记录](docs/04-实测记录.md) A3 |

## 核心链路

```
手机：CameraX 取帧 → ML Kit/ZXing 解码 → GS1 解析 → ScanResult(JSON)
        │  WiFi / TLS / WebSocket
PC  ：WS 服务端 → 去重 → 模板 → SendInput 注入前台焦点 → 回执
```

设计要点：

- **字节保真**：传输同时携带 `rawHex` / `rawBase64` / `text`，与扫码枪 VCP 输出语义一致，解析结果可两端重算比对。
- **三级保真**：带 GS 分隔符 → 精确；丢失分隔符 → 回溯推断并标注；无解 → 只展示不注入。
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

### Android 构建与安装

本机 SDK/JDK 由 VS2026 安装，未写入 PATH/环境变量；构建前显式指定（或自行设置同名环境变量）：

```powershell
$env:ANDROID_HOME = 'C:\Program Files (x86)\Android\android-sdk'
$env:JAVA_HOME    = 'C:\Program Files\Android\openjdk\jdk-21.0.8'
dotnet build src/VScan.Phone.Android -c Debug

# 项目已固定 EmbedAssembliesIntoApk=true / extractNativeLibs=false，产出可直接安装的自包含 APK。
# 自包含调试包约 265MB；安装前建议先卸载旧的 Fast Deployment 版。
adb uninstall com.vscan.phone
adb install src/VScan.Phone.Android/bin/Debug/net10.0-android/com.vscan.phone-Signed.apk
```

手机与 PC 需在**同一局域网**；手机输入 PC 的局域网 IP 与 PC 主窗口显示的 6 位配对码即可。
APK 目前为 debug 签名，首次使用请手动授予相机权限。修改 Android 打包属性后要
`dotnet clean` 或删除 `obj/bin` 再构建，避免复用旧的 fast-deploy 产物。
Debug 构建还包含一个只用于真机调试的 `DebugBenchActivity`（读取 App 外部文件目录
`files/bench/` 下的样码图并生成 `bench-report.{json,txt}`），Release 构建不包含它。
详细验证记录与未验证项见 [04-实测记录](docs/04-实测记录.md) A1、A2、A3 节。

> 本机若无法访问 nuget.org，在仓库根放置 `NuGet.Config` 指向本机缓存
> （`fallbackPackageFolders`）。该文件已加入 `.gitignore`，因人而异。

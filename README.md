# VScan · 虚拟扫码枪

用 Android 手机的摄像头扫描条码/二维码（重点：GS1 与 UDI 码），经 WiFi 送到 PC，由 PC 以"模拟键盘"的方式输入到**任何**接受键盘输入的前台输入框——对目标软件零改造。

| 项 | 取值 |
|---|---|
| 运行时 | .NET 10 (LTS) / C# 14 |
| UI | Avalonia 12.1.x |
| 首期范围 | Android 手机端 + Windows PC 端，局域网 WiFi |
| 状态 | M1 真机验证通过；M2 新功能已实现并提交，待桌面重启与真机验收（见 [04-实测记录](docs/04-实测记录.md)） |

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
| `VScan.Protocol` 协议 v1 | ✅ 信封/载荷/校验/映射，29 个测试 |
| `VScan.Server` + `VScan.Client` 传输 | ✅ WS 握手、回执、幂等、离线队列、重连；配对与 UDP 发现；Transport 20 个（18 通过、2 个 TLS Skip） |
| `VScan.Injection` 键盘注入 | ✅ Unicode + 剪贴板路径通过 S4 自检；扫描码路径受输入法干扰，已降级 |
| 配对 / 白名单 / 配对二维码 / UDP 发现 | ⚠️ 6 位配对码、设备白名单 DPAPI 持久化、PC 配对二维码显示、手机扫码配对、手机 UDP 搜索 PC、发现返回源地址均已实现；桌面重启与真机验收待做（见 04-T4/T5/A5） |
| TLS | ⚠️ 证书持久化（DPAPI PFX）、wss、证书 DER 指纹校验、明文回退均已实现；临时持久化 store 证书下 Kestrel+ScanClient 已握手成功（ping 2.1ms），且错误/缺失指纹被拒绝；但当前沙箱 .NET 进程无法生成/导入持久化私钥，2 个握手测试仍 Skip，待正常 Windows 会话与真机复验（见 04-T6） |
| 历史持久化 | ⚠️ PC/手机 JSON（各保留 200 条）已实现，探针验证往返/损坏文件；实际跨重启加载待验证（见 04-A6） |
| ZXing.Net 兜底 | ⚠️ 已接入（ML Kit 无候选时每 2 次失败跑 Y 平面 ZXing）；0.1.13 发现 ZXing.Net 与 assembly store 组合会在启动阶段崩溃，已关闭 store 规避（APK 约 301MB）；桌面 14 张样码实验未增加可注入 UDI 覆盖；真机双引擎行为待验（见 04-A7、A8） |
| PC 端托盘应用（接线注入） | ✅ 基础版：托盘、配对码、历史、暂停、结尾键；S5 通过（P95 238ms，04-S5）；M2 新增二维码配对/TLS 回退状态/历史持久化，待重启复验 |
| Avalonia 手机端 + 相机 | ⚠️ Redmi K50 M1 真机验证：连接/配对/扫码/PC 注入通过；相机复测 006（反色）、008（中心 ROI）、007（正常回归）通过；14 张样码整图基准正常 6/14、加兜底 9/14 可注入。M2 新增手电、点击对焦、连续扫码、扫码配对、历史持久化、ZXing 兜底、UDP 搜索与 TLS 指纹（0.1.13）；已修复 0.1.12 的启动崩溃与 ML Kit 关停竞态（后者待相机复验）；配对/重启等真机验收仍待完成 |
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

# 项目固定 EmbedAssembliesIntoApk=true / AndroidUseAssemblyStore=false / extractNativeLibs=false，
# 产出可直接安装的自包含 APK。关闭 assembly store 是为了规避 ZXing.Net 引入的启动崩溃（见 04-A8）；
# 代价是自包含调试包约 301MB（assembly store 版本约 279MB）。安装前建议先卸载旧的 Fast Deployment 版。
adb uninstall com.vscan.phone
adb install src/VScan.Phone.Android/bin/Debug/net10.0-android/com.vscan.phone-Signed.apk
```

手机与 PC 需在**同一局域网**；手机输入 PC 的局域网 IP 与 PC 主窗口显示的 6 位配对码即可。
APK 目前为 debug 签名，首次使用请手动授予相机权限。修改 Android 打包属性后要
`dotnet clean` 或删除 `obj/bin` 再构建，避免复用旧的 fast-deploy 产物。
Debug 构建还包含一个只用于真机调试的 `DebugBenchActivity`（读取 App 外部文件目录
`files/bench/` 下的样码图并生成 `bench-report.{json,txt}`），Release 构建不包含它。
详细验证记录与未验证项见 [04-实测记录](docs/04-实测记录.md) A1–A8、T5、T6 节。

> 本机若无法访问 nuget.org，在仓库根放置 `NuGet.Config` 指向本机缓存
> （`fallbackPackageFolders`）。该文件已加入 `.gitignore`，因人而异。

# Utochpad 文档

工作原理、安全模型与构建说明。内容以仓库当前代码为准。

## 工作原理

### 组件划分

```
┌─────────────────────────── Windows ────────────────────────────┐
│                                                                │
│  LogonUI ── 凭据提供程序 (CP, x64 COM)                          │
│      │  named pipe: utochpad-cp                                │
│      ▼                                                         │
│  UtochpadService (SYSTEM 服务)                                  │
│      ├── Kestrel HTTPS/WSS :42800  ◄──── 手机 (局域网)           │
│      ├── named pipe: utochpad-ui  ◄──── 控制面板                │
│      └── ViiperManager ──► viiper.exe (127.0.0.1:32420/32421)   │
│                                    │                           │
│                                    └── USB/IP ──► usbip-win2    │
│                                                   │            │
│                                    同一虚拟总线上：PTP + Radial  │
└────────────────────────────────────────────────────────────────┘
```

| 目录 | 作用 |
| --- | --- |
| `Windows/Service/Utochpad.CredentialProvider` | 凭据提供程序，在锁屏/登录界面显示用户磁贴 |
| `Windows/Service/Utochpad.Service` | SYSTEM 服务，持有手机连接、CP IPC、VIIPER 进程与虚拟设备；协议常量定义在 `Protocol/` |
| `Windows/Service/Lithnet.CredentialProvider` | 凭据提供程序封装，git 子模块 |
| `Windows/panel` | C# / WinUI 3 控制面板：配对二维码、推送密码、日志与维护（含关于）、设置 |
| `Windows/viiper` | 对 VIIPER 的自定义设备（`ptp`、`radial`），构建时覆盖到固定 commit 的上游源码 |
| `Windows/installer` | Inno Setup 安装包（`Utochpad.iss`、`build-installer.ps1`）与 `build-viiper.ps1` |
| `Android` | Compose 手机应用：配对、指纹解锁、横屏触控板 + Radial、独立设置页（除触控板外均由 Miuix 实现） |
| `brand` | 品牌资源 |

| 组件 | 技术 |
| --- | --- |
| Android 应用 | Kotlin · Jetpack Compose · Miuix · Android Keystore |
| Windows 服务 | C# · .NET 10 · LocalSystem Windows 服务 |
| 凭据提供程序 | COM · Lithnet.CredentialProvider · .NET 10 |
| 控制面板 | C# · WinUI 3 · Windows App SDK |
| 虚拟 USB 设备 | Go · VIIPER · usbip-win2 |

服务以 `LocalSystem` 运行，因此锁屏界面（LogonUI，SYSTEM 会话）也能通过命名管道请求手机验证。控制面板只是普通用户界面，不参与解锁。

### 配对

1. 服务在首次启动时生成自签 TLS 证书（RSA 2048，有效期 10 年），PFX 用 DPAPI（LocalMachine）保护，保存在 `%ProgramData%\Utochpad\config.json`。
2. 打开控制面板的“配对手机”页时，只要尚未配对，服务就会自动生成一次性 token（5 分钟有效）并显示二维码内容；已配对时显示手机卡片，点“重新配对”生成新二维码。未配对状态下二维码过期会自动换新。

   ```json
   {"name":"PC-NAME","host":"192.168.1.10","port":42800,"certSha256":"<证书 SHA-256 base64>","token":"..."}
   ```

   `host` 是唯一的连接地址：面板“设置”里选定的局域网 IP（默认自动选最优网卡）。手机只连接这一个地址，不做多地址候选。

   二维码无法扫描时，也可以复制同一段 JSON 的 base64url 编码手动粘贴。
3. 手机用二维码中的 `certSha256` 固定电脑的 TLS 证书，然后向 `POST https://<host>:<port>/pair` 提交 `token`、`deviceId` 与 `deviceName`。
4. 服务校验 token 后签发 32 字节设备令牌，只返回一次；服务端只保存 `SHA256(deviceToken)`，手机把设备令牌用 Keystore 加密保存。后续会话用该令牌认证。

面板没有“取消配对”或“解除配对”入口：重新配对会覆盖旧记录；手机端的“解除配对”只清空手机本地的配对与密码。

从旧版本升级时，服务会为已有配置补生成 TLS 证书，旧配对记录不再可用；手机需要重新扫描二维码。

### 会话

```
手机 → hello {deviceId, passwordSet}
服务 → ready
```

之后控制消息是 WebSocket 文本帧（JSON），PTP/Radial 是二进制帧：`[类型 1 字节][载荷]`，类型 1 = 32 字节 PTP，2 = 3 字节 Radial。TLS 负责加密、完整性与重放保护；设备就绪由 `startInput` → `inputReady`/`inputError` 表示。

### 解锁

1. 用户在锁屏点击 Utochpad 磁贴 → CP 的 `GetCredentials()` 通过 `utochpad-cp` 管道请求服务。
2. 服务向已连接手机发送 `unlockRequest`。
3. 手机检查自己在前台，然后用 **Android Keystore 指纹密钥**解开保存的密码，发送 `unlockResponse`。
4. 服务通过管道返回密码，CP 用 `SecureString` 构造 `CredentialResponseSecure` 完成登录。

### 控制面板（UI 管道）

面板是服务的本地管理客户端，不包含服务、凭据提供程序或解锁逻辑，通过 `\\.\pipe\utochpad-ui` 通信：

- 使用 StreamJsonRpc 在命名管道上运行 JSON-RPC；接口与 DTO 统一定义在 `Windows/Shared/Utochpad.Contracts/UiContracts.cs`。
- 面板通过 `IUiRpc` 调用状态、配对、密码、VIIPER 维护、地址设置和日志方法，每次操作建立独立连接。

### 触控板 / Radial

手机固定横屏，只有一页：整屏触控板 + 右侧垂直居中的旋钮。连接后手机发送一次 `startInput`。服务在**同一条虚拟 USB 总线**上创建两个设备，并各自保持一条控制流：

- `ptp`：Windows Precision Touchpad，最多 5 个同时触点；
- `radial`：Windows Radial Controller（Surface Dial），按键 + 相对旋转。

两个设备由 VIIPER 自动附加到 usbip-win2，因此手指和旋钮可以同时使用。之后手机直接发送原始设备帧：PTP 触点快照（最多 5 个触点）与 Radial 相对旋转量。

PTP 帧是**完整状态快照**：手机每次采样都发出所有手指的 ID、坐标和 Tip/Confidence，服务不做手势识别也不改写触点。点击、滚动、捏合、三指切换桌面等手势全部由 Windows 从触点流判定。

输入设备与锁屏状态无关：`startInput` 只要求手机已连接，锁屏、登录、切换用户都不会拆除设备；只有手机断线时 `PhoneHub` 才调用 `LeaveAsync`。

界面没有左/右键实体按键，点击由 Windows 从触点流判定。声明的物理表面约为横屏手机的 **6.40 × 3.00 英寸**。设备侧的帧格式与不可随意改动的时序约束见 `Windows/viiper/device/ptp`、`Windows/viiper/device/radial` 的源码注释。

### 端口、文件与日志

| 项目 | 值 |
| --- | --- |
| 手机 WebSocket | `wss://<PC>:42800/ws`（入站 TCP 42800） |
| 手机配对 | `POST https://<PC>:42800/pair` |
| VIIPER API | `127.0.0.1:32420` |
| VIIPER USB/IP | `127.0.0.1:32421` |
| CP 管道 | `\\.\pipe\utochpad-cp`（JSON-RPC / StreamJsonRpc；SYSTEM/Administrators 完全控制，Authenticated Users 读写） |
| UI 管道 | `\\.\pipe\utochpad-ui`（JSON-RPC / StreamJsonRpc；Authenticated Users） |
| 数据目录 | `%ProgramData%\Utochpad` |
| 配置 | `%ProgramData%\Utochpad\config.json` |
| 日志 | `%ProgramData%\Utochpad\logs\service-*.log`、`cp-*.log` |

日志目录默认只允许 SYSTEM 与管理员读取，查看时请用管理员权限的终端：

```powershell
Get-Content "$env:ProgramData\Utochpad\logs\service-*.log" -Tail 80
```

## 安全模型

### 设计原则

- 手机与电脑之间的所有业务数据都经过 TLS 加密（TLS 1.3，旧系统自动降到 TLS 1.2）；服务端使用自签证书，手机在配对时固定证书 SHA-256。
- 二维码中的 token 一次性、5 分钟有效；配对成功后服务端签发设备令牌，服务端只保存其 SHA-256。
- 每一次连接都由 TLS 提供重放保护与密钥更新；设备令牌只通过 TLS 传输。
- Windows 密码**只在手机**保存：密码本身用随机 PDK 加密，PDK 由 Android Keystore 中的指纹密钥包裹；没有指纹无法解出 PDK。
- 电脑端不持久化密码；CP 只在内存中以 `SecureString` 形式交给 Windows。
- `%ProgramData%\Utochpad` 在服务以 SYSTEM 运行时收紧为仅 SYSTEM/Administrators。
- CP 管道允许 Authenticated Users 连接（兼容以交互用户身份加载的凭据提供程序），但服务只接受**活动控制台会话**或 session 0 的客户端；其他已登录用户的会话会被拒绝，无法向手机请求解锁。
- 配对后服务端保存设备令牌哈希；未配对设备无法建立会话。

### 需要注意的边界

- 首次配对依赖二维码这个带外信道；服务端使用自签证书，手机通过二维码中的证书指纹完成固定，不依赖公共 CA。证书轮换（重置身份/重新生成配置）后，手机需要重新配对。
- 与 PIN 不同，凭据提供程序需要的是账户**密码**（本地账户密码或 Microsoft 账户密码）。Windows Hello PIN 不能用于这种方式。
- 只支持当前登录的单个 Windows 账户。
- 手机必须在解锁时保持 App 前台并处于解锁状态。

## 构建

### 环境要求

#### Windows

- Windows 11 x64；安装与卸载需要管理员权限。
- **.NET 10 SDK**（构建）。服务自包含发布；控制面板与凭据提供程序框架依赖发布。目标电脑需自行安装 .NET 10 Runtime、Windows App SDK 2.6.5 Runtime 和 Visual C++ Redistributable；安装器不会检测或安装这些运行时。
- **Go 1.27+**：仅在构建 VIIPER 时需要。
- **Inno Setup（推荐 7）**：仅在构建安装包时需要，需自行安装并把 `iscc` 加入 PATH：`winget install --id JRSoftware.InnoSetup.7 -e`。脚本只调用 PATH 中的 `iscc`（或用 `-Iscc` 指定路径），不搜索安装目录、不校验版本，也不会下载或随仓库提供 Inno Setup。
- **usbip-win2 驱动**：触控板与旋钮的必要条件，需自行安装：<https://github.com/vadimgrn/usbip-win2>。
- **just**（可选）：使用仓库根目录 `justfile` 里的快捷命令时安装：`winget install --id Casey.Just -e`。

#### Android

- Android 8.1（API 27）及以上，已录入指纹，与电脑处于同一局域网且路由器未开启 AP 隔离。

### 版本号

`.env` 保存两项构建版本：

```ini
VERSION=2.3.0
VIIPER_SHA=a02b5cb72065466064982bd63bff539b63515aac
```

`VERSION` 用于 Windows 安装包与 Android APK；`VIIPER_SHA` 是构建 `viiper.exe` 时使用的上游 VIIPER commit。

### 构建与安装（Windows）

#### 安装包（推荐）

在仓库根目录运行：

```powershell
.\Windows\installer\build-installer.ps1
```

输出 `.build\installer\Utochpad-Setup-<version>.exe`。中文向导会写入服务、凭据提供程序、控制面板与 `viiper.exe`，注册服务与 COM 宿主、添加防火墙规则（TCP 42800，专用/域网络），并仅检测 USBip 驱动。构建需要 .NET 10 SDK、Go 1.27+ 与 Inno Setup 7；首次构建会还原 WinUI 依赖并下载 VIIPER 上游源码（commit 由 `.env` 的 `VIIPER_SHA` 固定），之后复用 `.build\` 缓存。

安装器只检测 USBip 驱动；不会检测、下载或安装 .NET、Windows App SDK、Visual C++ 或其他运行时。目标电脑需在安装前自行准备这些运行时。USBip 驱动本身也需用户单独安装。Inno Setup 是构建机上的前置工具，脚本不会替你下载，安装包本身也不包含它。

常用参数：

```powershell
.\Windows\installer\build-installer.ps1 -PanelPublishDir "D:\build\panel"  # 复用已发布的面板目录
.\Windows\installer\build-installer.ps1 -SkipPanel                         # 复用 .build\panel-publish
.\Windows\installer\build-installer.ps1 -SkipViiper                        # 复用 .build\viiper\viiper.exe
.\Windows\installer\build-installer.ps1 -Version 1.1.0
```

安装包由 `Windows/installer/Utochpad.iss` 定义；第三方组件声明与 GPLv3 文本随安装包一起安装。

##### just 快捷命令

安装了 [just](https://github.com/casey/just) 时，仓库根目录的 `justfile` 只保留三个入口：

| 命令 | 作用 |
| --- | --- |
| `just build_windows` | 构建 Windows 安装包，等价于 `build-installer.ps1` |
| `just build_android` | 构建 Android release APK |
| `just clean` | 删除构建产物 |

直接运行 `just` 会列出命令；`build_android` 需要 `JAVA_HOME` 指向 JDK（见下文 Android APK）。额外参数仍可透传，例如复用已有的面板与 VIIPER 产物：

```powershell
just build_windows -SkipPanel -SkipViiper
```

#### 本地安装（开发机）

先构建安装包，再运行它——仓库没有另外的脚本安装途径：

```powershell
.\Windows\installer\build-installer.ps1
.\.build\installer\Utochpad-Setup-<version>.exe                               # 向导安装
.\.build\installer\Utochpad-Setup-<version>.exe /VERYSILENT /SUPPRESSMSGBOXES  # 无人值守
```

- 安装与卸载都走安装包：卸载在“设置 → 应用 → Utochpad”，会询问是否保留配对数据；命令行可用 `"%ProgramFiles%\Utochpad\unins000.exe" /VERYSILENT`。
- 反复构建时用 `-SkipPanel` / `-SkipViiper` 复用已有产物，省掉面板与 VIIPER 的编译。
- `Windows/Service/Lithnet.CredentialProvider` 是 git 子模块，新克隆后若该目录为空，先执行 `git submodule update --init --recursive`。
- 安装或卸载后建议注销/重启一次，让 LogonUI 重新加载凭据提供程序。

### 构建 VIIPER（含 ptp / radial）

仓库只保存覆盖层（`Windows/viiper/`）。上游 commit 由仓库根目录 `.env` 的 `VIIPER_SHA` 固定，脚本下载该 commit 的源码、应用覆盖层后编译：

```powershell
.\Windows\installer\build-viiper.ps1                          # 输出 .build\viiper\viiper.exe
.\Windows\installer\build-viiper.ps1 -Test                    # 同时运行 ptp / radial 设备测试
.\Windows\installer\build-viiper.ps1 -UpstreamSha <完整 SHA>   # 临时改用其他 commit
```

- 该 commit 已有 `.build\` 缓存时直接复用。
- 升级 VIIPER：修改 `.env` 中的 `VIIPER_SHA` 后重新构建；覆盖层是新增文件，不改上游源码。
- 所有构建产物集中在仓库根目录 `.build/`，已忽略，不会进版本库。

### 控制面板（WinUI 3）

开发调试（需要目标机已安装 Windows App SDK 2.6.5 Runtime）：

```powershell
dotnet run --project Windows\panel\Utochpad.Panel.csproj
```

- 面板使用框架依赖发布：只分发应用文件；目标电脑需自行安装 .NET 10 与 Windows App SDK Runtime。
- 安装包构建会生成 `.build\panel-publish\`，并将其中的发布文件安装到 `%ProgramFiles%\Utochpad\Panel`。
- 项目里的 `EnableMsixTooling` 必须保持开启：这是 `dotnet publish` 把 `Utochpad.pri`（内含编译后的 XAML）写进发布目录的前提。缺少它时发布不会报错，但面板启动几秒后会在 `Microsoft.UI.Xaml.dll` 中以 `0xc000027b` 崩溃；构建脚本会检查发布目录是否包含该文件。
- 面板通过 `\\.\pipe\utochpad-ui` 调用 C# 服务，协议见上文的“控制面板（UI 管道）”。
- WinUI 3 提供原生 Fluent 控件与系统主题；二维码使用 QRCoder 在本地生成。

### 仅构建（不安装）

```powershell
dotnet build Windows\Service\Utochpad.slnx -c Release -p:Platform=x64
```

### Android APK

用 Android Studio 打开 `Android/`，或命令行构建发布版：

```powershell
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"   # 按实际安装位置调整
cd Android
.\gradlew.bat :app:assembleRelease
```

输出 `.build\android\app\outputs\apk\release\app-release.apk`，版本号来自仓库根目录的 `.env`。

也可以直接运行 `just build_android`。

没有 `keystore.properties` 时 `assembleRelease` 仍可执行，但产物**未签名**，不能安装或分发；签名配置见下节。

#### 配置发布签名

发布版必须用自己的密钥签名，且该密钥一旦用于上架就不能更换（否则已安装用户无法升级）。仓库**不包含**密钥，第一次发布前在本机生成并妥善离线备份：

```powershell
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
cd Android
& "$env:JAVA_HOME\bin\keytool.exe" -genkeypair -v -keystore utochpad-release.jks `
  -alias utochpad -keyalg RSA -keysize 2048 -validity 10000
```

然后在 `Android/keystore.properties` 写入密钥信息（相对路径以 `Android/` 为基准；该文件与 `*.jks` 已被 `.gitignore` 忽略，**不要提交**）：

```properties
storeFile=utochpad-release.jks
storePassword=<密钥库口令>
keyAlias=utochpad
keyPassword=<密钥口令>
```

构建发布 APK 后输出 `.build\android\app\outputs\apk\release\app-release.apk`，会用上述密钥签名。

密钥与口令丢失后无法再发布同名应用的更新，务必备份 `utochpad-release.jks` 并保管口令。

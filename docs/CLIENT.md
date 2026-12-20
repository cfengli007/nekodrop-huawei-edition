# nekodrop：Windows 客户端与服务设计

## 3.3.0 主线预览版

安装包入口是 `rust/crates/nekodrop-gpui` 生成的 `nekodrop.exe`，通过共享控制器使用 CoreRuntime。GPUI 渲染窗口，`nekodrop-win-shell` 处理原生托盘、快捷键和拖放；独立 Rust 服务管理网卡。统一引擎按协议启动，华为分享与第三方插件宿主独立运行。Tauri / WebView2 属于早期试验分支，不是当前安装依赖。下方旧客户端资料供迁移和回退参考。


### 预览与回退构建

在具备构建依赖的 Windows 主机上运行以下命令之一。两条路径共用服务和协议进程，不共用客户端、插件宿主或暂存目录。

| 用途 | 命令（PowerShell） | 暂存目录 | 产物 |
|---|---|---|---|
| 预览，默认 | `.\scripts\build-installer.ps1 -ClientBackend rust` | `build\stage` | `nekodrop-<version>-setup.exe` |
| 迁移期回退 | `.\scripts\build-installer.ps1 -ClientBackend wpf` | `build\stage-wpf` | `rollback-wpf-<version>-setup.exe` |

回退构建要求 .NET 8 SDK 和原客户端源码，不依赖 WebView2。两套安装器使用同一应用 ID，不能当作并行安装使用。只有 Rust 包参与预览工作流。主线发布工作流构建 GPUI 包。推送分支会执行工作区测试、客户端自测、固定场景截图、传输测试、安装包和示例插件安装/更新/移除检查。构建和截图通过不等于六种协议实机互传通过，不能据此移除旧版源码。

### 旧 WebView2 试验版离线性能测量

在 Release 构建完成后运行 `pwsh -File scripts/measure-desktop.ps1`。该命令用临时配置和四个示例设备启动桌面进程，不启动网卡服务。它对比隐藏初期与回收后的 WebView2 子进程数、工作集和私有提交。空闲回收后会主动请求一次工作集裁剪，不能将该时点的工作集当作长期内存占用。随后依次测量四个原生浮窗从消息入队到离屏呈现调用返回的时间，并检查前台窗口是否改变。测量包含已预绘制的静止帧，不等于首启、活动传输或屏幕实际亮起耗时。

### 从源码运行（Windows）

```powershell
npm --prefix ui ci
npm --prefix ui run build
cargo build --manifest-path rust/Cargo.toml --workspace --bins --locked
.\rust\target\debug\nekodrop.exe --background
```

普通启动打开主窗口，传入文件路径打开待发送列表。`--snapshot DIR --lang zh --light` 走隔离的离线示例，不连接系统服务。界面事件和命令分别见 `ui/src/types/ipc.ts`、`ui/src/lib/tauri.ts`。设置转换、系统操作和协议路由位于 `src/desktop/`。下文涉及旧版 WPF 的部分仅作行为对照。


目标：像 Windows 自带功能一样用 AirDrop。装一次，之后不再弹 UAC；平时 Wi-Fi 照常上网；收文件走系统通知，发文件走资源管理器右键菜单。

## 1. 进程结构

```
┌───────────── 用户会话 ─────────────┐        ┌──────────── 会话 0（SYSTEM）────────────┐
│ nekodrop.exe（Rust 托盘客户端）     │ 管道   │ NekoDropService（Windows 服务）          │
│ · 托盘图标、发送窗口、设置          │◄──────►│ · 网卡归属：Intel 驱动 ⇄ 代理驱动         │
│ · 系统通知（接受/拒绝）             │\\.\pipe│ · 启停 nekodrop-radio / awdld / 引擎     │
│ · 右键“用 nekodrop 发送”入口        │\nekodrop│ · 信道/国家码策略（6 → 44/149）          │
│ · 蓝牙广播监听（按需唤醒）          │        │ · 收发任务、进度、已接收文件              │
└────────────────────────────────────┘        └─────────────────────────────────────────┘
```

- 服务以 LocalSystem 运行：锁页内存（DMA）、切换驱动、创建 Wintun/TAP 适配器、读取 Wi-Fi 配置文件，都不再需要 UAC。
- 客户端不需要管理员权限，开机随用户登录启动（`HKCU\...\Run`），只能连本机管道，管道 ACL 只允许交互用户和 SYSTEM。

## 2. 联网与 AirDrop 的关系（三种模式，设置里可选）

| 模式 | 行为 | 代价 |
|---|---|---|
| **同时**（默认，支持时） | 用户态驱动同时开两个 MAC 上下文：一个 BSS_STA 连你的路由器，一个 LISTENER 做 AWDL，固件分时切换信道（与 ForbiddenItlwm 的 coex 模式相同）。Windows 看到的网络是一个 TAP 以太网适配器，DHCP/ARP 由系统自己完成 | 只支持 WPA2-PSK / 开放网络；WPA3、企业网退回“按需” |
| 按需 | 平时网卡在 Intel 驱动下正常上网；手机打开 AirDrop 时（蓝牙广播）或你点“发送”时，服务接管网卡，传完自动还回 | 传输期间断网几十秒 |
| 关闭 | 已联网的 MT7925 保留 station TAP，只停 awdld。其他情况下将网卡交给 Windows | — |

“同时”模式的连接参数（SSID、BSSID、信道、密码）在接管网卡前，由服务通过 WLAN API 从 Windows 当前连接和配置文件里读出，用户不需要重新输入。

## 3. 界面（遵循 Windows 11 设计规范）

- **托盘图标**：状态用图标变化表示（空闲 / 可被发现 / 传输中）。左键打开发送窗口，右键菜单：
  - 打开 nekodrop
  - 接收：关闭 / 仅限联系人（2.1.0 起，需在 设置 → Apple ID 打开实验开关并有 Apple ID 身份）/ 所有人 10 分钟
  - 设置… / 退出
- **发送窗口**：Mica 背景、系统强调色、跟随浅色/深色主题、圆角。上半部分是附近设备，下半部分是待发送文件（可拖入）。点设备开始发送，进度显示在设备卡片上。
- **接收**：系统通知（Toast），标题“iPhone 想发送 2 张照片”，按钮“接受 / 拒绝”。点按钮用 `nekodrop:` 协议激活客户端（未打包应用的标准做法，不需要 COM 激活器）。完成后再发一条“已保存到 下载\nekodrop”，点击打开文件夹。
- **资源管理器**：
  - 右键菜单“用 nekodrop 发送”：优先通过 MSIX 稀疏包 `nekodrop.shell`（`IExplorerCommand`，支持多选）统一提供 Windows 11 一级菜单与 Windows 10/11 经典菜单入口；仅当稀疏包不可用或注册失败时，才回退写入传统注册表键（`HKCU\Software\Classes\*\shell\nekodrop` 与 `Directory\shell\nekodrop`），避免在经典菜单中重复出现两项。
  - “发送到 → nekodrop”快捷方式，两个入口都打开发送窗口并带上文件。
- **设置**：设备名称、保存位置、联网模式、开机启动、总是接受的设备列表。

## 4. 打包

- `nekodrop-setup.exe`（Inno Setup，按机器安装）：复制文件、签名并安装代理驱动包（不自动接管网卡）、安装并启动服务、添加防火墙规则（仅 `fe80::/64`）、开始菜单快捷方式（带 AUMID，系统通知需要）、注册右键菜单和 `nekodrop:` 协议。
- 卸载反向执行：还原网卡驱动、删除服务、防火墙规则和证书信任。
- AirDrop 协议引擎沿用 winawdl 的 Python 实现，随安装包附带 Python 嵌入式发行版，用户不需要装 Python。

## 5. 管道协议（JSON 行）

客户端 → 服务：`status`、`set_mode`、`discoverable`、`send {files, device}`、`answer {id, accept}`、`wake`。
服务 → 客户端：`state`、`devices`、`request {id, sender, files}`、`progress {id, done, total}`、`finished {id, ok, path}`。

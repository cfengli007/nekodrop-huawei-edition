> **nekodrop-huawei-edition** — 华为分享专版（fork of [zheznanohana/nekodrop](https://github.com/zheznanohana/nekodrop) v3.4.1-era tree）。上游原始 README 见 [UPSTREAM-README.md](UPSTREAM-README.md)。

# 这个 fork 改了什么

基于上游 nekodrop 源码，聚焦**华为分享（Huawei Share / DSoftBus LAN）**的可用性与速度：

## 1. DFile 传输提速（实测 12 MB/s → 60-80 MB/s）

PC 侧 worker `nekodrop-huaweishare` 的纯实现层优化，**线上协议字节零改动**（手机侧无感知）：

- 每条 DFile 会话只建一次 AES-128-GCM cipher（原实现每 1422 字节块重建一次）；
- 加密/组帧/发送全部改用复用缓冲区（原每块 4-5 次堆分配）；
- 接收端 in-place 解密进复用缓冲；
- 进度回调节流到 150ms（原每块一条 JSON 事件 println，1 GiB ≈ 75 万行 stdout）。

源码：`rust/crates/nekodrop-huaweishare/src/{wire.rs,dfile.rs}`（`DFileCipher` / `seal_dfile_with` / `seal_chunk_into` / `open_chunk_with`）。

## 2. 多网卡发现（不再挑网段）

原实现只在选中的一个网段里广播/接受发现。专版：

- 枚举所有 Up 适配器的私网 IPv4（内联 Win32 `GetAdaptersAddresses`，保持 GPL-3.0 依赖洁净）；
- 每网卡独立 UDP socket 广播 5684 发现包；
- 接收/发现校验放宽到“手机在任意一个本机网段”即可。

源码：`rust/crates/nekodrop-huaweishare/src/main.rs`（`all_nets()` / `send_sockets()`）。

## 3. Wi-Fi Direct 探针（`--wfd-probe`）

标准 Win32 WlanAPI 能力探针（零逆向）：列接口、驱动 PHY 能力、扫描所有可见 BSS。**实测结论**：华为手机开“所有人可见”时不广播任何标准 WFD/P2P 信标（发现走 BLE 私有协议），对照组 Windows 笔记本的 `DIRECT-` 广播全部可见——标准 Wi-Fi Direct 建链路线已排除并留档。

## 4. 更新链接指向本 fork

`rust/crates/nekodrop-core/src/updater.rs` 的六个端点常量全部指向本仓库（upstream 为 `zheznanohana/nekodrop`）。

# 构建

```powershell
cd rust
cargo build --release -p nekodrop-huaweishare   # 仅 worker（快速）
cargo test  --release -p nekodrop-huaweishare   # 13 个测试含回环 selftest
cargo build --release                            # 整个客户端（需 VS C++ 工具链）
```

worker 输出：`rust/target/release/nekodrop-huaweishare.exe`。把它放进任一 nekodrop 3.4.x 安装目录（或独立目录全家桶）即可生效。

# 使用（免管理员）

把整套 nekodrop 程序目录复制到任意可写位置（如 `D:\huawei-edition\`），覆盖入本 fork 编译的 `nekodrop-huaweishare.exe`，先退出已装实例（单实例锁 `Local\nekodrop-ui`），再运行目录里的 `nekodrop.exe`。设置/历史共用 `%LOCALAPPDATA%\nekodrop`。

# 已验证

- `cargo test -p nekodrop-huaweishare`：13/13（含 DFile 回环完整收发+校验）；
- `--selftest`：真实 TCP 握手 + 加密 DFile 通道 + 文件一致性；
- 实机：华为手机 ↔ PC，1 GiB 文件 60-80 MB/s（上游 ~12 MB/s）；
- 多网段发现单元用例（`multi_net_phone_on_other_subnet_is_accepted`）。

# 许可证

继承上游：整体 GPL-2.0/3.0 混合；`nekodrop-huaweishare` crate 为 GPL-3.0-only（基于 anDrop 的华为分享实现）。与 Apple、华为等厂商无任何隶属关系；AirDrop、Huawei Share 等名称归各自权利人，此处仅作兼容性说明。

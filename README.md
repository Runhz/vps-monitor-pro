<div align="center">

<img src="Assets/AppLogo.png" width="96" height="96" alt="VPS Monitor Pro Logo" />

# VPS Monitor Pro

**现代化 Claude 风格 Windows 开源多节点 VPS 流量监控、真实配额追踪与运维桌面终端**  
*A modern, zero-dependency .NET 8 WPF desktop dashboard for 3x-ui, Xray-core, and Linux VPS nodes — featuring Claude Day/Night themes and 120fps JellyMotion.*

[![Release](https://img.shields.io/github/v/release/Runhz/vps-monitor-pro?style=for-the-badge&color=D97757&label=Download)](https://github.com/Runhz/vps-monitor-pro/releases/latest)
[![.NET 8 WPF](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4?style=for-the-badge&logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Zero NuGet](https://img.shields.io/badge/Dependencies-Zero%20NuGet-2F7D57?style=for-the-badge)](#build-from-source)
[![License: MIT](https://img.shields.io/badge/License-MIT-C57B1C?style=for-the-badge)](LICENSE)

</div>

---

## 📦 一键下载 · 开箱即用 / One-Click Download

> **👉 前往 [GitHub Releases 最新版本](https://github.com/Runhz/vps-monitor-pro/releases/latest) 下载压缩包：**

| 安装包版本 | 文件名示例 | 适用人群与说明 |
| :--- | :--- | :--- |
| **完整独立版（推荐 · 零依赖）** | `VpsMonitorPro-vX.Y.Z-win-x64-standalone.zip` | **无需预先安装 .NET！** 解压后直接双击 `VpsMonitorPro.exe` 即可运行（内置独立运行时）。 |
| **轻量便携版（约 1 MB）** | `VpsMonitorPro-vX.Y.Z-win-x64-lite.zip` | 适合本机已安装 **.NET 8.0 Desktop Runtime (x64)** 的用户，体积小巧。 |

> 💡 首次启动如尚未配置服务器，软件会自动进入**安全演示体验模式（全脱敏示例数据）**，方便先体验界面与直连雷达；点击顶部引导横幅中的 **「立即连接我的服务器 →」** 即可快速接入你的面板或服务器。

---

## 🖼️ 界面预览 / Gallery

<table>
  <tr>
    <td width="50%">
      <div align="center"><strong>Warm Parchment · 日间羊皮纸总览</strong></div>
      <img src="docs/images/overview-day.png" alt="Overview Day Theme" />
    </td>
    <td width="50%">
      <div align="center"><strong>Warm Charcoal · 夜间暖炭黑总览</strong></div>
      <img src="docs/images/overview-night.png" alt="Overview Night Theme" />
    </td>
  </tr>
  <tr>
    <td width="50%">
      <div align="center"><strong>用户配额管理、预警徽章与协议分流</strong></div>
      <img src="docs/images/users-day.png" alt="User Management" />
    </td>
    <td width="50%">
      <div align="center"><strong>开源后端接入工作室与 DPAPI 配额源</strong></div>
      <img src="docs/images/settings-day.png" alt="Connection Studio & Settings" />
    </td>
  </tr>
</table>

---

## ✨ 核心特性 / Key Features

- **Claude 双色质感主题**：温润羊皮纸（Warm Parchment `#F5F3EE`）日间模式 + 暖炭黑（Warm Charcoal `#181715`）夜间模式，搭配陶土红（`#D97757`）点缀与等宽终端控制台，一键平滑热切换并持久化本地偏好。
- **120fps JellyMotion 弹簧动效**：侧边栏陶土红滑块指示器（`NavActiveIndicator`）、`JellySquishPop` 按压回弹、45ms 卡片错峰弹出（`JellyPageTransition`）、悬浮微抬卡片，以及带 0.1s 实时计时器的顶部活动胶囊与 `PipelineHud` 流水线抽屉。
- **三大开源后端无缝接入**：
  1. **`3x-ui / x-ui` REST API 模式**：直连面板接口获取入站列表、服务器 CPU/内存/磁盘/网速与客户端统计；完整支持**新增用户、修改配额与到期日、停用/恢复、重置流量、删除用户**及订阅生成。
  2. **原生 `Linux OpenSSH + Xray` 模式**：无需在服务器安装任何 Agent 或后台服务！通过 Windows 自带 `ssh.exe` 下发只读采集脚本，实时读取 `/proc/stat`、`/proc/meminfo`、`/proc/net/dev`、systemd 服务状态、TLS 证书剩余天数以及 `xray api statsquery` 用户流量（支持单机与双机协同）。
  3. **自定义脚本桥接（`Custom Bridge`）**：支持 `.ps1` / `.py` / `.cmd` 或任意可执行脚本，通过标准 JSON stdout/stdin 协议对接你自己的运维脚本。
- **独立零代理直连测速雷达**：内置 `DirectSpeedTester`（强制 `UseProxy = false`），彻底脱离本地系统代理/客户端干扰，对已配置的节点 TCP 端口与公共 HTTPS 探针（Cloudflare 204 / Google 204 / GitHub / Anthropic API）执行 4 轮并发采样，统计**中位延迟、抖动（Jitter）与丢包率**。
- **远端节点真实出口测试**：通过 OpenSSH 在节点本机直接发起 HTTPS 请求（Google / Cloudflare / Anthropic API / OpenAI API），真实诊断节点出站连通性与延迟。
- **三级真实配额解析引擎 + DPAPI 本地加密**：
  1. **Tier 1（服务商官方 API）**：支持通用 **SolusVM Client API** 与 **UCloud / SurferCloud OpenAPI**，所有 Key/Hash/PrivateKey 均使用 **Windows DPAPI** 加密保存于本地 `%LOCALAPPDATA%\VpsMonitorProOSS\secrets.dat`。
  2. **Tier 2（网卡增量校准锚点）**：免 API Key 录入已用流量并绑定此刻 Linux 主网卡 RX/TX 计数与开机时长，自动识别服务器重启/计数器重置并精确推算剩余流量。
  3. **Tier 3（代理/入站统计兜底）**：自动回退至 Xray 或面板统计流量。
- **零外部依赖离线二维码与多链接订阅分享**：纯 C# 实现 ISO/IEC 18004 QR Code 编码器，点击任意用户即可即时预览并扫码导入，支持自定义合并模板（`{host}` / `{token}` / `{subId}`）、备用恢复域名（`RecoveryHost`）及一键实时可用性检测。
- **月度对比与平滑走势图**：支持「仅看本月」与「跨月全览（自动识别跨月归零点并绘制分段隔断线）」，清晰对比「本月 vs 上月」双节点峰值流量与系统审计事件。
- **隐私脱敏诊断导出**：内置纯 C# 一键导出脱敏 JSON 诊断报告，自动剥离所有密码、私钥、API 凭据与订阅令牌。

---

## 🚀 快速接入指南 / Quick Start

### 方式一：接入 `3x-ui / x-ui` 面板（1 分钟上手）

1. 打开软件，点击左侧导航 **「开源接入与系统设置」**（或在演示横幅点击 **「立即连接我的服务器 →」**）。
2. 在 **「开源后端接入配置」** 中选中 **`3x-ui / x-ui 面板 API`**。
3. 填写面板参数：
   - **面板 Base URL**：例如 `https://panel.example.com:2053/panel`（包含你的 WebBasePath 前缀）
   - **用户名 / 密码**：面板登录账号（密码通过 Windows DPAPI 本地加密，绝不以明文存储）
   - **Sub Base URL（选填）**：例如 `https://sub.example.com:2096/sub/{subId}`
   - **直连测速 Host（选填）**：填写服务器域名或 IP（如 `node-a.example.com` 或 `203.0.113.10`），用于本机直连 TCP 雷达测速
   - 如使用自签名 HTTPS 证书，可勾选 **`IgnoreTlsErrors`**
4. 点击 **「保存并测试 3x-ui 连接」**，验证通过后将自动拉取全量入站与账号数据。

### 方式二：接入原生 `Linux OpenSSH + Xray`（单机或双机）

1. 确保本地 Windows 已启用 OpenSSH 客户端（Windows 10/11 默认自带 `ssh.exe`），且已配置公钥免密登录（支持 `~/.ssh/config` 主机别名或自定义 `-i` 私钥与 `ProxyJump`）。
2. 在 **「开源接入与系统设置」** 选中 **`Linux OpenSSH + Xray 原生`**。
3. 填写主节点（Primary Node）信息：
   - **节点名称 / 地区标签**：如 `US-West · 主节点` / `US-LAX`
   - **公网 Host / IP**：如 `203.0.113.10`（用于直连端口探测）与探测端口 `443,8443`
   - **SSH Target**：如 `root@203.0.113.10` 或 `~/.ssh/config` 别名
   - **监测服务 / Xray API**：默认 `xray, caddy` 与 `127.0.0.1:10085`
4. 如只需单节点，取消勾选备用节点的 **「启用双机」**；如需双机协同监控，填写备用节点（如 `198.51.100.20`）后点击 **「保存全部节点配置并立即同步」**。

> 📄 也可参考仓库内的配置示例模板 [`templates/config.example.json`](templates/config.example.json) 与自定义桥接数据契约。

---

## 🛠️ 从源码构建 / Build from Source

项目基于 **.NET 8.0 Windows WPF**，**零任何第三方 NuGet 包依赖**，可在 Windows 10/11 环境直接编译打包。

### 环境要求
- Windows 10 / 11 (x64)
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### 命令行编译

```powershell
# 克隆仓库
git clone https://github.com/Runhz/vps-monitor-pro.git
cd vps-monitor-pro

# 还原并编译 Release 版本
dotnet build VpsMonitorPro.csproj -c Release
```

### 一键发布独立单文件 / 轻量便携压缩包

仓库内置 [`Build-Release.ps1`](Build-Release.ps1)，可自动检测 .NET 8+ SDK 并生成发布产物：

```powershell
# 同时发布框架依赖版 (publish\) 与独立单文件版 (release-dist\standalone\)
.\Build-Release.ps1

# 仅构建独立单文件版并自动压缩为 ZIP
.\Build-Release.ps1 -SelfContained -PackageZip
```

---

## 📁 本地数据与隐私安全 / Data & Security

- 配置文件与历史采样均存储于当前用户的本地应用目录：`%LOCALAPPDATA%\VpsMonitorProOSS\`
  - `app-profile.json`：非敏感节点与面板连接配置
  - `secrets.dat`：面板密码与服务商 API Key/Hash/PrivateKey（使用 **Windows DPAPI** `CryptProtectData` 绑定当前用户加密）
  - `quota-anchors.json`：网卡增量校准锚点
  - `history.jsonl` / `events.jsonl`：本地流量历史曲线与运维审计日志
  - `ui-prefs.json`：Claude 日间/夜间主题偏好
- **绝不上传任何凭据或节点数据至第三方服务器**；所有直连测速与出口探测均为纯只读操作。

---

## 📄 开源协议 / License

本项目采用 [MIT License](LICENSE) 开源协议，欢迎 Star、Fork 与提交 Pull Request！

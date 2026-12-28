# 华为音乐 WPF 桌面客户端

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?logo=windows)](https://www.microsoft.com/windows)
[![License](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/Vincent-zhai-github/huawei-music-wpf)](https://github.com/Vincent-zhai-github/huawei-music-wpf/releases)

基于 **.NET 8** 与 **WPF** 开发的 Windows 第三方华为音乐桌面客户端，提供原生桌面播放体验、任务栏迷你控制条、桌面歌词、本地下载以及自动增量更新。

---

## 功能特性

- **官方扫码登录与安全存储**
  - 通过 WebView2 打开华为官方登录页完成扫码授权，登录后在侧边栏展示账号头像与昵称。
  - 会话令牌使用 Windows DPAPI（`CurrentUser`）本地加密持久化，支持会话自动刷新与安全退出。
- **音乐发现与曲库管理**
  - **音乐厅**：浏览推荐内容与排行榜歌单。
  - **现在就听（私人漫游）**：个性化 FM 漫游，支持「不喜欢」反馈优化推荐、切歌、收藏，以及右侧同步歌词（支持左对齐 / 居中切换）。
  - **每日推荐（每日 30 首）**：每日更新的个性化好歌精选，支持一键播放全部与刷新。
  - **我的收藏 / 我的歌单**：分页浏览收藏曲目、管理自建歌单（新建、删除等）与查看歌单详情。
  - **搜索与详情**：支持歌曲搜索，查看歌手页与专辑页。
  - **播放历史**：支持本机播放历史与华为云端历史双视图切换。
- **音频播放与队列控制**
  - 基于 WinRT `MediaPlayer` 引擎，支持 **标准 / HQ / 无损** 音质选择与无可用档位时自动回退。
  - 支持顺序播放、列表循环、单曲循环、随机播放，支持断点续播与播放失败自动跳曲。
  - 支持选择指定音频输出设备；应用内音量与 Windows 系统音量合成器独立分层记忆。
- **歌词与沉浸播放**
  - 支持沉浸式播放页（Stage）与同步歌词滚动，解析逐字 **KRC** 与标准 **LRC** 歌词，可选第三方歌词兜底。
  - 支持**桌面悬浮歌词**，可拖动位置、一键锁定，并自定义字体颜色与背景不透明度。
- **Windows 深度集成**
  - **任务栏播放控制条**：贴靠主屏任务栏显示封面、歌名、歌词与切歌按钮，支持直接拖拽边缘调整宽度及自定义配色。
  - **系统媒体控制（SMTC）**：在 Windows 媒体浮层展示封面与曲目信息，支持键盘/耳机媒体键控制。
  - **系统托盘与单实例**：支持关闭时最小化到托盘、托盘快捷菜单、开机自启与单实例窗口唤起。
  - **全局快捷键**：所有播放与收藏快捷键均可在设置页自定义。
- **本地下载**
  - 支持按自定义目录与音质下载歌曲，并在下载页统一查看和管理任务。
- **个性化外观**
  - 支持浅色 / 深色 / 跟随系统主题，支持预设与自定义强调色、面板透明度、窗口圆角、字体及字号缩放。
- **自动增量更新**
  - 集成 [Velopack](https://velopack.io/)，通过 GitHub Releases 自动检查并下载增量更新。

---

## 运行环境

- **操作系统**：Windows 10 1809（Build 17763）及以上（64 位）
- **运行依赖**：[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)（Windows 11 及大多数 Windows 10 已预装）
- Release 安装包为自包含（Self-Contained）构建，**无需额外安装 .NET Runtime**。

---

## 安装与使用

### 下载安装

前往 [Releases 页面](https://github.com/Vincent-zhai-github/huawei-music-wpf/releases) 下载最新版本的安装程序：

```text
HuaweiMusic-win-Setup-<版本号>.exe
```

安装包支持自定义安装目录，安装完成后即可在设置页或启动时自动接收后续增量更新。

### 默认全局快捷键

可在应用内 **设置 → 快捷键** 中修改或清空：

| 功能 | 默认快捷键 |
| --- | --- |
| 播放 / 暂停 | `Ctrl + Alt + P` |
| 下一首 | `Ctrl + Alt + →` |
| 上一首 | `Ctrl + Alt + ←` |
| 增大音量 | `Ctrl + Alt + ↑` |
| 减小音量 | `Ctrl + Alt + ↓` |
| 静音 / 取消静音 | `Ctrl + Alt + M` |
| 收藏当前歌曲 | `Ctrl + Alt + L` |

---

## 从源码构建

### 开发环境要求

- Windows 10 / 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（或兼容的更高版本 .NET SDK）
- （可选，仅构建自定义目录安装包需要）[Inno Setup 6](https://jrsoftware.org/isinfo.php)

### 构建与运行

```powershell
# 还原并构建整个解决方案
dotnet build HuaweiMusic.sln

# 启动 WPF 客户端
dotnet run --project src/HuaweiMusic.Wpf/HuaweiMusic.Wpf.csproj
```

### 运行单元测试

```powershell
dotnet test tests/HuaweiMusic.Core.Tests/HuaweiMusic.Core.Tests.csproj
```

### 打包发布

项目使用 Velopack 打包，并可选通过 Inno Setup 生成支持自定义安装目录的安装程序：

```powershell
# 生成 Velopack 发布包（输出至 dist\velopack）
.\build\pack-velopack.ps1

# 同时生成自定义目录安装包（需要本机安装 Inno Setup 6）
.\build\pack-velopack.ps1 -BuildCustomDirInstaller
```

推送 `v*` 格式标签（例如 `v0.1.15`）后，[`.github/workflows/release.yml`](.github/workflows/release.yml) 会自动运行单元测试、构建增量包与安装包并发布到 GitHub Releases。

---

## 项目结构

```text
huawei-music-wpf/
├── HuaweiMusic.sln                # 解决方案文件
├── Directory.Build.props          # 全局版本号与编译属性
├── src/
│   ├── HuaweiMusic.Core/          # 核心业务逻辑、协议封装、歌词解析、下载/队列/设置存储（无 UI 依赖）
│   └── HuaweiMusic.Wpf/           # WPF 桌面端界面、播放服务、SMTC、任务栏控制条、桌面歌词与自动更新
├── tests/
│   └── HuaweiMusic.Core.Tests/    # Core 层 xUnit 单元测试
├── build/                         # Velopack / Inno Setup / WiX 打包脚本与安装资源
├── docs/                          # 设计文档、协议说明与实施状态记录
├── tools/                         # 调试与网络/播放诊断工具脚本
└── .github/workflows/             # GitHub Actions 自动发布流水线
```

---

## 本地数据与日志路径

| 内容 | 默认路径 |
| --- | --- |
| 应用配置、加密会话、播放队列与封面缓存 | `%APPDATA%\HuaweiMusic\` |
| 播放诊断日志 | `%APPDATA%\HuaweiMusic\logs\playback.log` |
| 默认音乐下载目录 | `%USERPROFILE%\Music\华为音乐` |

---

## 免责声明

本项目为非官方的第三方桌面客户端，仅供个人学习与技术交流使用，与华为技术有限公司（Huawei）无任何隶属或合作关系。所有音乐内容、歌词及元数据版权均归原版权方所有。

---

## 开源协议

本项目基于 [Apache License 2.0](LICENSE) 开源。

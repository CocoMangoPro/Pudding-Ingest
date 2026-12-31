# Pudding Ingest

> **Put it in, keep it safe.**
>
> 面向摄影师与影像 DIT 工作流的 Windows 高速安全导卡、智能分拣与归档自检工具。

![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20x64-0078D4)
![Runtime](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4)
![Dependencies](https://img.shields.io/badge/Dependencies-Zero%20NuGet%20%7C%20Single%20EXE-2EA043)
![License](https://img.shields.io/badge/License-MIT-F59E0B)

**Pudding Ingest** 是一款纯 C# / WPF 开发的开源绿色单文件桌面工具，专为 Nikon 相机（NEF / HIF / JPG / N-RAW `.NEV` / 像素变化 / 对焦包围 / 机内代理 / 语音备忘录）以及常见视频与照片素材打造，提供从「**插卡预审 → 双盘镜像校验归档 → 清单留痕 → 事后冷备硬盘 SHA-256 体检**」的完整数据安全闭环。

<p align="center">
  <img src="docs/screenshots/01-hero.webp" alt="Pudding Ingest 主界面" width="100%"/>
</p>

---

## 目录

- [界面预览](#界面预览)
- [核心特性](#核心特性)
- [下载与快速开始](#下载与快速开始)
- [Windows SmartScreen 安全提示说明](#windows-smartscreen-安全提示说明)
- [写入模式、安全剪切与数据安全说明](#写入模式安全剪切与数据安全说明)
- [项目结构](#项目结构)
- [从源码构建与运行测试](#从源码构建与运行测试)
- [开源协议与免责声明](#开源协议与免责声明)

---

## 界面预览

| RAW 极速看图验焦与直方图 | 机内代理播放与 3D LUT 色彩还原 |
| :---: | :---: |
| ![RAW 极速看图验焦](docs/screenshots/02-raw-preview.webp) | ![机内代理与 3D LUT 还原](docs/screenshots/03-proxy-lut.webp) |

| 多卡双模式归档与校验闭环 | 原生材质与多套个性主题 |
| :---: | :---: |
| ![双模式归档与校验](docs/screenshots/04-archive-engine.webp) | ![原生材质与奶油布丁主题](docs/screenshots/05-theme-pudding.webp) |

---

## 核心特性

### 1. 数据安全与高速校验拷贝
- **原子落盘机制**：所有文件先写入 `.puddingpart` 临时文件，校验通过后再原子提交为正式文件名；中断残留的临时文件与 `.puddingbak` 备份会在下次归档或核验前自动恢复/清理。
- **零拷贝直读 SHA-256 校验**：安全模式下基于 Windows CNG（`bcrypt.dll`，支持 CPU 硬件加速）与 `FILE_FLAG_NO_BUFFERING` 绕过系统页缓存直接回读目标盘真实落盘数据，防止缓存假象与静默位翻转。
- **双盘镜像与标准清单**：支持一次读取同时写入主盘 + 副盘；默认生成 **TXT** 校验清单，在设置中开启「同时导出 ASC MHL 与 CSV 清单」后，可在安全模式下同步导出 **TXT / CSV / ASC MHL (`.mhl`)** 三格式清单。
- **USB 读卡器与 NAS 介质自适应保护**：自动识别本地 SSD / 机械硬盘 / USB 读卡器 / 网络共享（NAS），智能调节读块大小、并发策略与刷盘方式；支持最多 3 张物理存储卡并发导卡，源卡硬件异常时按卡隔离熔断。
- **防重复归档与目标目录比对**：维护历史卡片指纹，自动识别重复导卡或新增素材；内置目标目录快速（64 KB 头尾指纹）与深度（完整 SHA-256）核对。

### 2. 智能媒体识别与自动分拣
- **全格式元数据解析**：手写 EXIF / Nikon MakerNote / NCTG / QuickTime / RED 头解析器（零 ffmpeg 依赖），精准提取机型、镜头、焦距、曝光、星标、机内加锁、成像区域（FX/DX）、分辨率、帧率与编码信息。
- **专项拍摄序列自动识别**：
  - 自动聚合 **NEF 像素变化拍摄（Pixel Shift）** 与 **对焦包围拍摄（Focus Shift）** 独立序列文件夹，并支持像素变化素材一键交接至 Nikon NX Studio；
  - 自动关联 **RAW + JPG/HIF**、**NEV/R3D 正片 + 机内代理 MP4**（含跨目录配对）、**配对语音 `.WAV`**，支持联动勾选；
  - 支持按日期风格（多维分隔符/补零/显隐年份）、直入指定目录、按拍摄日期拆子目录与多卡分流策略。

### 3. 流畅看片、预览与事后自检
- **自研池化虚拟化面板**：支持大图、小图、纯图网格与 9 列详情列表瞬时切换，海量素材无卡顿。
- **内置高清检视器与视频播放**：支持照片 1:1 对焦缩放、RGB 实时直方图、HDR NEF / HIF 色调映射还原，以及常规视频内置播放与 **33³ GPU 3D LUT**（内置 N-Log / Log3G10 / HLG 等曲线及自定义 `.cube` 加载、左右分屏对比）。
- **事后清单体检（SHA-256 审计）**：在历史记录中可随时对旧归档项目或冷备硬盘发起 `.mhl` / `.txt` / `.csv` 事后复核，支持暂停/继续与体检报告导出。
- **实用工具箱**：内置安全弹卡菜单、年度导入热力图、NEV ⇄ R3D 批量扩展名转换与安全撤销、以及只清理白名单缓存与配置目录的「卸载小助手」。

### 4. 现代 Windows 视觉与个性化体验
- 支持跟随系统 / 深色 / 浅色模式、7 套背景材质（含 Win11 **Mica** 与 **Mica Alt** 液态玻璃 / 焦糖布丁 / 奶油布丁）与 7 套强调色（含自定义取色与 WCAG AA 对比度保障），支持 `Ctrl +/-` 界面字号缩放与多屏混合 DPI 自适应。

---

## 下载与快速开始

### 系统要求
- **操作系统**：Windows 10 / Windows 11（64 位 x64）
- **运行环境**：.NET Framework 4.8（Windows 10 1903 及以上与 Windows 11 均已系统内置，无需额外安装）

### 获取方式
1. 前往本仓库右侧的 **[Releases](../../releases)** 页面，下载最新版 `Pudding.exe`（或压缩包）。
2. **绿色单文件免安装**：将 `Pudding.exe` 放置在任意本地文件夹，双击即可直接运行。
3. 配置与历史记录保存在 `%AppData%\Pudding`，缩略图缓存保存在 `%LocalAppData%\Pudding\ThumbCache`；如需彻底移除本软件留下的配置与缓存，可直接使用工具箱内置的「卸载小助手」。

---

## Windows SmartScreen 安全提示说明

由于本项目为个人免费开源软件，**未购买商业 EV 代码签名证书**，首次运行从 GitHub 下载的 `Pudding.exe` 时，Windows Defender SmartScreen 可能会弹出蓝色提示窗「**Windows 已保护你的电脑**」。

- **放行方法**：点击弹窗中的 **「更多信息」** → **「仍要运行」** 即可正常启动。
- **安全核验建议**：
  1. 请务必仅从本仓库官方 **[Releases](../../releases)** 下载，并与发布说明中提供的 **SHA-256 校验值**核对一致；
  2. 本仓库完全开源且零第三方 NuGet 依赖，你也可以随时按下方步骤直接从源码自行编译验证。

---

## 写入模式、安全剪切与数据安全说明

为了避免界面堆砌过多红色警示弹窗影响正常操作，软件内保持简洁提示，将关键数据安全边界集中说明如下，**请在投入正式拍摄工作流前仔细阅读**：

### 1. 安全模式 vs 高速模式
| 模式 | 工作机制 | 清单产物 | 适用场景 |
|---|---|---|---|
| **安全模式（默认推荐）** | 边读源算 SHA-256 → 写入目标 → **绕过系统缓存直读回读目标文件再次计算 SHA-256**，逐位一致才提交 | 默认 `.txt`（在设置中开启「同时导出 ASC MHL 与 CSV 清单」后追加 `.csv` + `.mhl`） | **所有重要商拍、单卡素材、冷备归档、NAS / 移动硬盘写入** |
| **高速模式** | 写入后执行强制刷盘（Flush），**跳过写后回读 SHA-256 校验** | 默认 `.txt`（标注 `NO_READBACK`；开启上述开关后追加 `.csv`，不生成 `.mhl`） | 仅用于临时草稿素材、二次拷贝或对时间极度敏感且源卡会长期保留的场景 |

### 2. 安全剪切（Safe Cut）注意事项
- 剪切模式会**逐项**确认主盘（以及已开启时的副盘）和配对语音 `.WAV` 全部成功落盘后，再移除源卡上的对应文件；任何写入或校验失败、用户中止或源卡熔断都不会删除未确认成功的源文件。
- 默认开启 **「剪切时保留机内加锁原件」**（`KeepProtectedOnCut = true`）；若在设置中主动关闭该开关，机内加锁/只读文件也会在校验后被移除。
- **最佳实践建议**：
  - 重要商业项目请优先使用 **「复制模式 + 安全模式 + 双盘镜像」**；
  - 即使使用安全剪切，也建议在确认归档目录可正常打开、清单体检通过后，再在相机机内执行格式化。

### 3. 免责声明（AS IS）
本软件按 MIT 协议以**「按现状（AS IS）」**免费提供，作者已尽最大努力通过原子写入、直读校验与上百项自动化回归测试保障数据安全，但无法对因硬件故障、读卡器掉电、坏块、误操作或第三方环境异常导致的任何数据损失承担法律或经济赔偿责任。**请始终遵循 3-2-1 备份原则妥善保管您的珍贵影像资料。**

---

## 项目结构

| 路径 | 说明 |
|---|---|
| [`ingest/`](ingest/) | **Pudding Ingest** 独立 WPF 主程序源码（`ingest/PuddingIngest.csproj`，命名空间 `PuddingIngest`，零 NuGet 依赖） |
| [`ingest/Core/`](ingest/Core/) | 扫描、元数据解析、预检、安全拷贝、SHA-256 直读引擎、清单体检、历史库、缩略图管线、GPU 3D LUT 与池化虚拟化面板 |
| [`ingest/Tests/`](ingest/Tests/) | 126 组独立回归测试（`PuddingRegressionTests.cs`，编号至 `[128]`） |
| [`scripts/Run-RegressionTests.ps1`](scripts/Run-RegressionTests.ps1) | 一键编译并运行回归测试的 PowerShell 脚本（自动通过 `vswhere` 定位 Roslyn `csc.exe`，`/langversion:7.3`） |

> **说明**：工具箱中的「转码联动」功能目前处于预研与收口阶段（界面暂标为“即将上线”），本公开仓库当前聚焦 **Pudding Ingest** 导卡与归档自检核心代码。

---

## 从源码构建与运行测试

### 构建前置要求
- Windows 10 / 11 x64
- **.NET Framework 4.8 Targeting Pack（Developer Pack）**
- **Visual Studio 2019 / 2022 / 2026**（含 `.NET 桌面开发` 工作负载、MSBuild 与 Roslyn C# 编译器）或 **.NET SDK**（Windows 上构建 `net48` WPF）
- 请勿使用 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe` 或同目录旧版 `csc.exe`（最高仅支持 C# 5）

### 编译主程序（单文件绿色输出）

工程采用现代 SDK 风格 `.csproj`（`net48`、`LangVersion=7.3`、`x64`、零 NuGet）。产物输出到 `ingest/bin/<Release|Debug>/Pudding.exe`。

```powershell
# 方式 A：dotnet CLI
dotnet build .\ingest\PuddingIngest.csproj -c Release

# 方式 B：Visual Studio MSBuild（自动通过 vswhere 定位安装路径）
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsRoot = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
$msb = Join-Path $vsRoot 'MSBuild\Current\Bin\amd64\MSBuild.exe'
& $msb .\ingest\PuddingIngest.csproj /t:Rebuild /p:Configuration=Release /p:Platform=x64 /v:minimal /nologo
```

### 运行回归测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Run-RegressionTests.ps1
```

- 测试产物编译在 `%TEMP%` 独立目录中并在运行后自动清理，通过环境变量隔离配置，结束后自动清除测试新增的缩略图缓存，不污染本机环境。

---

## 开源协议与免责声明

- **开源协议**：本项目基于 **[MIT License](LICENSE)** 开源。
- **独立项目与商标声明**：Pudding Ingest 为个人独立发起的开源工具项目，与 **Nikon Corporation**、**RED Digital Cinema**、**Apple Inc.** 及 **Microsoft Corporation** 均无任何官方关联、背书或授权关系。文中与软件界面提及的 `Nikon`、`NEF`、`N-RAW`、`NX Studio`、`RED`、`R3D`、`Apple ProRes`、`Windows` 等名称及商标均归其各自权利人所有，仅用于说明文件格式与工作流兼容性。

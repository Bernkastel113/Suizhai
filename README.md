# 随摘（Suizhai）

> 纯本地运行的 Windows 桌面摘录、双语对照与素材整理工具。无需账号、默认零联网、复制 `data` 文件夹即可完整迁移。  
> *A local-first Windows desktop excerpting, bilingual reading, and knowledge-clipping workspace built with WPF and .NET 10.*

[![License: MIT](https://img.shields.io/badge/License-MIT-2F6F5E.svg)](LICENSE)
[![Platform: Windows 10/11](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-blue.svg)](#安装与使用)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](#从源码构建)

---

## 界面一览

![双栏对照阅读工作区](docs/screenshots/library-bilingual.png)

| 工作台概览（浅色） | 工作台概览（夜读深色） |
|---|---|
| ![工作台概览浅色](docs/screenshots/overview-light.png) | ![工作台概览深色](docs/screenshots/overview-dark.png) |

| 素材清单拖拽编排 | 快速保存与连续收集 |
|---|---|
| ![素材清单](docs/screenshots/material-lists.png) | ![快速保存](docs/screenshots/quick-capture.png) |

---

## 核心特性

- **无打扰跨软件摘录**：在浏览器、PDF、文档或编辑器中选中文字，按 `Ctrl+Alt+S` 或点击悬浮划词工具条即可保存，自动捕获窗口来源与网页链接；支持 `Ctrl+Alt+O` Windows 离线截图识字（OCR），支持拖拽图片自动保留原图。
- **所见即所得 + 轻 Markdown 存储**：直接排版编辑标题、加粗、斜体、删除线、划重点、行内代码、多行围栏代码块（`` ``` ``）、引用、列表、外链与 `[[#编号]]` 摘录双向引用；底层仍存为纯文本 Markdown 子集，打开再保存不破坏未改动的段落。
- **双语对照与可选翻译**：默认完全关闭联网；手动在「设置 → 翻译」配置 OpenAI 兼容接口（支持本地 Ollama / LM Studio，API Key 通过 Windows DPAPI 加密绑定接口地址）后，支持划词翻译、设置页「测试连接」、摘录库内一键补译/直接编辑译文，宽屏下自动开启原文/译文左右齐平双栏对照。
- **极速检索与知识回顾**：基于 SQLite FTS5 Trigram 全文索引，支持 `Ctrl+Alt+F` 全局快速搜索（带星标/双语筛选、译文预览、`Ctrl+T` 复制译文、选中部分粘贴回原窗口）；内置 `tag:`、`in:`、`from:`、`color:`、`is:bilingual`、`after:` 等组合语法，以及 `1 → 3 → 7 → 15 → 30 → 60` 天间隔回顾模式。
- **素材清单与全量带走**：支持多选加入多份素材清单、快速保存「连续收集锁定清单」、拖拽重排与一键复制 Markdown；支持实时单向同步到 Obsidian 等笔记文件夹（保留用户手工修改，自动生成块引用），支持 Markdown / HTML 读书笔记 / CSV / Anki / 全量 JSON 导出，以及 Kindle、微信读书、CSV、Markdown 与跨库合并导入。
- **可靠的数据安全与内置更新**：单目录便携架构（所有数据保存在程序旁边的 `data/` 目录），自动每日增量备份与第二备份位置（U 盘 / 网盘同步目录）镜像备份；「设置 → 关于」支持手动检查更新、SHA-256 校验与一键原地安全升级（自动备份并保留全部数据）。

---

## 安装与使用

### 方式一：下载便携版（推荐）
1. 前往 [GitHub Releases](https://github.com/Bernkastel113/Suizhai/releases) 下载最新的 `Suizhai-v*-win-x64.zip` 与 `SHA256SUMS.txt`。
2. 校验文件哈希（PowerShell）：
   ```powershell
   Get-FileHash .\Suizhai-v2.3.0-win-x64.zip -Algorithm SHA256
   ```
3. 将压缩包解压到**普通可写目录**（例如 `D:\Tools\随摘`，避免放在 `C:\Program Files` 或网盘同步目录），双击 `Suizhai.exe` 即可运行，无需预先安装 .NET 运行时。

> **关于 Windows SmartScreen 提示**：开源便携版未购买商业代码签名证书，首次启动时 Windows Defender SmartScreen 可能会弹出「Windows 已保护你的电脑」。如已通过 Releases 的 `SHA256SUMS.txt` 核验或由本仓库 GitHub Actions 自动构建产物获取，点击「更多信息 → 仍要运行」即可，也可按下方步骤自行从源码编译。

详细功能说明与快捷键列表请参阅 [使用说明.md](使用说明.md)。

---

## 从源码构建

### 环境要求
- Windows 10 (1809+) 或 Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（`10.0.100` 及以上）

### 构建与测试
```powershell
git clone https://github.com/Bernkastel113/Suizhai.git
cd Suizhai

# 运行全部单元测试（Core + WPF，496 项）
dotnet test .\Suizhai.sln

# 可选：运行真实 WPF 桌面窗口交互冒烟测试
$env:SUIZHAI_UI_TESTS = '1'
dotnet test .\tests\Suizhai.Tests\Suizhai.Tests.csproj --filter FullyQualifiedName~NarrowReadingAndAddingToMaterialsPreserveSearchAndSelection

# 调试运行（--preview 使用独立样例目录，不干扰日常实例与全局热键）
dotnet run --project .\src\Suizhai -- --preview
```

### 打包自包含便携版与分发 ZIP
```powershell
# 生成便携版到 dist\随摘\（不会改动已有的 data\ 目录）
powershell -ExecutionPolicy Bypass -File .\tools\publish.ps1

# 同时生成 artifacts\release\Suizhai-v<版本>-win-x64.zip 与 SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File .\tools\publish.ps1 -PackZip
```

---

## 项目结构

```text
├── src/
│   ├── Suizhai.Core/        # 跨界面纯核心库：SQLite 存储、FTS5 搜索、Markdown 解析/写回、导入导出、备份、笔记同步
│   └── Suizhai/             # Windows WPF 桌面端：MVVM 视图模型、富文本编辑器、UIA 独立进程抓取、离线 OCR、划词工具条、双主题控件
├── tests/
│   ├── Suizhai.Core.Tests/  # Core 层单元测试与回归测试（291 项）
│   └── Suizhai.Tests/       # WPF 编辑器、主题 WCAG AA 对比度、翻译、更新、ViewModel 与交互窗口冒烟测试（205 项）
├── tools/
│   ├── publish.ps1          # 测试门禁 + Release ReadyToRun 打包 + ZIP / SHA-256 生成脚本
│   └── perf.ps1             # 万级数据与长文编辑性能回归脚本
├── DESIGN.md                # 界面与交互规范
├── SECURITY.md              # 安全与隐私架构审计说明
├── THIRD-PARTY-NOTICES.md   # 第三方开源组件与许可证声明
└── 使用说明.md              # 随程序一同分发的用户手册
```

---

## 隐私与安全承诺

- **默认不联网**：不设账号、不遥测、不静默检查更新；仅当用户主动开启并点击翻译，或在「设置 → 关于」手动点击「检查更新」时才会发起按需 HTTPS 请求。
- **不记录正文日志**：诊断日志只记录时间戳、事件名、程序名、异常类型与耗时，绝不记录摘录正文、网址、剪贴板内容或 API Key。
- **透明的钩子与权限边界**：详见 [SECURITY.md](SECURITY.md)。

---

## 贡献与开源协议

欢迎通过 Issue 或 Pull Request 参与改进，贡献规范请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。  
本项目基于 [MIT License](LICENSE) 开源；随分发包一并包含的第三方开源组件声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

# PriceMemoDesktop

**Windows native C# + WebView2 real-time AI, Cloud, GPU & SaaS price comparison and FinOps TCO workbench**

[![Build & Verify](https://github.com/dinhanhc42866-droid/PriceMemoDesktop/actions/workflows/build.yml/badge.svg)](https://github.com/dinhanhc42866-droid/PriceMemoDesktop/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/dinhanhc42866-droid/PriceMemoDesktop)](https://github.com/dinhanhc42866-droid/PriceMemoDesktop/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64%20(.NET%20Framework%204.x)-0078D4.svg)](#quick-start)
[![Engines](https://img.shields.io/badge/Live%20Engines-57-0f766e.svg)](#feature-overview)

PriceMemoDesktop 是一款面向开发者与技术团队的 Windows 原生桌面比价与云成本（FinOps）测算工作台。基于 **.NET Framework 4.x WinForms + Microsoft Edge WebView2** 构建，单机本地运行、无需外部后端或 Docker，使用 Windows 自带 `csc.exe` 即可一键零 SDK 编译。

---

## 界面预览

| 推理引擎吞吐与自建 Token 单价 (`V23.5`) | AI 客服·CRM·席位税平替 (`V24.5`) |
| --- | --- |
| ![LLM Serving Engines](assets/screenshots/llm-serving-engines.png) | ![AI Helpdesk & CRM](assets/screenshots/ai-helpdesk-crm.png) |

| 今日省钱早报与跨页对比篮 (`V9.0`) | 全栈遥测与缓存健康审计 (`V15.0`) |
| --- | --- |
| ![Daily Digest & Pinboard](assets/screenshots/daily-digest-pinboard.png) | ![System Telemetry Console](assets/screenshots/telemetry-console.png) |

---

## 核心特性（15 大主页面 · 57 个实时引擎）

1. **零 SDK 原生桌面宿主**：WinForms + WebView2（`https://radar.localhost` 虚拟域名隔离），支持日间 / 护眼夜间 / 大字护眼三态主题与 Win11 DWM 原生标题栏同步，托盘常驻模式（`--tray`）自动低内存压缩。
2. **多维度 AI 与云服务 TCO 测算台**：
   - **API 中转站（Page 2，12 子台）**：官方模型价、Prompt Cache/Batch 半价、SWE-bench 实测、多模态/实时语音、RAG 全链路 TCO（FP32/INT8/Binary）、LLM 可观测性、AI 网关多 Key 池、推理引擎吞吐（`vLLM` / `SGLang` / `llama.cpp` / `LMDeploy` / `KTransformers`）。
   - **VPS 与云基建（Page 6，13 子台）**：低价 VPS、全球/国内 GPU 算力云、全栈 AI 基建/向量库免费层、域名续费与免费内网穿透、出海 SaaS/MoR 费率、按秒 Serverless GPU/LoRA 微调、零出站 S3/CDN、CI 构建与开源 PaaS 平替、Serverless 数据库/PG 平替、Redis/消息队列/实时推送、全文检索/日志/APM、异地灾备增量备份、产品埋点/A/B 实验/特性开关。
   - **网络与边缘安全（Page 7，4 子台）**：商业 VPN、住宅 ISP 代理与自建路由、零信任异地组网/SSO/密钥托管、WAF 网关与反代自动证书平替。
   - **AI 插件与开发工作台（Page 8，16 标签）**：插件/MCP/Skills 目录、四端多 MCP 配置打包器、开源自建网关/WebUI、AI 编程 CLI 雷达、云沙箱与 Agent 浏览器、ComfyUI 生图视频算力、端侧 WebGPU/.NET 零服务器 AI、多 Agent 编排工作流、AI 客服/CRM/预约/电子签席位税平替。
   - **价格、风控与前沿资讯（Pages 0/1/3/4/5/9/10/11/12/13/14）**：多站实时比价与历史趋势、18 币种汇率与海淘支付到手成本、本地硬件装机 vs 租云 GPU 回本、双通道后台降价提醒与批量布防、全栈 57 引擎遥测审计、HF 热门 Spaces/数据集、大模型评测红队护栏、PDF 版面解析与合成微调数据、免费 LLM API 与全球创业云金/学生包、eSIM 保号卡年费、国内大厂免额资源包。
3. **效率与导出能力**：全站 `Ctrl+K` Spotlight 搜索、`-关键词` 负向排除、`Alt+B` 今日省钱早报、跨页并排对比篮、4 格式一键导出（复制 Markdown / `.md` / UTF-8 BOM `.csv` / `.json`）、全部 `50/50` 前端 `get*Data()` 引用记忆化加速。
4. **本地优先与安全加固**：所有 `new Regex(...)` 强制 `500ms` 超时、所有 JSON 序列化独立 `Codec()`、XML 解析启用 `DtdProcessing.Prohibit` + `XmlResolver = null`、全链路 `IsSafeHttpsUri` / `safeHref` 校验、原子 `.tmp` 替换无 BOM 落盘、零遥测上报。

---

## 快速开始

### 方式一：下载预编译便携版（推荐）
1. 前往 [Releases](https://github.com/dinhanhc42866-droid/PriceMemoDesktop/releases) 下载 `PriceMemoDesktop-v24.5.0-win-x64.zip`。
2. 解压后直接双击 `PriceMemoRSS.exe` 启动（需 Windows 10/11 x64 及 Microsoft Edge WebView2 Runtime，Windows 11 已内置）。
3. 静默启动到系统托盘：

```powershell
.\PriceMemoRSS.exe --tray
```

### 方式二：零 SDK 一键从源码编译
无需安装 Visual Studio 或 .NET SDK，仅需 Windows 内置 `.NET Framework 4.x` 编译器（`csc.exe`）：

```powershell
git clone https://github.com/dinhanhc42866-droid/PriceMemoDesktop.git
cd PriceMemoDesktop
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\verify.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -Zip
```

构建产物位于 `dist\PriceMemoDesktop\PriceMemoRSS.exe` 与 `dist\PriceMemoDesktop-win-x64.zip`。

### 方式三：使用 Visual Studio / MSBuild 打开
直接打开根目录下的 [`PriceMemoDesktop.csproj`](PriceMemoDesktop.csproj) 即可编译与调试（`PlatformTarget = x64`、`LangVersion = 5`、`TreatWarningsAsErrors = true`）。

---

## 版本控制、桌面热部署与回滚

仓库内置 [`scripts/version-control.ps1`](scripts/version-control.ps1)，统一管理 Git 提交、桌面生产目录原子热部署、标签发版与无损回滚（默认目标为桌面 `PriceMemoDesktop` 目录，可用 `-TargetDir` 覆盖）：

```powershell
# 查看仓库状态、桌面 SHA256 一致性、进程健康度与备份快照
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\version-control.ps1 -Action status

# 跑通全部校验门禁后提交并推送
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\version-control.ps1 -Action save -Message "feat: describe change" -Push

# 校验编译并原子热部署到桌面（加 -DryRun 仅预览不重启）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\version-control.ps1 -Action deploy -DryRun
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\version-control.ps1 -Action deploy

# 按 Git 标签/提交通过隔离 worktree 构建回滚（省略 -Ref 则恢复桌面最新 .bak 快照）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\version-control.ps1 -Action rollback -Ref v24.5.0 -DryRun
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\version-control.ps1 -Action rollback -Ref v24.5.0

# 打语义化标签发版、打包 ZIP、同步桌面并推送触发 GitHub Release 自动发布
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\version-control.ps1 -Action release -Version v24.6.0 -DeployDesktop -Push
```

推送 `v*` 标签后，[`.github/workflows/build.yml`](.github/workflows/build.yml) 会在 Windows runner 上自动执行校验、编译打包并创建/更新对应版本的 GitHub Release（附带便携 `.zip` 与 SHA256 校验值）。

---

## 常用快捷键

| 快捷键 | 功能 |
| --- | --- |
| `Ctrl+K` | 打开全站 Spotlight 快速搜索 |
| `Alt+B` | 打开今日省钱早报弹窗 |
| `-词` | 搜索框排除指定品牌或关键词（例如 `-DataDome`） |
| `--tray` | 命令行参数：启动后直接驻留系统托盘 |

---

## 目录结构

```text
PriceMemoDesktop/
├── src/                        # 57 个 C# 5 后端宿主与实时数据/TCO 引擎 (partial class PriceMemoLive)
├── ui/live-rss.html            # 单页 WebView2 前端应用 (15 主页, 50 个记忆化数据读取器)
├── assets/                     # 应用图标、manifest 与 README 高清截图
├── lib/                        # 官方 WebView2 运行时 DLL 与微软许可声明
├── scripts/
│   ├── build.ps1               # 零 SDK Windows csc.exe 一键编译与打包脚本
│   ├── verify.ps1              # 正则超时、JS 语法、路径/密钥扫描与零警告编译校验
│   └── version-control.ps1     # Git 提交、桌面原子热部署、标签发版与无损回滚脚本
├── .github/workflows/build.yml # Windows CI 自动校验与构建流水线
├── PriceMemoDesktop.csproj     # MSBuild / Visual Studio 工程文件
├── LICENSE                     # MIT 开源许可
├── THIRD_PARTY_NOTICES.md      # 第三方依赖与公共数据源声明
├── CONTRIBUTING.md             # 贡献与代码规范
├── SECURITY.md                 # 安全架构与漏洞披露流程
└── CHANGELOG.md                # 版本演进日志 (v1.0 -> v24.5.0)
```

---

## 许可与声明

- 本项目源代码基于 [MIT License](LICENSE) 开源。
- `lib/` 下的 Microsoft Edge WebView2 Redistributable 组件遵循微软官方许可，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
- 软件展示的公开报价、汇率与开源版本信息均由客户端从公开来源直接拉取或在本地估算，仅供参考，不构成采购或商业建议。

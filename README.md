# SSD 写入卫士 (SSDWatch)

一款专为 **Windows 10 / 11（含 Windows 10 LTSC 2021）** 打造的轻量级、零冗余、暗色护眼原生桌面软件，用于实时监控固态硬盘（SSD）真实写入消耗、追踪异常高频写入进程并记录每日写入账本。

> **技术栈**：原生 C# + WPF（.NET 8 单文件发布，仅约 660 KB），零 Electron、零 SQLite、零注册表垃圾、极低自身写盘。

---

## 核心特性

- **双轨精准记账**
  - **原生 NVMe SMART 直读**：通过 Win32 `DeviceIoControl (IOCTL_STORAGE_QUERY_PROPERTY, 0x002D1400)` 原生读取 `DataUnitsWritten`、温度、已用寿命（PercentageUsed）与通电小时，不依赖第三方闭源驱动。
  - **Windows 底层物理盘计数器**：采集非本地化 WMI 物理磁盘计数器（`Win32_PerfRawData_PerfDisk_PhysicalDisk`），不受系统语言影响；同时兼容 `MSFT_StorageReliabilityCounter` 及可选 `smartctl` 兜底读取 SATA SSD。
  - **跨天切账与重启无缝衔接**：自动记录每日 SMART 起止值，关机、重启或睡眠期间的写入一字节不漏。
- **双轨防误报机制**
  - **近 60 秒滑动窗口 + 单周期突发检测**：持续 1 分钟真实写入超标或单次突发猛写才触发报警，杜绝短周期偶发抖动被放大误报。
  - **仅以物理盘真实写入为准**：避免 Electron / WebView 等软件的内部 IPC 管道流量导致假报警。
  - **内核/缓存刷盘自动标注**：当物理盘写入远高于可见进程总和时，自动标注「内核/缓存刷盘/VSS/已退出进程」，清晰定位来源。
  - **进程白名单**：头号嫌疑进程在白名单中时自动静默跳过弹窗（支持在实时榜/统计榜右键一键加入或移出白名单）。
- **极低自身写盘（绝不做 SSD 消耗源）**
  - 所有实时数据仅在内存中累加，严禁每秒写日志或使用 SQLite 高频提交。
  - 仅在到达自动存盘间隔（默认 15 分钟）、跨天、触发报警、系统睡眠/关机或手动保存时，通过临时文件原子替换写入轻量 JSON（`data/daily_ssd_stats.json`，自动保留最近 180 天与每日 Top 30 进程）。
- **暗色护眼原生界面与系统托盘**
  - 纯暗色现代界面（含 Windows 深色标题栏），四大清晰页面：**实时监控 / 每日统计 / 报警记录 / 参数设置**。
  - 绿色便携模式：所有配置与账本统一保存在程序同级 `data/` 目录。
  - 跨权限单实例保护：无论后台以普通权限还是管理员权限驻留托盘，重复打开均自动唤醒已有窗口，绝不产生重复托盘图标。
  - 一键配置 **Windows 计划任务开机后台静默自启**（最高权限 `HIGHEST`、免黑框、免 UAC 弹窗、不限电池/执行时间）。

---

## 功能模块一览

| 页面 | 功能说明 |
| :--- | :--- |
| **实时监控** | 运行与权限状态栏（支持普通权限降级运行 + 一键提权重启）、物理硬盘健康卡片（温度/剩余健康度/TBW/通电时间）、近 60 秒写入与今日消耗概览、实时活跃写入进程榜（右键快捷管理白名单） |
| **每日统计** | 支持 `最近 5 / 7 / 14 / 30 天` 及 `1~180 天` 自定义查询、周期总写入/日均写入/600 TBW 预计寿命估算、原生绘制每日写入柱状图（≥40 GB 标橙、≥100 GB 标红）、每日明细表与期间累计 Top N 进程榜 |
| **报警记录** | 结构化展示历史异常写入告警（时间、近 60 秒速率、单周期突发量、嫌疑进程与内核刷盘估算），支持一键刷新、清空记录与打开日志目录 |
| **参数设置** | 全中文可视化表单，保存即热生效（无需重启）；支持一键开启/关闭开机静默自启、测试弹窗与提示音、可视化管理白名单进程 |

---

## 快速开始

### 方式一：直接运行预编译版本（推荐）
1. 前往本仓库右侧 **Releases** 页面下载最新的 `SSDWatch.exe`（需安装 [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)，如发布页提供独立版则双击即用）。
2. 将 `SSDWatch.exe` 放到任意文件夹（如 `D:\Tools\SSDWatch\`）直接双击运行。
3. 如需直读 NVMe 原生硬件 SMART，点击首页顶部 **「以管理员身份重启以解锁硬件 SMART」**；如需开机免弹窗自动后台运行，可在 **【参数设置】** 中一键开启 **「开机后台静默自启」**。

### 方式二：从源码编译
需要安装 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows x64）：

```powershell
# 克隆仓库后，在项目根目录运行一键构建脚本（生成约 660 KB 轻量单文件）
.\build-release.ps1

# 或者打包包含 .NET 8 运行库的完全独立单文件（无需目标机器预装 .NET 8）
.\build-release.ps1 -SelfContained
```

或手动执行 `dotnet publish`：

```powershell
dotnet publish .\SSDWatchApp\SSDWatch.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\SSDWatchApp\publish
```

---

## 项目目录结构

```text
SSDWatch/
├── SSDWatchApp/                # C# + WPF 桌面客户端完整源码 (.NET 8)
│   ├── Assets/app.ico          # 应用与托盘图标
│   ├── Models/                 # 配置、账本、硬件与界面数据模型
│   ├── Native/                 # Win32 DeviceIoControl NVMe SMART 直读与跨权限单实例唤醒
│   ├── Services/               # 监控引擎、WMI 计数器、SMART 服务、计划任务、托盘服务
│   ├── Styles/Theme.xaml       # 暗色护眼主题与控件样式
│   ├── Views/                  # 实时监控 / 每日统计 / 报警记录 / 参数设置 四大页面
│   ├── App.xaml(.cs)           # 生命周期、单实例锁、系统关机/休眠落盘保护
│   └── MainWindow.xaml(.cs)    # 主窗口框架与深色标题栏
├── SSD-SmartHelper.ps1         # 早期 PowerShell 原型：NVMe SMART 读取模块
├── SSD-Monitor.ps1             # 早期 PowerShell 原型：后台监控脚本
├── SSD-Report.ps1              # 早期 PowerShell 原型：终端统计报表脚本
├── build-release.ps1           # Release 单文件一键构建脚本
├── LICENSE                     # MIT 开源许可证
└── README.md                   # 项目说明文档
```

> 运行软件后会在同级自动创建 `data/` 目录，用于存放 `config.json`、`daily_ssd_stats.json` 和 `alerts.log`（已加入 `.gitignore`，不会上传个人使用数据）。

---

## 常见问题（FAQ）

1. **为什么有时报警里的“物理盘突发写入”大于“嫌疑进程写入之和”？**
   - 这是 Windows 存储架构的正常现象：包括内核卷影快照（VSS / `volsnap.sys`）、虚拟内存换页（`pagefile.sys`）、Windows 内存文件缓存集中延迟刷盘（Lazy Write），以及在采样间隙内写完即退出的短命子进程，都不会计入当前常驻用户进程的 `IOWriteBytesPersec`。软件已在差值显著时自动标注 `内核/缓存刷盘/VSS/已退出进程`。
2. **为什么进程榜中的某个软件（如浏览器、Electron 应用）写入量看起来比物理盘总写入还大？**
   - Windows 进程计数器 `IOWriteBytesPersec` 同时包含磁盘 I/O 与部分进程间管道通信（IPC），因此本软件**严格以物理盘真实写入作为报警依据**，进程榜仅作为定位嫌疑对象的参考。
3. **SATA 固态硬盘支持读取 SMART 总写入量吗？**
   - 软件会自动尝试通过 Windows 可靠性计数器获取温度与磨损度；若本机安装了 [smartmontools (`smartctl`)](https://www.smartmontools.org/) 并加入环境变量，软件会自动调用其兜底读取 SATA SSD 的总写入量。

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源，欢迎自由使用、反馈与贡献。

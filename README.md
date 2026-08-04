# 猫眼电影排片监控（MaoyanMonitor）

定时监控猫眼电影指定影院的排片页面，当目标影片在目标日期出现排片时，立即通过邮件通知你。适合抢热门场次（首映、IMAX 等）时提前蹲守。

## 功能特性

- **GUI 图形界面版**（主推，C# WinForms）：可视化配置影院、影片、日期范围、检查间隔，实时日志与运行状态显示
- **邮件通知**：发现目标排片后通过 SMTP 发送邮件提醒，支持 SSL
- **防重复通知**：运行状态持久化到 `state.json`，重启程序后不会重复发送邮件
- **随机抖动**：每次检查间隔附加随机延迟（`jitter_seconds`），降低被风控识别的概率
- **Python 命令行版**：早期实现的轻量脚本，适合服务器/无界面环境

## 目录结构

```
maoyan-monitor/
├── MaoyanMonitor.exe           # GUI 版可执行文件（发行版下载即用）
├── MaoyanMonitor.exe.config
├── config.example.json         # 配置文件示例（复制为 config.json 使用）
├── MaoyanMonitor/              # GUI 版 C# 源码（.NET Framework 4.8）
│   ├── MainForm.cs             # 主窗体：配置 + 监控控制 + 实时日志
│   ├── MonitorEngine.cs        # 监控引擎：后台线程轮询
│   ├── MaoyanHttp.cs           # 猫眼页面抓取
│   ├── ShowtimeParser.cs       # 排片解析
│   ├── EmailSender.cs          # SMTP 邮件发送
│   ├── MonitorConfig.cs        # 配置读写
│   └── Program.cs
└── python-cli/                 # Python 命令行版
    ├── monitor_maoyan.py
    ├── requirements.txt
    └── start.bat
```

## 快速开始（GUI 版）

1. 从 [Releases（发行版）](../../releases) 下载最新版压缩包并解压
2. 将 `config.example.json` 复制为 `config.json`，按下方说明填写
3. 运行 `MaoyanMonitor.exe`，在界面上点 **开始监控** 即可；也可以直接在界面上修改配置并保存

> 运行环境：Windows + .NET Framework 4.8（Win10/11 自带）

## 配置说明（config.json）

| 字段 | 说明 |
|---|---|
| `cinema_url` | 猫眼影院页面地址，形如 `https://www.maoyan.com/cinema/181?poi=...` |
| `cinema_name` | 影院名称（用于通知文案） |
| `movie_keyword` | 要监控的影片关键词 |
| `target_dates` | 目标日期列表，`yyyy-MM-dd` 格式 |
| `check_interval_seconds` | 检查间隔（秒），建议不低于 300 |
| `jitter_seconds` | 间隔随机抖动上限（秒） |
| `email.*` | SMTP 邮件通知设置（服务器、端口、SSL、发件人、密码/授权码、收件人） |

> ⚠️ `config.json` 含邮箱密码，已被 `.gitignore` 排除，不会提交到仓库。

## Python 命令行版

```bat
cd python-cli
pip install -r requirements.txt
python monitor_maoyan.py
```

## 构建（源码）

用 Visual Studio 打开 `MaoyanMonitor\MaoyanMonitor.csproj`（目标框架 .NET Framework 4.8），Release 模式生成即可。

## 免责声明

本项目仅供个人学习交流使用，请合理设置检查间隔，勿对目标网站发起高频请求。
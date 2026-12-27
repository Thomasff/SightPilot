<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="asset/github/readme-header-dark.svg">
  <img src="asset/github/readme-header-light.svg" width="520" alt="SightPilot">
</picture>

**开源的 Windows 桌面助手，用语音或文字操作电脑，执行中可以随时改口**

支持 DeepSeek 等兼容 OpenAI 接口的视觉模型，使用自己的密钥。
语音识别在本机运行，无需独立显卡。

[![version](https://img.shields.io/github/v/release/Thomasff/SightPilot?label=version)](https://github.com/Thomasff/SightPilot/releases/latest)
![platform](https://img.shields.io/badge/platform-Windows%2011-0078D4)
![language](https://img.shields.io/badge/language-C%23-512BD4)
![license](https://img.shields.io/badge/license-MIT-green)

[English](README.md) · **简体中文**

</div>

---

## 简介

SightPilot 能看懂屏幕，也能操作鼠标和键盘。双击 `Ctrl`，说出或输入想让助手帮忙做的事，就会在当前软件里开始执行。

执行时可以随时插话，也可以自己接过键鼠。需要等待的任务也可交给 SightPilot 自动观察。

<div align="center">
  <img src="https://github.com/Thomasff/SightPilot/raw/assets/demo-email-zh.gif" width="880" alt="写邮件时插话改时间，SightPilot 停下，按新要求改完，发送前先请用户确认">
  <br><br>
  <img src="https://github.com/Thomasff/SightPilot/raw/assets/demo-install-zh.gif" width="880" alt="安装软件时，SightPilot 先请用户确认，再盯着等安装完成，装好后自动打开">
  <br>
  <sub>演示动画，依据实际录像制作，等待部分已加速</sub>
</div>

## 特性

- **随时改口** —— 执行中直接提出新要求，旧动作立即作废，从当前进度继续。
- **观察屏幕并等待** —— 安装完成、对方回复、出现报错时自动接着处理。画面由本机观察，大多数等待不消耗 token。
- **不抢键鼠** —— 用户操作时自动暂停，切到其他窗口后不抢占焦点。
- **语音和文字输入** —— 打字、按住说话、一直听，三种方式随时切换。
- **高危操作防护与自定义规则** —— 发送、删除、安装等操作先弹窗确认，发消息时列出收件人和全文。支持自定义按钮文字或快捷键防护规则，由本地程序在点击和按键前检查，不依赖模型自觉遵守。
- **自进化记忆** —— 任务结束后自动总结操作经验，下次直接用上。偏好和常用流程经确认后保存，越用越顺手。
- **屏幕标注** —— 在屏幕上圈出位置并配上文字，用来讲解界面、指出该点哪里。
- **后台处理文件** —— 读写 Word、PDF 等文件，期间不占用键鼠。
- **编辑已打开的 Office** —— 批量修改直接作用于正在编辑的 Excel、PowerPoint，不必逐格点击。

## 快速开始

1. 准备 Windows 11 电脑和模型密钥，推荐使用 [DeepSeek](https://platform.deepseek.com/api_keys)。
2. 从 [Releases](https://github.com/Thomasff/SightPilot/releases) 下载安装包（约 80 MB），首次启动时填入密钥。
3. 按引导下载语音识别模型（约 700 MB，只打字可跳过），再用计算器完成一次示例任务。

安装包没有代码签名。Windows 提示“已保护你的电脑”时，选择“更多信息”，再点“仍要运行”。开启“智能应用控制”的电脑会直接拦截，暂不支持。

| 操作 | 方式 |
| --- | --- |
| 唤出状态条、改口 | 双击 `Ctrl` |
| 按住说话 | 按住右 `Ctrl`，或双击 `Ctrl`、第二下按住 |
| 一直听 | 点击状态条左侧的麦克风 |
| 停止任务 | 连按两次 `Esc`，或说“停” |

费用由模型服务商收取。简单的 Office 任务约 0.01 到 0.03 元，按 2026 年 12 月的 DeepSeek 价格估算。

## 界面

<div align="center">
  <img src="https://github.com/Thomasff/SightPilot/raw/assets/screenshots-zh.png" width="880" alt="四张界面截图：在文档软件里圈出“页码”按钮，一次任务的对话记录，Excel 的规则和经验，七天的 token 用量">
  <br>
  <sub>屏幕标注、对话、记忆与规则、用量，内容均为示例</sub>
</div>

## 使用场景

| 场景 | 指令示例 |
| --- | --- |
| 盯着任务 | “我去睡觉了，帮我盯着这个 Agent，额度用完就用重置卡。记得设置电脑不睡眠” |
| 等待安装 | “装好了就打开，报错就告诉我” |
| 聊天 | “告诉小王会议改到三点” |
| 学习软件 | “教我加页码，我自己点” |
| 幻灯片 | “对齐这三个框，标题改成深蓝色” |
| 表格 | “按部门汇总，做成柱状图”，执行中补充“只要前五名” |
| 文件 | “把这份 PDF 的要点整理成 Word” |

## 隐私与安全

- **发送到模型服务商**：屏幕截图、窗口文字、语音转成的文字、读取的文件内容和命令输出。仅在执行任务、后台工作或开启“一直听”时发送。任务停下后，有时会再发送一次文字记录，用来整理经验。
- **密码框**：不读取内容，截图中涂黑，密码由用户输入。
- **保存在本机**：对话、记忆、设置、操作记录和加密后的密钥。录音不上传，截图不保存。
- **需要确认**：发送、删除、安装、关机、高风险命令，以及访问信任范围外的文件。
- **撤回**：直接修改的文件保留原件 30 天。通过命令修改的文件不一定能撤回。

危险操作主要按按钮名称和按键识别，没有名称的图标按钮、对话框的默认按钮可能漏判。命令以当前 Windows 账户运行，没有沙盒隔离。

## 已知限制

- 安全起见，无法操作以管理员身份运行的软件。
- 点击前的确认靠识别按钮文字。发送、删除、付款支持中、英、日、韩、德、法、西、葡、俄语，关闭、安装等只支持中英文。其他语言可以自己加规则，例如“点 Installieren 之前先问我”。
- 画图、游戏等界面没有可读取的文字，只能依靠截图操作，速度比纯文字慢，也可能点偏。
- 电脑外放声音时，“停”可能识别不到，可改用 `Esc`。
- 无人值守、长时间观察屏幕时，需要先关闭电脑的自动睡眠。

## 与 Skydive 的区别

| | SightPilot | Skydive |
| --- | --- | --- |
| 费用 | 按模型用量付费，可做到更低价格 | ChatGPT Pro 或 Business Premium 订阅 |
| 模型 | 可更换 | OpenAI |
| 屏幕输入 | 控件文字，按需截图 | 视频流输入 |
| 语音输入 | 本机转成文字 | 音频直接输入模型 |
| 源代码 | 开源 | 闭源 |

Skydive 信息来自[官方说明](https://learn.chatgpt.com/docs/features/skydive)，截至 2026 年 12 月 25 日。

## 实测

| 项目 | 结果 |
| --- | --- |
| 网页任务，中途改口 | 107 / 108 正确，改口后约 1.1 秒做出反应（中位数） |
| 随机打断 | 模拟 12,158 种打断顺序，旧动作执行 0 次 |
| 画图软件，16 个任务 | 用时和 token 用量都约为同一模型逐步截图做法的一半 |
| 本机语音识别 | 说完到出字约 0.7 秒（中位数），只用 CPU |
| 核心启动 | 0.08 到 0.14 秒 |

测试使用 `deepseek-flash`，电脑为 i7-14650HX、RTX 4060 Laptop。

## 构建

需要 .NET 10 SDK 和 Node.js。`parts.ps1` 下载文字识别模型和 llama.cpp。

```powershell
powershell -ExecutionPolicy Bypass -File app/parts.ps1
npm --prefix app/web ci
npm --prefix app/web run build
dotnet run --project app/src/Shell
```

制作安装包还需要 Visual Studio 的 C++ 组件和 Inno Setup 7，运行 `app/pack.ps1`。

## 许可

本项目使用 [MIT 许可证](LICENSE)。安装包中的第三方软件和模型见[第三方声明](app/licenses/THIRD-PARTY-NOTICES.txt)。

语音识别使用 [Qwen3-ASR](https://github.com/QwenLM/Qwen3-ASR)、[llama.cpp](https://github.com/ggml-org/llama.cpp)、[sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 和 [Silero VAD](https://github.com/snakers4/silero-vad)，文字识别使用 [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) 和 [RapidOCR](https://github.com/RapidAI/RapidOCR)。

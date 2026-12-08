# P0.6 本机模型验证

## 范围

通过 Windows 上的 Ollama 本机接口分别验证截图识别和报告生成。截图识别使用程序绘制的 1024 × 576 PNG，报告使用独立的示例活动文字。探针仅请求本机回环端口，合成图片在内存中生成。验证覆盖本机模型响应、中文结果、结构化字段、活动来源引用和运行开销。 [Ollama 图片输入](https://docs.ollama.com/capabilities/vision) · [结构化输出](https://docs.ollama.com/capabilities/structured-outputs)

## 复现步骤

1. 安装并启动 Windows 版 Ollama。仅做本机验证时，可在 Ollama 关闭云端功能后启动服务。 [Windows 安装](https://docs.ollama.com/windows) · [关闭云端功能](https://docs.ollama.com/faq#how-do-i-disable-ollamas-cloud-features)
2. 在 Windows 终端执行 `ollama pull gemma3:4b`。模型名使用确切标签，以便通过探针记录模型摘要和文件大小。 [Gemma 3 4B 模型卡](https://ollama.com/library/gemma3:4b)
3. 在仓库根目录用 PowerShell 7.2 或更新版本运行以下命令。自定义本机端口时传入 `-Port`。

```powershell
pwsh -NoProfile -File .\tools\Test-LocalOllama.ps1 -Port 11434
```

探针依次发送工作、学习、娱乐和仅显示加载状态的画面，以校验四种输出。探针中的 `Unknown` 对应产品中的待确认状态。报告请求包含三条示例活动，校验输出为中文、引用完整且只使用已提供的活动 ID。验收时还需核对实际措辞，确认模型没有虚构完成或交付结论。

客户端耗时包含本机 HTTP 请求与解析响应外层 JSON。服务端耗时及加载耗时取自 Ollama 响应。显存值为 Ollama 报告的模型驻留量。 [聊天接口](https://docs.ollama.com/api/chat) · [运行模型信息](https://docs.ollama.com/api/ps)

## 实测环境

| 项目 | 配置 |
| --- | --- |
| 操作系统 | Windows 26H2，Build 26300 |
| 处理器和内存 | Intel Core i7-14650HX，Windows 可见内存约 15.73 GiB |
| 显卡 | NVIDIA GeForce RTX 5060 Laptop GPU，Ollama 识别 7.7 GiB 显存，使用 Vulkan |
| 运行时 | Ollama 0.40.21，Windows 官方便携发布包的 CPU 与 Vulkan 组件；可执行文件签名有效 |
| 模型设置 | `gemma3:4b`，单并发，4096 上下文，temperature 0；服务仅监听 `127.0.0.1:11436`，已关闭 Ollama 云端功能 |

便携运行时和模型位于仓库的 Git 忽略目录，供本机后续验证复用。

## 2026-12-08 实测结果

模型清单摘要为 `68ceab7e468a31c988b44d5a4984a0e21f58c4f7158c6ce29c1804babac38df7`，3,350,272,403 字节（3.35 GB）。分段重组的文件通过官方清单中的 SHA-256 校验。Ollama 报告模型驻留显存 2,906,600,242 字节（约 2.71 GiB），当前便携测试运行时约 132 MB。运行时体积仅对应本次使用的 CPU 与 Vulkan 组件。

| 请求 | 首轮类别与耗时 | 最终复测类别与耗时 |
| --- | --- | --- |
| 工作画面 | Work · 47.130 秒（冷启动） | Work · 1.218 秒 |
| 学习画面 | Study · 1.704 秒 | Study · 1.129 秒 |
| 娱乐画面 | Work · 1.629 秒，误判 | Study · 1.100 秒，误判 |
| 仅显示加载提示 | Unknown · 1.233 秒 | Unknown · 0.947 秒 |
| 纯文本日报 | 8.929 秒 | 2.480 秒 |

首个请求中，Ollama 报告加载耗时 10.409 秒。中间一轮在调换提示次序后正确识别娱乐画面，但把只有加载提示的画面解释成正在加载游戏。本次三轮均取得可解析的中文结构化结果，视觉分类每轮通过 3/4。最终复测工作摘要还出现了没有依据的「完成」字样。

三轮纯文本日报均覆盖 A1、A2、A3，仅引用已提供的活动，人工核对未发现虚构的完成或交付结论。内容覆盖了编辑客户报表日期筛选代码、阅读栈与队列课件并开始练习，以及参加休闲合作对局。

## 结论

应用内安装指引和独立能力测试见 [P1.2 首次配置与 AI 模型设置](p12-model-settings.md)。

本机视觉输入、中文结构化输出及纯文本报告的技术链路已验证。保留 Gemma 3 4B 作为后续纯文本报告和视觉接入的开发基线。视觉分类的正式默认模型仍需使用更有代表性的截图对比选定，尤其要验证娱乐分类、证据不足时的待确认结果，以及活动完成状态的事实约束。本探针在任何样例不符合预期时返回失败。

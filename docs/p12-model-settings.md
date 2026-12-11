# P1.2 首次配置与 AI 模型设置

首次启动会打开配置窗口。可以保存当前选择，或点「暂不配置」进入主窗口，之后从「设置 → 配置 AI 模型」返回同一个配置窗口。截图识别和报告生成各自选择本机 Ollama、自定义兼容接口或暂不配置，也可以使用同一个模型。修改地址、模型或密钥后，受影响的测试状态会重置。

## 一键配置

在「截图识别」或「报告生成」页点击「一键配置当前页的本机 Ollama」。应用优先复用已下载的运行时和模型。缺少运行时时，支持的 Windows x64 和 ARM64 可下载并校验固定版本的官方免安装包。缺少 `gemma3:4b` 时自动下载，约 3.35 GB。界面显示进度并提供取消操作。示例测试通过后保存当前页并关闭设置，另一个任务保留上次已保存的配置。

TimeTrace 按需启动自己管理的 Ollama，仅监听 `127.0.0.1:11439`，确认云端功能已关闭。退出 TimeTrace 时关闭该进程。已保存的一键配置在下次识别或模型测试时自动重启服务。已有外部实例可继续由用户管理，手动配置入口保留。运行时下载到 `%LOCALAPPDATA%\TimeTrace\Ollama`，模型复用 Ollama 当前模型目录。源码构建也可使用项目技术验证留下的运行时和模型。 [Ollama Windows](https://docs.ollama.com/windows) · [官方运行时版本](https://github.com/ollama/ollama/releases/tag/v0.40.21)

## 配置与数据去向

- **手动配置本机 Ollama。** 应用提供 Windows 下载链接、安装条件、可复制的 `ollama pull gemma3:4b` 命令、实测磁盘与耗时和本机模型列表。调用只连接回环地址。用户确认已关闭 Ollama 云端功能后，应用核验本机模型列表与模型元数据，再发起示例测试。 [Ollama Windows 安装](https://docs.ollama.com/windows) · [关闭 Ollama 云端功能](https://docs.ollama.com/faq#how-do-i-disable-ollamas-cloud-features)
- **自定义云端。** 填写 HTTPS 兼容接口基址、模型名及服务商要求的 API 密钥。确认弹窗会显示实际测试地址和示例数据类型，费用由服务商计收。该接口禁止跟随重定向。更换接口地址后需要为新地址填写密钥。 [Chat Completions API](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create)
- **独立测试。** 视觉测试只发送程序生成的彩色 PNG 并校验颜色答案。报告测试只发送示例活动文字并校验返回内容。设置页分别显示通过、连接失败、模型未安装、图片能力不匹配、密钥无效、超时、限流等状态。
- **本地保存。** 模型来源、地址、名称、测试状态和凭据引用写入 `%LOCALAPPDATA%\TimeTrace\model-settings.json`。API 密钥保存在 Windows 凭据管理器。两项任务可各自替换或移除密钥。

单次立即识别和真实截图的云端授权见 [P1.3 采集状态与托盘](p13-recording-state.md)。后台定时截图的配置与单独云端授权见 [P1.4 定时采集与隐私拦截](p14-scheduled-capture.md)。

## 验证

```powershell
dotnet test TimeTrace.slnx -c Release --filter FullyQualifiedName~ModelConnectionTests
```

主项目 README 的 WPF 检查同时覆盖首次配置、暂不配置后的保存、重新打开设置和托盘生命周期。复测真实本机能力时，在两个任务页分别选择已安装的模型，再运行对应测试。

### 2026-12-08 结果

- Release 构建 0 警告、0 错误。Windows 用户会话中的 55 项 xUnit 测试全部通过。新增覆盖独立视觉与文本请求、纯文本模型的能力差异、云端鉴权错误、超时、限流、重定向、无效响应和设置读写。WPF 检查退出码为 0。
- Windows 上使用已准备的 Ollama 0.40.21 与 `gemma3:4b`，关闭 Ollama 云端功能后测试实际接入层。模型发现成功，三次视觉分别用时 8.89、0.53、0.13 秒，文本 0.27 秒。耗时对应 P1.2 的能力测试样例。测试服务已停止。
- 云端设置使用模拟服务验证。全新 Windows 环境中的下载安装流程，以及从设置页调用真实云端服务，留待后续验收。P0.7 记录了真实云端接口的独立技术验证。 [P0.7 云端验证](p07-cloud-validation.md)

### 2026-12-10 一键配置验证

- Release 构建 0 警告、0 错误，106 项测试通过，WPF 冒烟退出码为 0。
- 在真实 WPF 设置窗口点击一键配置，复用项目缓存中的 Ollama 和 `gemma3:4b`，合成图片测试通过后保存截图识别设置。另一个页签的已保存配置保留。关闭并重新创建主窗口后，使用保存的设置自动启动 Ollama 并读回本机模型列表。
- 全新 Windows 环境下载完整运行时及模型的端到端路径仍待实测。

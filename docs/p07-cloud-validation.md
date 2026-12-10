# P0.7 云端兼容接口验证

应用内云端配置与合成数据测试见 [P1.2 首次配置与 AI 模型设置](p12-model-settings.md)。产品报告请求在硅基流动 DeepSeek-V4.1-Flash 上的同样本四周期实测见 [P2 报告闭环验收](p2-report-acceptance.md)。

探针通过 OpenAI 兼容的 Chat Completions 接口发送合成 PNG 和示例文本，分别配置视觉模型与文本模型。样例与 P0.6 共用。默认请求 JSON Schema，也可针对仅支持 JSON 对象的服务显式使用 `-JsonMode JsonObject`。客户端检查活动类别、中文摘要和日报来源。 [Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create) · [结构化输出](https://developers.openai.com/api/docs/guides/structured-outputs)

## 本机模拟验证

```powershell
node tools/Test-CompatibleCloud.Mock.cjs
```

使用 PowerShell 7.2+ 与 Node.js。已通过 8 项模拟回归，覆盖成功请求、认证失败、模型不支持图片、限流、超时、无效响应、重定向及非法日报来源。测试核对合成图片尺寸、两类请求独立、日报请求只有文字，以及返回的 token 字段。图片能力探测失败后仍独立检测日报。测试同时检查返回结果和错误输出不含测试密钥。

使用 Ollama 0.40.21 与 Gemma 3 4B 在本机复测了 OpenAI 兼容路径。四张图均返回了结构化活动，分类 3/4，娱乐画面误判为学习。纯文本日报在 2.448 秒内生成，三处来源引用均通过校验，接口报告 140 个输入 token、160 个输出 token。测试服务已关闭。 [Ollama 兼容接口](https://docs.ollama.com/api/openai-compatibility)

## 真实服务联调

在运行测试的 PowerShell 会话中配置环境变量 `TIMETRACE_CLOUD_API_KEY`，把下面占位值换成已获授权的接口和模型。探针使用 HTTPS，禁止重定向。图片在内存中生成，测试请求只使用合成数据。

```powershell
pwsh -NoProfile -File .\tools\Test-CompatibleCloud.ps1 -BaseUrl 'https://服务商域名/v1' -VisionModel '视觉模型名' -TextModel '文本模型名'
```

联调记录模型和接口版本、四类样例结果、日报措辞与来源、端到端耗时和服务商返回的 token 用量。费用以账单或对应模型的官方费率计算，并标注图片输入、缓存等计费条件。与 P0.6 对照时使用相同样例。

## 2026-12-08 硅基流动实测

实际接口为 `https://api.siliconflow.cn/v1/chat/completions`。使用 `zai-org/GLM-5.3-Flash` 分别执行视觉和文本任务，启用 JSON Schema，请求包含 `max_tokens=512` 与 `enable_thinking=false`。仅发送四张合成图和三条示例活动。 [硅基流动 Chat Completions 文档](https://docs.siliconflow.cn/docs/api/chat-completions-post)

| 样例 | 分类或校验 | 客户端耗时 | 输入 token | 输出 token |
| --- | --- | ---: | ---: | ---: |
| 工作画面 | Work，通过 | 4.140 秒 | 919 | 166 |
| 学习画面 | Study，通过 | 4.271 秒 | 919 | 205 |
| 娱乐画面 | Life，通过 | 4.296 秒 | 919 | 215 |
| 仅加载提示 | Unknown，通过 | 3.328 秒 | 919 | 145 |
| 纯文本日报 | A1、A2、A3 均有引用，人工核对内容符合样例 | 11.389 秒 | 126 | 721 |

视觉分类为 4/4。本机兼容路径为 3/4，误判娱乐画面。同批样例中，云端的学习摘要把画面里的练习任务描述成完成，后续仍需验证对完成状态的限制。纯文本日报忠实保留了三条来源和活动内容。本次仅四张合成样例，完整准确率与真实画面表现需扩大样本复验。

接口合计报告 3,802 个输入 token、1,452 个输出 token。按模型卡未缓存输入 ¥0.80／百万 token、输出 ¥2.80／百万 token 计算，本轮估算 ¥0.0071，实际以账单为准。接口返回的日报输出用量为 721，超过请求中的 512 参数；本次无法确定具体原因，预算比较以返回用量及账单为准。 [硅基流动 GLM-5.3-Flash 模型卡与定价](https://cloud-rd.siliconflow.cn/models/zai-org%2FGLM-5.3-Flash)

# P0.7 云端兼容接口验证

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

截至 2026-12-08，真实云端的测试接口和授权密钥待提供，识别质量、延迟及费用待实测。

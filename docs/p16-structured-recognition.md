# P1.6 结构化识别与活动分类

定时识别优先依据前台应用和画面主要区域判断当前任务，每轮使用前台窗口所在的已选屏幕。听歌、制作音乐、追剧和游戏归娱乐／生活。仅打开浏览器或标签页、看不出具体用途时归其他。浏览器中能看出正在上课、处理工作或看剧时，按当前任务归类。

「立即识别」与定时采样使用同一套分类和校验流程。模型按 JSON 返回主要归属、动作标签、可见事实摘要、判断依据及待确认标记。应用校验字段、归属、内置动作和文字长度。少数明确的客户任务、课程作业和游戏对局线索会与归属交叉检查。阅读或推导正态分布等数学公式可识别为学习；可见活动但用途不明确时归为「其他」；黑屏等缺乏可见活动的样本仍可待确认。截图文字只作为观察材料，模型响应只进入识别结果处理。 [Ollama 结构化输出](https://docs.ollama.com/capabilities/structured-outputs) · [兼容 Chat Completions 接口](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create)

模型可收到当前画面、允许采集的应用名，以及过去 15 分钟同应用最多三条已分类活动的归属和动作标签。上下文只传这些字段。云端定时采集需要重新确认新增的数据范围，手动云端识别每次确认实际目的地。

SQLite v4 在 `%LOCALAPPDATA%\TimeTrace\history.db` 中将活动和来源事件合并为一次事务写入。一次手动识别或一个定时批次至多生成一条活动。发生时间取该批已处理画面的最早观察时间，起止时间相同。识别失败保存可以确认的应用名、时间和失败原因。取消、过期、去重或隐私拦截的画面不会产生识别活动，截图在处理后释放。前台观察和日统计见 [P1.7 时段划分与统计](p17-timeline-statistics.md)。

## 验证

```powershell
dotnet test TimeTrace.slnx -c Release --filter 'FullyQualifiedName~StructuredRecognitionTests|FullyQualifiedName~ModelConnectionTests'
```

回归覆盖归属约束、动作白名单、证据不足、模型响应中的未知字段、上下文上限、SQLite v3 迁移、批次去重、来源关联和失败记录。

- Release 构建 0 警告、0 错误，88 项 xUnit 测试和 WPF 托盘检查通过。
- Windows 上通过 WGC 捕获同一个合成编辑器窗口。本机 Ollama 0.40.21 与 Gemma 3 4B 将客户报表归为工作、课程作业归为学习、加载提示标为待确认。重开 SQLite 后三条记录保有各自的来源。关闭模型接口的测试保留了应用、观察时间和失败原因。
- 使用合成帧和本机模拟慢服务验证后台识别。两个完成批次及来源均入库，重复、被替换和取消批次均无活动写入。真实云端的新分类请求仍待实测。

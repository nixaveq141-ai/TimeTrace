# P1.3 采集状态与托盘

## 操作

- 主窗口和托盘共用记录状态。首次默认未开启，选择「开始记录」后可「暂停记录」或「恢复记录」。关闭主窗口会保留记录状态和已经确认的识别请求，托盘仍可控制。通过托盘退出时，应用停止接收新请求，并等待正在取消的截图或识别完成清理。
- 「立即识别」用于单次识别。开启记录后，从主窗口或托盘打开目标列表，确认当前显示器或窗口。该操作使用已通过测试并保存的视觉模型，结果以简短摘要显示在主窗口。选择云端模型时，每次发送真实截图前均显示目标及接口地址并征求确认。测试截图可在首次开启记录前使用，暂停时两个入口均不可用。
- 暂停会关闭目标列表、取消在途请求并丢弃迟到结果。恢复后必须发起新请求。同一时间只允许一个请求，取帧和发送前均检查桌面、目标及隐私拦截条件。JPEG 仅保留在当前请求内存中，处理完成或取消后清空缓冲。云端服务可能已经收到暂停前发送的数据。
- 「设置 → 启动偏好」下的 Windows 登录启动与恢复上次记录状态可分别开启，默认均关闭。启动项只写入当前用户。恢复偏好保存在 `%LOCALAPPDATA%\TimeTrace\recording-preferences.json`，上次暂停会恢复为暂停。 [Windows 启动注册表说明](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys)

定时采样、已选屏幕和闲置判断见 [P1.4 定时采集与隐私拦截](p14-scheduled-capture.md)。单次识别的活动与来源入库见 [P1.6 结构化识别与活动分类](p16-structured-recognition.md)。

## 验证

```powershell
dotnet test TimeTrace.slnx -c Release --filter 'FullyQualifiedName~CaptureSessionTests|FullyQualifiedName~ModelConnectionTests'
```

- Release 构建 0 警告、0 错误，Windows 用户会话中的 60 项 xUnit 测试通过。
- WPF 检查退出码为 0，覆盖首次配置、设置重开、关窗后从托盘开始、暂停和恢复，以及退出取消在途请求并等待清理。
- 自动化回归覆盖暂停后禁止发起 JPEG 请求、传输迟到结果丢弃、关闭后禁止再进入记录状态及恢复偏好持久化。
- 在真实 Windows 会话中，从应用主窗口确认一个合成 WPF 窗口。WGC 取得该窗口的一帧，本机 Ollama 0.40.21 与 Gemma 3 4B 返回了活动摘要。第二次取帧期间暂停，成功取消且禁用了新识别。
- 云端请求及取消使用模拟接口验证。Windows 登录启动项的实际重新登录触发仍待实测。

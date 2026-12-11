# P1.4 定时采集与隐私拦截

## 使用

1. 在「设置 → 配置 AI 模型」中通过截图识别测试并保存模型。
2. 打开「设置 → 定时采集设置」，选择要采集的显示器并保存。采样间隔默认 120 秒，可设为 5–3600 秒。键鼠闲置阈值默认 300 秒，可设为 30–86400 秒。云端模式在「配置 AI 模型 → 截图识别 → 自定义云端」顶部勾选授权，再保存并确认接口。已测试的云端模型可在「定时采集设置」查看授权状态。
3. 选择「开始记录」。桌面处于可用且活跃状态时从当前画面采样，关闭主窗口后继续运行。通过主窗口或托盘暂停时，取消当前请求。

可同时选中多块屏幕。每轮只采集当前前台窗口所在的已选屏幕。前台在未选屏幕、无法可靠确认前台活动、取帧期间前台切换或命中排除规则时，跳过该轮识别。本机模式只向 Ollama 发送。选择云端模式时，勾选定时发送并确认实际接口地址、所选屏幕及识别上下文的范围。更换视觉模型配置或云端屏幕选择需要重新确认。 [Windows 显示器设备接口](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-enumdisplaydevicesw)

截图期间 Windows 会短暂显示系统捕获边框。无边框采集需要 Windows 应用包声明对应权限，并由用户在系统提示中授权。当前 Release 构建使用系统默认边框。 [Windows 无边框采集要求](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.isborderrequired)

锁屏、睡眠、会话断开或键鼠闲置时暂停采样。桌面可用且恢复输入后从当前画面重新开始，跳过的时段无补采。显示配置变化后等待稳定并重新核对设备标识，不把旧屏幕编号用于替代设备。取帧、发送和发布结果前复核隐私条件，原始 JPEG 处理后释放。

静态画面复查与慢模型下的待处理批次规则见 [P1.5 画面去重与有界队列](p15-capture-deduplication.md)。识别结果和来源入库见 [P1.6 结构化识别与活动分类](p16-structured-recognition.md)。

## 验证

```powershell
dotnet test TimeTrace.slnx -c Release --filter 'FullyQualifiedName~SamplingScheduleTests|FullyQualifiedName~CaptureTargetTests|FullyQualifiedName~CapturePrivacyTests'
```

- Release 构建 0 警告、0 错误，65 项 xUnit 测试全部通过，WPF 托盘和退出检查退出码为 0。新增覆盖 120 秒默认间隔、自定义间隔、闲置阈值、延迟和忙碌时跳过、恢复、旧偏好兼容、云端确认绑定以及显示器替换和歧义处理。
- Windows 会话枚举到两块可识别的显示器。其中一块的已保存选择正确读回。主窗口隐藏后，以 5 秒配置触发连续两轮，两轮均被该屏的合成排除窗口拦截。
- 将授权移到自定义云端配置后，临时设置复验了两个页签的风险提示、拒绝发送、授权保存与回读、撤回授权和更换显示器后失效。Release 构建、141 项 xUnit 测试及 WPF 冒烟通过，1 项凭据实测跳过。复验未上传真实截图或报告文字。
- 将模拟锁屏／解锁、休眠／唤醒消息送入应用的系统事件入口。暂停期间超过一个采样间隔无新采样，恢复后重新采样。实际整屏发送、闲置后的真实键鼠恢复、物理热插拔和真实锁屏或睡眠仍待 P1 连续采集实测。

# TimeTrace

TimeTrace 是 Windows 桌面活动记录与报告工具。产品范围、标签体系和验收标准见[开发需求](docs/development-requirements.md)。

当前开发阶段为 P0.4 Windows 状态与截图边界。启动程序会打开 WPF 主窗口。同一 Windows 用户在同一登录会话中再次启动 TimeTrace 时，会请求打开已有窗口。

关闭主窗口后，TimeTrace 继续驻留在任务栏通知区域。可以双击托盘图标，或右键选择「打开 TimeTrace」恢复窗口。选择「退出 TimeTrace」结束进程。如果任务栏上没有看到图标，可以查看通知区域的隐藏图标。

点击主窗口的「截取一帧」，从 Windows 系统选择器选择屏幕或单个窗口。TimeTrace 只从所选目标获取一帧，最长边缩放至 1600 像素以内并在内存中编码为 JPEG。界面显示尺寸和编码大小，随后清空编码缓存。取消后可以重新选择。截图不写入文件、不上传，此操作由按钮触发。

主窗口显示桌面可用性、前台进程名、无输入秒数、显示器数量与最近一次会话、电源或显示变化。进程名和空闲时间仅用于当前状态展示。锁屏、睡眠、会话断开或输入桌面不可访问时，应用暂停截图入口并取消等待中的请求。截图期间检测到显示器数量、显示配置或缩放变化时，当前选择失效。如果 Windows 选择器仍显示旧的屏幕预览，请先点「取消」。选择器关闭后才可以重新截图，旧选择的返回结果会被丢弃。

## Windows 开发环境

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。仓库的 `global.json` 选择稳定版 .NET 10.0 SDK。首次恢复测试依赖需要访问 NuGet。

在仓库根目录运行：

```powershell
dotnet restore TimeTrace.slnx
dotnet build TimeTrace.slnx --configuration Release --no-restore
dotnet test TimeTrace.slnx --configuration Release --no-build
dotnet run --project src/TimeTrace.Desktop --configuration Release --no-build
```

自动检查 WPF 窗口的加载、关闭到托盘、恢复和退出：

```powershell
$app = Start-Process -FilePath 'src/TimeTrace.Desktop/bin/Release/net10.0-windows10.0.19041.0/TimeTrace.Desktop.exe' -ArgumentList '--smoke-test' -WindowStyle Hidden -Wait -PassThru
$app.ExitCode
```

退出码 `0` 代表窗口和托盘菜单的生命周期检查通过。[Windows CI](.github/workflows/windows-ci.yml) 在 GitHub 的推送和拉取请求上执行还原、构建、测试与托盘检查。

## Windows 桌面实测

自动化测试覆盖会话锁定、睡眠与唤醒、会话重连、显示消息处理，以及空闲计数回绕。下列实测用真实 Windows 会话和没有敏感内容的画面执行。外接显示器和不同缩放的用例依赖可用设备。

| 场景 | 验收操作 | 预期 |
| --- | --- | --- |
| 选择单块显示器 | 点「截取一帧」，选择一块显示器 | 显示 JPEG 尺寸，取帧只使用所选目标 |
| 锁屏重试 | 打开系统选择器，锁屏后解锁 | 原请求取消，桌面恢复可用后可以重新截图 |
| 睡眠唤醒 | 打开系统选择器后让 Windows 睡眠，再唤醒并解锁 | 原请求取消，不会在唤醒后继续旧请求；可以手动发起新的截图 |
| 热插拔与不同缩放 | 选择器打开时接入或断开外接屏；将应用移到缩放比例不同的屏幕 | 显示器数量或系统事件更新，旧选择器打开期间截图按钮保持禁用。关闭旧选择器后可重新选择，旧结果不会开始取帧 |

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `TimeTrace.Desktop` | WPF 窗口、托盘菜单和应用生命周期，引用其他四个模块 |
| `TimeTrace.Core` | 活动、标签及报告的业务规则 |
| `TimeTrace.Windows` | Windows 单实例激活、系统截图、内存编码以及会话、输入和显示状态检测 |
| `TimeTrace.Models` | 本机与云端模型接入 |
| `TimeTrace.Storage` | 本地数据存储与迁移 |
| `TimeTrace.Tests` | xUnit 测试，验证模块加载、单实例生命周期、JPEG 编码及 Windows 状态转换 |

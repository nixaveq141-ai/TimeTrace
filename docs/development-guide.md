# TimeTrace 开发指南

## Windows 开发环境

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。仓库的 `global.json` 选择稳定版 .NET 10.0 SDK。首次恢复测试依赖需要访问 NuGet。

在仓库根目录运行：

```powershell
dotnet restore TimeTrace.slnx
dotnet build TimeTrace.slnx --configuration Release --no-restore
dotnet test TimeTrace.slnx --configuration Release --no-build
dotnet run --project src/TimeTrace.Desktop --configuration Release --no-build
```

运行 WPF 首次配置、设置重开、托盘记录控制和退出取消检查。

```powershell
$app = Start-Process -FilePath 'src/TimeTrace.Desktop/bin/Release/net10.0-windows10.0.19041.0/TimeTrace.Desktop.exe' -ArgumentList '--smoke-test' -WindowStyle Hidden -Wait -PassThru
$app.ExitCode
```

退出码 `0` 代表窗口和托盘菜单的生命周期检查通过。[Windows CI](../.github/workflows/windows-ci.yml) 在 GitHub 的推送和拉取请求上执行还原、构建、测试与托盘检查。

## Windows 桌面实测

自动化测试覆盖会话锁定、睡眠与唤醒、会话重连、显示消息处理，以及空闲计数回绕。下列实测用真实 Windows 会话和没有敏感内容的画面执行。外接显示器和不同缩放的用例依赖可用设备。

| 场景 | 验收操作 | 预期 |
| --- | --- | --- |
| 核对截图来源 | 在两块屏幕分别显示不同颜色和编号的合成标记，轮流选择目标，用本机测试端点检查画面 | 每帧只出现所选屏幕的标记，JPEG 尺寸仅辅助核验 |
| 锁屏重试 | 打开 TimeTrace 目标列表，锁屏后解锁 | 旧列表关闭，桌面恢复可用后可以重新选择和截图 |
| 睡眠唤醒 | 打开目标列表后让 Windows 睡眠，再唤醒并解锁 | 旧列表关闭，桌面恢复可用后可以手动发起新的截图 |
| 热插拔与不同缩放 | 目标列表打开时接入或断开外接屏；将应用移到缩放比例不同的屏幕 | 显示器数量或系统事件更新，旧列表关闭。显示配置稳定后重新打开时只列出当前目标，旧选择无法开始取帧 |
| 排除应用与多屏 | 使用空白测试窗口，保存该应用的可执行文件名，再依次选择该窗口、所在屏幕和另一块屏幕。将测试窗口移到两屏交界，再分别检查两屏 | 排除窗口和有重叠的屏幕均提示「隐私拦截」，没有重叠且状态可核实的屏幕可以继续截图 |
| 在途排除 | 用无敏感内容的测试窗口，在取帧前及模型请求发送前分别进入目标屏幕，检查本机模拟服务的请求记录 | 命中时没有图片请求。暂停和恢复后，已取消请求不能再次发送或写入结果 |
| 托盘全屏保护 | 启用定时截图，将主窗口收进托盘。用同一游戏场景分别测试 TimeTrace 完全退出、托盘记录和全屏保护，覆盖独占全屏、无边框全屏及普通窗口，并对照至少两个采样周期的帧时间 | 全屏期间无新定时截图或视觉识别请求，切入时取消在途采样，退出后恢复。对照帧时间及 TimeTrace、Ollama 的 GPU 活动 |
| 长时间运行 | 连续运行 8 小时，每分钟记录 TimeTrace 与受管 Ollama 的工作集、CPU 和请求次数，包含断网、睡眠恢复和模型超时 | 记录平均值和峰值，核对内存和队列没有持续增长，恢复后能正常识别和生成报告 |
| 跨午夜采集 | 其他实机用例完成后，在专用测试桌面连续采集直到本地日期切换，并核对午夜两侧的时间线与日报 | 记录归属正确，活动与统计没有漏记或因午夜重复 |

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `TimeTrace.Desktop` | WPF 窗口、托盘菜单和应用生命周期，引用其他四个模块 |
| `TimeTrace.Core` | 采集会话状态，以及活动、标签和报告的业务规则 |
| `TimeTrace.Windows` | 单实例激活、登录启动项、系统截图、隐私拦截、内存编码及桌面状态检测 |
| `TimeTrace.Models` | Ollama 模型发现、本机／云端能力测试、单次截图识别和报告主题编排 |
| `TimeTrace.Storage` | 排除规则、模型配置、启动偏好，以及 SQLite 采集事件、活动和报告存储 |
| `TimeTrace.Tests` | xUnit 测试，验证模块加载、单实例生命周期、JPEG 编码及 Windows 状态转换 |

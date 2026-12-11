# TimeTrace

TimeTrace 是 Windows 桌面活动记录与报告工具。产品范围、标签体系和验收标准见[开发需求](docs/development-requirements.md)。

项目采用 [MIT 许可证](LICENSE)。

Windows 安装包通过 [GitHub Releases](https://github.com/nixaveq141-ai/TimeTrace/releases) 分发。安装与首次使用见[快速上手](docs/quick-start.md)，发布验证见 [P3 发布验收](docs/p3-release-acceptance.md)，数据保存和外发规则见[隐私说明](docs/privacy.md)。

SQLite 支持保存采集事件和活动时段，并按归属与状态筛选活动。技术验证和复现命令见 [P0.6 本机模型验证](docs/p06-local-model-validation.md)、[P0.7 云端接口验证](docs/p07-cloud-validation.md)、[P0.8 SQLite 与 Windows 凭据验证](docs/p08-storage-validation.md)和 [P1.1 活动数据模型](docs/p11-activity-data.md)。

启动程序会打开 WPF 主窗口。左侧导航提供今日概览、活动时间线、生成报告、报告历史和设置。 [P2.5 UI 重构](docs/p25-ui-redesign.md)同一 Windows 用户在同一登录会话中再次启动 TimeTrace 时，会请求打开已有窗口。

首次启动可分别配置截图识别和报告生成，也可以暂时跳过。在「设置 → 配置 AI 模型」可一键配置本机 Ollama，直接复用或下载模型、测试并保存当前页。也可手动选择 Ollama 或自定义云端接口。两项测试各自使用合成图片或示例活动文字。 [P1.2 配置与验证](docs/p12-model-settings.md)

主窗口和托盘均可开始、暂停、恢复记录。关闭主窗口后，TimeTrace 继续驻留在任务栏通知区域。右键托盘可查看记录状态、立即识别、恢复窗口或退出。首次默认关闭 Windows 登录启动和记录状态恢复，可在「设置 → 启动偏好」中开启。 [P1.3 操作与验证](docs/p13-recording-state.md)

在「设置 → 定时采集设置」可同时选择多块显示器，并保存采样间隔和闲置阈值。每轮只采集前台窗口所在的已选屏幕。经测试的截图识别模型可在主窗口关闭后运行定时采集，默认 120 秒采一次。锁屏、睡眠及闲置会暂停采集，排除规则会拦截受影响的画面。定时向云端发送真实截图需要单独确认。 [P1.4 操作与验证](docs/p14-scheduled-capture.md)

定时采样会跳过相似画面的识别，静态画面每 10 分钟获得一次复查机会。模型处理较慢时，待处理画面仅保留最新一批。 [P1.5 去重与有界队列](docs/p15-capture-deduplication.md)

立即识别与定时采样会将主要归属、动作标签、观察摘要、判断依据和来源写入本地活动库。证据不足时标为待确认，模型失败时保留可用的应用和时间信息。 [P1.6 结构化识别与活动分类](docs/p16-structured-recognition.md)

展开「按日查看时长」可查看工作、学习、娱乐／生活和其他的估算时长，以及暂停、闲置、休眠和归属未知等覆盖状态。跨午夜的时段按本地自然日分开统计。 [P1.7 时段划分与统计](docs/p17-timeline-statistics.md)

打开「活动时间线」可按日期浏览、搜索摘要，并按归属、动作、来源或待确认状态筛选。支持补录线下活动、编辑和删除原始记录，保存后自动刷新日统计。 [P1.8 统一活动时间线与人工修订](docs/p18-activity-timeline.md)

主窗口的「今日概览」显示采集状态、截至当前的分类时长、待确认和未覆盖时长。可以直接打开今日时间线或筛选待确认记录。 [P1.9 今日概览](docs/p19-today-overview.md)

点击「生成报告」可先按日报、周报、月报或自定义时段核对活动依据和分类时长，并组合归属、动作及待确认筛选。可用工作汇报、学习复盘或时间分布模板生成 AI 报告或本地事实汇总，按编号核对来源。 [P2.1 报告依据预览](docs/p21-report-preview.md) · [P2.2 报告模板与生成](docs/p22-report-generation.md)

点击「测试截图」并确认一块显示器或一个窗口，界面会显示 JPEG 尺寸与编码大小。开启记录后，也可选择「立即识别」，使用已通过测试的视觉模型生成一次摘要。云端识别会在发送真实截图前显示目标地址并要求确认。暂停会取消在途任务，恢复后可发起新的请求。

主窗口显示桌面可用性、前台进程名、无输入秒数、显示器数量与最近一次会话、电源或显示变化。进程名和空闲时间仅用于当前状态展示。锁屏、睡眠、会话断开或输入桌面不可访问时，应用关闭目标列表并取消等待中的请求。检测到显示器数量、显示配置或缩放变化时，应用清空旧选择，短暂禁用截图，显示配置稳定后重新枚举目标。

点击「报告历史」查看本机保存的成稿、生成状态和活动依据。可定位原活动，在同一任务中重试失败或中断的生成。历史报告支持编辑标题和正文、复制、导出 Markdown／TXT、查找和删除。重新生成可另存一份。 [P2.3 报告历史](docs/p23-report-history.md) · [P2.4 报告管理](docs/p24-report-management.md)

P2 四种周期、本地事实汇总、本机 AI 和硅基流动云端报告已使用同一套合成活动验收，核对了引用和失败恢复。 [P2 报告闭环验收](docs/p2-report-acceptance.md)

## 排除应用

在侧栏点击「设置」，展开「排除应用」，每行填写一个可执行文件名，例如 `notepad.exe`，再点「保存排除规则」。名称忽略大小写，`.exe` 后缀可省略。保存空列表可清除规则。规则保存在当前 Windows 用户的 `%LOCALAPPDATA%\TimeTrace\excluded-applications.txt`，重启后重新加载。规则无法读取或最近修改尚未保存时，截图入口会禁用。

排除应用的窗口与选中的显示器或窗口重叠时，TimeTrace 跳过整帧。完全落在另一块屏幕的静止窗口不会拦截当前屏幕；跨两块屏幕的窗口会拦截两块屏。窗口部分重叠或被其他窗口盖住时，仍采用保守拦截。取帧前后检查窗口范围，截图期间检测到排除应用发生相关窗口变化时丢弃当前请求。窗口范围或进程身份无法核实时，也可能安全跳过。此阶段的验证覆盖 Win32 顶层窗口和应用窗口的常见生命周期。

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

退出码 `0` 代表窗口和托盘菜单的生命周期检查通过。[Windows CI](.github/workflows/windows-ci.yml) 在 GitHub 的推送和拉取请求上执行还原、构建、测试与托盘检查。

## Windows 桌面实测

自动化测试覆盖会话锁定、睡眠与唤醒、会话重连、显示消息处理，以及空闲计数回绕。下列实测用真实 Windows 会话和没有敏感内容的画面执行。外接显示器和不同缩放的用例依赖可用设备。

| 场景 | 验收操作 | 预期 |
| --- | --- | --- |
| 选择单块显示器 | 点「测试截图」，选择一块显示器 | 显示 JPEG 尺寸，取帧只使用所选目标 |
| 锁屏重试 | 打开 TimeTrace 目标列表，锁屏后解锁 | 旧列表关闭，桌面恢复可用后可以重新选择和截图 |
| 睡眠唤醒 | 打开目标列表后让 Windows 睡眠，再唤醒并解锁 | 旧列表关闭，桌面恢复可用后可以手动发起新的截图 |
| 热插拔与不同缩放 | 目标列表打开时接入或断开外接屏；将应用移到缩放比例不同的屏幕 | 显示器数量或系统事件更新，旧列表关闭。显示配置稳定后重新打开时只列出当前目标，旧选择无法开始取帧 |
| 排除应用与多屏 | 使用空白测试窗口，保存该应用的可执行文件名，再依次选择该窗口、所在屏幕和另一块屏幕。将测试窗口移到两屏交界，再分别检查两屏 | 排除窗口和有重叠的屏幕均提示「隐私拦截」，没有重叠且状态可核实的屏幕可以继续截图 |

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `TimeTrace.Desktop` | WPF 窗口、托盘菜单和应用生命周期，引用其他四个模块 |
| `TimeTrace.Core` | 采集会话状态，以及活动、标签和报告的业务规则 |
| `TimeTrace.Windows` | 单实例激活、登录启动项、系统截图、隐私拦截、内存编码及桌面状态检测 |
| `TimeTrace.Models` | Ollama 模型发现、本机／云端能力测试、单次截图识别和报告主题编排 |
| `TimeTrace.Storage` | 排除规则、模型配置、启动偏好，以及 SQLite 采集事件、活动和报告存储 |
| `TimeTrace.Tests` | xUnit 测试，验证模块加载、单实例生命周期、JPEG 编码及 Windows 状态转换 |

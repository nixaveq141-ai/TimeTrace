# TimeTrace

TimeTrace 是 Windows 桌面活动记录与报告工具。产品范围、标签体系和验收标准见[开发需求](docs/development-requirements.md)。

当前阶段为 P0.2 窗口与托盘。启动程序会打开 WPF 主窗口。同一 Windows 用户在同一登录会话中再次启动 TimeTrace 时，会请求打开已有窗口。

关闭主窗口后，TimeTrace 继续驻留在任务栏通知区域。可以双击托盘图标，或右键选择「打开 TimeTrace」恢复窗口。选择「退出 TimeTrace」结束进程。如果任务栏上没有看到图标，可以查看通知区域的隐藏图标。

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
$app = Start-Process -FilePath 'src/TimeTrace.Desktop/bin/Release/net10.0-windows/TimeTrace.Desktop.exe' -ArgumentList '--smoke-test' -WindowStyle Hidden -Wait -PassThru
$app.ExitCode
```

退出码 `0` 代表窗口和托盘菜单的生命周期检查通过。[Windows CI](.github/workflows/windows-ci.yml) 在 GitHub 的推送和拉取请求上执行还原、构建、测试与托盘检查。

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `TimeTrace.Desktop` | WPF 窗口、托盘菜单和应用生命周期，引用其他四个模块 |
| `TimeTrace.Core` | 活动、标签及报告的业务规则 |
| `TimeTrace.Windows` | Windows 单实例激活，以及后续的会话、前台应用和屏幕采集接入 |
| `TimeTrace.Models` | 本机与云端模型接入 |
| `TimeTrace.Storage` | 本地数据存储与迁移 |
| `TimeTrace.Tests` | xUnit 测试，验证模块加载、重复启动请求与单实例所有权释放 |

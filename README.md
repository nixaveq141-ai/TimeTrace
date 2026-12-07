# TimeTrace

TimeTrace 是 Windows 桌面活动记录与报告工具。产品范围、标签体系和验收标准见[开发需求](docs/development-requirements.md)。

当前阶段为 P0.1 工程骨架。启动程序可以打开 WPF 主窗口。后续步骤将接入托盘、截图、模型和存储。

## Windows 开发环境

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。仓库的 `global.json` 选择稳定版 .NET 10.0 SDK。首次恢复测试依赖需要访问 NuGet。

在仓库根目录运行：

```powershell
dotnet restore TimeTrace.slnx
dotnet build TimeTrace.slnx --configuration Release --no-restore
dotnet test TimeTrace.slnx --configuration Release --no-build
dotnet run --project src/TimeTrace.Desktop --configuration Release --no-build
```

自动检查 WPF 是否能加载主窗口并退出：

```powershell
$app = Start-Process -FilePath 'src/TimeTrace.Desktop/bin/Release/net10.0-windows/TimeTrace.Desktop.exe' -ArgumentList '--smoke-test' -WindowStyle Hidden -Wait -PassThru
$app.ExitCode
```

退出码 `0` 代表窗口已完成加载。[Windows CI](.github/workflows/windows-ci.yml) 在 GitHub 的推送和拉取请求上执行相同的还原、构建、测试与启动检查。

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `TimeTrace.Desktop` | WPF 窗口和应用启动，引用其他四个模块 |
| `TimeTrace.Core` | 活动、标签及报告的业务规则 |
| `TimeTrace.Windows` | Windows 会话、前台应用和屏幕采集接入 |
| `TimeTrace.Models` | 本机与云端模型接入 |
| `TimeTrace.Storage` | 本地数据存储与迁移 |
| `TimeTrace.Tests` | xUnit 测试，当前验证桌面项目能加载各模块 |

# P3 发布验收

2026-12-11 用户确认 P2.5 验收通过。P3 以 Windows 11 x64 自包含安装包作为内部候选，版本号从 0.1.0 开始。正式签名和公开分发另行验收。

## 构建安装包

在仓库根目录使用与 `global.json` 匹配的 .NET SDK 和 Inno Setup 6.7 编译器。新版安装器要求管理员权限，默认安装到 Program Files。各 Windows 用户的历史、设置和凭据仍保存在各自的用户范围。卸载默认保留记录、配置和凭据。

```powershell
./tools/New-WindowsInstaller.ps1 -Version 0.1.1 -Compiler 'C:\Tools\Inno Setup 6\ISCC.exe'
```

脚本输出安装包及 SHA-256。参见[快速上手](quick-start.md)和[隐私说明](privacy.md)。 [Inno Setup 下载](https://jrsoftware.org/isdl.php)

签名构建需要在当前 Windows 用户证书存储中配置代码签名证书及其私钥，并安装 Windows SDK 的 SignTool。向构建脚本传入 `-SigningCertificateThumbprint` 和 `-SignTool` 路径。脚本会给安装包添加 SHA-256 Authenticode 签名和时间戳，验证通过后输出签名成品的 SHA-256。 [Microsoft SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/using-signtool-to-sign-a-file)

### GitHub 更新提醒

正式发布仓库是 [nixaveq141-ai/TimeTrace](https://github.com/nixaveq141-ai/TimeTrace)。本机构建时传入仓库名称。GitHub Actions 中也可沿用默认的 `GITHUB_REPOSITORY` 环境变量。

```powershell
./tools/New-WindowsInstaller.ps1 -Version 0.1.2 -GitHubRepository 'nixaveq141-ai/TimeTrace' -Compiler 'C:\Tools\Inno Setup 6\ISCC.exe'
```

发布正式 Release，标签使用 `v0.1.2`，上传 `TimeTrace-0.1.2-win-x64-Setup.exe`。标签、构建版本和附件文件名必须对应。应用只检查指定仓库的最新正式版。发现较新的 Windows x64 安装包后，弹窗显示版本号和 Release 正文，点击「前往发布页更新」打开该版本的官方页面。安装由用户发起。构建未指定仓库时，「软件更新」显示未配置。 [GitHub Releases API](https://docs.github.com/en/rest/releases/releases#get-the-latest-release)

正式仓库的版本检测依次使用 TimeTrace 官网、GitHub API、jsDelivr 默认节点、Fastly 节点和 Gcore 节点。每个来源最多尝试 4 秒。官网没有更高版本时会继续向 GitHub 核对，防止静态公告落后；GitHub 故障时再尝试 CDN。更新按钮始终指向该版本的 GitHub Release。

每次发布正式 Release 并确认安装包已上传后，更新 [官网版本清单](homepage/update.json) 的 `tag_name`、`body` 和 `assets`。运行 `node tools/Sync-HomepageRelease.mjs` 生成首页的版本与更新说明，再运行 `node tools/Sync-HomepageRelease.mjs --check` 确认同步。将清单和生成的首页一同提交并推送到 `main`。Cloudflare Pages 沿用现有构建配置。浏览器直接显示 HTML 中的版本说明，桌面端仍读取版本清单。CDN 的清单可能因缓存稍晚更新。

已验证构建可嵌入版本及仓库配置，模拟 Release 返回时只接受有对应安装包的较新正式版本。Release 构建、153 项 xUnit 及 WPF 冒烟通过。2026-12-11 发布 v0.1.2，匿名访问最新正式 Release 接口可读到安装包，公开下载链接返回 HTTP 200。已有 0.1.2 客户端的真实更新提示随下一正式版复验。 [v0.1.2 发布页](https://github.com/nixaveq141-ai/TimeTrace/releases/tag/v0.1.2)

已构建 0.1.2 自包含安装包，隔离目录中从 0.1.1 升级后核对了随包 MIT 许可证、正式 GitHub 仓库元数据、WPF 冒烟和卸载。安装包 SHA-256 为 `35E4D1088813F0539A8DDC7A9801AE86D450CC4A5EFF12E74684EFC82B5D3426`。

2026-12-12 发布 0.1.3。使用独立输出目录重新构建后，应用程序与程序集文件版本均为 0.1.3.0。153 项 xUnit 测试、发布载荷 WPF 冒烟、匿名 Release 查询和公开下载检查通过。安装包 SHA-256 为 `9CC9706CAEC35FBC49448D7C94818717A6A75D7FC26354D6FAE66975CC420117`。 [v0.1.3 发布页](https://github.com/nixaveq141-ai/TimeTrace/releases/tag/v0.1.3)

2026-12-12 发布 0.1.4，包含 Ollama 安装包与推荐模型的低速切源。基于 `a3fe347` 生成自包含 Windows 11 x64 安装包。158 项 xUnit 通过、1 项凭据实测跳过，发布载荷 WPF 冒烟通过。匿名下载返回 HTTP 200，GitHub 文件摘要与本地 SHA-256 `0C36E3D70139ED5F7A0A05368CA200E4F9665448E9C013C87D688B0049292100` 一致。安装阶段由 Inno Setup 请求管理员授权，安装包未签名。实际多 GB 下载和新装后的推理仍待复验。 [v0.1.4 发布页](https://github.com/nixaveq141-ai/TimeTrace/releases/tag/v0.1.4)

## 长时间运行

长时运行记录 Windows 构建、显示器、模型配置、采样间隔、任务数和进程内存走势。真实跨午夜的采集放在最后验收。

## 候选版验证与待办

| 项目 | 实测结果 |
| --- | --- |
| 构建与应用回归 | Release 构建 0 错误、0 警告。启用合成凭据后 142 项 xUnit 全通过 |
| 候选安装包 | Windows 11 x64，自包含 0.1.0。SHA-256 为 `C27ED51383189A317683D1004EA144F0B05E10536BD9147DFCABC1116CAFF963` |
| 同机隔离目录安装 | Windows 构建 26300。空目录全新安装及 WPF 首次启动冒烟通过，确认包内带运行时和随包说明 |
| 同机隔离目录升级 | 从使用上一工作构建的 0.0.9 安装测试包升级到 0.1.0。版本登记、启动及卸载通过。当前用户已有的三份数据文件在升级及卸载前后哈希一致 |
| 同机隔离目录卸载 | 安装目录的程序和卸载登记清除，应用数据保留。交互式数据目录提示留待人工核对 |
| SQLite 旧库迁移与界面回读 | 迁移临时 v1 数据库至 v8，SQLite 完整性检查通过。WPF 报告历史可读取旧正文及对应的活动摘要。旧引用缺少编号时沿用无编号状态 |
| 0.1.1 修复候选 | 修复未保存引用编号的旧报告缺少活动摘要的问题。Release 构建、142 项 xUnit、隔离目录 0.1.0 升级至 0.1.1、安装后 WPF 冒烟和静默卸载通过。SHA-256 为 `2B721573B31FF20D1FFF20035E233CFF4177E28F8D725A3FD90FC7019E58CA81` |

正式发布仍需在干净 Windows 环境做独立复验及核对交互卸载。长时真实采集需使用可工作的视觉模型和专用测试桌面，最后运行跨午夜用例。当前安装包无发布者签名，正式签名待确认。

v0.1.5 修复安装器入口的管理员权限声明，生成后、签名前更新外层 PE 清单。Windows 在非提权进程直接启动安装包时返回 740。升级目录优先读取已登记路径，找不到时可识别固定磁盘上的常规安装目录。无安装登记的本机路径探测选中 D 盘旧版目录，探测在写入应用文件之前退出。158 项测试通过、1 项跳过，自包含载荷启动通过。
v0.1.5 安装包已公开发布，下载返回 HTTP 200，GitHub 摘要与本地 SHA-256 一致。安装包未签名。 [v0.1.5 发布页](https://github.com/nixaveq141-ai/TimeTrace/releases/tag/v0.1.5)

v0.2.0 已公开发布。基于 0fb6d48，最近一轮 179 项测试通过、1 项凭据测试跳过。自包含载荷启动和安装器管理员权限验证通过，匿名下载 HTTP 200，文件未签名。SHA-256：FA491E11CCB0A3D964AE47571FF37A9909961800C45898933D05259A953FDA0F。真实跨午夜连续采集仍待实测。 [v0.2.0 发布页](https://github.com/nixaveq141-ai/TimeTrace/releases/tag/v0.2.0)

## 当前发布流程与发布历史

官网通过 Cloudflare 从 GitHub 部署页面。安装包可独立部署到自有服务器，在 `https://sync.puearill.top/downloads/` 提供版本化的安装包和同名 `.sha256` 文件。上线前从公开地址下载并核对发布时的 SHA-256，再将官网版本清单中的 `direct_download` 设为 `true` 并运行 `node tools/Sync-HomepageRelease.mjs`，一次生成所有官网入口。新版本客户端的更新按钮打开官网；已安装的旧客户端在升级前仍使用原入口。

Windows release candidate 工作流接受版本号和是否发布。只读构建任务运行 Release 测试，验证 Inno Setup 编译工具的签名，构建自包含安装包，并在隔离 Windows 运行器中检查全新安装和从公开的 v1.0.0 升级。升级后核对合成 SQLite、模型和采集配置的哈希，并使用已安装的应用程序集读取样本。独立发布任务仅在明确选择发布后运行，复核安装包 SHA-256、测试提交和版本，确认标签指向该提交后再创建 Release。

安装器预填已检测到的机器级安装目录，并检查最终路径是否位于本地固定盘、是否指向盘符根目录或包含重解析点。Windows 启动安装包时请求管理员权限，安装完成后从开始菜单打开应用。标准用户使用另一个管理员账号的授权流程和卸载提示仍须在干净 Windows 上验证。 [GitHub CLI 发布选项](https://cli.github.com/manual/gh_release_create)

阶段 D 本地用官网公布的 SHA-256 核验 Inno Setup 6.7.4 工具，编译了未发布的 Windows x64 测试安装包。自包含载荷读回合成 SQLite 和设置，WPF 冒烟退出码为 0。Release 209 项通过、1 项凭据实测跳过。此轮未触发现有本机安装的升级或卸载。 [Inno Setup 编译工具校验值](https://github.com/jrsoftware/issrc/releases/expanded_assets/is-6_7_4)

阶段 D 的 GitHub 候选运行验证了 `3b1a727` 上的预发布候选安装包。Windows 隔离新装、公开 v1.0.0 升级、安装后 WPF 冒烟、合成历史与配置的哈希及已安装程序集读回均通过。Release 209 项通过、1 项跳过。安装包 SHA-256 为 `6B504E4A955AC600F171AF8690C2ECFF5F90460D19F2618375FCA4DD4ED5601F`。发布任务跳过，交互式跨账号提权未覆盖。 [候选运行](https://github.com/nixaveq141-ai/TimeTrace/actions/runs/52080723108)
v1.0.0 已公开发布。GitHub Actions 51921726450 的 Release 测试、全新安装、v0.2.0 升级及模拟用户数据哈希保留检查通过。公开下载 HTTP 200，GitHub 安装包摘要与 SHA-256 附件一致。安装包未签名。SHA-256 e776957a2442543e8f94d3709f139541d1f047e6140f6e8d5d0d2668a4388bec。
v1.0.1 已公开发布。GitHub Actions 51922864032 的 Release 测试、全新安装、v1.0.0 升级和模拟用户数据哈希保留检查通过。公开下载 HTTP 200，GitHub 安装包摘要与 SHA-256 附件一致。安装包未签名。SHA-256 afa01bbdaa1d89dfd6c766a85fae06af3f02bd072f2bbaefc3e7afe6087527b9。

v1.1.0 已正式发布。Release 测试、隔离新装及 v1.0.0 升级通过。公开安装包 SHA-256 与校验附件一致。 [发布运行](https://github.com/nixaveq141-ai/TimeTrace/actions/runs/52205449085) [v1.1.0 发布说明](releases/v1.1.0.md)

本机复现 v1.1.0 回退到 C 盘的问题。机器级卸载记录和应用文件均指向 D 盘，原版路径检查返回 1，D 盘根目录和原安装目录均允许普通用户修改。后续安装器将识别与权限验证分开，显示检测到的原安装目录，权限不合格时在目录页提示并阻止覆盖。发布工作流增加了旧版自定义目录权限被放宽时的静默升级回归检查，验证升级退出、默认目录未生成副本以及旧版仍可启动。

v1.1.1 发布流程从最终安装包的 EXE 提取 Windows 应用清单，要求执行级别为 `requireAdministrator`。验证失败会中止发布。 [v1.1.1 发布说明](releases/v1.1.1.md)

v1.1.1 已公开发布。Release 测试 210 项通过、1 项跳过。工作流验证了管理员声明、全新安装、自定义目录从 v1.0.0 升级、权限不合格时阻止升级，以及合成数据保留与读回。公开下载的 SHA-256 为 `b0ceab79714afa17a35661e9337c6c11b4ee13d96521eb9b228e79c3afb54414`，与 GitHub 摘要及校验附件一致。本机通过非提升进程直接启动公开成品，Windows 返回 740。官网当前使用 GitHub Release 下载，跨账号交互式 UAC 仍待实机验证。 [发布运行](https://github.com/nixaveq141-ai/TimeTrace/actions/runs/52212893464)

后续安装器允许本地固定盘的普通目录用于新装和原地升级。取消 v1.1.0 之前的阶段 D 变更引入的目录 ACL 限制，保留管理员授权、盘符根目录和重解析点检查。发布工作流改用 Windows 运行器的临时目录验证新装和升级。本机路径脚本接受 D 盘原路径及不存在的候选目录，拒绝盘符根目录、UNC 路径和系统兼容性联接点。使用缓存测试载荷通过 Inno 编译，完整安装和升级验证随下一版发布执行。

v1.1.2 已公开发布。发布工作流通过 Release 测试、普通目录新装和从 v1.0.0 原地升级，升级后合成历史及设置读回通过。公开安装包 SHA-256 为 `00df8bc85dda83f8aca08408609f6ea47ed1607293163aac0ec2230d7cc19124`，与 GitHub 摘要及校验附件一致。非提权进程直接启动公开成品时，Windows 返回 740。 [发布运行](https://github.com/nixaveq141-ai/TimeTrace/actions/runs/52217116597)

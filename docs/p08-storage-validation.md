# P0.8 SQLite 与 Windows 凭据验证

## 存储约定

- 活动与标签关联、报告与其来源关联分别在一个事务中写入。记录 ID 作为稳定写入键，重复提交保留已有记录。活动和报告的时间保存为 UTC 刻度，并另存时区。
- 报告来源保存原活动 ID 及引用时的修订版本。活动删除后，报告正文和历史 ID 保留，当前活动外键置空，界面可据此标记失效引用。
- SQLite 打开时启用外键。升级通过事务更新结构和 `user_version`。P0.8 的 v1 样本作为历史基线，v2 新增活动修订版本和报告来源的引用版本。升级失败保留旧结构与版本，未知的新版库直接拒绝打开。 [Microsoft.Data.Sqlite 事务](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions)
- API 密钥由 Windows 凭据管理器按 `TimeTrace/<配置 ID>` 保存到当前用户的本机凭据集。存储模块的 SQLite 写入接口只接受活动和报告数据。 [Windows 通用凭据](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw)

## 复现

```powershell
dotnet test TimeTrace.slnx -c Release
$env:TIMETRACE_TEST_WINDOWS_CREDENTIALS = '1'
try {
    dotnet test TimeTrace.slnx -c Release --filter FullyQualifiedName~WindowsCredentialStoreTests
} finally {
    Remove-Item Env:TIMETRACE_TEST_WINDOWS_CREDENTIALS -ErrorAction SilentlyContinue
}
```

凭据测试需要 Windows 交互式用户会话，仅写入随机命名的合成值，测试结束后删除。SQLite 回归使用临时数据库，覆盖数据重开、并发去重、写入中途失败回滚、删除来源、有数据的旧库升级、迁移失败和新版库保护。

## 2026-12-08 验证结果

- Release 构建 0 警告、0 错误。36 项 xUnit 测试全部通过，包含 7 项 SQLite 回归和 1 项 Windows 凭据管理器实测。WPF 生命周期检查退出码为 0。
- 跨进程复核通过。第一个进程写入合成活动、标签关联、日报及来源后退出，第二个进程打开同一数据库并核对读回的标签、日报正文和来源修订版本。
- SQLite 使用 `Microsoft.Data.Sqlite.Core` 10.0.9 搭配 `SQLitePCLRaw.bundle_e_sqlite3` 3.0.5。完整 NuGet 依赖审计未报告警告。最初使用的默认组合引入了有已知漏洞的旧版原生 SQLite 依赖。 [NuGet 安全公告](https://github.com/advisories/GHSA-2m69-gcr7-jv3q)
- 迁移逐条执行 DDL，在每个版本的所有语句通过后更新 `user_version`。通过故意缺失 v1 来源表的样本验证，即使前一条 DDL 已执行，后续失败也会回滚前序结构修改并保留版本号。

P0.8 验证存储层和凭据层。活动字段基线见 [P1.1 活动数据模型](p11-activity-data.md)，SQLite v4 的识别证据和来源关联见 [P1.6 结构化识别与活动分类](p16-structured-recognition.md)。模型凭据接入和设置文件见 [P1.2 首次配置与 AI 模型设置](p12-model-settings.md)。

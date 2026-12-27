<div align="center">
  <img src="docs/homepage/icon.png" width="112" height="112" alt="TimeTrace 图标">
  <h1>TimeTrace</h1>
  <p><strong>看见时间的去向。</strong></p>
  <p>记录每天做过的事，回看工作和学习的时间分布，<br>把自己的活动记录整理成可编辑的日报、周报和月报。</p>
  <p>
    <a href="https://github.com/nixaveq141-ai/TimeTrace/releases/latest"><img src="https://img.shields.io/github/v/release/nixaveq141-ai/TimeTrace?label=Release&amp;color=0d655d" alt="最新正式版"></a>
    <a href="https://github.com/nixaveq141-ai/TimeTrace/releases/latest"><img src="https://img.shields.io/badge/Windows-11%20x64-0d655d" alt="支持 Windows 11 x64"></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MITNC--1.1-0d655d" alt="MITNC-1.1 许可证"></a>
  </p>
  <p>
    <strong><a href="https://github.com/nixaveq141-ai/TimeTrace/releases/latest">下载 Windows 版</a></strong>
    · <a href="https://timetrace.puearill.top/">访问官网</a>
    · <a href="docs/quick-start.md">快速上手</a>
    · <a href="docs/privacy.md">隐私说明</a>
  </p>
  <p><a href="README.en.md">English</a> · 简体中文</p>
  <img src="docs/images/timetrace-overview.png" width="900" alt="TimeTrace 今日概览页面，显示记录状态、分类时长和活动条数">
  <p>今日概览 · 示例数据</p>
</div>

## TimeTrace 能做什么

- **回看活动**。按日期查看时间线，补录线下活动，修正自动识别的分类，也可批量整理选中的记录。
- **了解时间分布**。按工作、学习、娱乐与生活等类别查看估算时长，以及未观察时段。
- **整理成稿**。使用内置或自定义模板生成和编辑报告，核对活动依据，并导出 Markdown 或 TXT。日报、周报和月报也可定时生成。
- **控制采集和数据**。选择显示器、星期和时段，排除应用或网站，也可在本机备份和恢复活动与报告。

## 安装

在下载页的 **Assets** 中选择 `TimeTrace-<版本>-win-x64-Setup.exe`。新版安装包需要通过 Windows 管理员授权。安装完成后，从 Windows 开始菜单打开 TimeTrace。

## 第一次使用

1. **注册或登录。** 首次打开时，先使用邮箱注册或登录 TimeTrace。如果已保存有效的登录状态，应用会自动恢复。仅登录不会开启云备份或授权上传活动记录和报告；自动云备份默认关闭，可在「设置 → 账号与云备份」中按需开启。
2. **选模型。** 打开「设置 → 配置 AI 模型」，分别设置截图识别和报告生成。截图识别需要支持图片输入的模型。你可以一键配置本机 Ollama，也可以填写自定义云端接口。本机配置会复用兼容的已安装模型，缺少组件时优先从官方源下载，直连过慢会自动测速选镜像。
3. **开始记录。** 首次运行默认选中当前可用的显示器。在「今日概览」点击「开始记录」。如需调整范围，可在「设置 → 定时采集设置」更改并保存。
4. **回看和修正。** 在「活动时间线」按日期查看记录，修正分类、处理待确认项，也可以补录线下活动。
5. **生成并导出。** 在「生成报告」选日报、周报、月报或自定义时段，核对活动依据后生成报告。在「报告历史」编辑标题和正文，或导出 Markdown 和 TXT。

如果想先体验报告功能，可以跳过模型设置，手动补录活动，再用「本地事实汇总」生成报告。

## 采集与隐私

- 只有开启记录后才会定时采集。关闭主窗口后，TimeTrace 会继续在托盘运行。想停止采集，可以从主窗口或托盘暂停记录，也可以从托盘退出。
- 定时采集仅处理前台窗口所在的已选显示器。锁屏、睡眠或闲置期间会暂停。可在「设置 → 排除应用和网站」添加规则。启用网站排除后，Chrome 和 Edge 支持域名核验，已知浏览器无法确认域名时会跳过该次截图。 [网站排除说明](docs/p44-website-exclusions.md)
- 截图在内存中处理，活动记录和报告默认保存在本机。云备份上传当前 Windows 用户的完整活动历史和报告，同一 Windows 用户切换 TimeTrace 账号后仍共用本机历史。云端截图识别、云端报告生成和云备份分别授权。 [查看隐私说明](docs/privacy.md)

## 更新与卸载

- **更新**。应用启动时会检查版本，发现新版会弹窗显示更新内容。也可在「设置 → 软件更新」手动检查。安装前从托盘退出旧版。
- **卸载**。在 Windows「已安装的应用」中卸载 TimeTrace。历史、设置和 Windows 凭据会保留。若迁移过数据目录，请分别核对当前库和原库的位置。 [删除本机数据](docs/privacy.md#卸载与数据删除)

## 反馈与许可

遇到问题可以到 [GitHub Issues](https://github.com/nixaveq141-ai/TimeTrace/issues) 提交反馈，请附上 TimeTrace 版本、Windows 版本和复现步骤，并去掉截图中的隐私信息。

本版本采用 [MIT + No Capture 许可证（MITNC-1.1）](LICENSE)，公开源代码，允许符合许可条件的主体商用。排除条款见许可证第 2 节。
在「设置 → 存储空间管理」管理历史库。云备份支持手动上传和可选的每日自动上传。参见[服务部署](docs/cloud-storage.md)。请先阅读[隐私说明](docs/privacy.md)。

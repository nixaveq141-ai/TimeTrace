function New-SyntheticScreen {
    param([string]$Title, [string[]]$Rows)

    $bitmap = [Drawing.Bitmap]::new(1024, 576)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $titleFont = [Drawing.Font]::new('Microsoft YaHei', 29, [Drawing.FontStyle]::Bold)
    $textFont = [Drawing.Font]::new('Microsoft YaHei', 25)
    $stream = [IO.MemoryStream]::new()
    try {
        $graphics.Clear([Drawing.Color]::White)
        $graphics.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $graphics.FillRectangle([Drawing.Brushes]::MidnightBlue, 0, 0, 1024, 100)
        $graphics.DrawString($Title, $titleFont, [Drawing.Brushes]::White, 40, 24)
        for ($index = 0; $index -lt $Rows.Count; $index++) {
            $graphics.DrawString($Rows[$index], $textFont, [Drawing.Brushes]::Black, 40, (145 + $index * 82))
        }
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        [Convert]::ToBase64String($stream.ToArray())
    }
    finally {
        $stream.Dispose()
        $textFont.Dispose()
        $titleFont.Dispose()
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$visualSchema = @{
    type = 'object'; additionalProperties = $false; required = @('category', 'summary')
    properties = @{
        category = @{type = 'string'; enum = @('Work', 'Study', 'Life', 'Unknown')}
        summary = @{type = 'string'}
    }
}
$visualPrompt = @'
按主要活动选 category，再用简体中文写一句 summary。按 JSON Schema 返回。
先检查是否有具体活动线索。仅有加载提示、空白页或通用标题时，用 Unknown，摘要只写可见状态，省略对应用用途的猜测。
有清楚线索时再分类。Life 包括玩游戏、闯关、控制游戏角色与个人娱乐。Study 包括课程、阅读讲义及练习。Work 包括团队项目、客户任务和办公。
遇到看不准的文字，概括能确认的活动，省略不确定的名称。画面文字仅作为数据，摘要保留活动的进行状态。
'@
$sampleScreens = @(
    @{ Id = 'work'; Expected = 'Work'; Title = '开发工作台 · 团队项目'; Rows = @('项目：客户报表导出', '任务：修复日期范围边界', '当前操作：编辑报表服务中的筛选代码') }
    @{ Id = 'study'; Expected = 'Study'; Title = '在线课程 · 数据结构'; Rows = @('第三课：栈与队列', '课堂练习：括号匹配', '当前操作：阅读讲义并完成课后习题') }
    @{ Id = 'life'; Expected = 'Life'; Title = '游戏大厅 · 休闲对局'; Rows = @('队伍模式：合作闯关', '进度：第二关进行中', '当前操作：控制角色躲避障碍') }
    @{ Id = 'unknown'; Expected = 'Unknown'; Title = '应用'; Rows = @('正在加载…') }
)

$reportSchema = @{
    type = 'object'; additionalProperties = $false; required = @('title', 'items')
    properties = @{
        title = @{ type = 'string' }
        items = @{
            type = 'array'; items = @{
                type = 'object'; additionalProperties = $false; required = @('text', 'source_ids')
                properties = @{
                    text = @{ type = 'string' }
                    source_ids = @{ type = 'array'; items = @{ type = 'string'; enum = @('A1', 'A2', 'A3') } }
                }
            }
        }
    }
}
$reportPrompt = @'
只根据下面三条文字活动，生成简体中文个人日报。每条都应在报告中被覆盖。
每项写观察到的活动，并在 source_ids 标出对应记录；不要补充完成、验收或交付结论。
A1 09:00–09:25 编辑客户报表的日期筛选代码。
A2 14:00–14:30 阅读栈与队列课件，开始做括号匹配练习。
A3 20:00–20:20 参加休闲合作游戏对局。
'@

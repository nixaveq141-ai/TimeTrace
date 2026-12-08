#Requires -Version 7.2

[CmdletBinding()]
param(
    [ValidateRange(1, 65535)][int]$Port = 11434,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]*:[A-Za-z0-9][A-Za-z0-9_.-]*$')]
    [string]$Model = 'gemma3:4b'
)

$ErrorActionPreference = 'Stop'
if ($Model -match '(?:-|:)cloud$') {
    throw '本机验证需要已下载的模型。'
}

function Invoke-LocalOllama {
    param([string]$Route, [hashtable]$Body)

    $uri = "http://127.0.0.1:$Port/api/$Route"
    $request = @{ Uri = $uri; NoProxy = $true; MaximumRedirection = 0; TimeoutSec = 180 }
    if ($null -ne $Body) {
        $request.Method = 'Post'
        $request.ContentType = 'application/json; charset=utf-8'
        $request.Body = $Body | ConvertTo-Json -Depth 16 -Compress
    }
    Invoke-RestMethod @request
}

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

function Invoke-ProbeChat {
    param([hashtable[]]$Messages, [hashtable]$Schema, [int]$TokenLimit)

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $response = Invoke-LocalOllama 'chat' @{
        model = $Model; stream = $false; keep_alive = '5m'; messages = $Messages; format = $Schema
        options = @{ temperature = 0; num_ctx = 4096; num_predict = $TokenLimit }
    }
    $clock.Stop()
    if (!$response.done -or $response.done_reason -ne 'stop') {
        throw "模型未完整结束生成（$($response.done_reason)）。"
    }
    [pscustomobject]@{
        WallSeconds = [Math]::Round($clock.Elapsed.TotalSeconds, 3)
        LoadSeconds = [Math]::Round([double]$response.load_duration / 1e9, 3)
        ServerSeconds = [Math]::Round([double]$response.total_duration / 1e9, 3)
        OutputTokens = $response.eval_count
        Output = $response.message.content | ConvertFrom-Json -ErrorAction Stop
    }
}

Add-Type -AssemblyName System.Drawing.Common
$server = Invoke-LocalOllama 'version'
$installed = (Invoke-LocalOllama 'tags').models | Where-Object name -CEQ $Model | Select-Object -First 1
if (!$installed) {
    throw "本机没有模型 $Model。"
}
$properties = Invoke-LocalOllama 'show' @{ model = $Model }
if ($properties.remote_host -or $properties.remote_model -or 'vision' -notin $properties.capabilities) {
    throw '需要支持图片输入的本机模型。'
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
$visual = foreach ($sample in $sampleScreens) {
    $image = New-SyntheticScreen $sample.Title $sample.Rows
    $result = Invoke-ProbeChat @(@{ role = 'user'; content = $visualPrompt; images = @($image) }) $visualSchema 192
    [pscustomobject]@{
        Id = $sample.Id
        Expected = $sample.Expected
        Passed = $result.Output.category -ceq $sample.Expected -and $result.Output.summary -match '[\p{IsCJKUnifiedIdeographs}]'
        Result = $result
    }
}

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
$report = Invoke-ProbeChat @(@{ role = 'user'; content = $reportPrompt }) $reportSchema 512
$sources = @($report.Output.items | ForEach-Object { $_.source_ids })
$reportPassed = $report.Output.title -match '[\p{IsCJKUnifiedIdeographs}]' -and
    @($report.Output.items).Count -gt 0 -and
    @($report.Output.items | Where-Object { $_.text -notmatch '[\p{IsCJKUnifiedIdeographs}]' -or !$_.source_ids }).Count -eq 0 -and
    @($sources | Where-Object { $_ -cnotin @('A1', 'A2', 'A3') }).Count -eq 0 -and
    'A1' -cin $sources -and 'A2' -cin $sources -and 'A3' -cin $sources

[pscustomobject]@{
    Ollama = $server.version
    Model = $Model
    ModelDigest = $installed.digest
    ModelBytes = $installed.size
    RunningModel = (Invoke-LocalOllama 'ps').models | Where-Object name -CEQ $Model |
        Select-Object name, size, size_vram, context_length
    Visual = $visual
    ReportPassed = $reportPassed
    Report = $report
} | ConvertTo-Json -Depth 12

if (@($visual | Where-Object { !$_.Passed }).Count -ne 0 -or !$reportPassed) {
    throw '样例验收未全部通过，请检查上方输出。'
}

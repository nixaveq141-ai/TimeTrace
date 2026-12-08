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
. (Join-Path $PSScriptRoot 'ModelProbeSamples.ps1')
$server = Invoke-LocalOllama 'version'
$installed = (Invoke-LocalOllama 'tags').models | Where-Object name -CEQ $Model | Select-Object -First 1
if (!$installed) {
    throw "本机没有模型 $Model。"
}
$properties = Invoke-LocalOllama 'show' @{ model = $Model }
if ($properties.remote_host -or $properties.remote_model -or 'vision' -notin $properties.capabilities) {
    throw '需要支持图片输入的本机模型。'
}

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

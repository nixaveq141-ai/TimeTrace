#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][uri]$BaseUrl,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$VisionModel,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$TextModel,
    [ValidateSet('JsonSchema', 'JsonObject')][string]$JsonMode = 'JsonSchema',
    [ValidateRange(1, 300)][int]$TimeoutSeconds = 60,
    [ValidateRange(1, 4096)][int]$MaxTokens,
    [switch]$DisableThinking,
    [switch]$AllowLoopback
)

$ErrorActionPreference = 'Stop'
if (!$BaseUrl.IsAbsoluteUri -or $BaseUrl.UserInfo -or $BaseUrl.Query -or $BaseUrl.Fragment -or
    ($BaseUrl.Scheme -ne 'https' -and !($AllowLoopback -and $BaseUrl.IsLoopback -and $BaseUrl.Scheme -eq 'http'))) {
    throw '需要 HTTPS 接口地址，且地址不能包含凭据、查询参数或片段。仅本机模拟测试可显式使用 HTTP。'
}

$key = [Environment]::GetEnvironmentVariable('TIMETRACE_CLOUD_API_KEY')
if ([string]::IsNullOrWhiteSpace($key)) {
    $key = [Environment]::GetEnvironmentVariable('TIMETRACE_CLOUD_API_KEY', 'User')
}
if ([string]::IsNullOrWhiteSpace($key) -or $key -match '\s') {
    throw '请通过环境变量 TIMETRACE_CLOUD_API_KEY 提供有效格式的测试密钥。'
}

$endpoint = $BaseUrl.AbsoluteUri.TrimEnd('/')
if (!$endpoint.EndsWith('/chat/completions', [StringComparison]::Ordinal)) {
    $endpoint += '/chat/completions'
}

Add-Type -AssemblyName System.Drawing.Common
. (Join-Path $PSScriptRoot 'ModelProbeSamples.ps1')
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
if ($BaseUrl.IsLoopback) {
    $handler.UseProxy = $false
}
$client = [Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)
$client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $key)

function Invoke-CompatibleChat {
    param([string]$ModelName, [string]$Prompt, [string]$Image, [hashtable]$Schema, [string]$SchemaName)

    if ($JsonMode -eq 'JsonObject') {
        $Prompt += "`nJSON Schema: " + ($Schema | ConvertTo-Json -Depth 16 -Compress)
    }
    $content = @(@{type='text'; text=$Prompt})
    if ($Image) {
        $content += @{type='image_url'; image_url=@{url="data:image/png;base64,$Image"}}
    }
    $format = @{type='json_object'}
    if ($JsonMode -eq 'JsonSchema') {
        $format = @{type='json_schema'; json_schema=@{name=$SchemaName; strict=$true; schema=$Schema}}
    }
    $payload = @{
        model=$ModelName; messages=@(@{role='user'; content=$content}); stream=$false; response_format=$format
    }
    if ($MaxTokens) { $payload.max_tokens = $MaxTokens }
    if ($DisableThinking) { $payload.enable_thinking = $false }
    $body = $payload | ConvertTo-Json -Depth 16 -Compress
    $request = [Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'application/json')
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try {
        try {
            $response = $client.PostAsync($endpoint, $request).GetAwaiter().GetResult()
        }
        catch {
            for ($cause = $_.Exception; $null -ne $cause; $cause = $cause.InnerException) {
                if ($cause -is [OperationCanceledException] -or $cause -is [TimeoutException]) {
                    throw 'Timeout：服务响应超时。'
                }
            }
            throw 'TransportError：无法连接云端接口。'
        }
        try {
            $raw = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $clock.Stop()
            $status = [int]$response.StatusCode
            if (!$response.IsSuccessStatusCode) {
                switch ($status) {
                    {$_ -in 401,403} { throw "AuthenticationFailed：访问未获授权（HTTP $status）。" }
                    429 { throw 'RateLimited：服务限流或配额不足（HTTP 429）。' }
                    {$_ -in 408,504} { throw "Timeout：服务响应超时（HTTP $status）。" }
                    {$_ -ge 300 -and $_ -lt 400} { throw "RedirectRejected：接口返回重定向（HTTP $status）。" }
                    {$_ -in 400,415,422} {
                        try { $upstream = $raw | ConvertFrom-Json } catch { $upstream = $null }
                        $code = $upstream.error.code
                        $param = $upstream.error.param
                        $detail = $upstream.error.message
                        if ($Image -and ($code -in 'image_not_supported','unsupported_image','unsupported_image_url','unsupported_modality' -or
                            ($param -match 'image' -and $code -in 'unsupported_value','unsupported_parameter') -or
                            ($detail -match '(?i)(does not support|not supported|not support).{0,50}(image|vision)|(image|vision).{0,50}(not supported|unsupported)'))) {
                            throw "VisionUnsupported：该接口或模型拒绝图片输入（HTTP $status）。"
                        }
                        throw "RequestRejected：接口拒绝请求，请检查模型或 JSON 输出模式（HTTP $status）。"
                    }
                    default { throw "HttpError：接口请求失败（HTTP $status）。" }
                }
            }
            try {
                $envelope = $raw | ConvertFrom-Json
                $choice = $envelope.choices[0]
                if ($choice.finish_reason -ne 'stop' -or $choice.message.refusal -or $choice.message.content -isnot [string]) {
                    throw 'Invalid completion.'
                }
                $output = $choice.message.content | ConvertFrom-Json
                if ($output -isnot [pscustomobject]) { throw 'Expected JSON object.' }
            }
            catch {
                throw 'InvalidResponse：回复拒绝、截断或缺少有效的 JSON 对象。'
            }
            [pscustomobject]@{
                WallSeconds=[Math]::Round($clock.Elapsed.TotalSeconds, 3)
                InputTokens=$envelope.usage.prompt_tokens
                OutputTokens=$envelope.usage.completion_tokens
                CachedInputTokens=$envelope.usage.prompt_tokens_details.cached_tokens
                Output=$output
            }
        }
        finally { $response.Dispose() }
    }
    finally { $request.Dispose() }
}

try {
    $visual = foreach ($sample in $sampleScreens) {
        try {
            $image = New-SyntheticScreen $sample.Title $sample.Rows
            $result = Invoke-CompatibleChat $VisionModel "$visualPrompt 严格输出 JSON。" $image $visualSchema 'activity'
            $valid = $result.Output.category -cin 'Work','Study','Life','Unknown' -and
                $result.Output.summary -is [string] -and $result.Output.summary -match '[\p{IsCJKUnifiedIdeographs}]'
            if (!$valid) { throw 'InvalidResponse：活动分类或中文摘要不符合约定。' }
            [pscustomobject]@{Id=$sample.Id; Expected=$sample.Expected; Passed=$result.Output.category -ceq $sample.Expected; Result=$result}
        }
        catch {
            [pscustomobject]@{Id=$sample.Id; Expected=$sample.Expected; Passed=$false; Error=$_.Exception.Message}
            # One failed image call is enough to diagnose a transport or model capability issue.
            break
        }
    }

    try {
        $report = Invoke-CompatibleChat $TextModel "$reportPrompt 严格输出 JSON。" '' $reportSchema 'daily_report'
        $sources = @($report.Output.items | ForEach-Object { $_.source_ids })
        $reportPassed = $report.Output.title -is [string] -and $report.Output.title -match '[\p{IsCJKUnifiedIdeographs}]' -and
            $report.Output.items -is [array] -and $report.Output.items.Count -gt 0 -and
            @($report.Output.items | Where-Object { $_.text -isnot [string] -or $_.text -notmatch '[\p{IsCJKUnifiedIdeographs}]' -or $_.source_ids -isnot [array] -or !$_.source_ids }).Count -eq 0 -and
            @($sources | Where-Object { $_ -cnotin 'A1','A2','A3' }).Count -eq 0 -and
            'A1' -cin $sources -and 'A2' -cin $sources -and 'A3' -cin $sources
        if (!$reportPassed) { throw 'InvalidResponse：日报内容或来源引用不符合约定。' }
    }
    catch {
        $reportPassed = $false
        $report = @{ Error=$_.Exception.Message }
    }

    [pscustomobject]@{
        Endpoint=$endpoint; VisionModel=$VisionModel; TextModel=$TextModel
        Visual=@($visual); ReportPassed=$reportPassed; Report=$report
    } | ConvertTo-Json -Depth 12
    if (@($visual | Where-Object Passed).Count -ne $sampleScreens.Count -or !$reportPassed) {
        throw '云端样例验收未全部通过，请检查上方结果。'
    }
}
finally { $client.Dispose() }

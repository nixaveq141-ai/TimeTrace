[CmdletBinding()]
param(
    [ValidatePattern('\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z')]
    [string]$Version = '0.1.0',
    [string]$DotNet = 'dotnet',
    [string]$Compiler = 'ISCC.exe',
    [string]$SignTool = 'signtool.exe',
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$SigningCertificateThumbprint,
    [uri]$TimestampServer = 'http://timestamp.digicert.com',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$')]
    [string]$GitHubRepository = $env:GITHUB_REPOSITORY,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../.dotnet-local/p3')
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../src/TimeTrace.Desktop/TimeTrace.Desktop.csproj'
$output = [IO.Path]::GetFullPath($OutputDirectory)
$publish = Join-Path $output "publish-$Version"
$packages = Join-Path $output 'packages'
$packageName = "TimeTrace-$Version-win-x64-Setup.exe"
$installer = Join-Path $packages $packageName
if (Test-Path -LiteralPath $installer) { throw "Installer already exists: $installer" }
if ($SigningCertificateThumbprint) {
    $SignTool = (Get-Command $SignTool -CommandType Application -ErrorAction Stop).Source
    $certificate = Get-Item -LiteralPath "Cert:/CurrentUser/My/$SigningCertificateThumbprint"
    if (!$certificate.HasPrivateKey -or $certificate.NotAfter -le [DateTime]::Now) {
        throw 'The signing certificate must have an accessible private key and be valid.'
    }
}
# A fresh payload directory avoids carrying files from a previous publish into the installer.
if (Test-Path -LiteralPath $publish) {
    throw "Publish directory already exists. Choose a new output directory: $publish"
}

$artifacts = Join-Path $output 'build'
$publishArguments = @($project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '--artifacts-path', $artifacts, '-o', $publish, "-p:Version=$Version")
if ($GitHubRepository) { $publishArguments += "-p:GitHubRepository=$GitHubRepository" }
& $DotNet publish @publishArguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish exited with code $LASTEXITCODE" }

$packageStage = Join-Path $output "package-stage-$([Guid]::NewGuid().ToString('N'))"
& $Compiler "/DReleaseVersion=$Version" "/DPublishDir=$publish" "/DPackageDir=$packageStage" (Join-Path $PSScriptRoot 'TimeTrace.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC exited with code $LASTEXITCODE" }

$stagedInstaller = Join-Path $packageStage $packageName

# Keep the loader's PE resource and appended installer data at their existing offsets.
$bytes = [IO.File]::ReadAllBytes($stagedInstaller)
$encoding = [Text.Encoding]::GetEncoding(28591)
$manifestLevels = [regex]::Matches($encoding.GetString($bytes), '<requestedExecutionLevel level="asInvoker" {12,}(?=uiAccess="false")')
if ($manifestLevels.Count -ne 1) {
    throw 'Cannot uniquely locate the padded Inno Setup loader manifest.'
}
$level = $manifestLevels[0]
$replacement = $encoding.GetBytes('<requestedExecutionLevel level="requireAdministrator"'.PadRight($level.Length))
[Array]::Copy($replacement, 0, $bytes, $level.Index, $replacement.Length)
[IO.File]::WriteAllBytes($stagedInstaller, $bytes)

if ($SigningCertificateThumbprint) {
    & $SignTool sign /sha1 $SigningCertificateThumbprint /fd SHA256 /tr $TimestampServer.AbsoluteUri /td SHA256 $stagedInstaller
    if ($LASTEXITCODE -ne 0) { throw "SignTool sign exited with code $LASTEXITCODE" }

    & $SignTool verify /pa /tw $stagedInstaller
    if ($LASTEXITCODE -ne 0) { throw "SignTool verify exited with code $LASTEXITCODE" }
}

New-Item -ItemType Directory -Force -Path $packages | Out-Null
[IO.File]::Move($stagedInstaller, $installer)
Remove-Item -LiteralPath $packageStage
Get-FileHash -Algorithm SHA256 -LiteralPath $installer

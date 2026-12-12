[CmdletBinding()]
param(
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

& $Compiler "/DReleaseVersion=$Version" "/DPublishDir=$publish" "/DPackageDir=$packages" (Join-Path $PSScriptRoot 'TimeTrace.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC exited with code $LASTEXITCODE" }

$installer = Join-Path $packages "TimeTrace-$Version-win-x64-Setup.exe"
# Inno elevates its inner setup process, but Windows Explorer reads the outer loader manifest.
# Use the reserved spaces in its manifest to keep the PE resource and Inno overlay offsets intact.
$bytes = [IO.File]::ReadAllBytes($installer)
$encoding = [Text.Encoding]::GetEncoding(28591)
$loader = $encoding.GetString($bytes)
$manifestLevel = [regex]::Matches($loader, '<requestedExecutionLevel level="asInvoker" {12,}(?=uiAccess="false")')
if ($manifestLevel.Count -ne 1) {
    throw 'Cannot uniquely locate the padded Inno Setup loader manifest; the installer was not signed.'
}
$match = $manifestLevel[0]
$requiredLevel = '<requestedExecutionLevel level="requireAdministrator"'
$replacement = $encoding.GetBytes($requiredLevel.PadRight($match.Length))
[Array]::Copy($replacement, 0, $bytes, $match.Index, $replacement.Length)
[IO.File]::WriteAllBytes($installer, $bytes)

if ($SigningCertificateThumbprint) {
    & $SignTool sign /sha1 $SigningCertificateThumbprint /fd SHA256 /tr $TimestampServer.AbsoluteUri /td SHA256 $installer
    if ($LASTEXITCODE -ne 0) { throw "SignTool sign exited with code $LASTEXITCODE" }

    & $SignTool verify /pa /tw $installer
    if ($LASTEXITCODE -ne 0) { throw "SignTool verify exited with code $LASTEXITCODE" }
}

Get-FileHash -Algorithm SHA256 -LiteralPath $installer

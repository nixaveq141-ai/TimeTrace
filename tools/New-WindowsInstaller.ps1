[CmdletBinding()]
param(
    [string]$Version = '0.1.0',
    [string]$DotNet = 'dotnet',
    [string]$Compiler = 'ISCC.exe',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$')]
    [string]$GitHubRepository = $env:GITHUB_REPOSITORY,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../.dotnet-local/p3')
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../src/TimeTrace.Desktop/TimeTrace.Desktop.csproj'
$output = [IO.Path]::GetFullPath($OutputDirectory)
$publish = Join-Path $output "publish-$Version"
$packages = Join-Path $output 'packages'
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

Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $packages "TimeTrace-$Version-win-x64-Setup.exe")

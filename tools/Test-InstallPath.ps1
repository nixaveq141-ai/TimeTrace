$ErrorActionPreference = 'Stop'
$env:PSModulePath = Join-Path $PSHOME 'Modules'

try {
    $requested = $env:TIMETRACE_INSTALL_PATH_CHECK
    if ($requested -notmatch '^[A-Za-z]:\\[^:\r\n]+$') { throw 'Expected a local path.' }
    $path = [IO.Path]::GetFullPath($requested)
    $root = [IO.Path]::GetPathRoot($path)
    if ((New-Object IO.DriveInfo($root)).DriveType -ne 'Fixed') { throw 'Expected a fixed drive.' }

    $current = $root
    if ($path.TrimEnd([char]'\') -eq $root.TrimEnd([char]'\')) { throw 'Choose a folder below the drive root.' }
    # Check existing entries without following links.
    foreach ($part in $path.Substring($root.Length).Split([char]'\', [StringSplitOptions]::RemoveEmptyEntries)) {
        try { $entry = Get-Item -LiteralPath (Join-Path $current $part) -Force }
        catch [System.Management.Automation.ItemNotFoundException] { exit 0 }
        if (-not $entry.PSIsContainer) { throw 'Expected an installation folder.' }
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse points are not supported.' }
        $current = $entry.FullName
    }

    $folders = New-Object 'System.Collections.Generic.Stack[string]'
    $folders.Push($current)
    while ($folders.Count -gt 0) {
        foreach ($entry in Get-ChildItem -LiteralPath ($folders.Pop()) -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse points are not supported.' }
            if ($entry.PSIsContainer) {
                $folders.Push($entry.FullName)
            }
        }
    }
    exit 0
}
catch { exit 1 }

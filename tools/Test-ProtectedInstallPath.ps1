$ErrorActionPreference = 'Stop'
$env:PSModulePath = Join-Path $PSHOME 'Modules'

$trustedOwners = @(
    'S-1-5-18', # SYSTEM
    'S-1-5-32-544', # Administrators
    'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464' # TrustedInstaller
)
$writeRights = ([int][Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership') -bor 0x50000000
$inheritance = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'

function Assert-ProtectedItem([IO.FileSystemInfo]$Item, [bool]$DriveRoot) {
    if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse points are not supported.' }
    $acl = Get-Acl -LiteralPath $Item.FullName
    $sidType = [Security.Principal.SecurityIdentifier]
    if ($acl.GetOwner($sidType).Value -notin $trustedOwners) { throw 'Untrusted owner.' }
    $rights = $writeRights
    if ($DriveRoot) {
        # A drive root may permit creating new folders without granting rights over existing children.
        $rights = $rights -band (-bnot [Security.AccessControl.FileSystemRights]::CreateDirectories)
    }
    foreach ($rule in $acl.GetAccessRules($true, $true, $sidType)) {
        if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $trustedOwners -and
            -not ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -and
            ($rule.FileSystemRights -band $rights)) { throw 'Untrusted write access.' }
    }
}

function Assert-ProtectedNewChild([IO.FileSystemInfo]$Parent) {
    $sidType = [Security.Principal.SecurityIdentifier]
    $acl = Get-Acl -LiteralPath $Parent.FullName
    foreach ($rule in $acl.GetAccessRules($true, $true, $sidType)) {
        if ($rule.AccessControlType -eq 'Allow' -and
            ($rule.InheritanceFlags -band $inheritance) -and
            $rule.IdentityReference.Value -notin ($trustedOwners + 'S-1-3-0') -and
            ($rule.FileSystemRights -band $writeRights)) { throw 'Untrusted inherited write access.' }
    }
}

try {
    $requested = $env:TIMETRACE_INSTALL_PATH_CHECK
    if ($requested -notmatch '^[A-Za-z]:\\[^:]' -or $requested -match '[\r\n]') { throw 'Expected a local path.' }
    $path = [IO.Path]::GetFullPath($requested)
    $root = [IO.Path]::GetPathRoot($path)
    if ((New-Object IO.DriveInfo($root)).DriveType -ne 'Fixed') { throw 'Expected a fixed drive.' }

    $current = $root
    Assert-ProtectedItem (Get-Item -LiteralPath $current -Force) $true
    # Missing children inherit the protected parent. Check existing entries without following links.
    foreach ($part in $path.Substring($root.Length).Split([char]'\', [StringSplitOptions]::RemoveEmptyEntries)) {
        try { $entry = Get-Item -LiteralPath (Join-Path $current $part) -Force }
        catch [System.Management.Automation.ItemNotFoundException] {
            Assert-ProtectedNewChild (Get-Item -LiteralPath $current -Force)
            exit 0
        }
        if (-not $entry.PSIsContainer) { throw 'Expected an installation folder.' }
        Assert-ProtectedItem $entry $false
        $current = $entry.FullName
    }

    $folders = New-Object 'System.Collections.Generic.Stack[string]'
    Assert-ProtectedNewChild (Get-Item -LiteralPath $current -Force)
    $folders.Push($current)
    while ($folders.Count -gt 0) {
        foreach ($entry in Get-ChildItem -LiteralPath ($folders.Pop()) -Force) {
            Assert-ProtectedItem $entry $false
            if ($entry.PSIsContainer) {
                Assert-ProtectedNewChild $entry
                $folders.Push($entry.FullName)
            }
        }
    }
    exit 0
}
catch { exit 1 }

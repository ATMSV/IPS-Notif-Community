$clientPath = "C:\latemas\projects\IPS-Notif\Lib\Client"

# Load dependencies
$dlls = Get-ChildItem -Path $clientPath -Filter "Intermech*.dll"
foreach ($dll in $dlls) {
    try { [System.Reflection.Assembly]::LoadFrom($dll.FullName) | Out-Null } catch {}
}

# Get IPackage interface members
$assembly = [System.Reflection.Assembly]::LoadFrom("$clientPath\Intermech.Interfaces.dll")
$ipackage = $assembly.GetType("Intermech.Interfaces.Plugins.IPackage")

Write-Host "=== IPackage Members ==="
$ipackage.GetMembers() | ForEach-Object {
    Write-Host "$($_.MemberType): $($_.Name)"
}

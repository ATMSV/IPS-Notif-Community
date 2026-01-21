$clientPath = "C:\latemas\projects\IPS-Notif\Lib\Client"

# Load all DLLs
$dlls = Get-ChildItem -Path $clientPath -Filter "Intermech*.dll"
foreach ($dll in $dlls) {
    try {
        [System.Reflection.Assembly]::LoadFrom($dll.FullName) | Out-Null
    } catch {}
}

# Search in all loaded assemblies
$assemblies = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.FullName -like "Intermech*" }
foreach ($assembly in $assemblies) {
    try {
        $types = $assembly.GetTypes()
        foreach ($type in $types) {
            if ($type.IsInterface -and $type.Name -eq "IPackage") {
                Write-Host "Found IPackage in: $($assembly.GetName().Name)"
                Write-Host "  FullName: $($type.FullName)"
                Write-Host "  Namespace: $($type.Namespace)"
            }
        }
    } catch {}
}

Write-Host ""
Write-Host "=== Searching for Package-related interfaces ==="
foreach ($assembly in $assemblies) {
    try {
        $types = $assembly.GetTypes()
        foreach ($type in $types) {
            if ($type.IsInterface -and $type.Name -like "*Package*") {
                Write-Host "$($assembly.GetName().Name): $($type.FullName)"
            }
        }
    } catch {}
}

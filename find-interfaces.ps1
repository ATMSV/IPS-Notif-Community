$clientPath = "C:\latemas\projects\IPS-Notif\Lib\Client"

# Load all DLLs to resolve dependencies
$dlls = Get-ChildItem -Path $clientPath -Filter "Intermech*.dll"
foreach ($dll in $dlls) {
    try {
        [System.Reflection.Assembly]::LoadFrom($dll.FullName) | Out-Null
    } catch {}
}

# Search in Intermech.Extensions.Interfaces.dll
$targetDll = Join-Path $clientPath "Intermech.Extensions.Interfaces.dll"
try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($targetDll)
    $types = $assembly.GetTypes()
    Write-Host "=== Interfaces in Intermech.Extensions.Interfaces.dll ==="
    foreach ($type in $types) {
        if ($type.IsInterface) {
            Write-Host $type.FullName
        }
    }
} catch {
    Write-Host "Error: $_"
}

$clientPath = "C:\latemas\projects\IPS-Notif\Lib\Client"

# Load all DLLs to resolve dependencies
$dlls = Get-ChildItem -Path $clientPath -Filter "Intermech*.dll"
foreach ($dll in $dlls) {
    try {
        [System.Reflection.Assembly]::LoadFrom($dll.FullName) | Out-Null
    } catch {
        # Ignore load errors
    }
}

# Now search for IPackage
$targetDll = Join-Path $clientPath "Intermech.Extensions.Interfaces.dll"
try {
    $assembly = [System.Reflection.Assembly]::LoadFrom($targetDll)
    $types = $assembly.GetTypes()
    foreach ($type in $types) {
        if ($type.Name -like "*Package*" -or $type.Name -like "*Extension*" -or $type.Name -like "*Module*") {
            Write-Host "$($type.FullName) - IsInterface: $($type.IsInterface)"
        }
    }
} catch {
    Write-Host "Error: $_"
}

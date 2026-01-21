$dllPath = "C:\latemas\projects\IPS-Notif\Lib\Client\Intermech.Extensions.Interfaces.dll"
$assembly = [System.Reflection.Assembly]::LoadFile($dllPath)
$types = $assembly.GetExportedTypes()
foreach ($type in $types) {
    Write-Host $type.FullName
}

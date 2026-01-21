$clientPath = "C:\latemas\projects\IPS-Notif\Lib\Client"

# Load all DLLs
$dlls = Get-ChildItem -Path $clientPath -Filter "Intermech*.dll"
foreach ($dll in $dlls) {
    try { [System.Reflection.Assembly]::LoadFrom($dll.FullName) | Out-Null } catch {}
}

Write-Host "=== NotificationEventArgs members ==="
$asm = [System.Reflection.Assembly]::LoadFrom("$clientPath\Intermech.Interfaces.Client.dll")
$type = $asm.GetTypes() | Where-Object { $_.Name -eq "NotificationEventArgs" }
if ($type) {
    $type.GetMembers() | ForEach-Object { Write-Host "$($_.MemberType): $($_.Name)" }
} else { Write-Host "NotificationEventArgs not found" }

Write-Host ""
Write-Host "=== IContentProvider ==="
$allAsm = [System.AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.FullName -like "Intermech*" }
foreach ($a in $allAsm) {
    $t = $a.GetTypes() | Where-Object { $_.Name -eq "IContentProvider" }
    if ($t) { Write-Host "Found in: $($a.GetName().Name) -> $($t.FullName)" }
}

Write-Host ""
Write-Host "=== BarSubItem / BarButtonItem ==="
foreach ($a in $allAsm) {
    $t = $a.GetTypes() | Where-Object { $_.Name -like "Bar*Item*" }
    foreach ($item in $t) { Write-Host "$($a.GetName().Name): $($item.FullName)" }
}

Write-Host ""
Write-Host "=== MetaDataHelper methods ==="
$type = $null
foreach ($a in $allAsm) {
    $t = $a.GetTypes() | Where-Object { $_.Name -eq "MetaDataHelper" }
    if ($t) { $type = $t; break }
}
if ($type) {
    $type.GetMethods() | Where-Object { $_.Name -like "Get*ID*" } | ForEach-Object {
        $params = ($_.GetParameters() | ForEach-Object { "$($_.ParameterType.Name) $($_.Name)" }) -join ", "
        Write-Host "$($_.Name)($params)"
    }
}

Write-Host ""
Write-Host "=== INavigatorService ==="
foreach ($a in $allAsm) {
    $t = $a.GetTypes() | Where-Object { $_.Name -eq "INavigatorService" }
    if ($t) { Write-Host "Found in: $($a.GetName().Name) -> $($t.FullName)" }
}

Write-Host ""
Write-Host "=== ConditionStructure ==="
foreach ($a in $allAsm) {
    $t = $a.GetTypes() | Where-Object { $_.Name -eq "ConditionStructure" }
    if ($t) { Write-Host "Found in: $($a.GetName().Name) -> $($t.FullName)" }
}

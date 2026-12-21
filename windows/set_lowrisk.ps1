# LowRiskFileTypes 策略：把 .exe 列为低风险 → 附件管理器对其不弹
# "打开文件 - 安全警告"（用户级，免管理员，可逆：删掉这个值即恢复）
# LowRiskFileTypes 把 exe/msi/bat/cmd 设为低风险，下载的可执行文件将不再弹附件管理器安全警告，降低误执行门槛。
# 仅当前用户；可逆（见备份文件中的恢复命令）。
$ErrorActionPreference = 'Stop'

$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Associations'
$regKey = 'HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\Associations'
if (-not (Test-Path $key)) { New-Item $key -Force | Out-Null }

$oldValue = $null
$oldValueExists = $false
$properties = Get-ItemProperty -Path $key
$property = $properties.PSObject.Properties['LowRiskFileTypes']
if ($null -ne $property) {
    $oldValue = [string]$property.Value
    $oldValueExists = $true
}
if ($oldValueExists) {
    $escapedOldValue = $oldValue.Replace('"', '\"')
    $restoreCommand = 'reg.exe add ' + $regKey + ' /v LowRiskFileTypes /t REG_SZ /d "' + $escapedOldValue + '" /f'
    $backupValue = $oldValue
} else {
    $restoreCommand = 'reg.exe delete ' + $regKey + ' /v LowRiskFileTypes /f'
    $backupValue = '<absent>'
}
$backupContent = @(
    "LowRiskFileTypes 原值：$backupValue"
    "恢复命令：$restoreCommand"
)
$backupPath = Join-Path $PSScriptRoot ("lowrisk-backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + ".txt")
try {
    Set-Content -LiteralPath $backupPath -Value $backupContent -Encoding UTF8
} catch {
    $backupPath = Join-Path $env:TEMP ("lowrisk-backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + ".txt")
    Set-Content -LiteralPath $backupPath -Value $backupContent -Encoding UTF8
}

New-ItemProperty -Path $key -Name LowRiskFileTypes -Value ".exe;.msi;.bat;.cmd" `
    -PropertyType String -Force | Out-Null
$v = (Get-ItemProperty $key).LowRiskFileTypes
Write-Host ("LowRiskFileTypes = [$v]")
if ($v -ne ".exe;.msi;.bat;.cmd") { Write-Host "WRITE FAILED"; exit 1 }
Write-Host "备份路径：$backupPath"
Write-Host "恢复命令：$restoreCommand"
Write-Host "policy OK"

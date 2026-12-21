# LowRiskFileTypes 把 exe/msi/bat/cmd 设为低风险，下载的可执行文件将不再弹附件管理器安全警告，降低误执行门槛。
# 仅当前用户；可逆（见备份文件中的恢复命令）。
$ErrorActionPreference = 'Stop'

$key = 'HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\Associations'
$psKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Associations'
if (-not (Test-Path $psKey)) { New-Item $psKey -Force | Out-Null }

# 备份读回同样走 reg.exe（该键 PS 读回异常，见下方注释）
$oldValue = $null
$oldValueExists = $false
$beforeQuery = reg.exe query $key /v LowRiskFileTypes 2>$null
if ($LASTEXITCODE -eq 0) {
    $beforeMatch = [regex]::Match(($beforeQuery -join "`n"), '(?im)^\s*LowRiskFileTypes\s+REG_SZ\s+(.*)$')
    if ($beforeMatch.Success) {
        $oldValue = $beforeMatch.Groups[1].Value.Trim()
        $oldValueExists = $true
    }
}
if ($oldValueExists) {
    $escapedOldValue = $oldValue.Replace('"', '\"')
    $restoreCommand = 'reg.exe add ' + $key + ' /v LowRiskFileTypes /t REG_SZ /d "' + $escapedOldValue + '" /f'
    $backupValue = $oldValue
} else {
    $restoreCommand = 'reg.exe delete ' + $key + ' /v LowRiskFileTypes /f'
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

# reg.exe 直写（Set-ItemProperty 在这个键上行为异常，读回为空）
reg.exe add $key /v LowRiskFileTypes /t REG_SZ /d ".exe;.msi;.bat;.cmd" /f
if ($LASTEXITCODE -ne 0) {
    throw "reg.exe 写入 LowRiskFileTypes 失败，退出码：$LASTEXITCODE"
}
$query = reg.exe query $key /v LowRiskFileTypes 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "reg.exe 查询 LowRiskFileTypes 失败：$($query -join ' | ')"
}
Write-Host ($query -join "`n")
$queryText = $query -join "`n"
$match = [regex]::Match($queryText, '(?im)^\s*LowRiskFileTypes\s+REG_SZ\s+(.*)$')
$actualValue = if ($match.Success) { $match.Groups[1].Value.Trim() } else { $null }
if ($actualValue -ne ".exe;.msi;.bat;.cmd") {
    Write-Host "WRITE FAILED; actual value: [$actualValue]"
    exit 1
}
Write-Host "LowRiskFileTypes 校验通过：[$actualValue]"
Write-Host "备份路径：$backupPath"
Write-Host "恢复命令：$restoreCommand"

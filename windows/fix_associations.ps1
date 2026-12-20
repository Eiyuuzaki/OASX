# 提权脚本：修复 Associations 键 ACL + 写入 LowRiskFileTypes
# LowRiskFileTypes 把 exe/msi/bat/cmd 设为低风险，下载的可执行文件将不再弹附件管理器安全警告，降低误执行门槛。
# 仅当前用户；可逆（见备份文件中的恢复命令）。
# （该键此前由提权实例创建，管理员所有权导致普通实例写入被拒）
$ErrorActionPreference = 'Stop'

$psKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Associations'
$regKey = 'HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\Associations'
if (-not (Test-Path $psKey)) { New-Item $psKey -Force | Out-Null }

# 1) 授予当前用户完全控制
try {
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
} catch {
    throw "无法获取当前用户 SID，不能设置 Associations 键 ACL。"
}
if (-not $identity) {
    throw "无法获取当前用户 SID，不能设置 Associations 键 ACL。"
}
$acl = Get-Acl $psKey
$rule = New-Object System.Security.AccessControl.RegistryAccessRule(
    $identity, "FullControl", "ContainerInherit", "None", "Allow")
$acl.SetAccessRule($rule)
Set-Acl $psKey $acl
Write-Host "ACL fixed for $identity"

# 2) 写入低风险文件类型（附件管理器对 .exe 不再弹安全警告）
# 备份读回走 reg.exe（与写入路径一致；该键 PS 读回曾有异常，见 set_lowrisk2 注释）
$oldValue = $null
$oldValueExists = $false
$beforeQuery = reg.exe query $regKey /v LowRiskFileTypes 2>$null
if ($LASTEXITCODE -eq 0) {
    $beforeMatch = [regex]::Match(($beforeQuery -join "`n"), '(?im)^\s*LowRiskFileTypes\s+REG_SZ\s+(.*)$')
    if ($beforeMatch.Success) {
        $oldValue = $beforeMatch.Groups[1].Value.Trim()
        $oldValueExists = $true
    }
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

reg.exe add $regKey /v LowRiskFileTypes /t REG_SZ /d ".exe;.msi;.bat;.cmd" /f
if ($LASTEXITCODE -ne 0) {
    throw "reg.exe 写入 LowRiskFileTypes 失败，退出码：$LASTEXITCODE"
}
$query = reg.exe query $regKey /v LowRiskFileTypes 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "reg.exe 查询 LowRiskFileTypes 失败：$($query -join ' | ')"
}
$queryText = $query -join "`n"
$match = [regex]::Match($queryText, '(?im)^\s*LowRiskFileTypes\s+REG_SZ\s+(.*)$')
$actualValue = if ($match.Success) { $match.Groups[1].Value.Trim() } else { $null }
if ($actualValue -ne ".exe;.msi;.bat;.cmd") {
    throw "LowRiskFileTypes 读回校验失败，实际值：[$actualValue]"
}

Write-Host "LowRiskFileTypes 校验通过：[$actualValue]"
Write-Host "备份路径：$backupPath"
Write-Host "恢复命令：$restoreCommand"
Write-Host "DONE - security warning for .exe is now suppressed"

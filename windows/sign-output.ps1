# 对目标 exe 做 Authenticode 签名（SHA256，带 RFC3161 时间戳）。
# 缺少 signtool 或证书、或 signtool 执行失败时：-Required true 则报错退出 1，
# 否则警告并退出 0（不阻断构建）。
# 由 OASX.WPF.csproj 的 SignOutput / SignPublish 目标调用，也可手动运行复核。
# 证书选择：传 -Thumbprint 时按 thumbprint 精确匹配并用 /sha1 签名
# （CI 导入证书后传值，同 subject 多证书时 /n 可能选错）；未传时
# 回退按 -Subject 用 /n 选证（本地手动签名路径）。
# 时间戳 /tr 依赖外网：带时间戳失败先退避 3 秒后重试一次；仍失败时
# Required=true 直接报错（强制签名不接受无时间戳降级），
# Required=false 则无时间戳重试并警告。

param(
    [Parameter(Mandatory = $true)][string]$TargetPath,
    [string]$Required = 'false',
    [string]$Subject = 'CN=OASX Dev',
    [string]$Thumbprint = ''
)

$ErrorActionPreference = 'Stop'

# 空 Subject 必须回退默认：否则 -like "**" 会匹配任意证书。
if ([string]::IsNullOrWhiteSpace($Subject)) { $Subject = 'CN=OASX Dev' }
$signer = $Subject -replace '^CN=', ''
# thumbprint 规范化与 install_trust.ps1 同口径：去空格/冒号、大写比较。
$normalizedThumbprint = ($Thumbprint -replace '[\s:]', '').ToUpperInvariant()
$kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$tool = Get-ChildItem -Path $kits -Filter signtool.exe -File -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.DirectoryName -match '\\x64$' } |
    Sort-Object FullName |
    Select-Object -Last 1
# Cert: 驱动器依赖 Microsoft.PowerShell.Security 自动加载：从 PowerShell 7
# 终端经 cmd 调到 Windows PowerShell 5.1 时会继承 PS7 的 PSModulePath，
# 该模块可能加载失败，驱动器不存在。枚举失败转为明确 $reason，交给下面
# 既有的 -Required 判定：true 硬失败 exit 1，false 警告降级 exit 0。
$cert = $null
$certLookupError = $null
try {
    if ($normalizedThumbprint) {
        $cert = Get-ChildItem Cert:\CurrentUser\My -ErrorAction Stop |
            Where-Object { ($_.Thumbprint -replace '[\s:]', '').ToUpperInvariant() -eq $normalizedThumbprint } |
            Select-Object -First 1
    } else {
        $certPattern = '*' + [System.Management.Automation.WildcardPattern]::Escape($Subject) + '*'
        $cert = Get-ChildItem Cert:\CurrentUser\My -ErrorAction Stop |
            Where-Object { $_.Subject -like $certPattern } |
            Select-Object -First 1
    }
} catch {
    $cert = $null
    $certLookupError = $_.Exception.Message
}

$reason = $null
if (-not (Test-Path -LiteralPath $TargetPath -PathType Leaf)) {
    $reason = "目标文件不存在：$TargetPath"
} elseif (-not $tool) {
    $reason = '未找到 Windows SDK signtool.exe'
} elseif ($certLookupError) {
    $reason = "无法枚举证书存储 Cert:\CurrentUser\My：$certLookupError"
} elseif (-not $cert) {
    $reason = if ($normalizedThumbprint) { "未找到证书 thumbprint $Thumbprint" } else { "未找到证书 $Subject" }
}

if ($reason) {
    if ($Required -ieq 'true') {
        Write-Error "无法签名：$reason"
        exit 1
    }
    Write-Warning "输出文件未签名：$reason"
    exit 0
}

function Invoke-Sign([bool]$WithTimestamp) {
    $signArgs = @('sign', '/fd', 'SHA256')
    if ($WithTimestamp) { $signArgs += @('/tr', 'http://timestamp.digicert.com', '/td', 'SHA256') }
    if ($normalizedThumbprint) { $signArgs += @('/sha1', $normalizedThumbprint) } else { $signArgs += @('/n', $signer) }
    $signArgs += $TargetPath
    # signtool 成功时也会向 stdout 写 "Done Adding Additional Store /
    # Successfully signed: ..."；不重定向会让函数返回 [stdout..., 退出码]
    # 数组，使调用方 $exitCode -ne 0 恒真（-Required true 时误判失败）。
    # 吞掉全部命令输出，严格只返回单个 [int] 退出码。
    # Windows PowerShell 5.1 在 $ErrorActionPreference='Stop' 下重定向
    # 原生 stderr 会抛 NativeCommandError（signtool 失败时必写 stderr），
    # 故局部降到 Continue 再合并重定向，finally 恢复原设置。
    $previousErrorAction = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $tool.FullName @signArgs 2>&1 | Out-Null
    } finally {
        $ErrorActionPreference = $previousErrorAction
    }
    return [int]$LASTEXITCODE
}

$exitCode = Invoke-Sign $true
if ($exitCode -ne 0) {
    # 时间戳服务瞬时不可达常见：DigiCert 短时抖动时立即重试作用
    # 有限，退避 3 秒后再带时间戳重试一次。
    Start-Sleep -Seconds 3
    $exitCode = Invoke-Sign $true
}
if ($exitCode -ne 0 -and $Required -ieq 'true') {
    Write-Error "signtool 签名失败（退出码 $exitCode）：$TargetPath"
    exit 1
}
if ($exitCode -ne 0) {
    $exitCode = Invoke-Sign $false
    if ($exitCode -eq 0) {
        Write-Warning "已签名但无时间戳（时间戳服务不可达）：$TargetPath"
        exit 0
    }
    Write-Warning "signtool 签名失败（退出码 $exitCode），输出文件未签名：$TargetPath"
    exit 0
}
Write-Output "Successfully signed: $TargetPath"
exit 0

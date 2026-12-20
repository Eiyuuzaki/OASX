# 对目标 exe 做 Authenticode 签名（SHA256）。
# 缺少 signtool 或证书时：-Required true 则报错退出 1，否则警告并退出 0（不阻断构建）。
# 由 OASX.WPF.csproj 的 SignOutput / SignPublish 目标调用，也可手动运行复核。

param(
    [Parameter(Mandatory = $true)][string]$TargetPath,
    [string]$Required = 'false',
    [string]$Subject = 'CN=OASX Dev'
)

$ErrorActionPreference = 'Stop'

$signer = $Subject -replace '^CN=', ''
$kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$tool = Get-ChildItem -Path $kits -Filter signtool.exe -File -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.DirectoryName -match '\\x64$' } |
    Sort-Object FullName |
    Select-Object -Last 1
$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -like "*$Subject*" } |
    Select-Object -First 1

$reason = $null
if (-not (Test-Path -LiteralPath $TargetPath -PathType Leaf)) {
    $reason = "目标文件不存在：$TargetPath"
} elseif (-not $tool) {
    $reason = '未找到 Windows SDK signtool.exe'
} elseif (-not $cert) {
    $reason = "未找到证书 $Subject"
}

if ($reason) {
    if ($Required -ieq 'true') {
        Write-Error "无法签名：$reason"
        exit 1
    }
    Write-Warning "输出文件未签名：$reason"
    exit 0
}

& $tool.FullName sign /fd SHA256 /n $signer $TargetPath
exit $LASTEXITCODE

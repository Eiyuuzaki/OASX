# TrustedPeople 信任该自签名发布者签名；私钥泄露时，攻击者可签出被本机信任的代码。
# 只应在确信证书来源时运行。撤销命令：Remove-Item Cert:\LocalMachine\TrustedPeople\<指纹>
# 不导入 Root：Root 会成为全用途信任根（包括 TLS），超出 Authenticode 需要。

param([Parameter(Mandatory=$true)][string]$ExpectedThumbprint)

$ErrorActionPreference = 'Stop'

$expected = ($ExpectedThumbprint -replace '[\s:]', '').ToUpperInvariant()

$principal = New-Object System.Security.Principal.WindowsPrincipal(
    [System.Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "请以管理员身份运行此脚本。"
}

$cer = Join-Path $PSScriptRoot "oasx-dev.cer"
if (-not (Test-Path -LiteralPath $cer -PathType Leaf)) {
    throw "证书文件不存在：$cer"
}

$certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($cer)
$thumbprint = ($certificate.Thumbprint -replace '[\s:]', '').ToUpperInvariant()
if ($thumbprint -ne $expected) {
    throw "证书指纹不匹配。实际指纹：$thumbprint"
}
if ($certificate.Subject -notlike '*CN=OASX Dev*' -or $certificate.Issuer -ne $certificate.Subject) {
    throw "证书主体或自签名校验失败。主体：$($certificate.Subject)；颁发者：$($certificate.Issuer)"
}
if ($certificate.NotAfter -lt (Get-Date)) {
    throw "证书已过期：$($certificate.NotAfter)"
}

Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
$installed = Get-ChildItem 'Cert:\LocalMachine\TrustedPeople' |
    Where-Object { ($_.Thumbprint -replace '[\s:]', '').ToUpperInvariant() -eq $thumbprint }
if (-not $installed) {
    throw "导入后未能在 LocalMachine\TrustedPeople 中找到证书：$thumbprint"
}

Write-Host "Certificate thumbprint: $thumbprint"
Write-Host "Certificate subject: $($certificate.Subject)"
Write-Host "machine trust installed: $thumbprint"

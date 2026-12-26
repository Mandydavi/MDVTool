<#
  CI 构建完成后的「本地签名」步骤：把未签名的发布清单签成正式清单，并生成签名的 version.json。

  CI（.github/workflows/release.yml）只负责打包与上传，**不持有私钥**；
  维护者在本机运行本脚本完成签名并覆盖上传，客户端与文件验证器只认签名后的清单。

  用法：
    powershell -ExecutionPolicy Bypass -File scripts\sign-release.ps1 -Tag v2.1.3

  做的事：
    1. 从 GitHub Release 下载 CI 生成的 release-manifest.json（未签名）
    2. 用 %USERPROFILE%\.mdv\signing-key.pem 对整份清单签名，覆盖上传
    3. 由清单里的 Update.zip 生成 version.json（url 指向该 tag 的 Update.zip）并签名
    4. 把 version.json 写到仓库根目录（提交后客户端下次检查才会看到更新）
#>
param(
    [string]$Tag = "",
    [string]$Repo = "Mandydavi/MDVTool",
    [string]$Key = (Join-Path $env:USERPROFILE '.mdv\signing-key.pem'),
    [string]$Note = "",
    [string]$OutDir = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $OutDir) { $OutDir = $root }
if (-not (Test-Path $Key)) { throw "找不到签名私钥：$Key" }

$openssl = (Get-Command openssl -ErrorAction SilentlyContinue)?.Source
if (-not $openssl) {
    foreach ($p in @("$env:ProgramFiles\Git\usr\bin\openssl.exe",
                     "$env:ProgramFiles\Git\mingw64\bin\openssl.exe",
                     "$env:ProgramFiles\OpenSSL-Win64\bin\openssl.exe")) {
        if (Test-Path $p) { $openssl = $p; break }
    }
}
if (-not $openssl) { throw "找不到 openssl" }

if (-not $Tag) {
    $Tag = (& gh release view --repo $Repo --json tagName --jq .tagName 2>$null | Select-Object -First 1)
    if (-not $Tag) { throw "无法确定最新 tag，请传 -Tag vX.Y.Z" }
}
$version = $Tag.TrimStart('v')
Write-Host "Tag      : $Tag"
Write-Host "Version  : $version"

$tmp = Join-Path $env:TEMP ("mdv-sign-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $tmp | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Invoke-OsslSign([byte[]]$bytes, [string]$keyPath) {
    $data = Join-Path $tmp ("d-" + [guid]::NewGuid().ToString("N"))
    $sig = Join-Path $tmp ("s-" + [guid]::NewGuid().ToString("N"))
    try {
        [IO.File]::WriteAllBytes($data, $bytes)
        & $openssl dgst -sha256 -sign $keyPath -out $sig $data
        if ($LASTEXITCODE -ne 0) { throw "openssl 签名失败" }
        return [Convert]::ToBase64String([IO.File]::ReadAllBytes($sig))
    } finally {
        Remove-Item $data, $sig -Force -ErrorAction SilentlyContinue
    }
}

try {
    # ---------------- 1. 下载未签名清单 ----------------
    & gh release download $Tag --repo $Repo -p release-manifest.json -D $tmp --clobber 2>$null
    $rawPath = Join-Path $tmp "release-manifest.json"
    if (-not (Test-Path $rawPath)) { throw "Release $Tag 里没有 release-manifest.json（CI 是否还在运行？）" }
    $m = Get-Content $rawPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($m.version -ne $version) { throw "清单版本（$($m.version)）与 tag（$version）不一致" }
    if ($m.sig) { Write-Host "清单已带签名，将重新签名覆盖" }

    # ---------------- 2. 重新签名整份清单 ----------------
    $names = [string[]]($m.artifacts | ForEach-Object { [string]$_.name })
    [Array]::Sort($names, [System.StringComparer]::Ordinal)
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append("MDV-RELEASE-MANIFEST-V1`n")
    [void]$sb.Append("$($m.product)|$($m.publisher)|$($m.version)|$($m.channel)|$($m.platform)`n")
    $arts = @()
    foreach ($n in $names) {
        $a = $m.artifacts | Where-Object { $_.name -eq $n } | Select-Object -First 1
        $sha = ([string]$a.sha256).ToLowerInvariant()
        [void]$sb.Append("$($a.name)|$($a.type)|$([int64]$a.size)|$sha`n")
        $arts += [ordered]@{ name = [string]$a.name; type = [string]$a.type; size = [int64]$a.size; sha256 = $sha }
    }
    $manifestSig = Invoke-OsslSign ([Text.Encoding]::UTF8.GetBytes($sb.ToString())) $Key

    $signedManifest = [ordered]@{
        product   = [string]$m.product
        publisher = [string]$m.publisher
        version   = [string]$m.version
        channel   = [string]$m.channel
        platform  = [string]$m.platform
        artifacts = $arts
        sig       = $manifestSig
    }
    $manifestOut = Join-Path $tmp "release-manifest.json"
    [IO.File]::WriteAllText($manifestOut, ($signedManifest | ConvertTo-Json -Depth 6) + "`n", $utf8)
    Write-Host "SIGNED   release-manifest.json ($($arts.Count) 个产物)"

    # ---------------- 3. 生成并签名 version.json ----------------
    $upd = $arts | Where-Object { $_.type -eq 'update' } | Select-Object -First 1
    if (-not $upd) { throw "清单里没有 type=update 的更新包" }
    $notes = if ($Note) { $Note } else { (& gh release view $Tag --repo $Repo --json name --jq .name 2>$null | Select-Object -First 1) }
    if (-not $notes) { $notes = "MDV Tool $version" }
    $verObj = [ordered]@{
        version = $version
        date    = (Get-Date -Format "yyyy-MM-dd")
        size    = [int64]$upd.size
        url     = "https://github.com/$Repo/releases/download/$Tag/$($upd.name)"
        notes   = [string]$notes
        sha256  = [string]$upd.sha256
    }
    $verPath = Join-Path $OutDir "version.json"
    [IO.File]::WriteAllText($verPath, ($verObj | ConvertTo-Json), $utf8)
    & (Join-Path $PSScriptRoot "sign-manifest.ps1") -Path $verPath -Key $Key | Out-Null
    Write-Host "SIGNED   version.json"

    # ---------------- 4. 覆盖上传 ----------------
    & gh release upload $Tag $manifestOut $verPath --repo $Repo --clobber
    if ($LASTEXITCODE -ne 0) { throw "上传签名清单失败" }
    Write-Host "UPLOADED release-manifest.json + version.json -> $Tag"
    Write-Host ""
    Write-Host "下一步：git add version.json && git commit -m `"chore: version.json 指向 $Tag`" && git push"
} finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

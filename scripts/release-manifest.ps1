<#
  生成并签名「官方发布清单」 release-manifest.json。

  清单记录某个版本全部正式产物的 名字 / 类型 / 大小 / SHA-256，
  签名对象是确定性序列化的整份清单（与客户端 ReleaseManifest.Payload() 逐字节一致）：

    MDV-RELEASE-MANIFEST-V1
    product|publisher|version|channel|platform
    name|type|size|sha256          （按 name 的 Ordinal 升序，末尾也有换行）

  用法：
    powershell -ExecutionPolicy Bypass -File scripts\release-manifest.ps1 -Version 2.1.3 -Dist dist
  私钥默认 %USERPROFILE%\.mdv\signing-key.pem；没有私钥时只生成未签名清单并给出警告。
#>
param(
    [string]$Version = "",
    [string]$Dist = "",
    [string]$Key = (Join-Path $env:USERPROFILE '.mdv\signing-key.pem'),
    [string]$Product = "MDV Tool",
    [string]$Publisher = "Mandydavi",
    [string]$Channel = "stable",
    [string]$Platform = "win-x64",
    [switch]$NoSign
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Dist) { $Dist = Join-Path $root "dist" }
if (-not $Version) {
    $m = [regex]::Match((Get-Content (Join-Path $root "src\MDVTool.Desktop\MDVTool.csproj") -Raw), '<Version>([^<]+)</Version>')
    if ($m.Success) { $Version = $m.Groups[1].Value } else { throw "无法确定版本号，请传 -Version" }
}
if (-not (Test-Path $Dist)) { throw "找不到发布目录：$Dist" }

function Get-ArtifactType([string]$name) {
    if ($name -match '-SingleFile\.exe$') { return 'single-file' }
    if ($name -match '-Portable\.zip$')   { return 'portable' }
    if ($name -match '-Setup\.exe$')      { return 'installer' }
    if ($name -match '-Bundle\.zip$')     { return 'bundle' }
    if ($name -match '-Update\.zip$')     { return 'update' }
    return 'other'
}

$files = Get-ChildItem $Dist -File | Where-Object { $_.Name -like "MDVTool-$Version-*" -and $_.Extension -in @('.exe', '.zip') }
if ($files.Count -eq 0) { throw "在 $Dist 里没有找到 MDVTool-$Version-* 的发布产物" }

$arts = @()
foreach ($f in $files) {
    $sha = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $arts += [ordered]@{ name = $f.Name; type = Get-ArtifactType $f.Name; size = [int64]$f.Length; sha256 = $sha }
}

# 与 C# 端 StringComparer.Ordinal 完全一致的排序
$names = [string[]]($arts | ForEach-Object { $_.name })
[Array]::Sort($names, [System.StringComparer]::Ordinal)
$byName = @{}
foreach ($a in $arts) { $byName[$a.name] = $a }
$sorted = @()
foreach ($n in $names) { $sorted += $byName[$n] }

$sb = New-Object System.Text.StringBuilder
[void]$sb.Append("MDV-RELEASE-MANIFEST-V1`n")
[void]$sb.Append("$Product|$Publisher|$Version|$Channel|$Platform`n")
foreach ($a in $sorted) {
    [void]$sb.Append("$($a.name)|$($a.type)|$($a.size)|$($a.sha256)`n")
}
$payload = $sb.ToString()
$payloadBytes = [Text.Encoding]::UTF8.GetBytes($payload)   # 不带 BOM，换行固定为 LF

$sig = ""
if (-not $NoSign) {
    if (-not (Test-Path $Key)) {
        Write-Warning "找不到签名私钥（$Key），生成的是未签名清单，客户端会拒绝使用"
    } else {
        $openssl = (Get-Command openssl -ErrorAction SilentlyContinue)?.Source
        if (-not $openssl) {
            foreach ($p in @("$env:ProgramFiles\Git\usr\bin\openssl.exe",
                             "$env:ProgramFiles\Git\mingw64\bin\openssl.exe",
                             "$env:ProgramFiles\OpenSSL-Win64\bin\openssl.exe")) {
                if (Test-Path $p) { $openssl = $p; break }
            }
        }
        if (-not $openssl) { throw "找不到 openssl，无法签名" }

        $tmpData = [IO.Path]::GetTempFileName()
        $tmpSig = [IO.Path]::GetTempFileName()
        try {
            [IO.File]::WriteAllBytes($tmpData, $payloadBytes)
            & $openssl dgst -sha256 -sign $Key -out $tmpSig $tmpData
            if ($LASTEXITCODE -ne 0) { throw "openssl 签名失败" }
            $sig = [Convert]::ToBase64String([IO.File]::ReadAllBytes($tmpSig))
        } finally {
            Remove-Item $tmpData, $tmpSig -Force -ErrorAction SilentlyContinue
        }
    }
}

$manifest = [ordered]@{
    product   = $Product
    publisher = $Publisher
    version   = $Version
    channel   = $Channel
    platform  = $Platform
    artifacts = $sorted
    sig       = $sig
}
$json = $manifest | ConvertTo-Json -Depth 6
$utf8 = New-Object System.Text.UTF8Encoding($false)
$out = Join-Path $Dist "release-manifest.json"
[IO.File]::WriteAllText($out, $json + "`n", $utf8)

Write-Host "MANIFEST $out"
foreach ($a in $sorted) { Write-Host ("  {0,-38} {1,-12} {2,12:N0}  {3}" -f $a.name, $a.type, $a.size, $a.sha256.Substring(0, 16) + "...") }
Write-Host ("SIGNED   " + $(if ($sig) { "yes (" + $sig.Substring(0, 24) + "...)" } else { "no" }))

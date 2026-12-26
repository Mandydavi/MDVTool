<#
 两阶段发版的「本地签名并发布」步骤。

 CI（.github/workflows/release.yml）只负责构建并以 **草稿（draft）** 创建 Release，
 不持有私钥、也不会把它设为 Latest；维护者在本机运行本脚本完成签名后才正式发布：

   1. 找到该 tag 的草稿 Release，下载 CI 生成的未签名 release-manifest.json
   2. 用 %USERPROFILE%\.mdv\signing-key.pem 对整份清单签名，覆盖上传
   3. 由清单里的 Update.zip 生成并签名 version.json（url 指向该 tag 的 Update.zip），覆盖上传
   4. 重新下载刚上传的两个附件，逐个核对 SHA-256（不一致就不发布）
   5. 取消草稿并把 Release 设为 Latest；version.json 写到仓库根目录（提交后客户端才能看到更新）

 用法：
    powershell -ExecutionPolicy Bypass -File scripts\sign-release.ps1 -Tag v2.1.3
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
$token = (& gh auth token).Trim()
if (-not $token) { throw "gh 未登录，请先 gh auth login" }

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

function GhJson([string]$path) {
    $raw = & gh api $path 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $raw) { throw "gh api 失败：$path" }
    return ($raw | Out-String | ConvertFrom-Json)
}

function Download-Asset($asset, [string]$dest) {
    $headers = @{ Authorization = "Bearer $token"; Accept = "application/octet-stream"; "User-Agent" = "MDV-Release" }
    Invoke-WebRequest -Uri $asset.url -OutFile $dest -Headers $headers -UseBasicParsing
}

function Upload-Asset($release, [string]$name, [string]$file) {
    $uploadUrl = ([string]$release.upload_url) -replace '\{\?name,label\}', ''
    $url = "$uploadUrl?name=$([uri]::EscapeDataString($name))"
    & gh api --method POST $url -H "Content-Type: application/octet-stream" --input $file | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "上传失败：$name" }
}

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
    # ---------------- 1. 找到该 tag 的 Release（草稿） ----------------
    $releases = @(GhJson "repos/$Repo/releases?per_page=50")
    $rel = $releases | Where-Object { $_.tag_name -eq $Tag } | Select-Object -First 1
    if (-not $rel) { throw "找不到 tag $Tag 对应的 Release（CI 是否还在构建？）" }
    $releaseId = $rel.id
    $isDraft = [bool]$rel.draft
    Write-Host ("Release  : #{0} draft={1}" -f $releaseId, $isDraft)
    if (-not $isDraft) { Write-Warning "该 Release 已经是正式状态，将重新签名并覆盖附件" }

    $asset = @($rel.assets) | Where-Object { $_.name -eq 'release-manifest.json' } | Select-Object -First 1
    if (-not $asset) { throw "Release 里没有 release-manifest.json（CI 构建可能未完成）" }
    $rawPath = Join-Path $tmp "release-manifest.json"
    Download-Asset $asset $rawPath

    # ---------------- 2. 重新签名整份清单 ----------------
    $m = Get-Content $rawPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($m.version -ne $version) { throw "清单版本（$($m.version)）与 tag（$version）不一致" }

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

    # ---------------- 4. 覆盖上传到 Release ----------------
    $fresh = GhJson "repos/$Repo/releases/$releaseId"
    foreach ($n in @('release-manifest.json', 'version.json')) {
        $old = @($fresh.assets) | Where-Object { $_.name -eq $n } | Select-Object -First 1
        if ($old) { & gh api --method DELETE "repos/$Repo/releases/assets/$($old.id)" | Out-Null }
    }
    Upload-Asset $fresh 'release-manifest.json' $manifestOut
    Upload-Asset $fresh 'version.json' $verPath
    Write-Host "UPLOADED 已签名清单 + version.json"

    # ---------------- 5. 回读校验：不一致就不发布 ----------------
    $fresh = GhJson "repos/$Repo/releases/$releaseId"
    foreach ($pair in @(@('release-manifest.json', $manifestOut), @('version.json', $verPath))) {
        $name = $pair[0]; $local = $pair[1]
        $a = @($fresh.assets) | Where-Object { $_.name -eq $name } | Select-Object -First 1
        if (-not $a) { throw "回读校验失败：Release 里找不到 $name" }
        $check = Join-Path $tmp ("check-" + $name)
        Download-Asset $a $check
        $want = (Get-FileHash $local -Algorithm SHA256).Hash.ToLowerInvariant()
        $got = (Get-FileHash $check -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($want -ne $got) { throw "回读校验失败：$name 哈希不一致" }
        Write-Host "VERIFIED $name"
    }

    # ---------------- 6. 正式发布（取消草稿并设为 Latest） ----------------
    if ($isDraft) {
        & gh api --method PATCH "repos/$Repo/releases/$releaseId" -f draft=false -f prerelease=false -f make_latest=true | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "发布 Release 失败" }
        Write-Host "PUBLISHED $Tag -> Latest"
    } else {
        Write-Host "已是最新正式版，附件已更新"
    }

    Write-Host ""
    Write-Host "下一步：git add version.json && git commit -m `"chore: version.json 指向 $Tag`" && git push"
} finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

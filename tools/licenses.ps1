<#
 配布物に同梱するサードパーティのライセンス文を、<出力先>\licenses\<パッケージ名>\ へ集める。
   pwsh tools/licenses.ps1 -Publish <dotnet publish の出力先>
 何を同梱したかは Tabridge.deps.json から読む（NuGet のパッケージと .NET のランタイム）。
#>
param(
    [Parameter(Mandatory)] [string]$Publish
)
$ErrorActionPreference = 'Stop'
$cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$deps = Get-Content (Join-Path $Publish 'Tabridge.deps.json') -Raw | ConvertFrom-Json -AsHashtable

# deps.json には、ネイティブの DLL だけを持つパッケージ（Windows App SDK の Base・Runtime など）が出ないので、
# 復元したパッケージの一覧も足す。ビルドにしか使わないもの（BuildTools）は除く。
$assets = Get-Content (Join-Path (Split-Path -Parent $PSScriptRoot) 'Tabridge\obj\project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
$keys = @($deps.libraries.Keys | Where-Object { $deps.libraries[$_].type -in 'package', 'runtimepack' }) +
    @($assets.libraries.Keys | Where-Object { $assets.libraries[$_].type -eq 'package' }) |
    Where-Object { $_ -notmatch 'BuildTools' } | Sort-Object -Unique

$missing = @()
foreach ($key in $keys) {
    $name, $version = $key -split '/', 2
    $name = $name -replace '^runtimepack\.', ''
    $dir = Join-Path $cache "$($name.ToLower())\$($version.ToLower())"
    $files = @(Get-ChildItem $dir -File -ErrorAction SilentlyContinue | Where-Object Name -match 'license|notice')
    $nuspec = Get-ChildItem $dir -Filter *.nuspec -ErrorAction SilentlyContinue | Select-Object -First 1
    $url = if ($nuspec) { ([xml](Get-Content $nuspec.FullName -Raw)).package.metadata.licenseUrl }
    if (-not $files -and -not $url) { $missing += "$name $version"; continue }
    $dest = Join-Path $Publish "licenses\$name"
    New-Item -ItemType Directory -Force $dest | Out-Null
    # ファイルが無いパッケージは、ライセンスの場所（nuspec の URL）を書いておく
    if ($files) { $files | Copy-Item -Destination $dest }
    else { Set-Content (Join-Path $dest 'LICENSE-URL.txt') "$name $version`n$url" -Encoding utf8 }
}
# ライセンス文のファイルを持たないパッケージは、配る前に条件を確認すること
foreach ($m in $missing) { Write-Warning "ライセンス文がありません: $m" }

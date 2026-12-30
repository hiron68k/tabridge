<#
 Tabridge のリリース用 zip を作る。
   pwsh tools/release.ps1                 x64 と ARM64 の両方
   pwsh tools/release.ps1 -Platform x64   片方だけ
 できるもの（dist/ 以下。git には入れない）:
   dist/Tabridge-<版>-<x64|arm64>.zip   自己完結（.NET・Windows App Runtime 同梱）。展開して Tabridge.exe を実行するだけ
   dist/SHA256SUMS.txt                  各 zip のハッシュ（配布ページに載せる）
 注意: 実行すると Tabridge/build-number.txt が +1 される（両方の zip は同じ版になる）。Tabridge.exe が起動中だと出力先が使えない場合がある。
#>
param(
    [ValidateSet('x64', 'ARM64', 'both')] [string]$Platform = 'both'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $root 'Tabridge\Tabridge.csproj'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

# x64 と ARM64 の版（ビルド数）をそろえるため、ビルド数をここで1回だけ決めて渡す（csproj は通常ビルドのたびに +1 する）
$numFile = Join-Path $root 'Tabridge\build-number.txt'
$next = [int](Get-Content $numFile -Raw).Trim() + 1

$targets = @()
if ($Platform -in 'x64', 'both') { $targets += @{ Platform = 'x64'; Rid = 'win-x64'; Tag = 'x64' } }
if ($Platform -in 'ARM64', 'both') { $targets += @{ Platform = 'ARM64'; Rid = 'win-arm64'; Tag = 'arm64' } }

foreach ($t in $targets) {
    $work = Join-Path $dist "work-$($t.Tag)\Tabridge"
    if (Test-Path $work) { Remove-Item $work -Recurse -Force }
    Write-Host "== publish $($t.Platform) =="
    dotnet publish $proj -c Release "-p:Platform=$($t.Platform)" -r $t.Rid --self-contained true -p:DebugType=None -p:DebugSymbols=false "-p:NextBuildNumber=$next" -o $work
    if ($LASTEXITCODE -ne 0) { throw "publish に失敗しました（$($t.Platform)）" }

    # ライセンスを同梱する（zip とインストーラーの両方に入る）
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $work 'LICENSE.txt')
    & (Join-Path $PSScriptRoot 'licenses.ps1') -Publish $work

    $exe = Join-Path $work 'Tabridge.exe'
    $ver = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
    $zip = Join-Path $dist "Tabridge-$ver-$($t.Tag).zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Write-Host "== zip $zip =="
    # フォルダー名ごと入れる（展開すると Tabridge\ ができる）
    Compress-Archive -Path $work -DestinationPath $zip -CompressionLevel Optimal
    # インストーラー（Inno Setup が入っているときだけ）
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($iscc) {
        Write-Host "== setup $($t.Tag) =="
        & $iscc /Qp "/DAppVersion=$ver" "/DSourceDir=$work" "/DOutDir=$dist" "/DArch=$($t.Tag)" (Join-Path $PSScriptRoot 'installer.iss')
        if ($LASTEXITCODE -ne 0) { throw "インストーラーの作成に失敗しました（$($t.Platform)）" }
    } else { Write-Warning 'Inno Setup が見つからないので、インストーラーは作りません（zip のみ）' }

    Remove-Item (Split-Path -Parent $work) -Recurse -Force
}

# 今ある zip すべてのハッシュを書き直す
$lines = Get-ChildItem "$dist\*" -Include 'Tabridge-*.zip','Tabridge-*-setup.exe' -File | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower()
    "$h  $($_.Name)"
}
Set-Content (Join-Path $dist 'SHA256SUMS.txt') $lines -Encoding utf8
Write-Host '== 完了 =='
Get-ChildItem $dist -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
Get-Content (Join-Path $dist 'SHA256SUMS.txt')

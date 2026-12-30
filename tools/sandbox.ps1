<#
 Windows サンドボックスで、インストールと起動を確認する（ランタイム未導入のまっさらな Windows）。
   pwsh tools/sandbox.ps1             dist/ の一番新しい x64 インストーラーを使う
   pwsh tools/sandbox.ps1 -NoStart    .wsb を作るだけ
 サンドボックスには dist/sandbox/in（読み取り専用）と dist/sandbox/out（結果）だけを見せる。ネットワークは切る。
 結果は dist/sandbox/out/result.txt と画面の画像。確認が終わったら、サンドボックスの窓は閉じる。
 前提: Windows の機能「Windows サンドボックス」が有効（管理者の PowerShell で
   Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All  のあと再起動）
#>
param([switch]$NoStart)
$ErrorActionPreference = 'Stop'
$dist = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
$setup = Get-ChildItem "$dist\Tabridge-*-x64-setup.exe" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $setup) { throw 'dist に x64 のインストーラーがありません（pwsh tools/release.ps1 -Platform x64）' }

$work = Join-Path $dist 'sandbox'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
$in = New-Item -ItemType Directory -Force (Join-Path $work 'in')
$out = New-Item -ItemType Directory -Force (Join-Path $work 'out')
Copy-Item $setup.FullName (Join-Path $in 'setup.exe')
Copy-Item (Join-Path $PSScriptRoot 'sandbox-inner.ps1') $in

$wsb = Join-Path $work 'tabridge.wsb'
@"
<Configuration>
  <Networking>Disable</Networking>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$($in.FullName)</HostFolder>
      <SandboxFolder>C:\fd-in</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$($out.FullName)</HostFolder>
      <SandboxFolder>C:\fd-out</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -ExecutionPolicy Bypass -File C:\fd-in\sandbox-inner.ps1</Command>
  </LogonCommand>
</Configuration>
"@ | Set-Content $wsb -Encoding utf8

Write-Host "使うインストーラー: $($setup.Name)"
if ($NoStart) { Write-Host $wsb; return }
if (-not (Test-Path "$env:WINDIR\System32\WindowsSandbox.exe")) { throw 'Windows サンドボックスが有効になっていません' }
Start-Process $wsb

$result = Join-Path $out 'result.txt'
$deadline = (Get-Date).AddMinutes(8)
while (-not ((Test-Path $result) -and (Get-Content $result -Raw) -match 'DONE')) {
    if ((Get-Date) -gt $deadline) { Write-Warning '8分待っても終わりません'; break }
    Start-Sleep 5
}
if (Test-Path $result) { Get-Content $result }

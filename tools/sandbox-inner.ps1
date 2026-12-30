# Runs inside Windows Sandbox (Windows PowerShell 5.1). Keep this file ASCII.
# Installs Tabridge, starts it, checks a few things, uninstalls, and writes C:\fd-out\result.txt.
$ErrorActionPreference = 'Stop'
$out = 'C:\fd-out'
$result = "$out\result.txt"
function Log($text) { Add-Content $result $text -Encoding utf8 }
function Send($cmd) {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'Tabridge.Test', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(30000)
    try {
        $utf8 = New-Object System.Text.UTF8Encoding($false)
        $writer = New-Object System.IO.StreamWriter($pipe, $utf8)
        $writer.NewLine = "`n"; $writer.AutoFlush = $true
        $writer.WriteLine(($cmd | ConvertTo-Json -Compress))
        $reader = New-Object System.IO.StreamReader($pipe, $utf8)
        return $reader.ReadLine()
    } finally { $pipe.Dispose() }
}

try {
    Log "OS: $((Get-CimInstance Win32_OperatingSystem).Caption) $([Environment]::OSVersion.Version)"
    Log "dotnet installed before: $(Test-Path "$env:ProgramFiles\dotnet")"

    $p = Start-Process 'C:\fd-in\setup.exe' -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/ALLUSERS', "/LOG=$out\setup.log" -Wait -PassThru
    Log "setup exit code: $($p.ExitCode)"
    $exe = "$env:ProgramFiles\Tabridge\Tabridge.exe"
    Log "exe exists: $(Test-Path $exe)"
    Log "start menu shortcut: $(Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Tabridge.lnk")"
    Log "version: $((Get-Item $exe).VersionInfo.ProductVersion)"

    # Normal start (the way a user starts it)
    $app = Start-Process $exe -PassThru
    Start-Sleep 15
    $app.Refresh()
    Log "normal start: alive=$(-not $app.HasExited) window=$($app.MainWindowTitle -like 'Tabridge*') responding=$($app.Responding)"
    if (-not $app.HasExited) {
        $app.CloseMainWindow() | Out-Null
        if (-not $app.WaitForExit(10000)) { Log 'normal close: did not exit'; $app.Kill() } else { Log "normal close: exit code $($app.ExitCode)" }
    }

    # Test mode: list a folder, preview an image, take a screenshot
    $app = Start-Process $exe -ArgumentList '--test', '--settings', 'C:\fd-test\settings.json' -PassThru
    $r = Send @{ cmd = 'navigate'; path = 'C:\Windows\Web\Wallpaper\Windows' } | ConvertFrom-Json
    Log "navigate ok: $($r.ok)"
    Send @{ cmd = 'preview'; on = $true } | Out-Null
    $state = (Send @{ cmd = 'state' } | ConvertFrom-Json).data
    $names = @($state.entries | ForEach-Object { $_.name })
    Log "entries: $($names.Count)"
    if ($names.Count -gt 0) {
        Send @{ cmd = 'select'; name = $names[0] } | Out-Null
        Start-Sleep 5
    }
    $r = Send @{ cmd = 'shot'; file = "$out\window.png" } | ConvertFrom-Json
    Log "screenshot ok: $($r.ok)"
    Send @{ cmd = 'quit' } | Out-Null
    Log "test mode exited: $($app.WaitForExit(10000))"

    $crash = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1026 } -ErrorAction SilentlyContinue | Where-Object { $_.Message -match 'Tabridge' })
    Log "crash events: $($crash.Count)"
    $crash | ForEach-Object { Log $_.Message }

    $u = Start-Process "$env:ProgramFiles\Tabridge\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
    Start-Sleep 10
    Log "uninstall exit code: $($u.ExitCode), exe left: $(Test-Path $exe)"
}
catch {
    Log "ERROR: $($_.Exception.Message) (line $($_.InvocationInfo.ScriptLineNumber))"
}
Log 'DONE'

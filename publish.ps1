<#
  publish.ps1 - test and build the modules here, put them in this repository's module source (.\source, signed by
  HashBoard with this PC's signing key), and install them into this PC's HashBoard.

    .\publish.ps1               tests, build, source, install, restart HashBoard so it loads the new builds
    .\publish.ps1 -NoRestart    same, but leave HashBoard running: the new builds load at its next start
    .\publish.ps1 -Only discs   just one module

  HashBoard locks a module's files while it runs, so each build goes in beside it as modules\<id>.pending, and
  HashBoard swaps it in when it starts. The restart brings HashBoard back exactly as it was (--restore); services
  keep running and the jiggler carries on. .\source is what the public module source serves once it is pushed.
#>
param([switch]$NoRestart, [string]$Only = '', [string]$HashBoardApp = (Join-Path $PSScriptRoot '..\HashBoard\app'))
$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$app    = (Resolve-Path $HashBoardApp).Path
$exe    = Join-Path $app 'HashBoard.exe'
$hb     = Join-Path $app 'hb.exe'
$marker = Join-Path $app '.updating'
$source = Join-Path $root 'source'
$modules = @(@{ Id = 'discs'; Project = 'src\Discs' }, @{ Id = 'archivist'; Project = 'src\Archivist' }, @{ Id = 'record'; Project = 'src\Recorder' }, @{ Id = 'lights'; Project = 'src\Lights' }) | Where-Object { -not $Only -or $_.Id -eq $Only }
if ($modules.Count -eq 0) { throw "There's no module called '$Only' here." }

Write-Host 'Running tests...' -ForegroundColor Cyan
dotnet run --project (Join-Path $root 'tests\HashBoard.Modules.Tests') -c Release --nologo | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw 'Tests failed - nothing was installed.' }

$running = @(Get-Process HashBoard -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
foreach ($m in $modules) {
    Write-Host "Building $($m.Id)..." -ForegroundColor Cyan
    dotnet build (Join-Path $root $m.Project) -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Build of $($m.Id) failed - nothing more was installed." }
    $built = Join-Path $root ($m.Project + '\bin\Release\net10.0-windows')

    # The module source: packed, listed and signed by HashBoard (it holds this PC's signing key).
    if ($running.Count -gt 0) { & $hb module publish $built --source $source --name 'HashBoard modules' | Out-Host }
    else { Write-Host 'HashBoard is not running: the source was not updated (run hb module publish later).' -ForegroundColor Yellow }

    # This PC's HashBoard: only the module's own files (HashBoard's are already in app\).
    $pending = Join-Path $app "modules\$($m.Id).pending"
    if (Test-Path $pending) { Remove-Item -Recurse -Force $pending }
    New-Item -ItemType Directory -Force $pending | Out-Null
    Get-ChildItem $built -File | Where-Object { $_.Name -notmatch '^HashBoard(\.Core|\.Kit)?\.(dll|pdb|exe)$' -and ($_.Extension -in '.dll', '.pdb' -or $_.Name -eq 'module.json') } |
        Copy-Item -Destination $pending
    Write-Host "$($m.Id) staged in $pending" -ForegroundColor Green
}

if ($running.Count -eq 0) { Write-Host 'HashBoard is not running: the new modules load when it next starts.' -ForegroundColor Green; return }
if ($NoRestart) { Write-Host 'HashBoard left running: the new modules load when it next starts.' -ForegroundColor Green; return }

[IO.File]::WriteAllText($marker, "HashBoard is restarting for a module update. Started $(Get-Date -Format s).")
try {
    Write-Host 'Restarting HashBoard so it loads the new modules...' -ForegroundColor Cyan
    & $hb quit | Out-Null
    foreach ($p in $running) { if (-not $p.WaitForExit(15000)) { throw "HashBoard (PID $($p.Id)) did not close. Quit it from its tray icon; the new modules load when it starts again." } }
}
finally {
    Remove-Item $marker -ErrorAction SilentlyContinue
    if (@(Get-Process HashBoard -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }).Count -eq 0) {
        & $hb __launch --restore | Out-Null      # on its own: whatever ran this script can't take HashBoard down later
        if ($LASTEXITCODE -ne 0) { Start-Process $exe -ArgumentList '--restore' }
        Write-Host 'HashBoard restarted as it was (window or tray), with the new modules.' -ForegroundColor Green
    }
}

<#
  check.ps1 - the modules' logic tests, then HashBoard's whole screen check with these builds loaded (--modules):
  every HashBoard check plus each module's own, on throwaway data with a pretend disc drive, a pretend MakeMKV and a
  pretend Archivist, a pretend ffmpeg, pretend screens and a pretend keyboard (the real ones are never touched). The pictures and
  ui-check.txt land in .\check-out.
#>
$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$hbRoot = (Resolve-Path (Join-Path $root '..\HashBoard')).Path
$bin    = Join-Path $hbRoot 'src\HashBoard\bin\Release\net10.0-windows'
$out    = Join-Path $root 'check-out'
$mods   = Join-Path ([IO.Path]::GetTempPath()) ('hb-mods-' + [guid]::NewGuid().ToString('N'))
$data   = Join-Path ([IO.Path]::GetTempPath()) ('hb-modules-check-' + [guid]::NewGuid().ToString('N'))

Write-Host 'Building (HashBoard too)...' -ForegroundColor Cyan
dotnet build (Join-Path $hbRoot 'src\HashBoard') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'HashBoard build failed.' }
dotnet build (Join-Path $hbRoot 'src\hb') -c Release --nologo -v q
Copy-Item (Join-Path $hbRoot 'src\hb\bin\Release\net10.0\hb.*') $bin -Force      # the screen check's Stop test needs hb beside it
dotnet build (Join-Path $root 'HashBoard.Modules.slnx') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

Write-Host 'Logic tests...' -ForegroundColor Cyan
dotnet run --project (Join-Path $root 'tests\HashBoard.Modules.Tests') -c Release --nologo --no-build | Select-Object -Last 1

foreach ($m in 'Discs', 'Archivist', 'Recorder', 'Lights') {
    $dst = Join-Path $mods $m.ToLowerInvariant()
    New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item (Join-Path $root "src\$m\bin\Release\net10.0-windows\*") $dst -Recurse
}

Write-Host 'Screen check (a couple of minutes)...' -ForegroundColor Cyan
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out, $data | Out-Null
$p = Start-Process (Join-Path $bin 'HashBoard.exe') -ArgumentList "--data `"$data`" --snap `"$out`" --modules `"$mods`"" -PassThru
if (-not $p.WaitForExit(600000)) { $p.Kill(); throw 'The screen check took more than 10 minutes.' }
$r = Get-Content (Join-Path $out 'ui-check.txt') -Encoding UTF8
$fail = @($r | Where-Object { $_ -clike 'FAIL *' })
Write-Host ("{0} passed, {1} failed" -f @($r | Where-Object { $_ -clike 'PASS *' }).Count, $fail.Count) -ForegroundColor ($(if ($fail.Count) { 'Red' } else { 'Green' }))
$fail
Remove-Item -Recurse -Force $data, $mods -ErrorAction SilentlyContinue

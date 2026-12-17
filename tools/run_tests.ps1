param(
    [switch]$Keep,
    [switch]$Stop,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$Specs
)

$ErrorActionPreference = "Continue"

$Repo      = Split-Path -Parent $PSScriptRoot
$GameDir   = if ($env:GAME_DIR) { $env:GAME_DIR } else { "C:\Program Files (x86)\Steam\steamapps\common\DawnOfWar4\DawnOfWar4" }
$BepDir    = Join-Path $GameDir "BepInEx"
$Plugins   = Join-Path $BepDir "plugins"
$ModCfgDir = Join-Path $BepDir "config\BetterHotkeys"
$ModCfg    = Join-Path $BepDir "config\dow4.betterhotkeys.cfg"
$ConfigDat = Join-Path (Split-Path -Parent $GameDir) "Config\config.dat"
$TestDir   = Join-Path $BepDir "config\BetterHotkeys.Tests"
$HostDir   = Join-Path $TestDir "host"
$SpecsDir  = Join-Path $Repo "mod\BetterHotkeys.Tests\specs"
$OutRoot   = Join-Path $Repo "mod\BetterHotkeys.Tests\results"

$ModDll    = Join-Path $Repo "mod\BetterHotkeys\bin\Release\net6.0\BetterHotkeys.dll"
$TestDll   = Join-Path $Repo "mod\BetterHotkeys.Tests\bin\Release\net6.0\BetterHotkeys.Tests.dll"
$HostDll   = Join-Path $Repo "mod\BetterHotkeys.TestHost\bin\Release\net6.0\BetterHotkeys.TestHost.dll"

$StateRoot = Join-Path $env:LOCALAPPDATA "BetterHotkeysTestRunner"
$Session   = Join-Path $StateRoot "session"
$BackupDir = Join-Path $StateRoot "backups"
$AppId     = 2272360
$TimeoutSec = if ($env:RUN_TIMEOUT) { [int]$env:RUN_TIMEOUT } else { 1500 }

function Fail([string]$msg) {
    Write-Error "run_tests.ps1: $msg"
    exit 2
}

function Get-GameProcs {
    Get-Process -Name "DawnOfWar4" -ErrorAction SilentlyContinue
}

function Read-Heartbeat {
    $statusFile = Join-Path $TestDir "status.json"
    if (-not (Test-Path $statusFile)) {
        return [PSCustomObject]@{ Age = 9999; TestDll = "-"; ModDll = "-"; Phase = "-"; HostDll = "-" }
    }
    try {
        $raw = Get-Content $statusFile -Raw | ConvertFrom-Json
        $age = [int]([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() - [long]$raw.time)
        return [PSCustomObject]@{
            Age     = [Math]::Max(0, $age)
            TestDll = if ($raw.testDll) { [string]$raw.testDll } else { "-" }
            ModDll  = if ($raw.modDll)  { [string]$raw.modDll }  else { "-" }
            Phase   = if ($raw.phase)   { [string]$raw.phase }   else { "-" }
            HostDll = if ($raw.hostDll) { [string]$raw.hostDll } else { "-" }
        }
    } catch {
        return [PSCustomObject]@{ Age = 9999; TestDll = "-"; ModDll = "-"; Phase = "-"; HostDll = "-" }
    }
}

function Test-HarnessAlive {
    (Read-Heartbeat).Age -lt 15
}

function Get-FileHashSafe([string]$path) {
    if (-not (Test-Path $path)) { return "absent" }
    (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Start-TestSession {
    New-Item -ItemType Directory -Path $Session -Force | Out-Null
    New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
    if (Test-Path $ModCfgDir) {
        $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
        Copy-Item -Path $ModCfgDir -Destination (Join-Path $BackupDir "BetterHotkeys-$stamp") -Recurse -Force
        Get-ChildItem -Path $BackupDir -Directory | Sort-Object CreationTime -Descending | Select-Object -Skip 10 | Remove-Item -Recurse -Force
    }
    if (Test-Path $ModCfg) {
        Copy-Item -Path $ModCfg -Destination (Join-Path $Session "dow4.betterhotkeys.cfg") -Force
    }
    if (Test-Path (Join-Path $BepDir "LogOutput.log")) {
        Copy-Item -Path (Join-Path $BepDir "LogOutput.log") -Destination (Join-Path $Session "LogOutput.log") -Force
    }
    @{
        ConfigDatSum = Get-FileHashSafe $ConfigDat
        ProfileSum   = Get-FileHashSafe (Join-Path $ModCfgDir "profile.json")
        CfgSum       = Get-FileHashSafe $ModCfg
    } | ConvertTo-Json | Set-Content -Path (Join-Path $Session "sums.json") -Encoding UTF8
}

function Stop-HarnessGame {
    if (Test-HarnessAlive) {
        $reqId = "quit-$(Get-Date -Format 'yyyyMMddHHmmssffff')"
        $quitObj = @{ Id = $reqId; Quit = $true } | ConvertTo-Json
        $tmp = Join-Path $TestDir "run.json.tmp"
        Set-Content -Path $tmp -Value $quitObj -Encoding UTF8
        Move-Item -Path $tmp -Destination (Join-Path $TestDir "run.json") -Force
        for ($i = 0; $i -lt 30; $i++) {
            if (-not (Get-GameProcs)) { break }
            Start-Sleep -Seconds 2
        }
    }
    $procs = Get-GameProcs
    if ($procs) {
        Write-Host "run_tests.ps1: stopping harness DawnOfWar4 process(es)..." -ForegroundColor Yellow
        $procs | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
}

function End-TestSession {
    if (-not (Test-Path $Session)) { return 0 }
    Remove-Item -Path (Join-Path $Plugins "BetterHotkeys.Tests.dll"), (Join-Path $Plugins "BetterHotkeys.TestHost.dll") -Force -ErrorAction SilentlyContinue
    if ((-not (Test-Path (Join-Path $Plugins "BetterHotkeys.dll"))) -and (Test-Path $ModDll)) {
        Copy-Item -Path $ModDll -Destination (Join-Path $Plugins "BetterHotkeys.dll") -Force
    }
    Remove-Item -Path $TestDir -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path (Join-Path $Session "dow4.betterhotkeys.cfg") -and (Test-Path (Split-Path -Parent $ModCfg))) {
        Copy-Item -Path (Join-Path $Session "dow4.betterhotkeys.cfg") -Destination $ModCfg -Force
    }
    if (Test-Path (Join-Path $Session "LogOutput.log")) {
        Copy-Item -Path (Join-Path $Session "LogOutput.log") -Destination (Join-Path $BepDir "LogOutput.log") -Force
    }
    $sumsPath = Join-Path $Session "sums.json"
    $bad = 0
    if (Test-Path $sumsPath) {
        $sums = Get-Content $sumsPath -Raw | ConvertFrom-Json
        if ((Get-FileHashSafe $ConfigDat) -ne $sums.ConfigDatSum) {
            Write-Error "run_tests.ps1: ERROR config.dat changed!"
            $bad = 1
        }
        if ((Get-FileHashSafe $ModCfg) -ne $sums.CfgSum) {
            Write-Error "run_tests.ps1: ERROR cfg differs after restore!"
            $bad = 1
        }
        if ((Get-FileHashSafe (Join-Path $ModCfgDir "profile.json")) -ne $sums.ProfileSum) {
            Write-Host "== profile.json changed during session (kept). Backup copy saved under $BackupDir."
        }
    }
    Remove-Item -Path $Session -Recurse -Force -ErrorAction SilentlyContinue
    if ($bad -eq 0) {
        Write-Host "== Session ended: test harness cleaned up, cfg and log restored, config.dat unchanged." -ForegroundColor Green
    }
    return $bad
}

function Stage-Builds {
    New-Item -ItemType Directory -Path $HostDir -Force | Out-Null
    foreach ($src in @(
        $ModDll,
        $TestDll,
        ([System.IO.Path]::ChangeExtension($ModDll, ".pdb")),
        ([System.IO.Path]::ChangeExtension($TestDll, ".pdb"))
    )) {
        if (Test-Path $src) {
            $dst = Join-Path $HostDir (Split-Path -Leaf $src)
            $tmp = "$dst.tmp"
            Copy-Item -Path $src -Destination $tmp -Force
            Move-Item -Path $tmp -Destination $dst -Force
        }
    }
    $genFile = Join-Path $HostDir "generation"
    $genTmp  = "$genFile.tmp"
    Set-Content -Path $genTmp -Value ([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds().ToString()) -NoNewline -Encoding ASCII
    Move-Item -Path $genTmp -Destination $genFile -Force
}

function Install-Host {
    Remove-Item -Path (Join-Path $Plugins "BetterHotkeys.dll"), (Join-Path $Plugins "BetterHotkeys.Tests.dll") -Force -ErrorAction SilentlyContinue
    Copy-Item -Path $HostDll -Destination (Join-Path $Plugins "BetterHotkeys.TestHost.dll") -Force
}

function Uninstall-Host {
    Remove-Item -Path (Join-Path $Plugins "BetterHotkeys.TestHost.dll") -Force -ErrorAction SilentlyContinue
    if (Test-Path $ModDll) {
        Copy-Item -Path $ModDll -Destination (Join-Path $Plugins "BetterHotkeys.dll") -Force
    }
}

if (-not (Test-Path $BepDir)) { Fail "BepInEx not found in $GameDir" }
if (-not (Test-Path $ConfigDat)) { Fail "config.dat not found at $ConfigDat" }

$running = @(Get-GameProcs)
$ours = 0
if ($running.Count -gt 0) {
    if ((Test-Path $Session) -and (Test-HarnessAlive)) {
        $ours = 1
    } else {
        Fail "DawnOfWar4 is running (PID $($running[0].Id)) without an active test harness session. Refusing to touch your game."
    }
} elseif (Test-Path $Session) {
    Write-Host "run_tests.ps1: previous session ended without game running; restoring state first." -ForegroundColor Yellow
    $rcPrev = End-TestSession
    if ($rcPrev -ne 0) { exit 2 }
}

if ($Stop) {
    if ($ours -eq 1) { Stop-HarnessGame }
    if (@(Get-GameProcs).Count -gt 0) { Fail "DawnOfWar4 is still running; session left open." }
    $rcStop = End-TestSession
    exit $rcStop
}

$resolvedSpecs = @()
if (-not $Specs -or $Specs.Count -eq 0) {
    $resolvedSpecs = @(Get-ChildItem -Path $SpecsDir -Filter "*.json" | Sort-Object Name | Select-Object -ExpandProperty FullName)
} else {
    foreach ($a in $Specs) {
        if (Test-Path $a) {
            $resolvedSpecs += (Resolve-Path $a).Path
        } elseif (Test-Path (Join-Path $SpecsDir "$a.json")) {
            $resolvedSpecs += (Resolve-Path (Join-Path $SpecsDir "$a.json")).Path
        } else {
            Fail "no spec '$a'"
        }
    }
}
if ($resolvedSpecs.Count -eq 0) { Fail "no specs found" }

Write-Host "== Building BetterHotkeys, BetterHotkeys.Tests, and BetterHotkeys.TestHost" -ForegroundColor Cyan
foreach ($proj in @(
    (Join-Path $Repo "mod\BetterHotkeys\BetterHotkeys.csproj"),
    (Join-Path $Repo "mod\BetterHotkeys.Tests\BetterHotkeys.Tests.csproj"),
    (Join-Path $Repo "mod\BetterHotkeys.TestHost\BetterHotkeys.TestHost.csproj")
)) {
    dotnet build $proj -c Release -p:GameDir="$GameDir" --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail "build failed for $proj" }
}
if (-not ((Test-Path $ModDll) -and (Test-Path $TestDll) -and (Test-Path $HostDll))) {
    Fail "one or more build DLLs are missing"
}

$modSum  = Get-FileHashSafe $ModDll
$testSum = Get-FileHashSafe $TestDll
$hostSum = Get-FileHashSafe $HostDll

if ($ours -eq 1) {
    $hb = Read-Heartbeat
    if ($hb.TestDll -eq $testSum -and $hb.ModDll -eq $modSum) {
        Write-Host "== Reusing running harness game (DLLs unchanged)" -ForegroundColor Green
    } elseif ($hb.HostDll -eq $hostSum -and $hb.Phase -eq "Idle") {
        Write-Host "== Hot-swapping rebuilt DLLs into running harness game..." -ForegroundColor Cyan
        Stage-Builds
        $t0 = Get-Date
        $swapped = $false
        while (((Get-Date) - $t0).TotalSeconds -lt 60) {
            if (-not (Get-GameProcs)) { break }
            $cur = Read-Heartbeat
            if ($cur.TestDll -eq $testSum -and $cur.ModDll -eq $modSum) {
                $swapped = $true
                break
            }
            Start-Sleep -Seconds 1
        }
        if ($swapped) {
            Write-Host "   hot-reloaded in $([math]::Round(((Get-Date) - $t0).TotalSeconds, 1))s" -ForegroundColor Green
            Copy-Item -Path $ModDll -Destination (Join-Path $Plugins "BetterHotkeys.dll") -Force
        } else {
            Write-Host "== Hot-reload timed out after 60s; restarting harness game..." -ForegroundColor Yellow
            Stop-HarnessGame
            $ours = 0
        }
    } else {
        Write-Host "== Cannot hot-swap in phase '$($hb.Phase)'; restarting harness game..." -ForegroundColor Yellow
        Stop-HarnessGame
        $ours = 0
    }
}

$launched = 0
if ($ours -eq 0) {
    if (-not (Test-Path $Session)) { Start-TestSession }
    if (Test-Path $TestDir) { Remove-Item -Path $TestDir -Recurse -Force }
    New-Item -ItemType Directory -Path $TestDir -Force | Out-Null
    Stage-Builds
    Install-Host
    $launched = 1
}

$runId = Get-Date -Format "yyyyMMdd-HHmmss"
$testsList = @()
foreach ($p in $resolvedSpecs) {
    $testsList += (Get-Content $p -Raw | ConvertFrom-Json)
}
$testsList = @($testsList | Sort-Object @{ Expression = { if ($null -ne $_.order) { [int]$_.order } else { 50 } } }, @{ Expression = { [string]$_.name } })

$reqObj = @{
    Id        = $runId
    KeepAlive = [bool]$Keep
    Tests     = $testsList
}
$reqJson = $reqObj | ConvertTo-Json -Depth 100
$reqTmp  = Join-Path $TestDir "run.json.tmp"
Set-Content -Path $reqTmp -Value $reqJson -Encoding UTF8
Move-Item -Path $reqTmp -Destination (Join-Path $TestDir "run.json") -Force

$profileBefore = Get-FileHashSafe (Join-Path $ModCfgDir "profile.json")
$specNames = ($resolvedSpecs | ForEach-Object { [System.IO.Path]::GetFileNameWithoutExtension($_) }) -join ", "
Write-Host "== Request $runId [$specNames] (KeepAlive=$($Keep.IsPresent))" -ForegroundColor Cyan

if ($launched -eq 1) {
    Write-Host "   launching Dawn of War IV (AppId $AppId) via Steam..."
    Start-Process "steam://rungameid/$AppId"
    $tLaunch = Get-Date
    while (-not (Get-GameProcs) -and (((Get-Date) - $tLaunch).TotalSeconds -lt 180)) {
        Start-Sleep -Seconds 2
    }
    if (-not (Get-GameProcs)) {
        [void](End-TestSession)
        Fail "game did not start within 180s"
    }
    Write-Host "   DawnOfWar4 process running" -ForegroundColor Green
}

$outDir = Join-Path $OutRoot $runId
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$startTime = Get-Date
$removedHost = $false
$status = "timeout"
$summaryFile = Join-Path $TestDir "summary-$runId.txt"
$resultsFile = Join-Path $TestDir "results-$runId.json"

while (((Get-Date) - $startTime).TotalSeconds -lt $TimeoutSec) {
    if (-not $removedHost -and (Test-HarnessAlive)) {
        Uninstall-Host
        $removedHost = $true
    }
    if (Test-Path $summaryFile) {
        $status = "done"
        break
    }
    if (-not (Get-GameProcs)) {
        $status = "exited"
        break
    }
    Start-Sleep -Seconds 3
}

if (Test-Path $resultsFile) { Copy-Item -Path $resultsFile -Destination (Join-Path $outDir "results.json") -Force }
if (Test-Path $summaryFile) { Copy-Item -Path $summaryFile -Destination (Join-Path $outDir "summary.txt") -Force }
Get-ChildItem -Path $TestDir -Filter "shot-*.png" -ErrorAction SilentlyContinue | ForEach-Object {
    Move-Item -Path $_.FullName -Destination (Join-Path $outDir $_.Name) -Force
}
if (Test-Path (Join-Path $BepDir "LogOutput.log")) {
    Copy-Item -Path (Join-Path $BepDir "LogOutput.log") -Destination (Join-Path $outDir "LogOutput.log") -Force
}

$exitCode = 0
$outSummary = Join-Path $outDir "summary.txt"
if (Test-Path $outSummary) {
    Get-Content $outSummary
    $firstLine = (Get-Content $outSummary -TotalCount 1)
    if ($firstLine -notmatch "^PASSED") { $exitCode = 1 }
} else {
    Write-Host "   no summary ($status). Tail of LogOutput.log:" -ForegroundColor Yellow
    if (Test-Path (Join-Path $outDir "LogOutput.log")) {
        Get-Content (Join-Path $outDir "LogOutput.log") -Tail 25
    }
    $exitCode = 1
}

$outLog = Join-Path $outDir "LogOutput.log"
if ((Test-Path $outLog) -and (Select-String -Path $outLog -Pattern "Patches applied more than once" -Quiet)) {
    Write-Host "   WARNING: 'Patches applied more than once' detected in LogOutput.log; consider -Stop and relaunch." -ForegroundColor Yellow
}
if ((Get-FileHashSafe (Join-Path $ModCfgDir "profile.json")) -ne $profileBefore) {
    Write-Host "   WARNING: player's profile.json hash changed during this run." -ForegroundColor Yellow
}

$elapsed = [math]::Round(((Get-Date) - $startTime).TotalSeconds, 1)
Write-Host "   results saved to: $outDir ($elapsed s, status=$status)"

if ($Keep -and $status -eq "done" -and (@(Get-GameProcs).Count -gt 0)) {
    Write-Host "== Game left running in harness Idle mode. Re-run with -Keep to hot-swap changes, or -Stop to quit and restore." -ForegroundColor Green
    exit $exitCode
}

Stop-HarnessGame
if (@(Get-GameProcs).Count -gt 0) { Fail "DawnOfWar4 still running; session left open." }
$endCode = End-TestSession
if ($endCode -ne 0) { $exitCode = 2 }
exit $exitCode

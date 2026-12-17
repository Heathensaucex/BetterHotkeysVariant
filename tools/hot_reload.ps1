param(
    [switch]$Start,
    [switch]$Reload,
    [switch]$Stop
)

$ErrorActionPreference = "Stop"

$Repo      = Split-Path -Parent $PSScriptRoot
$GameDir   = if ($env:GAME_DIR) { $env:GAME_DIR } else { "C:\Program Files (x86)\Steam\steamapps\common\DawnOfWar4\DawnOfWar4" }
$BepDir    = Join-Path $GameDir "BepInEx"
$Plugins   = Join-Path $BepDir "plugins"
$TestDir   = Join-Path $BepDir "config\BetterHotkeys.Tests"
$HostDir   = Join-Path $TestDir "host"

$ModDll    = Join-Path $Repo "mod\BetterHotkeys\bin\Release\net6.0\BetterHotkeys.dll"
$TestDll   = Join-Path $Repo "mod\BetterHotkeys.Tests\bin\Release\net6.0\BetterHotkeys.Tests.dll"
$HostDll   = Join-Path $Repo "mod\BetterHotkeys.TestHost\bin\Release\net6.0\BetterHotkeys.TestHost.dll"
$AppId     = 2272360

function Build-All {
    Write-Host "== Building BetterHotkeys, BetterHotkeys.Tests, and BetterHotkeys.TestHost..." -ForegroundColor Cyan
    foreach ($proj in @(
        (Join-Path $Repo "mod\BetterHotkeys\BetterHotkeys.csproj"),
        (Join-Path $Repo "mod\BetterHotkeys.Tests\BetterHotkeys.Tests.csproj"),
        (Join-Path $Repo "mod\BetterHotkeys.TestHost\BetterHotkeys.TestHost.csproj")
    )) {
        dotnet build $proj -c Release -p:GameDir="$GameDir" --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "Build failed for $proj" }
    }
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

if ($Stop) {
    Write-Host "== Stopping Dawn of War IV and restoring normal plugin..." -ForegroundColor Yellow
    Get-Process -Name "DawnOfWar4" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Remove-Item -Path (Join-Path $Plugins "BetterHotkeys.TestHost.dll"), (Join-Path $Plugins "BetterHotkeys.Tests.dll") -Force -ErrorAction SilentlyContinue
    if (Test-Path $ModDll) {
        Copy-Item -Path $ModDll -Destination (Join-Path $Plugins "BetterHotkeys.dll") -Force
    }
    Remove-Item -Path $TestDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "[OK] Restored normal BetterHotkeys.dll in BepInEx\plugins." -ForegroundColor Green
    exit 0
}

if ($Reload) {
    if (-not (Get-Process -Name "DawnOfWar4" -ErrorAction SilentlyContinue)) {
        throw "DawnOfWar4 is not running. Use -Start first."
    }
    Build-All
    Stage-Builds
    Write-Host "[OK] Staged new build and bumped host\generation. TestHost will hot-swap it into the running game." -ForegroundColor Green
    exit 0
}

# Default or -Start: launch a normal game hosted by TestHost (no run.json = stays Idle in normal play)
if (Get-Process -Name "DawnOfWar4" -ErrorAction SilentlyContinue) {
    Write-Host "DawnOfWar4 is already running. Use -Reload to hot-swap code changes, or -Stop to clean up." -ForegroundColor Yellow
    exit 0
}

Build-All
if (Test-Path $TestDir) { Remove-Item -Path $TestDir -Recurse -Force }
New-Item -ItemType Directory -Path $TestDir -Force | Out-Null
Stage-Builds

# Swap plugins so TestHost owns loading BetterHotkeys.dll
Remove-Item -Path (Join-Path $Plugins "BetterHotkeys.dll"), (Join-Path $Plugins "BetterHotkeys.Tests.dll") -Force -ErrorAction SilentlyContinue
Copy-Item -Path $HostDll -Destination (Join-Path $Plugins "BetterHotkeys.TestHost.dll") -Force

Write-Host "== Launching Dawn of War IV via Steam (AppId $AppId) in live hot-reload mode..." -ForegroundColor Cyan
Start-Process "steam://rungameid/$AppId"
Write-Host "[OK] Play any race normally. Edit your .cs files and run with -Reload whenever you want to hot-swap changes." -ForegroundColor Green

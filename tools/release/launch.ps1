# Starts the game with the program in this folder, in its window, and waits for it to end. Started by
# series-x.cmd (the game sees an Xbox Series X) and series-s.cmd (which passes -SeriesS); both hand on
# -Intro, which keeps the game's intro video.
#
# The game's folder and the options are read from options.ini in the package's folder (options.ps1;
# configure.cmd writes the folder, the output size and the add-ons into it), at each launch. The
# shader cache, the game's saves and settings, and the log stay there too: cache\, data\,
# logs\play.log (written anew at each launch). Nothing is asked and nothing is downloaded here: DLSS's, Streamline's and FSR's
# libraries are configure.cmd's to fetch, and the game starts without those that are not there.
param([switch]$Intro, [switch]$SeriesS)
$ErrorActionPreference = 'Stop'
$bin = $PSScriptRoot
$here = Split-Path -Parent $bin

. (Join-Path $bin 'options.ps1')
. (Join-Path $bin 'libraries.ps1')
$ini = Join-Path $here 'options.ini'
$opt = Read-Options $ini
$owned = @(Get-OwnedAddons $opt['licenses'] $ini)

if (-not $opt['game_dir']) { throw "no game folder in ${ini}: run configure.cmd first" }
$title = Join-Path $opt['game_dir'] 'game_scarlett_master.exe'
if (-not (Test-Path -LiteralPath $title)) { throw "no game at ${title}: run configure.cmd again" }

# Only these switches: none taken over from the shell this is started in.
Get-ChildItem env:LARP_* | ForEach-Object { Remove-Item "env:$($_.Name)" }
$env:LARP_CACHE_DIR = Join-Path $here 'cache'
$env:LARP_DATA_DIR = Join-Path $here 'data'
# Frame-rate cap; without the variable the game keeps the one settings.ini / F10 holds.
if ($opt['frame_rate'] -ne 'default') { $env:LARP_FRAME_RATE = $opt['frame_rate'] }
# The output size the game renders at; without the variable the game keeps the one its settings hold.
if ($opt['resolution'] -ne 'default') { $env:LARP_RESOLUTION = $opt['resolution'] }
# DLSS's and FSR's libraries, where configure.cmd put them. Streamline's folder is bin\streamline,
# where the program looks for it by itself.
$env:LARP_DLSS_PATH = Join-Path $bin 'dlss'
$env:LARP_FSR_PATH = Join-Path $bin 'fsr'
# Intel XeSS frame generation (the launcher's Frame Generation box): 2 to 4, 0 off. Intel's libxess_fg.dll and
# libxell.dll go in bin\xess; cards other than Intel's get 2x.
$env:LARP_XESS_PATH = Join-Path $bin 'xess'
$env:LARP_XESS_FG = '0'
$env:LARP_NR = ''
$env:NR_VRAM_RESERVE_MB = '256'
$env:NR_VRAM_LOW_MB = '128'
# 3x and 4x on cards other than Intel's: Intel's checks patched in memory, unsupported by Intel (the launcher
# sets it for those choices only).
$env:LARP_XESS_UNLOCK = '0'
$env:LARP_ANTILAG2 = '0'
$env:LARP_DSTORAGE_PRIORITY = '-1'
$env:LARP_DSTORAGE_WORKERS = 'auto'
# Pipeline compile worker threads: '' = full burst (all logical cores, up to 32), or a number like '4', '6', '8', '10'.
$env:LARP_PRELOAD_THREADS = ''
# AMD RDNA 3/4 + NVMe optimizations (persisted by Americas Launcher):
# - Disable FSR 4 auto-exposure shadow crush on RDNA 3/4 (native FP8 FSR 4.1.2 keeps the title's own pre_exposure).
$env:LARP_FSR_AUTO_EXPOSURE = '0'
# - Cap non-lasting graphics pipeline compile stalls per frame (v1.1.6 #335 still waits on critical/BRDF/compute pipelines).
$env:LARP_PIPELINE_WAIT_MS = '8'
# - Larger DirectStorage staging buffer for PCIe 4.0 NVMe streaming.
$env:LARP_DSTORAGE_STAGING_MB = '128'
# - Clean borderless 1440p VRR output (avoids Alt+Enter white-screen quirk) & skip 4K startup intro.
$env:LARP_DISPLAY_MODE = 'borderless'
$env:LARP_SKIP_INTRO = '1'
# larp #572: a new non-critical pipeline keeps the 8 ms cap on later frames too (pop-in instead of a multi-second freeze).
$env:LARP_PIPELINE_WAIT_MULTI_DROP = '1'
# larp #604 (AMD): pooled host copies instead of a CreateCommittedResource per upload.
$env:LARP_COPY_SLAB = '1'
# larp #654: sound threads in Windows' Pro Audio class (no crackle under CPU load).
$env:LARP_SOUND_THREADS = '1'
# Offload Opus audio decoding off the title's thread onto a background sound thread.
$env:LARP_APU_AHEAD = '1'
# Cap pre-pinned previously-drawn graphics pipelines (fewer first-use hitches; 0=off, 1=all, N=first N).
$env:LARP_KEEP_DRAWN_PIPELINES = '1500'
# Input profile: auto (controller + mouse & keyboard seamlessly, custom binds in controls.ini).
$env:LARP_CONTROLS = 'auto'
$absent = @(Get-LibrarySets | Where-Object { @(Get-MissingFiles $bin $_).Count } | ForEach-Object { $_.name })
if ($owned.Count) { $env:LARP_LICENSES = ($owned | ForEach-Object { $Addons[$_].id }) -join ',' }

$logs = Join-Path $here 'logs'
New-Item -ItemType Directory -Force $env:LARP_CACHE_DIR, $env:LARP_DATA_DIR, $logs | Out-Null
$log = Join-Path $logs 'play.log'
Set-Location $here
$args_ = @('run', "`"$title`"", '--execute')
if ($SeriesS) { $args_ += @('--console', 'series-s') }
if ($opt['stream_budget'] -ne 'default') { $args_ += @('--stream-budget', $opt['stream_budget']) }
# Cap card memory at 11 GB ONLY when DLSS 5 (LARP_NR) is active, so its network keeps room without starving 16 GB+ GPUs.
if ($env:LARP_NR) { $args_ += @('--card-budget', '11264') }
$args_ += '--'
if (-not $Intro) { $args_ += '-skipToIIS' }
Write-Host "game: $title, as an Xbox Series $(if ($SeriesS) { 'S' } else { 'X' })"
Write-Host "options.ini: $($opt['frame_rate']) frames a second, output size $($opt['resolution']), stream budget $($opt['stream_budget']), add-ons owned: $(if ($owned.Count) { $owned -join ', ' } else { 'none' })"
if ($absent.Count) { Write-Host "not in bin\: $($absent -join ', ') (the game runs without; configure.cmd downloads them)" }
Write-Host "log:  $log"
# Register larp.exe as High Performance GPU in Windows DirectX settings so WDDM prioritizes its VRAM budget.
try {
    $gpuKey = 'HKCU:\Software\Microsoft\DirectX\UserGpuPreferences'
    if (-not (Test-Path $gpuKey)) { New-Item -Path $gpuKey -Force | Out-Null }
    Set-ItemProperty -Path $gpuKey -Name (Join-Path $bin 'larp.exe') -Value 'GpuPreference=2;' -ErrorAction SilentlyContinue
} catch {}
# Worker placement: leave LARP_WORKER_PLACEMENT unset so pipeline compile workers burst across all cores
# (unless capped via LARP_PRELOAD_THREADS) while DirectStorage, shadow refresh, and reaper stay on E-cores
# on hybrid Intel CPUs instead of competing with game threads on P-cores.
$p = Start-Process -FilePath (Join-Path $bin 'larp.exe') -ArgumentList $args_ -NoNewWindow -PassThru `
    -RedirectStandardOutput $log -RedirectStandardError "$log.err"
$null = $p.Handle
try { $p.PriorityClass = 'AboveNormal' } catch {}
$p.WaitForExit()
Get-Content "$log.err" | Add-Content $log
Remove-Item -LiteralPath "$log.err"
Write-Host "exit $($p.ExitCode)"
exit $p.ExitCode

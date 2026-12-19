param(
    [string]$Msys2Root = $(if ($env:MSYS2_ROOT) { $env:MSYS2_ROOT } else { "C:\msys64" }),
    [string]$FFmpegTag = "n7.1.1"
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path "$PSScriptRoot\..").Path
$destZip = Join-Path $repoRoot "osu.Game.Rulesets.Replayer\Resources\Native\ffmpeg-win-x64.zip"

Write-Output "=========================================================="
Write-Output "   Replayer Custom FFmpeg Minimal Build Toolchain"
Write-Output "=========================================================="
Write-Output "Target MSYS2 Path : $Msys2Root"
Write-Output "FFmpeg Tag/Branch : $FFmpegTag"
Write-Output "Output Native Zip : $destZip"
Write-Output ""

# 1. Locate or install MSYS2
$bash = Join-Path $Msys2Root "usr\bin\bash.exe"

if (-not (Test-Path $bash))
{
    if ((Test-Path "C:\msys64\usr\bin\bash.exe") -and -not (Test-Path $Msys2Root))
    {
        Write-Output "Found existing MSYS2 at C:\msys64, copying/moving to $Msys2Root..."
        Copy-Item -Path "C:\msys64" -Destination $Msys2Root -Recurse -Force
    }
    else
    {
        Write-Output "MSYS2 not found at $Msys2Root. Installing MSYS2 via winget..."
        winget install MSYS2.MSYS2 --location $Msys2Root --silent --accept-package-agreements --accept-source-agreements
        
        # If winget installed to default C:\msys64 instead of requested Msys2Root, move it over
        if (-not (Test-Path $bash) -and (Test-Path "C:\msys64\usr\bin\bash.exe"))
        {
            Write-Output "Relocating MSYS2 from C:\msys64 to $Msys2Root..."
            $parent = Split-Path $Msys2Root -Parent
            if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force }
            Move-Item -Path "C:\msys64" -Destination $Msys2Root -Force
        }
    }
}

if (-not (Test-Path $bash))
{
    throw "MSYS2 installation failed or bash.exe not found at $bash"
}

Write-Output "Using MSYS2 at: $Msys2Root"

# Helper function to invoke MSYS2 bash with MinGW64 environment
function Invoke-Msys2([string]$cmd)
{
    Write-Output ">> [MSYS2] $cmd"
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $bash
    $psi.Arguments = "-lc ""$cmd"""
    $psi.EnvironmentVariables["MSYSTEM"] = "MINGW64"
    $psi.EnvironmentVariables["CHERE_INVOKING"] = "1"
    $psi.EnvironmentVariables["PATH"] = "/mingw64/bin:/usr/bin:" + $psi.EnvironmentVariables["PATH"]
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $false
    $psi.RedirectStandardError = $false
    $proc = [System.Diagnostics.Process]::Start($psi)
    $proc.WaitForExit()
    if ($proc.ExitCode -ne 0)
    {
        throw "MSYS2 command failed with exit code $($proc.ExitCode)"
    }
}

# 2. Install MinGW-w64 toolchain in MSYS2
Write-Output ""
Write-Output "Step 1: Ensuring MinGW-w64 build tools in MSYS2..."
Invoke-Msys2 "pacman -S --needed --noconfirm mingw-w64-x86_64-gcc mingw-w64-x86_64-nasm make diffutils pkgconf git"

# 3. Prepare FFmpeg source code (7.1 branch)
$thirdPartyDir = Join-Path $repoRoot "third_party"
if (-not (Test-Path $thirdPartyDir)) { New-Item -ItemType Directory -Path $thirdPartyDir -Force }
$ffmpegSrc = Join-Path $thirdPartyDir "FFmpeg-$FFmpegTag"

if (-not (Test-Path (Join-Path $ffmpegSrc "configure")))
{
    Write-Output ""
    Write-Output "Step 2: Cloning FFmpeg $FFmpegTag..."
    git clone --depth 1 -b $FFmpegTag https://github.com/FFmpeg/FFmpeg.git $ffmpegSrc
}

# Convert Windows path to MSYS2 POSIX path
$msysSrc = ($ffmpegSrc -replace '\\', '/' -replace '^([a-zA-Z]):', '/$1').ToLower()
$distDir = "$msysSrc/dist"

# 4. Configure & Compile minimal FFmpeg
Write-Output ""
Write-Output "Step 3: Configuring minimal LGPL FFmpeg..."
$configureCmd = "cd '$msysSrc' && ./configure " +
    "--prefix='$distDir' " +
    "--enable-shared " +
    "--disable-static " +
    "--disable-gpl " +
    "--disable-version3 " +
    "--disable-nonfree " +
    "--disable-programs " +
    "--disable-doc " +
    "--disable-avdevice " +
    "--disable-avfilter " +
    "--disable-postproc " +
    "--disable-network " +
    "--disable-everything " +
    "--enable-protocol=file,pipe " +
    "--enable-demuxer=mov,mp4,rawvideo,mp3,ogg,wav,pcm_s16le,pcm_f32le " +
    "--enable-muxer=mp4,mov " +
    "--enable-decoder=pcm_s16le,pcm_f32le,rawvideo,mp3,mp3float,vorbis,h264,hevc " +
    "--enable-encoder=aac " +
    "--enable-parser=h264,hevc,av1,mpegaudio,vorbis " +
    "--enable-bsf=h264_mp4toannexb,hevc_mp4toannexb " +
    "--disable-debug " +
    "--disable-autodetect " +
    "--arch=x86_64"

Invoke-Msys2 $configureCmd

Write-Output ""
Write-Output "Step 4: Compiling FFmpeg (parallel build)..."
$nproc = (Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors
if (-not $nproc -or $nproc -lt 1) { $nproc = 8 }
Invoke-Msys2 "cd '$msysSrc' && make -j$nproc && make install"

# 5. Verify & Strip output DLLs
$binDir = Join-Path $ffmpegSrc "dist\bin"
Write-Output ""
Write-Output "Step 5: Verifying built libraries in $binDir..."

# Ensure libwinpthread-1.dll is copied alongside FFmpeg DLLs
$winpthreadSrc = Join-Path $Msys2Root "mingw64\bin\libwinpthread-1.dll"
if (Test-Path $winpthreadSrc)
{
    Copy-Item -Path $winpthreadSrc -Destination (Join-Path $binDir "libwinpthread-1.dll") -Force
}

$requiredDlls = @(
    "avcodec-61.dll",
    "avformat-61.dll",
    "avutil-59.dll",
    "swresample-5.dll",
    "swscale-8.dll",
    "libwinpthread-1.dll"
)

$dllPaths = @()
foreach ($dll in $requiredDlls)
{
    $p = Join-Path $binDir $dll
    if (-not (Test-Path $p))
    {
        throw "Expected compiled library not found: $p"
    }
    $dllPaths += $p
    $size = (Get-Item $p).Length
    Write-Output "  Built: $dll ($([math]::Round($size / 1MB, 2)) MB, $size bytes)"
}

Write-Output "Stripping debug symbols from DLLs..."
Invoke-Msys2 "cd '$distDir/bin' && strip *.dll"

# Print stripped sizes
Write-Output "Stripped sizes:"
foreach ($dll in $requiredDlls)
{
    $p = Join-Path $binDir $dll
    $size = (Get-Item $p).Length
    Write-Output "  Stripped: $dll ($([math]::Round($size / 1MB, 2)) MB, $size bytes)"
}

# 6. Compress and update project resource
Write-Output ""
Write-Output "Step 6: Packaging into $destZip..."
$nativeDir = Split-Path $destZip -Parent
if (-not (Test-Path $nativeDir)) { New-Item -ItemType Directory -Path $nativeDir -Force }
if (Test-Path $destZip) { Remove-Item $destZip -Force }

Compress-Archive -Path $dllPaths -DestinationPath $destZip -CompressionLevel Optimal
$finalZipSize = (Get-Item $destZip).Length
Write-Output "Custom minimal FFmpeg bundle created successfully!"
Write-Output "Compressed ZIP size: $([math]::Round($finalZipSize / 1MB, 2)) MB ($finalZipSize bytes)"

Write-Output ""
Write-Output "=========================================================="
Write-Output "   Custom FFmpeg build completed successfully!"
Write-Output "=========================================================="

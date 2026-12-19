param(
    [string]$Configuration = "Release",
    [string[]]$DeployPaths = @(),
    [switch]$Pause
)

# Release build script for the Replayer ruleset.
#
# Produces a single, self-contained osu.Game.Rulesets.Replayer.dll that can be dropped into the
# game's `rulesets` folder on its own. The ruleset needs HarmonyLib at runtime for hot-injection,
# so ILRepack merges it in and /internalize marks the merged types internal so they cannot collide
# with any other copy in the process.

$ErrorActionPreference = "Stop"

$projectDir = Join-Path $PSScriptRoot "osu.Game.Rulesets.Replayer"
$buildPath = Join-Path $projectDir "publish"
$output = Join-Path $buildPath "osu.Game.Rulesets.Replayer.dll"
$source = Join-Path $buildPath "osu.Game.Rulesets.Replayer.source.dll"

$harmonyVersion = if ($env:REPLAYER_HARMONY_VERSION) { $env:REPLAYER_HARMONY_VERSION } else { "2.4.2" }
$harmonyPath = Join-Path $HOME ".nuget/packages/lib.harmony/$harmonyVersion/lib/net10.0/0Harmony.dll"

$ffmpegAutoGenPath = Join-Path $HOME ".nuget/packages/ffmpeg.autogen/7.0.0/lib/netstandard2.1/FFmpeg.AutoGen.dll"
if (-not (Test-Path $ffmpegAutoGenPath))
{
    $ffmpegAutoGenPath = Join-Path $HOME ".nuget/packages/ffmpeg.autogen/7.0.0/lib/netstandard2.0/FFmpeg.AutoGen.dll"
}

$vorticeMFPath = Join-Path $HOME ".nuget/packages/vortice.mediafoundation/2.4.2/lib/net6.0/Vortice.MediaFoundation.dll"

$frameworkDir = Get-ChildItem -Path (Join-Path $HOME ".nuget/packages/ppy.osu.framework") -Directory -ErrorAction SilentlyContinue |
    Where-Object { Test-Path (Join-Path $_.FullName "lib/net10.0/osu.Framework.dll") } |
    Sort-Object { try { [System.Version]$_.Name } catch { $_.Name } } -Descending |
    Select-Object -First 1

$frameworkLib = if ($frameworkDir) { Join-Path $frameworkDir.FullName "lib/net10.0" } else { $null }

if (Test-Path $buildPath)
{
    Remove-Item $buildPath -Recurse -Force
}

Write-Output "Building $projectDir ($Configuration)..."
dotnet build $projectDir -c $Configuration -o $buildPath

if (-not (Test-Path $output))
{
    throw "Build produced no output at $output"
}

if (-not (Test-Path $harmonyPath))
{
    throw "0Harmony.dll not found at $harmonyPath. Please ensure Lib.Harmony 2.4.2 package is restored."
}

if (Test-Path $source)
{
    Remove-Item $source -Force
}

Rename-Item $output "osu.Game.Rulesets.Replayer.source.dll"

Write-Output "Restoring dotnet tools..."
Push-Location $PSScriptRoot
try
{
    dotnet tool restore

    Write-Output "Running ILRepack to bundle Harmony, FFmpeg.AutoGen, and Vortice.MediaFoundation into standalone Ruleset DLL..."

    $libArgs = @("-lib:$buildPath")
    if ($frameworkLib)
    {
        $libArgs += "-lib:$frameworkLib"
    }

    $sharpgenDir = Join-Path $HOME ".nuget/packages/sharpgen.runtime/2.0.0-beta.13/lib/net6.0"
    if (Test-Path $sharpgenDir)
    {
        $libArgs += "-lib:$sharpgenDir"
    }

    $vorticeDXGIDir = Join-Path $HOME ".nuget/packages/vortice.dxgi/2.4.2/lib/net6.0"
    if (Test-Path $vorticeDXGIDir)
    {
        $libArgs += "-lib:$vorticeDXGIDir"
    }

    $vorticeD3D11Dir = Join-Path $HOME ".nuget/packages/vortice.direct3d11/2.4.2/lib/net6.0"
    if (Test-Path $vorticeD3D11Dir)
    {
        $libArgs += "-lib:$vorticeD3D11Dir"
    }

    dotnet tool run ilrepack -out:$output `
        $source `
        $harmonyPath `
        $ffmpegAutoGenPath `
        $vorticeMFPath `
        @libArgs `
        /internalize

    if ($LASTEXITCODE -ne 0)
    {
        throw "ILRepack failed with exit code $LASTEXITCODE"
    }

    $satelliteDlls = Get-ChildItem -Path $buildPath -Filter "osu.Game.Rulesets.Replayer.resources.dll" -Recurse |
        Where-Object { $_.Directory.FullName -ne $buildPath }

    if ($satelliteDlls.Count -gt 0)
    {
        Write-Output "Embedding $($satelliteDlls.Count) satellite resource assemblies into $output..."
        $embedArgs = @()
        foreach ($sat in $satelliteDlls)
        {
            $culture = $sat.Directory.Name
            $resName = "osu.Game.Rulesets.Replayer.Resources.Satellite.$culture.dll"
            $embedArgs += $resName
            $embedArgs += $sat.FullName
        }

        $embedderProject = Join-Path $PSScriptRoot "tools/ResourceEmbedder/ResourceEmbedder.csproj"
        dotnet run --project $embedderProject -c Release -- @libArgs $output @embedArgs
        if ($LASTEXITCODE -ne 0)
        {
            throw "ResourceEmbedder failed with exit code $LASTEXITCODE"
        }

        # Remove satellite culture directories to ensure true single-file output
        foreach ($sat in $satelliteDlls)
        {
            $cultureDir = $sat.Directory.FullName
            if (Test-Path $cultureDir)
            {
                Remove-Item -Path $cultureDir -Recurse -Force
            }
        }
    }

    # Clean up intermediate source dll
    if (Test-Path $source)
    {
        Remove-Item $source -Force
    }

    # Clean up referenced solution build files copied by dotnet build
    $cleanupFiles = @(
        "osu.Game.dll",
        "osu.Game.pdb",
        "osu.Game.xml",
        "osu.Game.deps.json",
        "osu.Game.Rulesets.Replayer.deps.json",
        "0Harmony.dll",
        "FFmpeg.AutoGen.dll",
        "Vortice.Direct3D11.dll",
        "Vortice.DXGI.dll",
        "Vortice.DirectX.dll",
        "Vortice.Mathematics.dll",
        "SharpGen.Runtime.dll"
    )
    foreach ($f in $cleanupFiles)
    {
        $target = Join-Path $buildPath $f
        if (Test-Path $target)
        {
            Remove-Item $target -Force
        }
    }
}
finally
{
    Pop-Location
}

Write-Output ""
Write-Output "Single-file release artifact successfully created:"
Write-Output "  $output"

if ($DeployPaths.Count -eq 0 -and -not [string]::IsNullOrWhiteSpace($env:REPLAYER_DEPLOY_DIRS))
{
    $DeployPaths = $env:REPLAYER_DEPLOY_DIRS -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
}

foreach ($targetDir in $DeployPaths)
{
    if (Test-Path $targetDir)
    {
        try
        {
            Copy-Item -Path $output -Destination (Join-Path $targetDir "osu.Game.Rulesets.Replayer.dll") -Force
            Write-Output "Deployed to $(Join-Path $targetDir 'osu.Game.Rulesets.Replayer.dll')"
        }
        catch
        {
            Write-Warning "Could not copy to $targetDir ($($_.Exception.Message))."
        }
    }
    else
    {
        Write-Warning "Deploy directory does not exist: $targetDir"
    }
}
Write-Output ""
Write-Output "All dependencies (Lib.Harmony, FFmpeg.AutoGen, Vortice.MediaFoundation) and localization resources (zh, zh-Hant) are bundled into this single DLL."
Write-Output "Install it by copying that single file into the game's 'rulesets' folder:"
Write-Output "  portable install : <osu! folder>\rulesets\"
Write-Output "  normal install   : %APPDATA%\osu\rulesets\"

if ($Pause)
{
    pause
}

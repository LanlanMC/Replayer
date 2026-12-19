# Replayer - In-Game Replay Video Renderer for osu!lazer

A ruleset-based in-game replay video rendering and export plugin for **osu!(lazer)**. It integrates directly into the game client by registering as a `Ruleset`.

> **Platform note**: Current hardware encoding and native bundling target **Windows (`win-x64`)**.

---

## Features

- **Leaderboard Integration**: Adds a "Render Video" option directly to score context menus on leaderboards.
- **Dedicated Settings Screen**: Configure framerate, video encoder, quality (CRF), audio bitrate, video-only mode, HUD visibility, background dim, output directory, and results screen recording.
- **Hardware-Accelerated Video Encoding**: Dynamic hardware encoder detection with automatic selection across:
  - **NVIDIA NVENC** (H.264 / HEVC / AV1 via D3D11)
  - **AMD AMF** & **Intel QSV** (H.264 / HEVC / AV1 via D3D11 / Media Foundation)
- **Offline Frame & Audio Capture**:
  - Offline frame stepping with synchronized gameplay and optional results screen recording.
  - Offline audio mixing for beatmap tracks and hitsounds, accounting for rate-adjust mods (<img src="https://i.ppy.sh/66e30376b55b42527188625212f95ee0160cdf8f/68747470733a2f2f6f73752e7070792e73682f77696b692f696d616765732f47616d65706c61792f47616d655f6d6f6469666965725f286c617a6572292f696d672f6d6f64732f44542e706e673f31" alt="DT" style="zoom:33%;" />, <img src="https://i.ppy.sh/2ea7181ac4cbb58d577560523b8179b3db183f63/68747470733a2f2f6f73752e7070792e73682f77696b692f696d616765732f47616d65706c61792f47616d655f6d6f6469666965725f286c617a6572292f696d672f6d6f64732f4e432e706e673f31" alt="NC" style="zoom: 33%;" />, <img src="https://i.ppy.sh/ebeb9cc975d2c6f0fe74d452295159b30c76eebd/68747470733a2f2f6f73752e7070792e73682f77696b692f696d616765732f47616d65706c61792f47616d655f6d6f6469666965725f286c617a6572292f696d672f6d6f64732f48542e706e673f31" alt="HT" style="zoom:33%;" />, <img src="https://i.ppy.sh/b09821f9257df809d0123aa970e7750d6b6c1b99/68747470733a2f2f6f73752e7070792e73682f77696b692f696d616765732f47616d65706c61792f47616d655f6d6f6469666965725f286c617a6572292f696d672f6d6f64732f44432e706e673f31" alt="DC" style="zoom:33%;" />).
- **In-Process FFmpeg Muxing**: Bundles a minimal LGPL FFmpeg shared build (`ffmpeg-win-x64.zip`) and muxes directly to MP4 via `FFmpeg.AutoGen` — no separate FFmpeg installation is required.
- **Single-File Distribution**: `build.ps1` merges managed dependencies (`Lib.Harmony`, `FFmpeg.AutoGen`, `Vortice.MediaFoundation`) and localization resources (`en`, `zh`, `zh-Hant`) into a single `osu.Game.Rulesets.Replayer.dll`.

---

## Requirements

- Windows (`win-x64`) with a GPU supporting NVENC, AMF, or QSV hardware encoding
- [.NET 10.0 SDK](https://dotnet.microsoft.com/)
- A sibling [osu!(lazer)](https://github.com/ppy/osu) source checkout (referenced as `../osu/osu.Game/osu.Game.csproj`)

Expected directory layout:

```text
<workspace>/
├── osu/
│   └── osu.Game/osu.Game.csproj
└── Replayer/
    └── osu.Game.Rulesets.Replayer/
```

---

## Build

### Standalone Single-File DLL (Recommended)

Run the packaging script from the repository root:

```powershell
.\build.ps1
```

Optional parameters:
- `-Configuration Debug|Release` (default: `Release`)
- `-DeployPaths "<path1>","<path2>"` (or set `$env:REPLAYER_DEPLOY_DIRS` as semicolon-separated folders) to copy the built DLL into local `rulesets` directories automatically.

This builds the ruleset, runs `ILRepack` and `ResourceEmbedder`, and outputs a self-contained DLL at:

```text
osu.Game.Rulesets.Replayer/publish/osu.Game.Rulesets.Replayer.dll
```

### Standard `dotnet build`

```powershell
dotnet build osu.Game.Rulesets.Replayer/osu.Game.Rulesets.Replayer.csproj -c Release
```

---

## Installation

Copy the built `osu.Game.Rulesets.Replayer.dll` into your osu!(lazer) `rulesets` folder:

- **Standard install (Windows)**: `%APPDATA%\osu\rulesets\`
- **Portable install**: `<osu! folder>\rulesets\`

---

## Third-Party Components

- **FFmpeg (`n7.1.1`)**: Bundled in `osu.Game.Rulesets.Replayer/Resources/Native/ffmpeg-win-x64.zip` as minimal **LGPL v2.1+** shared libraries (`--enable-shared --disable-gpl --disable-version3 --disable-nonfree`). It can be rebuilt from source using [`tools/build-ffmpeg-minimal.ps1`](tools/build-ffmpeg-minimal.ps1) with MSYS2 MinGW-w64.
- **Managed libraries**: `Lib.Harmony` (MIT), `FFmpeg.AutoGen` (LGPL v3.0), `Vortice.Direct3D11`, `Vortice.DXGI`, and `Vortice.MediaFoundation` (MIT).

See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) and [`THIRD_PARTY_LICENSES/`](THIRD_PARTY_LICENSES/) for details.

---

## License

This project is licensed under the [MIT License](LICENSE).

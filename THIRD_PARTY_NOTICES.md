# Third-Party Notices

This project includes or links against the following third-party software components.

## FFmpeg (`n7.1.1`)

- **Bundled artifact**: `osu.Game.Rulesets.Replayer/Resources/Native/ffmpeg-win-x64.zip`
- **Included shared libraries**:
  - `avcodec-61.dll`
  - `avformat-61.dll`
  - `avutil-59.dll`
  - `swresample-5.dll`
  - `swscale-8.dll`
- **License**: GNU Lesser General Public License v2.1 or later (**LGPL v2.1+**). See [`THIRD_PARTY_LICENSES/COPYING.LGPLv2.1`](THIRD_PARTY_LICENSES/COPYING.LGPLv2.1) for the full license text.
- **Source & build configuration**: Built from unmodified upstream FFmpeg `n7.1.1` (https://github.com/FFmpeg/FFmpeg) as minimal shared libraries with:
  `--enable-shared --disable-static --disable-gpl --disable-version3 --disable-nonfree --disable-programs --disable-doc --disable-avdevice --disable-avfilter --disable-postproc --disable-network --disable-everything`
  plus the explicit demuxers/muxers/decoders/encoders/parsers/BSFs/protocols in [`tools/build-ffmpeg-minimal.ps1`](tools/build-ffmpeg-minimal.ps1).
- **Relinking / replacement**: Because FFmpeg is built and loaded as separate shared libraries (`.dll`), users may replace them with compatible LGPL FFmpeg builds.
- **IJG notice**: Portions of FFmpeg (`libavcodec/jfdctfst.c`, `libavcodec/jfdctint_template.c`, `libavcodec/jrevdct.c`) are derived from libjpeg by the Independent JPEG Group (IJG).

## MinGW-w64 `libwinpthread-1.dll`

- **Bundled artifact**: Inside `osu.Game.Rulesets.Replayer/Resources/Native/ffmpeg-win-x64.zip`
- **License**: Permissive MIT / BSD-style licenses (MinGW-w64 `winpthreads`).
- **Source**: Distributed alongside the MinGW-w64 GCC toolchain used by [`tools/build-ffmpeg-minimal.ps1`](tools/build-ffmpeg-minimal.ps1).

## osu! (`ppy/osu`)

- Certain UI, configuration, and localization source files are derived from [osu!](https://github.com/ppy/osu) (Copyright (c) ppy Pty Ltd `<contact@ppy.sh>`) and retain their original MIT license headers.

## Managed NuGet Dependencies

| Package | License | Usage |
| :--- | :--- | :--- |
| `Lib.Harmony` | MIT | Runtime patching (ILRepack-merged into single DLL) |
| `FFmpeg.AutoGen` | LGPL v3.0 ([`THIRD_PARTY_LICENSES/COPYING.LGPLv3`](THIRD_PARTY_LICENSES/COPYING.LGPLv3)) | Managed P/Invoke bindings for FFmpeg (ILRepack-merged) |
| `Vortice.Direct3D11` / `Vortice.DXGI` / `Vortice.MediaFoundation` | MIT | D3D11 / DXGI / Media Foundation hardware encoding (`Vortice.MediaFoundation` ILRepack-merged) |

using System;
using System.Runtime.InteropServices;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Configuration;
using osu.Game.Rulesets.Replayer.Encoder.Mft;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace osu.Game.Rulesets.Replayer.Encoder.Nvenc
{
    public sealed unsafe class NvencD3D11Encoder : IVideoEncoder
    {
        private const int buffer_count = D3D11ColorConverter.BUFFER_COUNT;

        private readonly ID3D11Device device;
        private readonly ID3D11DeviceContext context;
        private readonly uint width;
        private readonly uint height;
        private readonly int fps;
        public Action<ReadOnlySpan<byte>, long, bool>? OnPacketEncoded { get; set; }

        private IntPtr encoder;
        private NvencNative.NV_ENCODE_API_FUNCTION_LIST funcs;

        private NvencNative.NvEncOpenEncodeSessionExDelegate openSession = null!;
        private NvencNative.NvEncGetEncodePresetCountDelegate getPresetCount = null!;
        private NvencNative.NvEncGetEncodePresetGUIDsDelegate getPresetGuids = null!;
        private NvencNative.NvEncGetEncodePresetConfigExDelegate getPresetConfigEx = null!;
        private NvencNative.NvEncInitializeEncoderDelegate initEncoder = null!;
        private NvencNative.NvEncCreateBitstreamBufferDelegate createBitstreamBuffer = null!;
        private NvencNative.NvEncDestroyBitstreamBufferDelegate destroyBitstreamBuffer = null!;
        private NvencNative.NvEncRegisterResourceDelegate registerResource = null!;
        private NvencNative.NvEncUnregisterResourceDelegate unregisterResource = null!;
        private NvencNative.NvEncMapInputResourceDelegate mapInputResource = null!;
        private NvencNative.NvEncUnmapInputResourceDelegate unmapInputResource = null!;
        private NvencNative.NvEncEncodePictureDelegate encodePicture = null!;
        private NvencNative.NvEncLockBitstreamDelegate lockBitstream = null!;
        private NvencNative.NvEncUnlockBitstreamDelegate unlockBitstream = null!;
        private NvencNative.NvEncDestroyEncoderDelegate destroyEncoder = null!;
        private NvencNative.NvEncGetLastErrorStringDelegate getLastError = null!;

        private D3D11ColorConverter? colorConverter;
        private readonly ID3D11Texture2D[] intermediateTextures = new ID3D11Texture2D[buffer_count];
        private readonly IntPtr[] registeredResources = new IntPtr[buffer_count];
        private readonly IntPtr[] bitstreamBuffers = new IntPtr[buffer_count];
        private readonly bool[] slotInFlight = new bool[buffer_count];
        private int headSlot;
        private int inFlightCount;

        private uint nvencBufferFormat;
        private bool isDisposed;
        private bool isFlushed;

        public NvencD3D11Encoder(
            ID3D11Device device,
            ID3D11DeviceContext context,
            uint width,
            uint height,
            int fps,
            VideoEncoderOptions options,
            Format dxgiFormat,
            Action<ReadOnlySpan<byte>, long, bool> onPacketEncoded,
            Guid? codecGuid = null)
        {
            this.device = device;
            this.context = context;
            this.width = width;
            this.height = height;
            this.fps = fps;
            OnPacketEncoded = onPacketEncoded;

            initialize(options, dxgiFormat, codecGuid ?? NvencNative.NV_ENC_CODEC_H264_GUID);
        }

        private void initialize(VideoEncoderOptions options, Format dxgiFormat, Guid encodeGuid)
        {
            funcs = new NvencNative.NV_ENCODE_API_FUNCTION_LIST
            {
                version = NvencNative.NVENCAPI_STRUCT_VERSION(2)
            };

            int res = NvencNative.NvEncodeAPICreateInstance(ref funcs);
            if (res != NvencNative.NV_ENC_SUCCESS)
                throw new InvalidOperationException($"NvEncodeAPICreateInstance failed with error {res}");

            bindDelegates();

            try
            {
                var sessionParams = new NvencNative.NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS
                {
                    version = NvencNative.NVENCAPI_STRUCT_VERSION(1),
                    deviceType = NvencNative.NV_ENC_DEVICE_TYPE_DIRECTX,
                    device = device.NativePointer,
                    apiVersion = NvencNative.NVENCAPI_VERSION
                };

                res = openSession(ref sessionParams, out encoder);
                if (res != NvencNative.NV_ENC_SUCCESS || encoder == IntPtr.Zero)
                    throw new InvalidOperationException($"nvEncOpenEncodeSessionEx failed with error {res}");

                var targetGuid = encodeGuid;

                res = getPresetCount(encoder, ref targetGuid, out uint presetCount);
                if (res != NvencNative.NV_ENC_SUCCESS || presetCount == 0)
                    throw new InvalidOperationException($"Failed to get NVENC presets: {res}");

                var requestedPreset = options.EffectiveNvencPreset;
                Guid desiredPresetGuid = mapPresetGuid(requestedPreset);
                Guid chosenPreset = NvencNative.NV_ENC_PRESET_P4_GUID;

                IntPtr pGuids = Marshal.AllocHGlobal((int)presetCount * 16);

                try
                {
                    res = getPresetGuids(encoder, ref targetGuid, pGuids, presetCount, out presetCount);
                    if (res != NvencNative.NV_ENC_SUCCESS)
                        throw new InvalidOperationException($"nvEncGetEncodePresetGUIDs failed: {res}, {getLastErrorString()}");

                    bool foundDesired = false;

                    for (uint i = 0; i < presetCount; i++)
                    {
                        Guid g = Marshal.PtrToStructure<Guid>(pGuids + (int)(i * 16));

                        if (g == desiredPresetGuid)
                        {
                            chosenPreset = g;
                            foundDesired = true;
                            break;
                        }
                    }

                    if (!foundDesired && presetCount > 3)
                    {
                        // Fallback to Preset P4 (usually index 3)
                        chosenPreset = Marshal.PtrToStructure<Guid>(pGuids + 3 * 16);
                    }
                    else if (!foundDesired && presetCount > 0)
                    {
                        chosenPreset = Marshal.PtrToStructure<Guid>(pGuids);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(pGuids);
                }

                var tuning = options.EffectiveTuning;
                uint tuningInfo = tuning switch
                {
                    ReplayerVideoTuning.LowLatency => NvencNative.NV_ENC_TUNING_INFO_LOW_LATENCY,
                    ReplayerVideoTuning.UltraLowLatency => NvencNative.NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY,
                    _ => NvencNative.NV_ENC_TUNING_INFO_HIGH_QUALITY
                };

                var presetConfig = new NvencNative.NV_ENC_PRESET_CONFIG
                {
                    version = NvencNative.NVENCAPI_STRUCT_VERSION(5) | (1u << 31)
                };
                presetConfig.presetCfg.version = NvencNative.NVENCAPI_STRUCT_VERSION(9) | (1u << 31);

                res = getPresetConfigEx(encoder, ref targetGuid, ref chosenPreset, tuningInfo, ref presetConfig);
                if (res != NvencNative.NV_ENC_SUCCESS)
                    throw new InvalidOperationException($"nvEncGetEncodePresetConfigEx failed: {res}, {getLastErrorString()}");

                var encodeConfig = presetConfig.presetCfg;

                // Profile
                var profile = options.EffectiveProfile;
                encodeConfig.profileGUID = mapProfileGuid(targetGuid, profile);

                // Rate control
                var rcMode = options.EffectiveRateControlMode;
                int crf = Math.Clamp(options.CRF, 0, 51);
                uint targetBitrate = (uint)Math.Clamp(options.BitrateBps, VideoEncoderOptions.MIN_BITRATE_BPS, VideoEncoderOptions.MAX_BITRATE_BPS);
                uint maxBitrate = (uint)Math.Max(targetBitrate, Math.Clamp(options.MaxBitrateBps, VideoEncoderOptions.MIN_BITRATE_BPS, VideoEncoderOptions.MAX_BITRATE_BPS));

                switch (rcMode)
                {
                    case ReplayerRateControlMode.CBR:
                        encodeConfig.rcParams.rateControlMode = NvencNative.NV_ENC_PARAMS_RC_CBR;
                        encodeConfig.rcParams.averageBitRate = targetBitrate;
                        encodeConfig.rcParams.maxBitRate = targetBitrate;
                        encodeConfig.rcParams.vbvBufferSize = targetBitrate;
                        encodeConfig.rcParams.vbvInitialDelay = targetBitrate / 2;
                        break;

                    case ReplayerRateControlMode.PeakConstrainedVBR:
                        encodeConfig.rcParams.rateControlMode = NvencNative.NV_ENC_PARAMS_RC_VBR;
                        encodeConfig.rcParams.averageBitRate = targetBitrate;
                        encodeConfig.rcParams.maxBitRate = maxBitrate;
                        encodeConfig.rcParams.vbvBufferSize = maxBitrate;
                        encodeConfig.rcParams.vbvInitialDelay = maxBitrate / 2;
                        break;

                    case ReplayerRateControlMode.LowDelayVBR:
                    case ReplayerRateControlMode.GlobalLowDelayVBR:
                        encodeConfig.rcParams.rateControlMode = NvencNative.NV_ENC_PARAMS_RC_VBR;
                        encodeConfig.rcParams.averageBitRate = targetBitrate;
                        encodeConfig.rcParams.maxBitRate = maxBitrate;
                        encodeConfig.rcParams.vbvBufferSize = (uint)Math.Max((ulong)targetBitrate * 2 / (ulong)Math.Max(1, fps), 65_536);
                        encodeConfig.rcParams.vbvInitialDelay = encodeConfig.rcParams.vbvBufferSize;
                        break;

                    case ReplayerRateControlMode.UnconstrainedVBR:
                    case ReplayerRateControlMode.GlobalVBR:
                        encodeConfig.rcParams.rateControlMode = NvencNative.NV_ENC_PARAMS_RC_VBR;
                        encodeConfig.rcParams.averageBitRate = targetBitrate;
                        encodeConfig.rcParams.maxBitRate = 0;
                        encodeConfig.rcParams.vbvBufferSize = 0;
                        encodeConfig.rcParams.vbvInitialDelay = 0;
                        break;

                    case ReplayerRateControlMode.Quality:
                    default:
                        encodeConfig.rcParams.rateControlMode = NvencNative.NV_ENC_PARAMS_RC_CONSTQP;
                        uint qp = (uint)crf;
                        encodeConfig.rcParams.constQP[0] = qp; // I
                        encodeConfig.rcParams.constQP[1] = qp; // P
                        encodeConfig.rcParams.constQP[2] = qp; // B
                        break;
                }

                encodeConfig.gopLength = options.EffectiveGopFrames;
                encodeConfig.frameIntervalP = 1; // Low latency: IPPP GOP without B-frame reordering delay

                // Configure codec specific settings in encodeCodecConfig
                byte* pCodec = encodeConfig.encodeCodecConfig;

                if (targetGuid == NvencNative.NV_ENC_CODEC_H264_GUID)
                {
                    uint* pFlags = (uint*)pCodec;
                    *pFlags |= 1u << 6; // outputAUD = 1 (Access Unit Delimiter)
                    *pFlags |= 1u << 8; // repeatSPSPPS = 1 (Repeat SPS/PPS with every IDR frame)

                    *(uint*)(pCodec + 4) = 0; // level / gopLength
                    *(uint*)(pCodec + 8) = encodeConfig.gopLength; // idrPeriod
                }
                else if (targetGuid == NvencNative.NV_ENC_CODEC_HEVC_GUID)
                {
                    // In NV_ENC_CONFIG_HEVC:
                    // offset 0: level = 0 (auto)
                    // offset 4: tier = 0 (main)
                    // offset 16: flags (bit 4: outputAUD, bit 7: repeatSPSPPS)
                    // offset 28: idrPeriod
                    uint* pFlags = (uint*)(pCodec + 16);
                    *pFlags |= 1u << 4; // outputAUD = 1
                    *pFlags |= 1u << 7; // repeatSPSPPS = 1
                    *(uint*)(pCodec + 28) = encodeConfig.gopLength; // idrPeriod
                }
                else if (targetGuid == NvencNative.NV_ENC_CODEC_AV1_GUID)
                {
                    // In NV_ENC_CONFIG_AV1:
                    // offset 16: flags (bit 0: outputAnnexBFormat = 0, bit 2: repeatSeqHdr = 1)
                    // offset 20: idrPeriod
                    uint* pFlags = (uint*)(pCodec + 16);
                    *pFlags &= ~1u; // outputAnnexBFormat = 0 (OBU stream for MP4)
                    *pFlags |= 1u << 2; // repeatSeqHdr = 1
                    *(uint*)(pCodec + 20) = encodeConfig.gopLength; // idrPeriod
                }

                IntPtr pEncodeConfig = Marshal.AllocHGlobal(sizeof(NvencNative.NV_ENC_CONFIG));

                try
                {
                    Marshal.StructureToPtr(encodeConfig, pEncodeConfig, false);

                    var initParams = new NvencNative.NV_ENC_INITIALIZE_PARAMS
                    {
                        version = NvencNative.NVENCAPI_STRUCT_VERSION(7) | (1u << 31),
                        encodeGUID = targetGuid,
                        presetGUID = chosenPreset,
                        encodeWidth = width,
                        encodeHeight = height,
                        darWidth = width,
                        darHeight = height,
                        frameRateNum = (uint)fps,
                        frameRateDen = 1,
                        enablePTD = 1,
                        tuningInfo = tuningInfo,
                        encodeConfig = pEncodeConfig
                    };

                    res = initEncoder(encoder, ref initParams);
                    if (res != NvencNative.NV_ENC_SUCCESS)
                        throw new InvalidOperationException($"nvEncInitializeEncoder failed: {res}, {getLastErrorString()}");
                }
                finally
                {
                    Marshal.FreeHGlobal(pEncodeConfig);
                }

                // Prefer D3D11 NV12 color conversion (BT.709 limited) to cut VRAM bandwidth by 2.67x; fall back to 32bpp RGBA/BGRA if unsupported
                Texture2DDescription texDesc = default;

                try
                {
                    colorConverter = new D3D11ColorConverter(device, context, width, height, fps);
                    nvencBufferFormat = NvencNative.NV_ENC_BUFFER_FORMAT_NV12;
                }
                catch (NotSupportedException ex)
                {
                    colorConverter?.Dispose();
                    colorConverter = null;
                    Logger.Log($"Replayer NVENC: D3D11ColorConverter unavailable ({ex.Message}), falling back to 32bpp texture copy.", LoggingTarget.Runtime, LogLevel.Debug);

                    Format intermediateDxgiFormat;

                    if (dxgiFormat == Format.R8G8B8A8_UNorm)
                    {
                        intermediateDxgiFormat = Format.R8G8B8A8_UNorm;
                        nvencBufferFormat = NvencNative.NV_ENC_BUFFER_FORMAT_ABGR;
                    }
                    else
                    {
                        intermediateDxgiFormat = Format.B8G8R8A8_UNorm;
                        nvencBufferFormat = NvencNative.NV_ENC_BUFFER_FORMAT_ARGB;
                    }

                    texDesc = new Texture2DDescription
                    {
                        Width = (int)width,
                        Height = (int)height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = intermediateDxgiFormat,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                    };
                }

                for (int i = 0; i < buffer_count; i++)
                {
                    ID3D11Texture2D slotTexture;

                    if (colorConverter != null)
                    {
                        slotTexture = colorConverter.GetNV12Texture(i);
                    }
                    else
                    {
                        intermediateTextures[i] = device.CreateTexture2D(texDesc);
                        slotTexture = intermediateTextures[i];
                    }

                    var regRes = new NvencNative.NV_ENC_REGISTER_RESOURCE
                    {
                        version = NvencNative.NVENCAPI_STRUCT_VERSION(5),
                        resourceType = NvencNative.NV_ENC_INPUT_RESOURCE_TYPE_DIRECTX,
                        width = width,
                        height = height,
                        resourceToRegister = slotTexture.NativePointer,
                        bufferFormat = nvencBufferFormat,
                        bufferUsage = NvencNative.NV_ENC_INPUT_IMAGE
                    };

                    res = registerResource(encoder, ref regRes);
                    if (res != NvencNative.NV_ENC_SUCCESS)
                        throw new InvalidOperationException($"nvEncRegisterResource [{i}] failed: {res}, {getLastErrorString()}");

                    registeredResources[i] = regRes.registeredResource;

                    var createBitstream = new NvencNative.NV_ENC_CREATE_BITSTREAM_BUFFER
                    {
                        version = NvencNative.NVENCAPI_STRUCT_VERSION(1)
                    };

                    res = createBitstreamBuffer(encoder, ref createBitstream);
                    if (res != NvencNative.NV_ENC_SUCCESS)
                        throw new InvalidOperationException($"nvEncCreateBitstreamBuffer [{i}] failed: {res}, {getLastErrorString()}");

                    bitstreamBuffers[i] = createBitstream.bitstreamBuffer;
                }

                Logger.Log(
                    $"Replayer NVENC: Session initialized ({width}x{height} @ {fps}fps, Mode={options.VideoSettingsMode}, RC={rcMode}, " +
                    $"Bitrate={targetBitrate}, MaxBitrate={maxBitrate}, CRF={crf}, Profile={profile}, Preset={requestedPreset}, Tuning={tuning}, GOP={encodeConfig.gopLength}, format=0x{nvencBufferFormat:X})",
                    LoggingTarget.Runtime, LogLevel.Debug);
            }
            catch
            {
                releaseResources(true);
                throw;
            }
        }

        private static Guid mapPresetGuid(ReplayerNvencPreset preset) => preset switch
        {
            ReplayerNvencPreset.P1 => NvencNative.NV_ENC_PRESET_P1_GUID,
            ReplayerNvencPreset.P2 => NvencNative.NV_ENC_PRESET_P2_GUID,
            ReplayerNvencPreset.P3 => NvencNative.NV_ENC_PRESET_P3_GUID,
            ReplayerNvencPreset.P4 => NvencNative.NV_ENC_PRESET_P4_GUID,
            ReplayerNvencPreset.P5 => NvencNative.NV_ENC_PRESET_P5_GUID,
            ReplayerNvencPreset.P6 => NvencNative.NV_ENC_PRESET_P6_GUID,
            ReplayerNvencPreset.P7 => NvencNative.NV_ENC_PRESET_P7_GUID,
            _ => NvencNative.NV_ENC_PRESET_P4_GUID
        };

        private static Guid mapProfileGuid(Guid codecGuid, ReplayerVideoProfile profile)
        {
            if (profile == ReplayerVideoProfile.Auto)
                return NvencNative.NV_ENC_CODEC_PROFILE_AUTOSELECT_GUID;

            if (codecGuid == NvencNative.NV_ENC_CODEC_H264_GUID)
            {
                return profile switch
                {
                    ReplayerVideoProfile.Baseline => NvencNative.NV_ENC_H264_PROFILE_BASELINE_GUID,
                    ReplayerVideoProfile.Main => NvencNative.NV_ENC_H264_PROFILE_MAIN_GUID,
                    ReplayerVideoProfile.High => NvencNative.NV_ENC_H264_PROFILE_HIGH_GUID,
                    _ => NvencNative.NV_ENC_CODEC_PROFILE_AUTOSELECT_GUID
                };
            }

            if (codecGuid == NvencNative.NV_ENC_CODEC_HEVC_GUID)
                return profile == ReplayerVideoProfile.Main ? NvencNative.NV_ENC_HEVC_PROFILE_MAIN_GUID : NvencNative.NV_ENC_CODEC_PROFILE_AUTOSELECT_GUID;

            if (codecGuid == NvencNative.NV_ENC_CODEC_AV1_GUID)
                return profile == ReplayerVideoProfile.Main ? NvencNative.NV_ENC_AV1_PROFILE_MAIN_GUID : NvencNative.NV_ENC_CODEC_PROFILE_AUTOSELECT_GUID;

            return NvencNative.NV_ENC_CODEC_PROFILE_AUTOSELECT_GUID;
        }

        private void bindDelegates()
        {
            openSession = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncOpenEncodeSessionExDelegate>(funcs.nvEncOpenEncodeSessionEx);
            getPresetCount = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncGetEncodePresetCountDelegate>(funcs.nvEncGetEncodePresetCount);
            getPresetGuids = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncGetEncodePresetGUIDsDelegate>(funcs.nvEncGetEncodePresetGUIDs);
            getPresetConfigEx = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncGetEncodePresetConfigExDelegate>(funcs.nvEncGetEncodePresetConfigEx);
            initEncoder = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncInitializeEncoderDelegate>(funcs.nvEncInitializeEncoder);
            createBitstreamBuffer = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncCreateBitstreamBufferDelegate>(funcs.nvEncCreateBitstreamBuffer);
            destroyBitstreamBuffer = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncDestroyBitstreamBufferDelegate>(funcs.nvEncDestroyBitstreamBuffer);
            registerResource = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncRegisterResourceDelegate>(funcs.nvEncRegisterResource);
            unregisterResource = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncUnregisterResourceDelegate>(funcs.nvEncUnregisterResource);
            mapInputResource = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncMapInputResourceDelegate>(funcs.nvEncMapInputResource);
            unmapInputResource = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncUnmapInputResourceDelegate>(funcs.nvEncUnmapInputResource);
            encodePicture = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncEncodePictureDelegate>(funcs.nvEncEncodePicture);
            lockBitstream = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncLockBitstreamDelegate>(funcs.nvEncLockBitstream);
            unlockBitstream = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncUnlockBitstreamDelegate>(funcs.nvEncUnlockBitstream);
            destroyEncoder = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncDestroyEncoderDelegate>(funcs.nvEncDestroyEncoder);
            getLastError = Marshal.GetDelegateForFunctionPointer<NvencNative.NvEncGetLastErrorStringDelegate>(funcs.nvEncGetLastErrorString);
        }

        public void EncodeFrame(ID3D11Texture2D sourceTexture, long frameIndex)
        {
            if (isDisposed || isFlushed || encoder == IntPtr.Zero)
                return;

            // If all ring slots are in-flight, drain the oldest slot BEFORE writing to its GPU texture / bitstream buffer
            if (inFlightCount == buffer_count)
            {
                if (slotInFlight[headSlot])
                    drainBitstreamSlot(headSlot);

                headSlot = (headSlot + 1) % buffer_count;
                inFlightCount--;
            }

            int slot = (headSlot + inFlightCount) % buffer_count;

            // 1. GPU Color Conversion (NV12) or Direct VRAM Copy (32bpp fallback)
            if (colorConverter != null)
                colorConverter.Convert(sourceTexture, slot);
            else
                context.CopyResource(intermediateTextures[slot], sourceTexture);

            // 2. Map resource to NVENC
            var map = new NvencNative.NV_ENC_MAP_INPUT_RESOURCE
            {
                version = NvencNative.NVENCAPI_STRUCT_VERSION(4),
                registeredResource = registeredResources[slot]
            };

            int res = mapInputResource(encoder, ref map);

            if (res != NvencNative.NV_ENC_SUCCESS)
            {
                Logger.Log($"Replayer NVENC: mapInputResource failed: {res}, {getLastErrorString()}", LoggingTarget.Runtime, LogLevel.Error);
                return;
            }

            // 3. Submit encode picture asynchronously without immediate lockBitstream stall
            ulong timestamp100ns = (ulong)(frameIndex * 10_000_000.0 / fps);
            ulong duration100ns = (ulong)(10_000_000.0 / fps);

            var pic = new NvencNative.NV_ENC_PIC_PARAMS
            {
                version = NvencNative.NVENCAPI_STRUCT_VERSION(7) | (1u << 31),
                inputWidth = width,
                inputHeight = height,
                inputPitch = width,
                inputBuffer = map.mappedResource,
                outputBitstream = bitstreamBuffers[slot],
                bufferFmt = map.mappedBufferFmt,
                pictureStruct = NvencNative.NV_ENC_PIC_STRUCT_FRAME,
                frameIdx = (uint)frameIndex,
                inputTimeStamp = timestamp100ns,
                inputDuration = duration100ns
            };

            res = encodePicture(encoder, ref pic);

            // 4. Unmap immediately
            unmapInputResource(encoder, map.mappedResource);

            if (res != NvencNative.NV_ENC_SUCCESS)
            {
                Logger.Log($"Replayer NVENC: encodePicture failed: {res}, {getLastErrorString()}", LoggingTarget.Runtime, LogLevel.Error);
                return;
            }

            slotInFlight[slot] = true;
            inFlightCount++;
        }

        public void Flush()
        {
            if (isDisposed || isFlushed || encoder == IntPtr.Zero)
                return;

            isFlushed = true;

            try
            {
                var pic = new NvencNative.NV_ENC_PIC_PARAMS
                {
                    version = NvencNative.NVENCAPI_STRUCT_VERSION(7) | (1u << 31),
                    encodePicFlags = NvencNative.NV_ENC_PIC_FLAG_EOS
                };

                int res = encodePicture(encoder, ref pic);

                if (res != NvencNative.NV_ENC_SUCCESS)
                {
                    Logger.Log($"Replayer NVENC: encodePicture EOS returned {res}, {getLastErrorString()}", LoggingTarget.Runtime, LogLevel.Debug);
                }

                drainBitstreamBuffers();
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer NVENC: Error sending EOS: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        private void drainBitstreamBuffers()
        {
            while (inFlightCount > 0)
            {
                if (slotInFlight[headSlot])
                    drainBitstreamSlot(headSlot);

                headSlot = (headSlot + 1) % buffer_count;
                inFlightCount--;
            }
        }

        private void drainBitstreamSlot(int slot)
        {
            slotInFlight[slot] = false;

            if (encoder == IntPtr.Zero || bitstreamBuffers[slot] == IntPtr.Zero)
                return;

            var lockBs = new NvencNative.NV_ENC_LOCK_BITSTREAM
            {
                version = NvencNative.NVENCAPI_STRUCT_VERSION(2) | (1u << 31),
                outputBitstream = bitstreamBuffers[slot]
            };

            int res = lockBitstream(encoder, ref lockBs);

            if (res == NvencNative.NV_ENC_SUCCESS)
            {
                try
                {
                    if (lockBs.bitstreamSizeInBytes > 0)
                    {
                        long fIdx = lockBs.frameIdx;
                        bool isKey = lockBs.pictureType == NvencNative.NV_ENC_PIC_TYPE_IDR || (fIdx == 0 && lockBs.pictureType == NvencNative.NV_ENC_PIC_TYPE_I);
                        var span = new ReadOnlySpan<byte>((void*)lockBs.bitstreamBufferPtr, (int)lockBs.bitstreamSizeInBytes);
                        OnPacketEncoded?.Invoke(span, fIdx, isKey);
                    }
                }
                finally
                {
                    unlockBitstream(encoder, bitstreamBuffers[slot]);
                }
            }
            else
            {
                Logger.Log($"Replayer NVENC: lockBitstream failed on slot {slot}: {res}, {getLastErrorString()}", LoggingTarget.Runtime, LogLevel.Error);
            }
        }

        private string getLastErrorString()
        {
            if (encoder == IntPtr.Zero)
                return string.Empty;

            try
            {
                IntPtr pStr = getLastError(encoder);
                return Marshal.PtrToStringUTF8(pStr) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing)
        {
            if (isDisposed)
                return;

            try
            {
                if (disposing)
                    Flush();
            }
            finally
            {
                isDisposed = true;
                releaseResources(disposing);
            }
        }

        ~NvencD3D11Encoder()
        {
            Dispose(false);
        }

        private void releaseResources(bool disposing)
        {
            for (int i = 0; i < buffer_count; i++)
            {
                if (registeredResources[i] != IntPtr.Zero && encoder != IntPtr.Zero && unregisterResource != null)
                {
                    try { unregisterResource(encoder, registeredResources[i]); }
                    catch { }

                    registeredResources[i] = IntPtr.Zero;
                }

                if (bitstreamBuffers[i] != IntPtr.Zero && encoder != IntPtr.Zero && destroyBitstreamBuffer != null)
                {
                    try { destroyBitstreamBuffer(encoder, bitstreamBuffers[i]); }
                    catch { }

                    bitstreamBuffers[i] = IntPtr.Zero;
                }

                if (disposing && intermediateTextures[i] != null)
                {
                    try { intermediateTextures[i].Dispose(); }
                    catch { }

                    intermediateTextures[i] = null!;
                }
            }

            if (disposing && colorConverter != null)
            {
                try { colorConverter.Dispose(); }
                catch { }

                colorConverter = null;
            }

            if (encoder != IntPtr.Zero && destroyEncoder != null)
            {
                try { destroyEncoder(encoder); }
                catch { }

                encoder = IntPtr.Zero;
            }
        }
    }
}

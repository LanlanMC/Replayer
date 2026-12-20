using System;
using System.Runtime.InteropServices;

namespace osu.Game.Rulesets.Replayer.Encoder.Nvenc
{
    public static unsafe class NvencNative
    {
        [DllImport("nvEncodeAPI64.dll", EntryPoint = "NvEncodeAPICreateInstance")]
        public static extern int NvEncodeAPICreateInstance(ref NV_ENCODE_API_FUNCTION_LIST functionList);

        [DllImport("nvEncodeAPI64.dll", EntryPoint = "NvEncodeAPIGetMaxSupportedVersion")]
        public static extern int NvEncodeAPIGetMaxSupportedVersion(out uint version);

        private static uint? negotiatedVersion;

        public static uint NVENCAPI_VERSION
        {
            get
            {
                if (negotiatedVersion.HasValue)
                    return negotiatedVersion.Value;

                try
                {
                    if (NvEncodeAPIGetMaxSupportedVersion(out uint maxVer) == 0 && maxVer > 0)
                    {
                        uint driverMajor = maxVer & 0xF;
                        uint driverMinor = (maxVer >> 24) & 0xFF;

                        // Clamp to SDK 12.2 or driver's maximum if driver is older than 12.2
                        if (driverMajor < 12 || (driverMajor == 12 && driverMinor < 2))
                        {
                            negotiatedVersion = maxVer;
                            return negotiatedVersion.Value;
                        }
                    }
                }
                catch { }

                negotiatedVersion = 12u | (2u << 24);
                return negotiatedVersion.Value;
            }
        }

        public static uint NVENCAPI_STRUCT_VERSION(uint ver) => NVENCAPI_VERSION | (ver << 16) | (0x7u << 28);

        public static readonly Guid NV_ENC_CODEC_H264_GUID = new Guid("6bc82762-4e63-4ca4-aa85-1e50f321f6bf");
        public static readonly Guid NV_ENC_CODEC_HEVC_GUID = new Guid("790cdc88-4522-4d7b-9425-bda9975f7603");
        public static readonly Guid NV_ENC_CODEC_AV1_GUID = new Guid("0a352289-0aa7-4759-862d-5d15cd16d254");

        // Presets P1-P7
        public static readonly Guid NV_ENC_PRESET_P1_GUID = new Guid("fc0a8d3e-45f8-4cf8-80c7-298871590ebf");
        public static readonly Guid NV_ENC_PRESET_P2_GUID = new Guid("f581cfb8-88d6-4381-93f0-df13f9c27dab");
        public static readonly Guid NV_ENC_PRESET_P3_GUID = new Guid("36850110-3a07-441f-94d5-3670631f91f6");
        public static readonly Guid NV_ENC_PRESET_P4_GUID = new Guid("90a7b826-df06-4862-b9d2-cd6d73a08681");
        public static readonly Guid NV_ENC_PRESET_P5_GUID = new Guid("21c6e6b4-297a-4cba-998f-b6cbde72ade3");
        public static readonly Guid NV_ENC_PRESET_P6_GUID = new Guid("8e75c279-6299-4ab6-8302-0b215a335cf5");
        public static readonly Guid NV_ENC_PRESET_P7_GUID = new Guid("84848c12-6f71-4c13-931b-53e283f57974");

        public static readonly Guid NV_ENC_CODEC_PROFILE_AUTOSELECT_GUID = new Guid("bfd6f8e7-233c-4341-8b3e-4818523803f4");

        // Codec Profile GUIDs
        public static readonly Guid NV_ENC_H264_PROFILE_BASELINE_GUID = new Guid("0727bcaa-78c4-4c83-8c2f-ef3dff267c6a");
        public static readonly Guid NV_ENC_H264_PROFILE_MAIN_GUID = new Guid("60b5c1d4-67fe-4790-94d5-c4726d7b6e6d");
        public static readonly Guid NV_ENC_H264_PROFILE_HIGH_GUID = new Guid("e7cbc309-4f7a-4b89-af2a-d537c92be310");
        public static readonly Guid NV_ENC_HEVC_PROFILE_MAIN_GUID = new Guid("b514c39a-b55b-40fa-878f-f1253b4dfdec");
        public static readonly Guid NV_ENC_AV1_PROFILE_MAIN_GUID = new Guid("5f2a39f5-f14e-4f95-9a9e-b76d568fcf97");

        public const uint NV_ENC_DEVICE_TYPE_DIRECTX = 0;
        public const uint NV_ENC_INPUT_RESOURCE_TYPE_DIRECTX = 0;

        public const uint NV_ENC_BUFFER_FORMAT_NV12 = 0x00000001;
        public const uint NV_ENC_BUFFER_FORMAT_ARGB = 0x01000000; // Matches DXGI_FORMAT_B8G8R8A8_UNORM
        public const uint NV_ENC_BUFFER_FORMAT_ABGR = 0x10000000; // Matches DXGI_FORMAT_R8G8B8A8_UNORM

        public const uint NV_ENC_INPUT_IMAGE = 0;

        public const uint NV_ENC_PIC_STRUCT_FRAME = 1;
        public const uint NV_ENC_PIC_FLAG_EOS = 1;

        public const uint NV_ENC_PIC_TYPE_P = 0x0;
        public const uint NV_ENC_PIC_TYPE_B = 0x1;
        public const uint NV_ENC_PIC_TYPE_I = 0x2;
        public const uint NV_ENC_PIC_TYPE_IDR = 0x3;

        public const uint NV_ENC_TUNING_INFO_HIGH_QUALITY = 1;
        public const uint NV_ENC_TUNING_INFO_LOW_LATENCY = 2;
        public const uint NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY = 3;

        public const uint NV_ENC_PARAMS_RC_CONSTQP = 0x0;
        public const uint NV_ENC_PARAMS_RC_VBR = 0x1;
        public const uint NV_ENC_PARAMS_RC_CBR = 0x2;

        public const int NV_ENC_SUCCESS = 0;

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENCODE_API_FUNCTION_LIST
        {
            public uint version;
            public uint reserved;
            public IntPtr nvEncOpenEncodeSession;
            public IntPtr nvEncGetEncodeGUIDCount;
            public IntPtr nvEncGetEncodeProfileGUIDCount;
            public IntPtr nvEncGetEncodeProfileGUIDs;
            public IntPtr nvEncGetEncodeGUIDs;
            public IntPtr nvEncGetInputFormatCount;
            public IntPtr nvEncGetInputFormats;
            public IntPtr nvEncGetEncodeCaps;
            public IntPtr nvEncGetEncodePresetCount;
            public IntPtr nvEncGetEncodePresetGUIDs;
            public IntPtr nvEncGetEncodePresetConfig;
            public IntPtr nvEncInitializeEncoder;
            public IntPtr nvEncCreateInputBuffer;
            public IntPtr nvEncDestroyInputBuffer;
            public IntPtr nvEncCreateBitstreamBuffer;
            public IntPtr nvEncDestroyBitstreamBuffer;
            public IntPtr nvEncEncodePicture;
            public IntPtr nvEncLockBitstream;
            public IntPtr nvEncUnlockBitstream;
            public IntPtr nvEncLockInputBuffer;
            public IntPtr nvEncUnlockInputBuffer;
            public IntPtr nvEncGetEncodeStats;
            public IntPtr nvEncGetSequenceParams;
            public IntPtr nvEncRegisterAsyncEvent;
            public IntPtr nvEncUnregisterAsyncEvent;
            public IntPtr nvEncMapInputResource;
            public IntPtr nvEncUnmapInputResource;
            public IntPtr nvEncDestroyEncoder;
            public IntPtr nvEncInvalidateRefFrames;
            public IntPtr nvEncOpenEncodeSessionEx;
            public IntPtr nvEncRegisterResource;
            public IntPtr nvEncUnregisterResource;
            public IntPtr nvEncReconfigureEncoder;
            public IntPtr reserved1;
            public IntPtr nvEncCreateMVBuffer;
            public IntPtr nvEncDestroyMVBuffer;
            public IntPtr nvEncRunMotionEstimationOnly;
            public IntPtr nvEncGetLastErrorString;
            public IntPtr nvEncSetIOCudaStreams;
            public IntPtr nvEncGetEncodePresetConfigEx;
            public IntPtr nvEncGetSequenceParamEx;
            public IntPtr nvEncRestoreEncoderState;
            public IntPtr nvEncLookaheadPicture;
            public fixed ulong reserved2[275];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS
        {
            public uint version;
            public uint deviceType;
            public IntPtr device;
            public IntPtr reserved;
            public uint apiVersion;
            public fixed uint reserved1[253];
            public fixed ulong reserved2[64];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_INITIALIZE_PARAMS
        {
            public uint version;
            public Guid encodeGUID;
            public Guid presetGUID;
            public uint encodeWidth;
            public uint encodeHeight;
            public uint darWidth;
            public uint darHeight;
            public uint frameRateNum;
            public uint frameRateDen;
            public uint enableEncodeAsync;
            public uint enablePTD;
            public uint bitfields;
            public uint privDataSize;
            public uint reserved;
            public IntPtr privData;
            public IntPtr encodeConfig; // NV_ENC_CONFIG*
            public uint maxEncodeWidth;
            public uint maxEncodeHeight;
            public fixed uint maxMEHintCountsPerBlock[8]; // 2 * 16 bytes
            public uint tuningInfo;
            public uint bufferFormat;
            public uint numStateBuffers;
            public uint outputStatsLevel;
            public fixed uint reserved1[284];
            public fixed ulong reserved2[64];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_PRESET_CONFIG
        {
            public uint version;
            public uint reserved;
            public NV_ENC_CONFIG presetCfg;
            public fixed uint reserved1[256];
            public fixed ulong reserved2[64];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_CONFIG
        {
            public uint version;
            public Guid profileGUID;
            public uint gopLength;
            public int frameIntervalP;
            public uint monoChromeEncoding;
            public uint frameFieldMode;
            public uint mvPrecision;
            public NV_ENC_RC_PARAMS rcParams;
            public fixed byte encodeCodecConfig[360];
            public fixed uint reserved[278];
            public fixed ulong reserved2[64];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_RC_PARAMS
        {
            public uint version;
            public uint rateControlMode;
            public fixed uint constQP[3];
            public uint averageBitRate;
            public uint maxBitRate;
            public uint vbvBufferSize;
            public uint vbvInitialDelay;
            public uint bitfields;
            public fixed uint minQP[3];
            public fixed uint maxQP[3];
            public fixed uint initialRCQP[3];
            public uint tempoaralIdQPMap;
            public fixed byte rest[48];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_CREATE_BITSTREAM_BUFFER
        {
            public uint version;
            public uint size;
            public uint memoryHeap;
            public uint reserved;
            public IntPtr bitstreamBuffer;
            public IntPtr bitstreamBufferPtr;
            public fixed uint reserved1[58];
            public fixed ulong reserved2[64];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_REGISTER_RESOURCE
        {
            public uint version;
            public uint resourceType;
            public uint width;
            public uint height;
            public uint pitch;
            public uint subResourceIndex;
            public IntPtr resourceToRegister;
            public IntPtr registeredResource;
            public uint bufferFormat;
            public uint bufferUsage;
            public IntPtr pInputFencePoint;
            public fixed uint chromaOffset[2];
            public fixed uint chromaOffsetIn[2];
            public fixed uint reserved1[244];
            public fixed ulong reserved2[61];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_MAP_INPUT_RESOURCE
        {
            public uint version;
            public uint subResourceIndex;
            public IntPtr inputResource;
            public IntPtr registeredResource;
            public IntPtr mappedResource;
            public uint mappedBufferFmt;
            public fixed uint reserved1[251];
            public fixed ulong reserved2[63];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_PIC_PARAMS
        {
            public uint version;
            public uint inputWidth;
            public uint inputHeight;
            public uint inputPitch;
            public uint encodePicFlags;
            public uint frameIdx;
            public ulong inputTimeStamp;
            public ulong inputDuration;
            public IntPtr inputBuffer;
            public IntPtr outputBitstream;
            public IntPtr completionEvent;
            public uint bufferFmt;
            public uint pictureStruct;
            public uint pictureType;
            public fixed byte codecPicParams[208];
            public fixed uint meHintCountsPerBlock[4];
            public IntPtr meExternalHints;
            public fixed uint reserved2[7];
            public fixed ulong reserved5[2];
            public IntPtr qpDeltaMap;
            public uint qpDeltaMapSize;
            public uint reservedBitFields;
            public fixed ushort meHintRefPicDist[2];
            public int diffPicNumHint;
            public IntPtr alphaBuffer;
            public IntPtr meExternalSbHints;
            public uint meSbHintsCount;
            public uint stateBufferIdx;
            public IntPtr outputReconBuffer;
            public fixed uint reserved3[284];
            public fixed ulong reserved6[57];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NV_ENC_LOCK_BITSTREAM
        {
            public uint version;
            public uint bitfields;
            public IntPtr outputBitstream;
            public IntPtr sliceOffsets;
            public uint frameIdx;
            public uint hwEncodeStatus;
            public uint numSlices;
            public uint bitstreamSizeInBytes;
            public ulong outputTimeStamp;
            public ulong outputDuration;
            public IntPtr bitstreamBufferPtr;
            public uint pictureType;
            public uint pictureStruct;
            public uint frameAvgQP;
            public uint frameSatd;
            public uint ltrFrameIdx;
            public uint ltrFrameBitmap;
            public uint temporalId;
            public uint intraMBCount;
            public uint interMBCount;
            public int averageMVX;
            public int averageMVY;
            public uint alphaLayerSizeInBytes;
            public uint outputStatsPtrSize;
            public uint reserved;
            public IntPtr outputStatsPtr;
            public uint frameIdxDisplay;
            public fixed uint reserved1[219];
            public fixed ulong reserved2[63];
            public fixed uint reservedInternal[8];
        }

        // Delegates
        public delegate int NvEncOpenEncodeSessionExDelegate(ref NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS openSessionParams, out IntPtr encoder);

        public delegate int NvEncGetEncodePresetCountDelegate(IntPtr encoder, ref Guid encodeGUID, out uint presetCount);

        public delegate int NvEncGetEncodePresetGUIDsDelegate(IntPtr encoder, ref Guid encodeGUID, IntPtr presetGuids, uint guidArraySize, out uint guidCount);

        public delegate int NvEncGetEncodePresetConfigExDelegate(IntPtr encoder, ref Guid encodeGUID, ref Guid presetGUID, uint tuningInfo, ref NV_ENC_PRESET_CONFIG presetConfig);

        public delegate int NvEncInitializeEncoderDelegate(IntPtr encoder, ref NV_ENC_INITIALIZE_PARAMS initParams);

        public delegate int NvEncCreateBitstreamBufferDelegate(IntPtr encoder, ref NV_ENC_CREATE_BITSTREAM_BUFFER createBitstreamBuffer);

        public delegate int NvEncDestroyBitstreamBufferDelegate(IntPtr encoder, IntPtr bitstreamBuffer);

        public delegate int NvEncRegisterResourceDelegate(IntPtr encoder, ref NV_ENC_REGISTER_RESOURCE registerResource);

        public delegate int NvEncUnregisterResourceDelegate(IntPtr encoder, IntPtr registeredResource);

        public delegate int NvEncMapInputResourceDelegate(IntPtr encoder, ref NV_ENC_MAP_INPUT_RESOURCE mapInputResource);

        public delegate int NvEncUnmapInputResourceDelegate(IntPtr encoder, IntPtr mappedResource);

        public delegate int NvEncEncodePictureDelegate(IntPtr encoder, ref NV_ENC_PIC_PARAMS picParams);

        public delegate int NvEncLockBitstreamDelegate(IntPtr encoder, ref NV_ENC_LOCK_BITSTREAM lockBitstream);

        public delegate int NvEncUnlockBitstreamDelegate(IntPtr encoder, IntPtr outputBitstream);

        public delegate int NvEncDestroyEncoderDelegate(IntPtr encoder);

        public delegate IntPtr NvEncGetLastErrorStringDelegate(IntPtr encoder);
    }
}

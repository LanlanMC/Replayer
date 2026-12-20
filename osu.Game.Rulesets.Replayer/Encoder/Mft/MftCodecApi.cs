using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using osu.Game.Rulesets.Replayer.Configuration;
using Vortice.MediaFoundation;

namespace osu.Game.Rulesets.Replayer.Encoder.Mft
{
    /// <summary>
    /// Minimal unsafe COM wrapper for Windows Media Foundation <c>ICodecAPI</c>
    /// plus verified <c>CODECAPI_*</c> property GUIDs and profile constants.
    /// </summary>
    internal sealed unsafe class MftCodecApi : IDisposable
    {
        public static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

        public static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
        public static readonly Guid CODECAPI_AVEncCommonQuality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");
        public static readonly Guid CODECAPI_AVEncCommonQualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
        public static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
        public static readonly Guid CODECAPI_AVEncCommonMaxBitRate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465");
        public static readonly Guid CODECAPI_AVEncCommonBufferSize = new("0db96574-b6a4-4c8b-8106-3773de0310cd");
        public static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
        public static readonly Guid CODECAPI_AVEncVideoEncodeQP = new("2cb5696b-23fb-4ce1-a0f9-ef5b90fd55ca");
        public static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
        public static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390a0e-4367-4a67-9c90-8d5f35d259c0");
        public static readonly Guid CODECAPI_AVEncCommonRealTime = new("0309fe3e-52b0-466d-b77a-62402ab7bb16");

        /// <summary>MF_MT_MPEG2_PROFILE / MF_MT_VIDEO_PROFILE</summary>
        public static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");

        // eAVEncH264VProfile
        public const uint H264_PROFILE_BASELINE = 66;
        public const uint H264_PROFILE_MAIN = 77;
        public const uint H264_PROFILE_HIGH = 100;

        // eAVEncH265VProfile / eAVEncAV1VProfile
        public const uint HEVC_PROFILE_MAIN_420_8 = 1;
        public const uint AV1_PROFILE_MAIN_420_8 = 1;

        private const ushort vt_empty = 0;
        private const ushort vt_bool = 11;
        private const ushort vt_ui4 = 19;
        private const ushort vt_ui8 = 21;
        private const ushort vt_i4 = 3;
        private const short variant_true = -1;
        private const short variant_false = 0;

        [DllImport("oleaut32.dll")]
        private static extern int VariantClear(VARIANT* pvarg);

        [StructLayout(LayoutKind.Sequential, Size = 24)]
        private struct VARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public ulong data1;
            public ulong data2;
        }

        private IntPtr ptr;

        private MftCodecApi(IntPtr ptr)
        {
            this.ptr = ptr;
        }

        public static MftCodecApi? TryQuery(IMFTransform transform)
        {
            try
            {
                Guid iid = IID_ICodecAPI;
                int hr = Marshal.QueryInterface(transform.NativePointer, in iid, out IntPtr codecApiPtr);
                if (hr >= 0 && codecApiPtr != IntPtr.Zero)
                    return new MftCodecApi(codecApiPtr);
            }
            catch
            {
            }

            return null;
        }

        public static uint? MapProfileToMfValue(Guid codecSubtype, ReplayerVideoProfile profile)
        {
            if (profile == ReplayerVideoProfile.Auto)
                return null;

            if (codecSubtype == VideoFormatGuids.H264)
            {
                return profile switch
                {
                    ReplayerVideoProfile.Baseline => H264_PROFILE_BASELINE,
                    ReplayerVideoProfile.Main => H264_PROFILE_MAIN,
                    ReplayerVideoProfile.High => H264_PROFILE_HIGH,
                    _ => null
                };
            }

            if (codecSubtype == HardwareEncoderDetector.GUID_HEVC)
                return profile == ReplayerVideoProfile.Main ? HEVC_PROFILE_MAIN_420_8 : null;

            if (codecSubtype == HardwareEncoderDetector.GUID_AV1)
                return profile == ReplayerVideoProfile.Main ? AV1_PROFILE_MAIN_420_8 : null;

            return null;
        }

        private IntPtr getVtableEntry(int slot)
        {
            IntPtr* vtable = *(IntPtr**)ptr;
            return vtable[slot];
        }

        public bool IsSupported(Guid api)
        {
            if (ptr == IntPtr.Zero)
                return false;

            try
            {
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)getVtableEntry(3);
                return fn(ptr, &api) == 0; // S_OK (S_FALSE == 1 means unsupported)
            }
            catch
            {
                return false;
            }
        }

        public bool TrySetUInt32(Guid api, uint value)
        {
            if (ptr == IntPtr.Zero)
                return false;

            try
            {
                VARIANT v = default;
                v.vt = vt_ui4;
                v.data1 = value;
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, VARIANT*, int>)getVtableEntry(9);
                return fn(ptr, &api, &v) >= 0;
            }
            catch
            {
                return false;
            }
        }

        public bool TrySetUInt64(Guid api, ulong value)
        {
            if (ptr == IntPtr.Zero)
                return false;

            try
            {
                VARIANT v = default;
                v.vt = vt_ui8;
                v.data1 = value;
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, VARIANT*, int>)getVtableEntry(9);
                return fn(ptr, &api, &v) >= 0;
            }
            catch
            {
                return false;
            }
        }

        public bool TrySetBool(Guid api, bool value)
        {
            if (ptr == IntPtr.Zero)
                return false;

            try
            {
                VARIANT v = default;
                v.vt = vt_bool;
                v.data1 = (ulong)(ushort)(value ? variant_true : variant_false);
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, VARIANT*, int>)getVtableEntry(9);
                return fn(ptr, &api, &v) >= 0;
            }
            catch
            {
                return false;
            }
        }

        public bool TryGetUInt32Range(Guid api, out uint min, out uint max, out uint step)
        {
            min = 0;
            max = 0;
            step = 1;

            if (ptr == IntPtr.Zero)
                return false;

            VARIANT vMin = default, vMax = default, vStep = default;

            try
            {
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, VARIANT*, VARIANT*, VARIANT*, int>)getVtableEntry(5);
                if (fn(ptr, &api, &vMin, &vMax, &vStep) < 0)
                    return false;

                if (!tryExtractUInt32(ref vMin, out min) || !tryExtractUInt32(ref vMax, out max))
                    return false;

                if (!tryExtractUInt32(ref vStep, out step) || step == 0)
                    step = 1;

                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                clearVariant(ref vMin);
                clearVariant(ref vMax);
                clearVariant(ref vStep);
            }
        }

        public IReadOnlyList<uint>? TryGetUInt32Values(Guid api)
        {
            if (ptr == IntPtr.Zero)
                return null;

            VARIANT* values = null;
            uint count = 0;

            try
            {
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, VARIANT**, uint*, int>)getVtableEntry(6);
                if (fn(ptr, &api, &values, &count) < 0 || values == null || count == 0)
                    return null;

                var list = new List<uint>((int)count);

                for (uint i = 0; i < count; i++)
                {
                    if (tryExtractUInt32(ref values[i], out uint val))
                        list.Add(val);
                    clearVariant(ref values[i]);
                }

                return list.Count > 0 ? list : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (values != null)
                {
                    for (uint i = 0; i < count; i++)
                        clearVariant(ref values[i]);

                    Marshal.FreeCoTaskMem((IntPtr)values);
                }
            }
        }

        private static bool tryExtractUInt32(ref VARIANT v, out uint result)
        {
            switch (v.vt)
            {
                case vt_ui4:
                    result = (uint)(v.data1 & 0xFFFFFFFF);
                    return true;

                case vt_i4:
                    int signed = unchecked((int)(v.data1 & 0xFFFFFFFF));

                    if (signed >= 0)
                    {
                        result = (uint)signed;
                        return true;
                    }

                    result = 0;
                    return false;

                case vt_ui8:
                    result = (uint)Math.Min(v.data1, uint.MaxValue);
                    return true;

                case vt_empty:
                default:
                    result = 0;
                    return false;
            }
        }

        private static void clearVariant(ref VARIANT v)
        {
            if (v.vt != vt_empty)
            {
                try
                {
                    fixed (VARIANT* p = &v)
                        VariantClear(p);
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            if (ptr != IntPtr.Zero)
            {
                try { Marshal.Release(ptr); }
                catch { }

                ptr = IntPtr.Zero;
            }
        }
    }
}

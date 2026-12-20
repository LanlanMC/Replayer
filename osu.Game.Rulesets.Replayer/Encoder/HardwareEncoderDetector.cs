using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Configuration;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace osu.Game.Rulesets.Replayer.Encoder
{
    public static unsafe class HardwareEncoderDetector
    {
        private static List<ReplayerEncoderType>? cachedEncoders;
        private static readonly Lock detection_lock = new Lock();

        public static readonly Guid GUID_HEVC = new Guid("43564548-0000-0010-8000-00aa00389b71");
        public static readonly Guid GUID_AV1 = new Guid("31305641-0000-0010-8000-00aa00389b71");
        private static readonly Guid guid_vendor_id = new Guid("3aecb0cc-035b-4bcc-8185-2b8d551ef3af");
        private static readonly Guid guid_friendly_name = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");

        internal static IReadOnlyList<ReplayerEncoderType>? TryGetCachedEncoders() => Volatile.Read(ref cachedEncoders);

        public static IReadOnlyList<ReplayerEncoderType> GetAvailableEncoders()
        {
            var cached = Volatile.Read(ref cachedEncoders);
            if (cached != null)
                return cached;

            lock (detection_lock)
            {
                cached = Volatile.Read(ref cachedEncoders);
                if (cached != null)
                    return cached;

                var list = new List<ReplayerEncoderType> { ReplayerEncoderType.Auto };
                string primaryGpu = getPrimaryGpuName().ToUpperInvariant();
                bool mfStarted = false;

                try
                {
                    MediaFactory.MFStartup().CheckError();
                    mfStarted = true;

                    bool hasNvencH264 = false, hasNvencHevc = false, hasNvencAv1 = false;
                    bool hasAmfH264 = false, hasAmfHevc = false, hasAmfAv1 = false;
                    bool hasQsvH264 = false, hasQsvHevc = false, hasQsvAv1 = false;

                    probeMftEncoders(VideoFormatGuids.H264, ref hasNvencH264, ref hasAmfH264, ref hasQsvH264);
                    probeMftEncoders(GUID_HEVC, ref hasNvencHevc, ref hasAmfHevc, ref hasQsvHevc);
                    probeMftEncoders(GUID_AV1, ref hasNvencAv1, ref hasAmfAv1, ref hasQsvAv1);

                    Logger.Log($"Replayer: Primary GPU: '{primaryGpu}' | MFT Hardware Encoders: " +
                               $"NVENC(H264={hasNvencH264}, HEVC={hasNvencHevc}, AV1={hasNvencAv1}) | " +
                               $"AMF(H264={hasAmfH264}, HEVC={hasAmfHevc}, AV1={hasAmfAv1}) | " +
                               $"QSV(H264={hasQsvH264}, HEVC={hasQsvHevc}, AV1={hasQsvAv1})", LoggingTarget.Runtime, LogLevel.Debug);

                    // Add detected encoders
                    if (hasNvencH264) list.Add(ReplayerEncoderType.NvencH264);
                    if (hasNvencHevc) list.Add(ReplayerEncoderType.NvencHevc);
                    if (hasNvencAv1) list.Add(ReplayerEncoderType.NvencAv1);

                    if (hasAmfH264) list.Add(ReplayerEncoderType.AmfH264);
                    if (hasAmfHevc) list.Add(ReplayerEncoderType.AmfHevc);
                    if (hasAmfAv1) list.Add(ReplayerEncoderType.AmfAv1);

                    if (hasQsvH264) list.Add(ReplayerEncoderType.QsvH264);
                    if (hasQsvHevc) list.Add(ReplayerEncoderType.QsvHevc);
                    if (hasQsvAv1) list.Add(ReplayerEncoderType.QsvAv1);
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Error detecting hardware encoders via MFT: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                }
                finally
                {
                    if (mfStarted)
                    {
                        try { MediaFactory.MFShutdown(); }
                        catch { }
                    }
                }

                if (list.Count == 1)
                {
                    // Fallback default based on primary GPU vendor
                    if (primaryGpu.Contains("AMD") || primaryGpu.Contains("RADEON"))
                        list.Add(ReplayerEncoderType.AmfH264);
                    else if (primaryGpu.Contains("INTEL") || primaryGpu.Contains("ARC"))
                        list.Add(ReplayerEncoderType.QsvH264);
                    else
                        list.Add(ReplayerEncoderType.NvencH264);
                }

                Volatile.Write(ref cachedEncoders, list);
                return list;
            }
        }

        private static void probeMftEncoders(Guid codecSubtype, ref bool isNvidia, ref bool isAmd, ref bool isIntel)
        {
            uint flags = 0x00000004 | 0x00000002 | 0x00000040; // Hardware | Async | SortAndFilter
            var reg = new RegisterTypeInfo
            {
                GuidMajorType = MediaTypeGuids.Video,
                GuidSubtype = codecSubtype
            };

            IntPtr ppp;
            uint count;

            try
            {
                MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, flags, null, reg, out ppp, out count);
            }
            catch
            {
                return;
            }

            if (count == 0 || ppp == IntPtr.Zero)
            {
                if (ppp != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(ppp);
                return;
            }

            try
            {
                IntPtr* ptrs = (IntPtr*)ppp;

                for (int i = 0; i < count; i++)
                {
                    if (ptrs[i] == IntPtr.Zero)
                        continue;

                    using var act = new IMFActivate(ptrs[i]);
                    ptrs[i] = IntPtr.Zero;

                    string vendor = "";
                    string name = "";

                    try { vendor = act.GetString(guid_vendor_id); }
                    catch { }

                    try { name = act.GetString(guid_friendly_name); }
                    catch { }

                    string combined = $"{vendor} {name}".ToUpperInvariant();

                    if (combined.Contains("10DE") || combined.Contains("NVIDIA") || combined.Contains("GEFORCE"))
                        isNvidia = true;
                    else if (combined.Contains("1002") || combined.Contains("AMD") || combined.Contains("RADEON"))
                        isAmd = true;
                    else if (combined.Contains("8086") || combined.Contains("INTEL") || combined.Contains("QUICKSYNC") || combined.Contains("ARC"))
                        isIntel = true;
                }
            }
            finally
            {
                IntPtr* ptrs = (IntPtr*)ppp;

                for (int i = 0; i < count; i++)
                {
                    if (ptrs[i] != IntPtr.Zero)
                    {
                        try { Marshal.Release(ptrs[i]); }
                        catch { }

                        ptrs[i] = IntPtr.Zero;
                    }
                }

                Marshal.FreeCoTaskMem(ppp);
            }
        }

        private static string getPrimaryGpuName()
        {
            try
            {
                if (DXGI.CreateDXGIFactory1(out IDXGIFactory1? factory).Success && factory != null)
                {
                    for (int i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1? adapter).Success && adapter != null; i++)
                    {
                        var desc = adapter.Description1;
                        string name = desc.Description ?? string.Empty;

                        if ((desc.Flags & AdapterFlags.Software) == 0 && !string.IsNullOrWhiteSpace(name))
                        {
                            adapter.Dispose();
                            factory.Dispose();
                            return name;
                        }

                        adapter.Dispose();
                    }

                    factory.Dispose();
                }
            }
            catch { }

            return string.Empty;
        }
    }
}

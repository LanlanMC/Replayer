using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Configuration;
using osu.Game.Rulesets.Replayer.Encoder.Mft;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace osu.Game.Rulesets.Replayer.Encoder
{
    public sealed class EncoderCapabilities
    {
        public ReplayerEncoderType EncoderType { get; init; }
        public string EncoderName { get; init; } = string.Empty;
        public bool UsedMftProbe { get; init; }
        public bool ProbeSucceeded { get; init; }

        public IReadOnlyList<ReplayerRateControlMode> SupportedRateControlModes { get; init; } =
            Enum.GetValues<ReplayerRateControlMode>();

        public IReadOnlyList<ReplayerVideoProfile> SupportedProfiles { get; init; } =
            [ReplayerVideoProfile.Auto];

        public bool SupportsQuality { get; init; } = true;
        public bool SupportsEncodeQp { get; init; } = true;
        public bool SupportsMaxBitrate { get; init; } = true;
        public bool SupportsQualityVsSpeed { get; init; } = true;
        public int QualityVsSpeedMin { get; init; } = 0;
        public int QualityVsSpeedMax { get; init; } = 100;
        public bool SupportsGopSize { get; init; } = true;
        public bool SupportsLowLatencyMode { get; init; } = true;
        public bool SupportsRealTimeMode { get; init; } = true;

        public IReadOnlyList<string> Notes { get; init; } = [];
    }

    public static unsafe class HardwareEncoderDetector
    {
        private static List<ReplayerEncoderType>? cachedEncoders;
        private static readonly Dictionary<ReplayerEncoderType, EncoderCapabilities> cached_capabilities = new();
        private static readonly Lock detection_lock = new Lock();
        private static readonly Lock capabilities_lock = new Lock();

        public static readonly Guid GUID_HEVC = new Guid("43564548-0000-0010-8000-00aa00389b71");
        public static readonly Guid GUID_AV1 = new Guid("31305641-0000-0010-8000-00aa00389b71");
        private static readonly Guid guid_vendor_id = new Guid("3aecb0cc-035b-4bcc-8185-2b8d551ef3af");
        private static readonly Guid guid_friendly_name = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");

        internal static IReadOnlyList<ReplayerEncoderType>? TryGetCachedEncoders() => Volatile.Read(ref cachedEncoders);

        internal static EncoderCapabilities? TryGetCachedCapabilities(ReplayerEncoderType encoderType)
        {
            lock (capabilities_lock)
                return cached_capabilities.TryGetValue(encoderType, out var caps) ? caps : null;
        }

        public static EncoderCapabilities GetEncoderCapabilities(ReplayerEncoderType encoderType)
        {
            lock (capabilities_lock)
            {
                if (cached_capabilities.TryGetValue(encoderType, out var existing))
                    return existing;
            }

            var probed = probeCapabilitiesInternal(encoderType);

            lock (capabilities_lock)
                cached_capabilities[encoderType] = probed;

            return probed;
        }

        private static Guid resolveCodecSubtype(ReplayerEncoderType encoderType)
        {
            if (VideoEncoderOptions.IsAv1Encoder(encoderType))
                return GUID_AV1;
            if (VideoEncoderOptions.IsHevcEncoder(encoderType))
                return GUID_HEVC;
            return VideoFormatGuids.H264;
        }

        private static EncoderCapabilities probeCapabilitiesInternal(ReplayerEncoderType encoderType)
        {
            Guid codecSubtype = resolveCodecSubtype(encoderType);
            string? preferredVendor = VideoEncoderOptions.GetPreferredVendor(encoderType);
            var validProfiles = VideoEncoderOptions.GetValidProfiles(encoderType);

            bool mfStarted = false;
            IMFTransform? transform = null;
            MftCodecApi? codecApi = null;
            string encoderName = string.Empty;
            var notes = new List<string>();

            try
            {
                MediaFactory.MFStartup().CheckError();
                mfStarted = true;

                transform = ActivateBestMftTransform(codecSubtype, preferredVendor, out encoderName);
                codecApi = MftCodecApi.TryQuery(transform);

                bool supportsQuality = false;
                bool supportsEncodeQp = false;
                bool supportsMaxBitrate = false;
                bool supportsQvs = false;
                int qvsMin = 0;
                int qvsMax = 100;
                bool supportsGop = false;
                bool supportsLowLatency = false;
                bool supportsRealTime = false;
                var supportedRcModes = new List<ReplayerRateControlMode>();

                if (codecApi != null)
                {
                    if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonRateControlMode))
                    {
                        var values = codecApi.TryGetUInt32Values(MftCodecApi.CODECAPI_AVEncCommonRateControlMode);

                        if (values != null && values.Count > 0)
                        {
                            foreach (uint val in values)
                            {
                                if (Enum.IsDefined(typeof(ReplayerRateControlMode), (int)val))
                                {
                                    var mode = (ReplayerRateControlMode)(int)val;
                                    if (!supportedRcModes.Contains(mode))
                                        supportedRcModes.Add(mode);
                                }
                            }
                        }
                        else if (codecApi.TryGetUInt32Range(MftCodecApi.CODECAPI_AVEncCommonRateControlMode, out uint rcMin, out uint rcMax, out uint rcStep))
                        {
                            for (uint val = rcMin; val <= rcMax; val += rcStep)
                            {
                                if (Enum.IsDefined(typeof(ReplayerRateControlMode), (int)val))
                                {
                                    var mode = (ReplayerRateControlMode)(int)val;
                                    if (!supportedRcModes.Contains(mode))
                                        supportedRcModes.Add(mode);
                                }

                                if (val == uint.MaxValue)
                                    break;
                            }
                        }
                        else
                        {
                            // Encoder advertises rate control support but does not enumerate values.
                            supportedRcModes.AddRange(Enum.GetValues<ReplayerRateControlMode>());
                        }
                    }

                    supportsQuality = codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonQuality);
                    supportsEncodeQp = codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncVideoEncodeQP);
                    supportsMaxBitrate = codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonMaxBitRate);
                    supportsQvs = codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonQualityVsSpeed);

                    if (supportsQvs && codecApi.TryGetUInt32Range(MftCodecApi.CODECAPI_AVEncCommonQualityVsSpeed, out uint minVal, out uint maxVal, out _))
                    {
                        qvsMin = (int)Math.Clamp(minVal, 0, 100);
                        qvsMax = (int)Math.Clamp(maxVal, qvsMin, 100);
                    }

                    supportsGop = codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncMPVGOPSize);
                    supportsLowLatency = codecApi.IsSupported(MftCodecApi.CODECAPI_AVLowLatencyMode);
                    supportsRealTime = codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonRealTime);
                }

                if (supportedRcModes.Count == 0)
                {
                    supportedRcModes.Add(ReplayerRateControlMode.CBR);
                    supportedRcModes.Add(ReplayerRateControlMode.Quality);
                    notes.Add("rate_control_unenumerated");
                }

                // Probe accepted profiles via SetOutputType on a throwaway MFT instance.
                var probedProfiles = new List<ReplayerVideoProfile> { ReplayerVideoProfile.Auto };
                bool anyNonAutoAccepted = false;

                foreach (var profile in validProfiles)
                {
                    if (profile == ReplayerVideoProfile.Auto)
                        continue;

                    uint? mfProfile = MftCodecApi.MapProfileToMfValue(codecSubtype, profile);
                    if (!mfProfile.HasValue)
                        continue;

                    try
                    {
                        using var testType = MediaFactory.MFCreateMediaType();
                        testType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                        testType.Set(MediaTypeAttributeKeys.Subtype, codecSubtype);
                        testType.Set(MediaTypeAttributeKeys.AvgBitrate, VideoEncoderOptions.DEFAULT_BITRATE_BPS);
                        testType.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)1920 << 32) | 1080u);
                        testType.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)60 << 32) | 1u);
                        testType.Set(MediaTypeAttributeKeys.PixelAspectRatio, ((ulong)1 << 32) | 1u);
                        testType.Set(MediaTypeAttributeKeys.InterlaceMode, (int)VideoInterlaceMode.Progressive);
                        testType.Set(MftCodecApi.MF_MT_MPEG2_PROFILE, mfProfile.Value);
                        transform.SetOutputType(0, testType, 0);
                        probedProfiles.Add(profile);
                        anyNonAutoAccepted = true;
                    }
                    catch
                    {
                        // Driver rejected this profile.
                    }
                }

                // Some hardware MFTs reject SetOutputType before a DXGI device manager is bound;
                // only filter profiles when at least one non-Auto profile was positively accepted.
                var supportedProfiles = anyNonAutoAccepted ? probedProfiles : validProfiles;

                if (codecApi == null)
                    notes.Add("no_codec_api");
                if (!supportsQuality && !supportsEncodeQp)
                    notes.Add("no_quality_qp");
                if (!supportsMaxBitrate)
                    notes.Add("no_max_bitrate");
                if (!supportsQvs)
                    notes.Add("no_qvs");
                if (!supportsGop)
                    notes.Add("no_gop");
                if (!supportsLowLatency && !supportsRealTime)
                    notes.Add("no_tuning");

                Logger.Log(
                    $"Replayer: Probed '{encoderName}' ({encoderType}) | RC=[{string.Join(",", supportedRcModes)}] | Profiles=[{string.Join(",", supportedProfiles)}] | " +
                    $"Q={supportsQuality} QP={supportsEncodeQp} MaxBR={supportsMaxBitrate} QvS={supportsQvs}({qvsMin}-{qvsMax}) GOP={supportsGop} LL={supportsLowLatency} RT={supportsRealTime}",
                    LoggingTarget.Runtime, LogLevel.Debug);

                return new EncoderCapabilities
                {
                    EncoderType = encoderType,
                    EncoderName = encoderName,
                    UsedMftProbe = true,
                    ProbeSucceeded = true,
                    SupportedRateControlModes = supportedRcModes,
                    SupportedProfiles = supportedProfiles,
                    SupportsQuality = supportsQuality || supportsEncodeQp,
                    SupportsEncodeQp = supportsEncodeQp,
                    SupportsMaxBitrate = supportsMaxBitrate,
                    SupportsQualityVsSpeed = supportsQvs,
                    QualityVsSpeedMin = qvsMin,
                    QualityVsSpeedMax = qvsMax,
                    SupportsGopSize = supportsGop,
                    SupportsLowLatencyMode = supportsLowLatency,
                    SupportsRealTimeMode = supportsRealTime,
                    Notes = notes
                };
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Capability probe failed for {encoderType}: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);

                bool isNvenc = VideoEncoderOptions.IsNvencEncoder(encoderType);

                if (isNvenc)
                {
                    notes.Add("nvenc_fallback_probe");
                    return new EncoderCapabilities
                    {
                        EncoderType = encoderType,
                        EncoderName = encoderType.ToString(),
                        UsedMftProbe = false,
                        ProbeSucceeded = false,
                        SupportedRateControlModes =
                        [
                            ReplayerRateControlMode.CBR, ReplayerRateControlMode.PeakConstrainedVBR, ReplayerRateControlMode.UnconstrainedVBR, ReplayerRateControlMode.Quality,
                            ReplayerRateControlMode.LowDelayVBR, ReplayerRateControlMode.GlobalVBR, ReplayerRateControlMode.GlobalLowDelayVBR
                        ],
                        SupportedProfiles = validProfiles,
                        SupportsQuality = true,
                        SupportsEncodeQp = true,
                        SupportsMaxBitrate = true,
                        SupportsQualityVsSpeed = true,
                        SupportsGopSize = true,
                        SupportsLowLatencyMode = true,
                        SupportsRealTimeMode = true,
                        Notes = notes
                    };
                }

                notes.Add("probe_failed");
                return new EncoderCapabilities
                {
                    EncoderType = encoderType,
                    EncoderName = encoderType.ToString(),
                    UsedMftProbe = true,
                    ProbeSucceeded = false,
                    SupportedRateControlModes = Enum.GetValues<ReplayerRateControlMode>(),
                    SupportedProfiles = validProfiles,
                    Notes = notes
                };
            }
            finally
            {
                codecApi?.Dispose();
                transform?.Dispose();

                if (mfStarted)
                {
                    try { MediaFactory.MFShutdown(); }
                    catch { }
                }
            }
        }

        internal static IMFTransform ActivateBestMftTransform(Guid targetCodecGuid, string? targetVendor, out string encoderName)
        {
            uint flags = 0x00000004 | 0x00000002 | 0x00000040; // Hardware + Async + SortAndFilter
            var reg = new RegisterTypeInfo
            {
                GuidMajorType = MediaTypeGuids.Video,
                GuidSubtype = targetCodecGuid
            };

            IntPtr ppp;
            uint count;
            MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, flags, null, reg, out ppp, out count);

            if (count == 0 || ppp == IntPtr.Zero)
            {
                if (ppp != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(ppp);
                    ppp = IntPtr.Zero;
                }

                // Fallback to all encoders (sync + async) for this codec
                flags = 0x0000003F; // All
                MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, flags, null, reg, out ppp, out count);
            }

            if (count == 0 || ppp == IntPtr.Zero)
            {
                if (ppp != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(ppp);
                throw new NotSupportedException($"No compatible MFT encoder found on this system for codec {targetCodecGuid}.");
            }

            var candidatesList = new List<(IMFActivate Activate, int Score, string Name)>();
            encoderName = "Unknown";
            string normalizedVendor = targetVendor?.ToUpperInvariant() ?? string.Empty;

            try
            {
                IntPtr* ptrs = (IntPtr*)ppp;

                for (uint i = 0; i < count; i++)
                {
                    if (ptrs[i] == IntPtr.Zero)
                        continue;

                    var act = new IMFActivate(ptrs[i]);
                    ptrs[i] = IntPtr.Zero;

                    string vendor = "";
                    string name = "";

                    try { vendor = act.GetString(guid_vendor_id); }
                    catch { }

                    try { name = act.GetString(guid_friendly_name); }
                    catch { }

                    string combined = $"{vendor} {name}".ToUpperInvariant();
                    int score = 50;

                    if (!string.IsNullOrEmpty(normalizedVendor))
                    {
                        if (normalizedVendor == "AMD" && (combined.Contains("1002") || combined.Contains("AMD") || combined.Contains("RADEON")))
                            score = 100;
                        else if (normalizedVendor == "NVIDIA" && (combined.Contains("10DE") || combined.Contains("NVIDIA") || combined.Contains("GEFORCE")))
                            score = 100;
                        else if (normalizedVendor == "INTEL" && (combined.Contains("8086") || combined.Contains("INTEL") || combined.Contains("QUICKSYNC") || combined.Contains("ARC")))
                            score = 100;
                    }

                    candidatesList.Add((act, score, name));
                }

                candidatesList.Sort((a, b) => b.Score.CompareTo(a.Score));

                foreach (var item in candidatesList)
                {
                    try
                    {
                        item.Activate.Set(TransformAttributeKeys.TransformAsyncUnlock, (uint)1);
                        var trans = item.Activate.ActivateObject<IMFTransform>();
                        trans.Attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, (uint)1);
                        encoderName = !string.IsNullOrEmpty(item.Name) ? item.Name : "Hardware MFT";
                        return trans;
                    }
                    catch
                    {
                    }
                }

                throw new NotSupportedException($"Failed to activate any MFT encoder for codec {targetCodecGuid} (Vendor={normalizedVendor}).");
            }
            finally
            {
                foreach (var item in candidatesList)
                {
                    try { item.Activate.Dispose(); }
                    catch { }
                }

                IntPtr* ptrs = (IntPtr*)ppp;

                for (uint i = 0; i < count; i++)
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

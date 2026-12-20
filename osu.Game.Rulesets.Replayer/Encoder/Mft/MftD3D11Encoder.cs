using System;
using System.Threading;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Configuration;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using ResultCode = Vortice.MediaFoundation.ResultCode;

namespace osu.Game.Rulesets.Replayer.Encoder.Mft
{
    public sealed unsafe class MftD3D11Encoder : IVideoEncoder
    {
        private readonly ID3D11Device device;
        private readonly ID3D11DeviceContext context;
        private readonly uint width;
        private readonly uint height;
        private readonly int fps;
        private readonly int crf;
        private readonly VideoEncoderOptions options;
        private readonly Guid targetCodecGuid;
        private readonly Action<ReadOnlySpan<byte>, long, bool> onPacketEncoded;
        private readonly string? preferredVendor;
        public Action<ReadOnlySpan<byte>, long, bool>? OnPacketEncoded { get; set; }

        private D3D11ColorConverter? colorConverter;
        private IMFDXGIDeviceManager? deviceManager;
        private IMFTransform? transform;
        private IMFMediaEventGenerator? eventGenerator;
        private IMFSample? manualSample;
        private IMFMediaBuffer? manualBuffer;
        private bool isAsyncMft;
        private int pendingNeedInput;
        private bool? originalMultithreadProtected;
        private bool mfStarted;
        private bool isDisposed;
        private bool isFlushed;
        private long lastFrameIndex = -1;
        private bool mftProvidesOutputSamples;
        private int outputBufferSize;

        public MftD3D11Encoder(
            ID3D11Device device,
            ID3D11DeviceContext context,
            uint width,
            uint height,
            int fps,
            VideoEncoderOptions options,
            Guid targetCodecGuid,
            Action<ReadOnlySpan<byte>, long, bool> onPacketEncoded,
            string? preferredVendor = null)
        {
            this.device = device;
            this.context = context;
            this.width = width;
            this.height = height;
            this.fps = fps;
            this.options = options;
            crf = Math.Clamp(options.CRF, 0, 51);
            this.targetCodecGuid = targetCodecGuid;
            this.onPacketEncoded = onPacketEncoded;
            this.preferredVendor = preferredVendor;

            initialize();
        }

        private void initialize()
        {
            try
            {
                MediaFactory.MFStartup().CheckError();
                mfStarted = true;

                // 1. D3D11 color converter in GPU VRAM (BGRA -> NV12)
                colorConverter = new D3D11ColorConverter(device, context, width, height, fps);

                // 2. DXGI Device Manager
                deviceManager = MediaFactory.MFCreateDXGIDeviceManager();
                deviceManager.ResetDevice(device).CheckError();

                // 3. Find matching hardware encoder
                string targetVendor = preferredVendor?.ToUpperInvariant() ?? getDeviceVendor(device);
                transform = HardwareEncoderDetector.ActivateBestMftTransform(targetCodecGuid, targetVendor, out string encoderName);
                Logger.Log($"Replayer MFT: Activated encoder '{encoderName}' for codec {targetCodecGuid}", LoggingTarget.Runtime, LogLevel.Debug);

                if (transform.Attributes.GetUInt32(TransformAttributeKeys.TransformAsync, out uint asyncVal).Success && asyncVal != 0)
                {
                    eventGenerator = transform.QueryInterfaceOrNull<IMFMediaEventGenerator>();
                    isAsyncMft = eventGenerator != null;
                }

                // Enable D3D11 Multithread Protection so MFT worker threads and game threads can safely access D3D11 device
                using (var multithread = device.QueryInterfaceOrNull<ID3D11Multithread>())
                {
                    if (multithread != null)
                        originalMultithreadProtected = multithread.SetMultithreadProtected(true);
                }

                // Resolve effective encoding parameters
                var rcMode = options.EffectiveRateControlMode;
                var profile = options.EffectiveProfile;
                var tuning = options.EffectiveTuning;
                int qualityVsSpeed = options.EffectiveQualityVsSpeed;
                uint gopFrames = options.EffectiveGopFrames;
                bool useTargetBitrate = VideoEncoderOptions.UsesTargetBitrate(rcMode);
                bool useMaxBitrate = VideoEncoderOptions.UsesMaxBitrate(rcMode);
                int targetBitrate = useTargetBitrate
                    ? Math.Clamp(options.BitrateBps, VideoEncoderOptions.MIN_BITRATE_BPS, VideoEncoderOptions.MAX_BITRATE_BPS)
                    : VideoEncoderOptions.EstimateBitrateFromCrf(width, height, fps, crf);
                int maxBitrate = useMaxBitrate
                    ? Math.Max(targetBitrate, Math.Clamp(options.MaxBitrateBps, VideoEncoderOptions.MIN_BITRATE_BPS, VideoEncoderOptions.MAX_BITRATE_BPS))
                    : targetBitrate;
                bool lowLatency = tuning is ReplayerVideoTuning.LowLatency or ReplayerVideoTuning.UltraLowLatency;

                // 4. Bind DXGI Device Manager
                try
                {
                    transform.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)(ulong)deviceManager.NativePointer);
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer MFT: SetD3DManager note: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                }

                // 4b. Configure ICodecAPI properties (0 B-frames, tuning, rate control, quality/bitrate, quality-vs-speed, GOP)
                applyCodecApiSettings(rcMode, targetBitrate, maxBitrate, qualityVsSpeed, gopFrames, lowLatency);

                // 5. Configure Output MediaType
                uint? mfProfile = MftCodecApi.MapProfileToMfValue(targetCodecGuid, profile);
                setOutputMediaType(targetBitrate, mfProfile);

                // 6. Configure Input MediaType (NV12)
                using (var inputType = MediaFactory.MFCreateMediaType())
                {
                    inputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                    inputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                    inputType.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
                    inputType.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)fps << 32) | 1);
                    inputType.Set(MediaTypeAttributeKeys.PixelAspectRatio, ((ulong)1 << 32) | 1);
                    inputType.Set(MediaTypeAttributeKeys.InterlaceMode, (int)VideoInterlaceMode.Progressive);
                    inputType.Set(MediaTypeAttributeKeys.VideoNominalRange, (uint)NominalRange.Range16_235);
                    inputType.Set(MediaTypeAttributeKeys.YuvMatrix, (uint)VideoTransferMatrix.Bt709);
                    inputType.Set(MediaTypeAttributeKeys.VideoPrimaries, (uint)VideoPrimaries.Bt709);
                    inputType.Set(MediaTypeAttributeKeys.TransferFunction, (uint)VideoTransferFunction.Func709);

                    transform.SetInputType(0, inputType, 0);
                }

                // 7. Check stream output info
                var streamInfo = transform.GetOutputStreamInfo(0);
                mftProvidesOutputSamples = (streamInfo.Flags & 0x00000100) != 0; // MFT_OUTPUT_STREAM_PROVIDES_SAMPLES
                outputBufferSize = streamInfo.Size > 0 ? streamInfo.Size : (int)(width * height * 4);

                if (!mftProvidesOutputSamples)
                {
                    manualBuffer = MediaFactory.MFCreateMemoryBuffer(outputBufferSize);
                    manualSample = MediaFactory.MFCreateSample();
                    manualSample.AddBuffer(manualBuffer);
                }

                // 8. Start streaming
                transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
                transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);

                Logger.Log(
                    $"Replayer MFT: Initialized successfully ({width}x{height} @ {fps}fps, Codec={targetCodecGuid}, " +
                    $"Mode={options.VideoSettingsMode}, RC={rcMode}, Bitrate={targetBitrate}, MaxBitrate={maxBitrate}, " +
                    $"CRF={crf}, Profile={profile}, QvS={qualityVsSpeed}, Tuning={tuning}, GOP={gopFrames}, " +
                    $"Async={isAsyncMft}, ProvidesSamples={mftProvidesOutputSamples})",
                    LoggingTarget.Runtime,
                    LogLevel.Debug);
            }
            catch (Exception ex)
            {
                releaseResources();
                throw new InvalidOperationException($"Failed to initialize MFT D3D11 encoder: {ex.Message}", ex);
            }
        }

        private void applyCodecApiSettings(
            ReplayerRateControlMode rcMode,
            int targetBitrate,
            int maxBitrate,
            int qualityVsSpeed,
            uint gopFrames,
            bool lowLatency)
        {
            if (transform == null)
                return;

            // Keep legacy transform attribute fallbacks for MFTs that read them directly
            try { transform.Attributes.Set(MftCodecApi.CODECAPI_AVLowLatencyMode, lowLatency ? (uint)1 : (uint)0); }
            catch { }

            try { transform.Attributes.Set(MftCodecApi.CODECAPI_AVEncMPVDefaultBPictureCount, (uint)0); }
            catch { }

            try { transform.Attributes.Set(MftCodecApi.CODECAPI_AVEncCommonRealTime, lowLatency ? (uint)1 : (uint)0); }
            catch { }

            using var codecApi = MftCodecApi.TryQuery(transform);

            if (codecApi == null)
            {
                Logger.Log("Replayer MFT: ICodecAPI unavailable on this encoder; only basic output media type settings applied.",
                    LoggingTarget.Runtime, LogLevel.Debug);
                return;
            }

            // Always enforce 0 B-frames (IPPP) for current mux pipeline
            if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncMPVDefaultBPictureCount))
                codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncMPVDefaultBPictureCount, 0);

            // Tuning -> LowLatency / RealTime
            if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVLowLatencyMode))
                codecApi.TrySetBool(MftCodecApi.CODECAPI_AVLowLatencyMode, lowLatency);

            if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonRealTime))
                codecApi.TrySetBool(MftCodecApi.CODECAPI_AVEncCommonRealTime, lowLatency);

            // Rate Control Mode
            if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonRateControlMode))
            {
                if (!codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncCommonRateControlMode, (uint)rcMode))
                    Logger.Log($"Replayer MFT: Failed to set RateControlMode={rcMode}", LoggingTarget.Runtime, LogLevel.Debug);
            }

            if (rcMode == ReplayerRateControlMode.Quality)
            {
                // Prefer exact QP (0-51) when supported; otherwise map CRF 0-51 -> Quality 0-100
                bool setQp = false;
                if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncVideoEncodeQP))
                    setQp = codecApi.TrySetUInt64(MftCodecApi.CODECAPI_AVEncVideoEncodeQP, (ulong)crf);

                if (!setQp && codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonQuality))
                {
                    uint quality = (uint)Math.Clamp((int)Math.Round((51 - crf) * 100.0 / 51.0), 0, 100);
                    codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncCommonQuality, quality);
                }
            }
            else
            {
                if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonMeanBitRate))
                    codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncCommonMeanBitRate, (uint)targetBitrate);

                if (VideoEncoderOptions.UsesMaxBitrate(rcMode) && codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonMaxBitRate))
                    codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncCommonMaxBitRate, (uint)maxBitrate);

                if (rcMode is ReplayerRateControlMode.LowDelayVBR or ReplayerRateControlMode.GlobalLowDelayVBR
                    && codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonBufferSize))
                {
                    uint bufSize = (uint)Math.Max((long)targetBitrate * 2 / Math.Max(1, fps), 65_536);
                    codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncCommonBufferSize, bufSize);
                }
            }

            // Quality vs Speed (Preset)
            if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncCommonQualityVsSpeed))
            {
                uint qvsValue = (uint)Math.Clamp(qualityVsSpeed, 0, 100);
                if (codecApi.TryGetUInt32Range(MftCodecApi.CODECAPI_AVEncCommonQualityVsSpeed, out uint minQvs, out uint maxQvs, out _))
                    qvsValue = Math.Clamp(qvsValue, minQvs, maxQvs);
                codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncCommonQualityVsSpeed, qvsValue);
            }

            // GOP size (keyframe interval in frames)
            if (codecApi.IsSupported(MftCodecApi.CODECAPI_AVEncMPVGOPSize))
                codecApi.TrySetUInt32(MftCodecApi.CODECAPI_AVEncMPVGOPSize, gopFrames);
        }

        private void setOutputMediaType(int targetBitrate, uint? mfProfile)
        {
            if (transform == null)
                return;

            void apply(bool includeProfile)
            {
                using var outputType = MediaFactory.MFCreateMediaType();
                outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                outputType.Set(MediaTypeAttributeKeys.Subtype, targetCodecGuid);
                outputType.Set(MediaTypeAttributeKeys.AvgBitrate, targetBitrate);
                outputType.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
                outputType.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)fps << 32) | 1);
                outputType.Set(MediaTypeAttributeKeys.PixelAspectRatio, ((ulong)1 << 32) | 1);
                outputType.Set(MediaTypeAttributeKeys.InterlaceMode, (int)VideoInterlaceMode.Progressive);
                outputType.Set(MediaTypeAttributeKeys.VideoNominalRange, (uint)NominalRange.Range16_235);
                outputType.Set(MediaTypeAttributeKeys.YuvMatrix, (uint)VideoTransferMatrix.Bt709);
                outputType.Set(MediaTypeAttributeKeys.VideoPrimaries, (uint)VideoPrimaries.Bt709);
                outputType.Set(MediaTypeAttributeKeys.TransferFunction, (uint)VideoTransferFunction.Func709);

                if (includeProfile && mfProfile.HasValue)
                    outputType.Set(MftCodecApi.MF_MT_MPEG2_PROFILE, mfProfile.Value);

                transform.SetOutputType(0, outputType, 0);
            }

            try
            {
                apply(includeProfile: true);
            }
            catch (Exception ex) when (mfProfile.HasValue)
            {
                Logger.Log($"Replayer MFT: Output profile {mfProfile.Value} rejected ({ex.Message}), retrying with encoder default profile.",
                    LoggingTarget.Runtime, LogLevel.Debug);
                apply(includeProfile: false);
            }
        }

        public void EncodeFrame(ID3D11Texture2D sourceTexture, long frameIndex)
        {
            if (isDisposed || isFlushed || transform == null || colorConverter == null)
                return;

            lastFrameIndex = frameIndex;

            // 1. Drain any pending output packets before feeding new frame
            if (isAsyncMft)
                pumpAsyncEventsNoWait();
            else
                drainOutput();

            int slot = (int)(frameIndex % D3D11ColorConverter.BUFFER_COUNT);

            // 2. GPU color conversion BGRA -> NV12 into ping-pong slot
            colorConverter.Convert(sourceTexture, slot);

            // 3. Wrap NV12 texture into DXGI surface buffer
            var mediaBuffer = MediaFactory.MFCreateDXGISurfaceBuffer(
                typeof(ID3D11Texture2D).GUID,
                colorConverter.GetNV12Texture(slot),
                0,
                false);

            using (mediaBuffer)
            using (var sample = MediaFactory.MFCreateSample())
            {
                sample.AddBuffer(mediaBuffer);

                // 100-nanosecond units for PTS & Duration
                long pts = frameIndex * 10_000_000L / fps;
                long duration = 10_000_000L / fps;
                sample.SampleTime = pts;
                sample.SampleDuration = duration;

                submitInputSample(sample);
            }

            // 4. Drain any ready output packets
            if (isAsyncMft)
                pumpAsyncEventsNoWait();
            else
                drainOutput();
        }

        private void submitInputSample(IMFSample sample)
        {
            if (isAsyncMft && eventGenerator != null)
            {
                int retries = 0;

                while (true)
                {
                    pumpAsyncEventsNoWait();

                    while (pendingNeedInput == 0)
                    {
                        using var ev = eventGenerator.GetEvent(0);
                        dispatchAsyncEvent(ev);
                    }

                    pendingNeedInput--;

                    try
                    {
                        transform!.ProcessInput(0, sample, 0);
                        return;
                    }
                    catch (SharpGenException ex) when ((uint)ex.ResultCode.Code == 0xC00D36B5) // MF_E_NOTACCEPTING
                    {
                        retries++;

                        if (retries > 100)
                            throw new InvalidOperationException($"Async MFT encoder remained MF_E_NOTACCEPTING after {retries} retries on frame {lastFrameIndex}.", ex);
                    }
                }
            }

            int syncRetries = 0;

            while (true)
            {
                try
                {
                    transform!.ProcessInput(0, sample, 0);
                    return;
                }
                catch (SharpGenException ex) when ((uint)ex.ResultCode.Code == 0xC00D36B5) // MF_E_NOTACCEPTING
                {
                    syncRetries++;
                    context.Flush();
                    drainOutput();

                    if (syncRetries < 10)
                        Thread.Yield();
                    else
                        Thread.Sleep(1);

                    if (syncRetries > 100)
                        throw new InvalidOperationException($"MFT encoder remained MF_E_NOTACCEPTING after {syncRetries} retries on frame {lastFrameIndex}.", ex);
                }
            }
        }

        private void pumpAsyncEventsNoWait()
        {
            if (eventGenerator == null)
                return;

            while (true)
            {
                IMFMediaEvent ev;

                try
                {
                    ev = eventGenerator.GetEvent(1); // MF_EVENT_FLAG_NO_WAIT
                }
                catch (SharpGenException ex) when (ex.ResultCode == ResultCode.NoEventsAvailable)
                {
                    break;
                }

                using (ev)
                {
                    dispatchAsyncEvent(ev);
                }
            }
        }

        private void dispatchAsyncEvent(IMFMediaEvent ev)
        {
            var eventType = ev.Type;

            if (eventType == MediaEventTypes.TransformNeedInput)
                pendingNeedInput++;
            else if (eventType == MediaEventTypes.TransformHaveOutput)
                processSingleOutput();
            else if (eventType == MediaEventTypes.Error)
                throw new InvalidOperationException($"MFT async event error: 0x{ev.Status.Code:X8}");
        }

        private void processSingleOutput()
        {
            if (transform == null)
                return;

            var outBuf = new OutputDataBuffer();

            try
            {
                outBuf.Sample = null!;
                outBuf.Events = null!;

                if (!mftProvidesOutputSamples)
                {
                    manualBuffer!.CurrentLength = 0;
                    outBuf.Sample = manualSample!;
                }

                var result = transform.ProcessOutput(ProcessOutputFlags.None, 1, ref outBuf, out _);

                if (result == ResultCode.TransformNeedMoreInput || result.Failure)
                    return;

                if (outBuf.Sample != null)
                    processOutputSample(outBuf.Sample);
            }
            finally
            {
                outBuf.Events?.Dispose();

                if (outBuf.Sample != null && !ReferenceEquals(outBuf.Sample, manualSample))
                    outBuf.Sample.Dispose();
            }
        }

        private void drainOutput()
        {
            if (transform == null)
                return;

            var outBuf = new OutputDataBuffer();

            while (true)
            {
                try
                {
                    outBuf.Sample = null!;
                    outBuf.Events = null!;

                    if (!mftProvidesOutputSamples)
                    {
                        manualBuffer!.CurrentLength = 0;
                        outBuf.Sample = manualSample!;
                    }

                    var result = transform.ProcessOutput(ProcessOutputFlags.None, 1, ref outBuf, out _);

                    if (result == ResultCode.TransformNeedMoreInput || result.Failure)
                        break;

                    if (outBuf.Sample != null)
                    {
                        processOutputSample(outBuf.Sample);
                    }
                }
                finally
                {
                    outBuf.Events?.Dispose();

                    if (outBuf.Sample != null && !ReferenceEquals(outBuf.Sample, manualSample))
                        outBuf.Sample.Dispose();
                }
            }
        }

        private void processOutputSample(IMFSample sample)
        {
            try
            {
                using (var contig = sample.BufferCount == 1
                           ? sample.GetBufferByIndex(0)
                           : sample.ConvertToContiguousBuffer())
                {
                    contig.Lock(out var pData, out _, out int length);

                    try
                    {
                        if (length > 0 && pData != IntPtr.Zero)
                        {
                            var span = new ReadOnlySpan<byte>((void*)pData, length);
                            bool isKeyframe = sample.GetUInt32(SampleAttributeKeys.CleanPoint, out uint cleanPoint).Success && cleanPoint != 0;

                            long frameIdx = lastFrameIndex;

                            try
                            {
                                long timeHns = sample.SampleTime;
                                if (timeHns >= 0 && fps > 0)
                                    frameIdx = (timeHns * fps + 5_000_000L) / 10_000_000L;
                            }
                            catch { }

                            (OnPacketEncoded ?? onPacketEncoded)(span, frameIdx, isKeyframe);
                        }
                    }
                    finally
                    {
                        contig.Unlock();
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer MFT: Error reading encoded sample: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public void Flush()
        {
            if (isDisposed || isFlushed || transform == null)
                return;

            isFlushed = true;

            try
            {
                transform.ProcessMessage(TMessageType.MessageCommandDrain, UIntPtr.Zero);

                if (isAsyncMft && eventGenerator != null)
                {
                    while (true)
                    {
                        using var ev = eventGenerator.GetEvent(0);
                        var eventType = ev.Type;

                        if (eventType == MediaEventTypes.TransformHaveOutput)
                            processSingleOutput();
                        else if (eventType == MediaEventTypes.TransformDrainComplete)
                            break;
                        else if (eventType == MediaEventTypes.Error)
                            throw new InvalidOperationException($"MFT async drain error: 0x{ev.Status.Code:X8}");
                    }
                }
                else
                {
                    drainOutput();
                }

                transform.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero);
                transform.ProcessMessage(TMessageType.MessageNotifyEndStreaming, UIntPtr.Zero);
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer MFT: Error during flush: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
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
                releaseResources();
            }
        }

        ~MftD3D11Encoder()
        {
            Dispose(false);
        }

        private void releaseResources()
        {
            try { manualSample?.Dispose(); }
            catch { }

            manualSample = null;

            try { manualBuffer?.Dispose(); }
            catch { }

            manualBuffer = null;

            try { eventGenerator?.Dispose(); }
            catch { }

            eventGenerator = null;

            try { colorConverter?.Dispose(); }
            catch { }

            colorConverter = null;

            try { transform?.Dispose(); }
            catch { }

            transform = null;

            try { deviceManager?.Dispose(); }
            catch { }

            deviceManager = null;

            if (originalMultithreadProtected == false)
            {
                try
                {
                    using var multithread = device.QueryInterfaceOrNull<ID3D11Multithread>();
                    multithread?.SetMultithreadProtected(false);
                }
                catch { }

                originalMultithreadProtected = null;
            }

            if (mfStarted)
            {
                mfStarted = false;

                try { MediaFactory.MFShutdown(); }
                catch { }
            }
        }

        private static string getDeviceVendor(ID3D11Device device)
        {
            try
            {
                using var dxgiDevice = device.QueryInterfaceOrNull<IDXGIDevice>();

                if (dxgiDevice != null && dxgiDevice.GetAdapter(out var adapter).Success && adapter != null)
                {
                    using (adapter)
                    {
                        uint vendorId = (uint)adapter.Description.VendorId;
                        if (vendorId == 0x1002) return "AMD";
                        if (vendorId == 0x10DE) return "NVIDIA";
                        if (vendorId == 0x8086) return "INTEL";
                    }
                }
            }
            catch { }

            return "";
        }
    }
}

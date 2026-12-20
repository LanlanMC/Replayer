using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using osu.Framework.Logging;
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
        private readonly Guid targetCodecGuid;
        private readonly Action<ReadOnlySpan<byte>, long, bool> onPacketEncoded;
        private readonly string? preferredVendor;
        public Action<ReadOnlySpan<byte>, long, bool>? OnPacketEncoded { get; set; }

        private static readonly Guid guid_vendor_id = new Guid("3aecb0cc-035b-4bcc-8185-2b8d551ef3af");
        private static readonly Guid guid_friendly_name = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");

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
            int crf,
            Guid targetCodecGuid,
            Action<ReadOnlySpan<byte>, long, bool> onPacketEncoded,
            string? preferredVendor = null)
        {
            this.device = device;
            this.context = context;
            this.width = width;
            this.height = height;
            this.fps = fps;
            this.crf = crf;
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
                IMFTransform? matchedTransform = null;
                string encoderName = "Unknown";

                try
                {
                    IntPtr* ptrs = (IntPtr*)ppp;
                    string targetVendor = preferredVendor?.ToUpperInvariant() ?? getDeviceVendor(device);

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

                        if (!string.IsNullOrEmpty(targetVendor))
                        {
                            if (targetVendor == "AMD" && (combined.Contains("1002") || combined.Contains("AMD") || combined.Contains("RADEON")))
                                score = 100;
                            else if (targetVendor == "NVIDIA" && (combined.Contains("10DE") || combined.Contains("NVIDIA") || combined.Contains("GEFORCE")))
                                score = 100;
                            else if (targetVendor == "INTEL" && (combined.Contains("8086") || combined.Contains("INTEL") || combined.Contains("QUICKSYNC") || combined.Contains("ARC")))
                                score = 100;
                        }

                        candidatesList.Add((act, score, name));
                    }

                    candidatesList.Sort((a, b) => b.Score.CompareTo(a.Score));

                    foreach (var item in candidatesList)
                    {
                        var act = item.Activate;

                        try
                        {
                            act.Set(TransformAttributeKeys.TransformAsyncUnlock, (uint)1);
                            var trans = act.ActivateObject<IMFTransform>();
                            trans.Attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, (uint)1);

                            matchedTransform = trans;
                            encoderName = !string.IsNullOrEmpty(item.Name) ? item.Name : "Hardware MFT";
                            break;
                        }
                        catch
                        {
                        }
                    }

                    if (matchedTransform == null)
                        throw new NotSupportedException($"Failed to activate any MFT encoder for codec {targetCodecGuid} (Vendor={targetVendor}).");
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

                transform = matchedTransform;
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

                // Configure low-latency & 0 B-frames to prevent frame pipeline buffering deadlock
                try { transform.Attributes.Set(new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee"), (uint)1); }
                catch { } // CODECAPI_AVLowLatencyMode

                try { transform.Attributes.Set(new Guid("8d390a0e-4367-4a67-9c90-8d5f35d259c0"), (uint)0); }
                catch { } // CODECAPI_AVEncMPVDefaultBPictureCount

                try { transform.Attributes.Set(new Guid("0309fe3e-52b0-466d-b77a-62402ab7bb16"), (uint)1); }
                catch { } // CODECAPI_AVEncCommonRealTime

                // 4. Bind DXGI Device Manager
                try
                {
                    transform.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)(ulong)deviceManager.NativePointer);
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer MFT: SetD3DManager note: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                }

                // 5. Configure Output MediaType
                using (var outputType = MediaFactory.MFCreateMediaType())
                {
                    outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                    outputType.Set(MediaTypeAttributeKeys.Subtype, targetCodecGuid);

                    // Estimate bitrate from resolution & FPS, adjusted by CRF
                    int baseBitrate = (int)(width * height * fps * 0.15);
                    double crfFactor = Math.Pow(0.94, crf - 18);
                    int targetBitrate = (int)(baseBitrate * crfFactor);
                    targetBitrate = Math.Clamp(targetBitrate, 1_000_000, 100_000_000);

                    outputType.Set(MediaTypeAttributeKeys.AvgBitrate, targetBitrate);
                    outputType.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
                    outputType.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)fps << 32) | 1);
                    outputType.Set(MediaTypeAttributeKeys.PixelAspectRatio, ((ulong)1 << 32) | 1);
                    outputType.Set(MediaTypeAttributeKeys.InterlaceMode, (int)VideoInterlaceMode.Progressive);
                    outputType.Set(MediaTypeAttributeKeys.VideoNominalRange, (uint)NominalRange.Range16_235);
                    outputType.Set(MediaTypeAttributeKeys.YuvMatrix, (uint)VideoTransferMatrix.Bt709);
                    outputType.Set(MediaTypeAttributeKeys.VideoPrimaries, (uint)VideoPrimaries.Bt709);
                    outputType.Set(MediaTypeAttributeKeys.TransferFunction, (uint)VideoTransferFunction.Func709);

                    transform.SetOutputType(0, outputType, 0);
                }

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

                Logger.Log($"Replayer MFT: Initialized successfully ({width}x{height} @ {fps}fps, Codec={targetCodecGuid}, Async={isAsyncMft}, ProvidesSamples={mftProvidesOutputSamples})",
                    LoggingTarget.Runtime,
                    LogLevel.Debug);
            }
            catch (Exception ex)
            {
                releaseResources();
                throw new InvalidOperationException($"Failed to initialize MFT D3D11 encoder: {ex.Message}", ex);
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

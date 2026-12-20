using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ManagedBass;
using ManagedBass.Mix;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Rendering;

namespace osu.Game.Rulesets.Replayer.Audio
{
    /// <summary>
    ///     Captures osu!'s internal audio (track + hit sounds) directly from BASS mixers in real-time,
    ///     writing the combined output to a standard 16-bit PCM WAV file matching the exact sample rate of the audio device.
    /// </summary>
    public class AudioRecorder : IDisposable
    {
        private const int bits_per_sample = 16;
        private const int file_buffer_size = 65536;
        private const int mix_chunk_bytes = 32768;
        private const int max_queued_chunks = 2048;

        private static readonly ConcurrentDictionary<Type, MemberInfo?> global_mixer_member_cache = new();
        private static readonly ConcurrentDictionary<Type, PropertyInfo?> mixer_handle_prop_cache = new();

        private readonly AudioManager audioManager;
        private readonly ConcurrentQueue<AudioChunk> globalQueue = new();
        private readonly ConcurrentQueue<AudioChunk> sampleQueue = new();
        private readonly ConcurrentQueue<AudioChunk> trackQueue = new();
        private int channels = 2;

        private CancellationTokenSource? cts;
        private SemaphoreSlim? dataSignal;
        private int signalPending;
        private FileStream? fileStream;
        private int globalDspHandle;
        private DSPProcedure? globalDspProcedure;
        private int globalMixerHandle;
        private bool isGlobalFloat;
        private byte[]? globalPcmScratch;

        private bool isGlobalMixer;
        private bool isRecording;
        private bool isDisposed;
        private Task? mixerTask;
        private int sampleDspHandle;
        private DSPProcedure? sampleDspProcedure;
        private int sampleMixerHandle;

        private int silentStreamHandle;
        private StreamProcedure? silentStreamProcedure;
        private long totalBytesWritten;

        private int trackDspHandle;
        private DSPProcedure? trackDspProcedure;
        private int trackMixerHandle;

        public bool MutePhysicalOutput { get; set; } = true;

        public AudioRecorder(AudioManager audioManager, string? customWavPath = null, double startCaptureTime = 0)
        {
            this.audioManager = audioManager;
            StartCaptureTime = startCaptureTime;
            WavFilePath = customWavPath ??
                          Path.Combine(ReplayRenderSession.GetTempDirectory(), $"osu_replayer_audio_{Guid.NewGuid():N}.wav");
        }

        private int bytesPerSample => channels * (bits_per_sample / 8);

        public string WavFilePath { get; }

        public double StartCaptureTime { get; set; }

        public long BytesRecorded => Interlocked.Read(ref totalBytesWritten);
        public int SampleRate { get; private set; } = 44100;

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (isDisposed)
                return;

            if (disposing)
            {
                StopAsync().GetAwaiter().GetResult();
                cts?.Dispose();
                cts = null;
                dataSignal?.Dispose();
                dataSignal = null;
                clearQueueBuffers();
            }
            else
            {
                // Finalizer: unmanaged DSP cleanup only
                if (globalMixerHandle != 0 && globalDspHandle != 0)
                {
                    Bass.ChannelRemoveDSP(globalMixerHandle, globalDspHandle);
                    globalDspHandle = 0;
                }

                if (trackMixerHandle != 0 && trackDspHandle != 0)
                {
                    Bass.ChannelRemoveDSP(trackMixerHandle, trackDspHandle);
                    trackDspHandle = 0;
                }

                if (sampleMixerHandle != 0 && sampleDspHandle != 0)
                {
                    Bass.ChannelRemoveDSP(sampleMixerHandle, sampleDspHandle);
                    sampleDspHandle = 0;
                }

                if (silentStreamHandle != 0)
                {
                    if (sampleMixerHandle != 0)
                        BassMix.MixerRemoveChannel(silentStreamHandle);
                    Bass.StreamFree(silentStreamHandle);
                    silentStreamHandle = 0;
                }
            }

            isDisposed = true;
        }

        ~AudioRecorder()
        {
            Dispose(false);
        }

        private static MemberInfo? getGlobalMixerMember(Type audioManagerType)
        {
            return global_mixer_member_cache.GetOrAdd(audioManagerType, static t =>
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                return (MemberInfo?)t.GetProperty("GlobalMixerHandle", flags) ?? t.GetField("GlobalMixerHandle", flags);
            });
        }

        private static PropertyInfo? getMixerHandleProperty(Type mixerType)
        {
            return mixer_handle_prop_cache.GetOrAdd(mixerType, static t =>
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                return t.GetProperty("Handle", flags) ?? t.GetProperty("Handle");
            });
        }

        public void Start()
        {
            if (isRecording)
                return;

            try
            {
                // Check for global mixer (used when WASAPI is active)
                var globalMixerMember = getGlobalMixerMember(audioManager.GetType());
                var globalMixerBindable = globalMixerMember switch
                {
                    PropertyInfo prop => prop.GetValue(audioManager),
                    FieldInfo field => field.GetValue(audioManager),
                    _ => null
                } as IBindable<int?>;

                if (globalMixerBindable?.Value != null)
                {
                    globalMixerHandle = globalMixerBindable.Value.Value;

                    if (globalMixerHandle != 0)
                    {
                        isGlobalMixer = true;

                        if (Bass.ChannelGetInfo(globalMixerHandle, out var info))
                        {
                            isGlobalFloat = (info.Flags & BassFlags.Float) != 0;
                            if (info.Frequency > 0)
                                SampleRate = info.Frequency;
                            if (info.Channels > 0)
                                channels = info.Channels;
                        }

                        fileStream = new FileStream(WavFilePath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: file_buffer_size);
                        writeWavHeader(fileStream);

                        Interlocked.Exchange(ref signalPending, 0);
                        dataSignal?.Dispose();
                        dataSignal = new SemaphoreSlim(0, 1);

                        cts = new CancellationTokenSource();
                        mixerTask = Task.Run(() => mixingLoop(cts.Token));

                        globalDspProcedure = onGlobalAudio;
                        globalDspHandle = Bass.ChannelSetDSP(globalMixerHandle, globalDspProcedure, IntPtr.Zero);
                        if (globalDspHandle == 0)
                            throw new InvalidOperationException($"Failed to set DSP on global mixer: {Bass.LastError}");

                        isRecording = true;
                        return;
                    }
                }

                // Default BASS routing: TrackMixer + SampleMixer
                var trackMixer = audioManager.TrackMixer;
                var sampleMixer = audioManager.SampleMixer;

                if (trackMixer != null)
                {
                    var prop = getMixerHandleProperty(trackMixer.GetType());
                    trackMixerHandle = (int)(prop?.GetValue(trackMixer) ?? 0);

                    if (trackMixerHandle != 0 && Bass.ChannelGetInfo(trackMixerHandle, out var trackInfo))
                    {
                        if (trackInfo.Frequency > 0)
                            SampleRate = trackInfo.Frequency;
                        if (trackInfo.Channels > 0)
                            channels = trackInfo.Channels;
                    }
                }

                if (sampleMixer != null)
                {
                    var prop = getMixerHandleProperty(sampleMixer.GetType());
                    sampleMixerHandle = (int)(prop?.GetValue(sampleMixer) ?? 0);
                }

                fileStream = new FileStream(WavFilePath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: file_buffer_size);
                writeWavHeader(fileStream);

                Interlocked.Exchange(ref signalPending, 0);
                dataSignal?.Dispose();
                dataSignal = new SemaphoreSlim(0, 1);

                cts = new CancellationTokenSource();
                mixerTask = Task.Run(() => mixingLoop(cts.Token));

                if (sampleMixerHandle != 0)
                {
                    // SampleMixer pauses when no samples are active (BassFlags.MixerPause).
                    // Add a silent continuous decode stream so SampleMixer never pauses.
                    silentStreamProcedure = (handle, buffer, length, user) =>
                    {
                        zeroOutBuffer(buffer, length);
                        return length;
                    };
                    silentStreamHandle = Bass.CreateStream(SampleRate, channels, BassFlags.Decode,
                        silentStreamProcedure, IntPtr.Zero);
                    if (silentStreamHandle != 0)
                        BassMix.MixerAddChannel(sampleMixerHandle, silentStreamHandle, BassFlags.Default);

                    sampleDspProcedure = onSampleAudio;
                    sampleDspHandle = Bass.ChannelSetDSP(sampleMixerHandle, sampleDspProcedure, IntPtr.Zero);
                    if (sampleDspHandle == 0)
                        throw new InvalidOperationException($"Failed to set DSP on sample mixer: {Bass.LastError}");
                }

                if (trackMixerHandle != 0)
                {
                    trackDspProcedure = onTrackAudio;
                    trackDspHandle = Bass.ChannelSetDSP(trackMixerHandle, trackDspProcedure, IntPtr.Zero);
                    if (trackDspHandle == 0)
                        throw new InvalidOperationException($"Failed to set DSP on track mixer: {Bass.LastError}");
                }

                isRecording = true;
            }
            catch (Exception ex)
            {
                rollbackStart();
                Logger.Log($"Replayer: Failed to start audio recording: {ex.Message}", LoggingTarget.Runtime,
                    LogLevel.Error);
                throw;
            }
        }

        private void rollbackStart()
        {
            isRecording = false;

            if (globalMixerHandle != 0 && globalDspHandle != 0)
            {
                Bass.ChannelRemoveDSP(globalMixerHandle, globalDspHandle);
                globalDspHandle = 0;
            }

            if (trackMixerHandle != 0 && trackDspHandle != 0)
            {
                Bass.ChannelRemoveDSP(trackMixerHandle, trackDspHandle);
                trackDspHandle = 0;
            }

            if (sampleMixerHandle != 0 && sampleDspHandle != 0)
            {
                Bass.ChannelRemoveDSP(sampleMixerHandle, sampleDspHandle);
                sampleDspHandle = 0;
            }

            if (silentStreamHandle != 0)
            {
                if (sampleMixerHandle != 0)
                    BassMix.MixerRemoveChannel(silentStreamHandle);
                Bass.StreamFree(silentStreamHandle);
                silentStreamHandle = 0;
            }

            if (cts != null)
            {
                try { cts.Cancel(); }
                catch { }

                if (mixerTask != null)
                {
                    try { mixerTask.GetAwaiter().GetResult(); }
                    catch { }
                }

                try { cts.Dispose(); }
                catch { }

                cts = null;
            }

            mixerTask = null;
            dataSignal?.Dispose();
            dataSignal = null;

            if (fileStream != null)
            {
                try
                {
                    fileStream.Dispose();
                }
                catch { }

                fileStream = null;

                try
                {
                    if (File.Exists(WavFilePath))
                        File.Delete(WavFilePath);
                }
                catch { }
            }

            clearQueueBuffers();
        }

        private void clearQueueBuffers()
        {
            while (trackQueue.TryDequeue(out var chunk))
                ArrayPool<byte>.Shared.Return(chunk.Buffer);

            while (sampleQueue.TryDequeue(out var chunk))
                ArrayPool<byte>.Shared.Return(chunk.Buffer);

            while (globalQueue.TryDequeue(out var chunk))
                ArrayPool<byte>.Shared.Return(chunk.Buffer);
        }

        private static unsafe void zeroOutBuffer(IntPtr buffer, int length)
        {
            if (buffer != IntPtr.Zero && length > 0)
                new Span<byte>((void*)buffer, length).Clear();
        }

        private void signalDataAvailable()
        {
            if (Interlocked.Exchange(ref signalPending, 1) == 0)
            {
                try
                {
                    dataSignal?.Release();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (SemaphoreFullException)
                {
                }
            }
        }

        private void onTrackAudio(int handle, int channel, IntPtr buffer, int length, IntPtr user)
        {
            if (!isRecording || length <= 0) return;

            if (trackQueue.Count >= max_queued_chunks)
            {
                if (MutePhysicalOutput)
                    zeroOutBuffer(buffer, length);
                return;
            }

            byte[] data = ArrayPool<byte>.Shared.Rent(length);
            Marshal.Copy(buffer, data, 0, length);

            if (trackQueue.Count >= max_queued_chunks)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
            else
            {
                trackQueue.Enqueue(new AudioChunk(data, length));
                signalDataAvailable();
            }

            if (MutePhysicalOutput)
                zeroOutBuffer(buffer, length);
        }

        private void onSampleAudio(int handle, int channel, IntPtr buffer, int length, IntPtr user)
        {
            if (!isRecording || length <= 0) return;

            if (sampleQueue.Count >= max_queued_chunks)
            {
                if (MutePhysicalOutput)
                    zeroOutBuffer(buffer, length);
                return;
            }

            byte[] data = ArrayPool<byte>.Shared.Rent(length);
            Marshal.Copy(buffer, data, 0, length);

            if (sampleQueue.Count >= max_queued_chunks)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
            else
            {
                sampleQueue.Enqueue(new AudioChunk(data, length));
                signalDataAvailable();
            }

            if (MutePhysicalOutput)
                zeroOutBuffer(buffer, length);
        }

        private void onGlobalAudio(int handle, int channel, IntPtr buffer, int length, IntPtr user)
        {
            if (!isRecording || length <= 0) return;

            if (globalQueue.Count >= max_queued_chunks)
            {
                if (MutePhysicalOutput)
                    zeroOutBuffer(buffer, length);
                return;
            }

            byte[] data = ArrayPool<byte>.Shared.Rent(length);
            Marshal.Copy(buffer, data, 0, length);

            if (globalQueue.Count >= max_queued_chunks)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
            else
            {
                globalQueue.Enqueue(new AudioChunk(data, length));
                signalDataAvailable();
            }

            if (MutePhysicalOutput)
                zeroOutBuffer(buffer, length);
        }

        private void mixingLoop(CancellationToken ct)
        {
            CircularRingBuffer? trackFifo = null;
            CircularRingBuffer? sampleFifo = null;
            byte[]? mixChunk = null;
            byte[]? sampleChunk = null;
            bool hasObservedTrack = false;

            if (!isGlobalMixer)
            {
                trackFifo = new CircularRingBuffer();
                sampleFifo = new CircularRingBuffer();
                mixChunk = new byte[mix_chunk_bytes];
                sampleChunk = new byte[mix_chunk_bytes];
            }

            while (!ct.IsCancellationRequested)
            {
                // Reset signalPending before draining queues so concurrent enqueues cannot be missed
                Interlocked.Exchange(ref signalPending, 0);
                bool hadData = false;

                if (isGlobalMixer)
                {
                    while (globalQueue.TryDequeue(out var chunk))
                    {
                        hadData = true;
                        writeGlobalChunk(chunk);
                    }
                }
                else
                {
                    while (trackQueue.TryDequeue(out var chunk))
                    {
                        hadData = true;
                        trackFifo!.Write(chunk.Buffer, 0, chunk.Length);
                        ArrayPool<byte>.Shared.Return(chunk.Buffer);
                    }

                    while (sampleQueue.TryDequeue(out var chunk))
                    {
                        hadData = true;
                        sampleFifo!.Write(chunk.Buffer, 0, chunk.Length);
                        ArrayPool<byte>.Shared.Return(chunk.Buffer);
                    }

                    if (!hasObservedTrack)
                    {
                        if (trackFifo!.Length > 0)
                        {
                            hasObservedTrack = true;

                            // Prepend silence padding for negative start time (Intro Lead-in)
                            if (StartCaptureTime < 0)
                            {
                                int leadInBytes = (int)Math.Round(-StartCaptureTime / 1000.0 * SampleRate) * bytesPerSample;
                                leadInBytes = leadInBytes / bytesPerSample * bytesPerSample;

                                if (leadInBytes > 0 && fileStream != null)
                                {
                                    byte[] silenceBuffer = new byte[Math.Min(leadInBytes, mix_chunk_bytes)];
                                    int remaining = leadInBytes;

                                    while (remaining > 0)
                                    {
                                        int toWrite = Math.Min(remaining, silenceBuffer.Length);
                                        fileStream.Write(silenceBuffer, 0, toWrite);
                                        Interlocked.Add(ref totalBytesWritten, toWrite);
                                        remaining -= toWrite;
                                    }
                                }
                            }
                        }
                        else
                        {
                            // Before track produces its first audio chunk, discard excess pre-roll silence from sampleFifo
                            if (sampleFifo!.Length > 2048)
                                sampleFifo.Discard(sampleFifo.Length - 2048);
                        }
                    }

                    if (hasObservedTrack)
                    {
                        // Track audio is the master timebase. Hit sounds are mixed additively in real-time.
                        while (trackFifo!.Length >= mix_chunk_bytes)
                        {
                            int trackBytes = trackFifo.Read(mixChunk!, 0, mix_chunk_bytes);
                            int sampleBytes = sampleFifo!.Read(sampleChunk!, 0, trackBytes);

                            mixAndWriteChunk(mixChunk!, sampleChunk!, trackBytes, sampleBytes);
                        }
                    }
                }

                if (!hadData)
                {
                    if (Volatile.Read(ref signalPending) != 0)
                        continue;

                    try
                    {
                        dataSignal?.Wait(ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            if (isGlobalMixer)
            {
                while (globalQueue.TryDequeue(out var chunk))
                    writeGlobalChunk(chunk);
            }
            else
            {
                while (trackQueue.TryDequeue(out var chunk))
                {
                    trackFifo!.Write(chunk.Buffer, 0, chunk.Length);
                    ArrayPool<byte>.Shared.Return(chunk.Buffer);
                }

                while (sampleQueue.TryDequeue(out var chunk))
                {
                    sampleFifo!.Write(chunk.Buffer, 0, chunk.Length);
                    ArrayPool<byte>.Shared.Return(chunk.Buffer);
                }

                if (hasObservedTrack)
                {
                    while (trackFifo!.Length > 0)
                    {
                        int trackBytes = trackFifo.Read(mixChunk!, 0, Math.Min(mixChunk!.Length, trackFifo.Length));
                        int sampleBytes = sampleFifo!.Read(sampleChunk!, 0, trackBytes);

                        mixAndWriteChunk(mixChunk!, sampleChunk!, trackBytes, sampleBytes);
                    }
                }
                else
                {
                    // Fallback if no track was ever played (e.g. unit tests or hit sound tests)
                    while (sampleFifo!.Length > 0)
                    {
                        int sampleBytes = sampleFifo.Read(sampleChunk!, 0, Math.Min(sampleChunk!.Length, sampleFifo.Length));

                        if (fileStream != null)
                        {
                            fileStream.Write(sampleChunk!, 0, sampleBytes);
                            Interlocked.Add(ref totalBytesWritten, sampleBytes);
                        }
                    }
                }
            }
        }

        private void mixAndWriteChunk(byte[] mixChunk, byte[] sampleChunk, int trackBytes, int sampleBytes)
        {
            int samples = sampleBytes / 2;

            if (samples > 0)
            {
                Span<short> trackSamples = MemoryMarshal.Cast<byte, short>(mixChunk.AsSpan(0, samples * 2));
                ReadOnlySpan<short> hitSamples = MemoryMarshal.Cast<byte, short>(sampleChunk.AsSpan(0, samples * 2));

                for (int i = 0; i < samples; i++)
                    trackSamples[i] = (short)Math.Clamp(trackSamples[i] + hitSamples[i], short.MinValue, short.MaxValue);
            }

            if (fileStream != null)
            {
                fileStream.Write(mixChunk, 0, trackBytes);
                Interlocked.Add(ref totalBytesWritten, trackBytes);
            }
        }

        private void writeGlobalChunk(in AudioChunk chunk)
        {
            if (fileStream == null || chunk.Length <= 0)
            {
                ArrayPool<byte>.Shared.Return(chunk.Buffer);
                return;
            }

            try
            {
                if (isGlobalFloat)
                {
                    // Convert 32-bit float PCM to 16-bit signed PCM using reusable scratch buffer
                    int floatCount = chunk.Length / 4;
                    int pcmByteCount = floatCount * 2;

                    if (pcmByteCount > 0)
                    {
                        if (globalPcmScratch == null || globalPcmScratch.Length < pcmByteCount)
                            globalPcmScratch = new byte[pcmByteCount];

                        ReadOnlySpan<float> srcFloats = MemoryMarshal.Cast<byte, float>(chunk.Buffer.AsSpan(0, floatCount * 4));
                        Span<short> dstShorts = MemoryMarshal.Cast<byte, short>(globalPcmScratch.AsSpan(0, pcmByteCount));

                        for (int i = 0; i < floatCount; i++)
                            dstShorts[i] = (short)Math.Clamp((int)(srcFloats[i] * 32767f), short.MinValue, short.MaxValue);

                        fileStream.Write(globalPcmScratch, 0, pcmByteCount);
                        Interlocked.Add(ref totalBytesWritten, pcmByteCount);
                    }
                }
                else
                {
                    fileStream.Write(chunk.Buffer, 0, chunk.Length);
                    Interlocked.Add(ref totalBytesWritten, chunk.Length);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(chunk.Buffer);
            }
        }

        public async Task StopAsync()
        {
            if (!isRecording)
            {
                if (fileStream != null)
                {
                    try
                    {
                        finalizeWavHeader(fileStream, totalBytesWritten);
                        await fileStream.FlushAsync().ConfigureAwait(false);
                        fileStream.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Failed to finalize WAV header: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                    }
                    finally
                    {
                        fileStream = null;
                    }
                }

                return;
            }

            isRecording = false;

            // Remove DSPs immediately to prevent further incoming callbacks
            if (trackMixerHandle != 0 && trackDspHandle != 0)
            {
                Bass.ChannelRemoveDSP(trackMixerHandle, trackDspHandle);
                trackDspHandle = 0;
            }

            if (sampleMixerHandle != 0 && sampleDspHandle != 0)
            {
                Bass.ChannelRemoveDSP(sampleMixerHandle, sampleDspHandle);
                sampleDspHandle = 0;
            }

            if (globalMixerHandle != 0 && globalDspHandle != 0)
            {
                Bass.ChannelRemoveDSP(globalMixerHandle, globalDspHandle);
                globalDspHandle = 0;
            }

            // Remove and free silent stream
            if (silentStreamHandle != 0)
            {
                if (sampleMixerHandle != 0)
                    BassMix.MixerRemoveChannel(silentStreamHandle);
                Bass.StreamFree(silentStreamHandle);
                silentStreamHandle = 0;
            }

            // Stop mixer thread
            if (cts != null)
            {
                cts.Cancel();

                if (mixerTask != null)
                {
                    try
                    {
                        await mixerTask.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { }
                }
            }

            globalPcmScratch = null;

            // Finalize WAV header with actual data length and detected sample rate
            if (fileStream != null)
            {
                try
                {
                    finalizeWavHeader(fileStream, totalBytesWritten);
                    await fileStream.FlushAsync().ConfigureAwait(false);
                    fileStream.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Failed to finalize WAV header: {ex.Message}", LoggingTarget.Runtime,
                        LogLevel.Error);
                }
                finally
                {
                    fileStream = null;
                }
            }
        }

        private void writeWavHeader(Stream stream)
        {
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                // RIFF chunk descriptor
                writer.Write(new[] { 'R', 'I', 'F', 'F' });
                writer.Write(0); // placeholder for chunk size
                writer.Write(new[] { 'W', 'A', 'V', 'E' });

                // "fmt " sub-chunk
                writer.Write(new[] { 'f', 'm', 't', ' ' });
                writer.Write(16); // Subchunk1Size for PCM
                writer.Write((short)1); // AudioFormat: 1 = PCM
                writer.Write((short)channels);
                writer.Write(SampleRate);
                writer.Write(SampleRate * bytesPerSample); // ByteRate
                writer.Write((short)bytesPerSample); // BlockAlign
                writer.Write((short)bits_per_sample);

                // "data" sub-chunk
                writer.Write(new[] { 'd', 'a', 't', 'a' });
                writer.Write(0); // placeholder for data size
            }
        }

        private void finalizeWavHeader(Stream stream, long dataLength)
        {
            if (stream.CanSeek)
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    stream.Seek(4, SeekOrigin.Begin);
                    writer.Write((int)(dataLength + 36)); // RIFF chunk size

                    stream.Seek(22, SeekOrigin.Begin);
                    writer.Write((short)channels);
                    writer.Write(SampleRate);
                    writer.Write(SampleRate * bytesPerSample);
                    writer.Write((short)bytesPerSample);
                    writer.Write((short)bits_per_sample);

                    stream.Seek(40, SeekOrigin.Begin);
                    writer.Write((int)dataLength); // data sub-chunk size
                }
            }
        }

        private readonly struct AudioChunk
        {
            public readonly byte[] Buffer;
            public readonly int Length;

            public AudioChunk(byte[] buffer, int length)
            {
                Buffer = buffer;
                Length = length;
            }
        }

        private sealed class CircularRingBuffer
        {
            private readonly byte[] buffer;
            private readonly int capacity;
            private int head;
            private int tail;
            private int count;

            public CircularRingBuffer(int capacity = 4 * 1024 * 1024)
            {
                this.capacity = capacity;
                buffer = new byte[capacity];
            }

            public int Length => count;

            public void Write(byte[] src, int offset, int length)
            {
                if (length <= 0) return;

                if (length > capacity)
                {
                    offset += length - capacity;
                    length = capacity;
                }

                if (length > capacity - count)
                {
                    Discard(length - (capacity - count));
                }

                int firstPart = Math.Min(length, capacity - tail);
                Buffer.BlockCopy(src, offset, buffer, tail, firstPart);
                int secondPart = length - firstPart;

                if (secondPart > 0)
                {
                    Buffer.BlockCopy(src, offset + firstPart, buffer, 0, secondPart);
                }

                tail = (tail + length) % capacity;
                count += length;
            }

            public int Read(byte[] dst, int offset, int length)
            {
                int toRead = Math.Min(length, count);
                if (toRead <= 0) return 0;

                int firstPart = Math.Min(toRead, capacity - head);
                Buffer.BlockCopy(buffer, head, dst, offset, firstPart);
                int secondPart = toRead - firstPart;

                if (secondPart > 0)
                {
                    Buffer.BlockCopy(buffer, 0, dst, offset + firstPart, secondPart);
                }

                head = (head + toRead) % capacity;
                count -= toRead;
                return toRead;
            }

            public void Discard(int length)
            {
                int toDiscard = Math.Min(length, count);
                if (toDiscard <= 0) return;

                head = (head + toDiscard) % capacity;
                count -= toDiscard;
            }
        }
    }
}

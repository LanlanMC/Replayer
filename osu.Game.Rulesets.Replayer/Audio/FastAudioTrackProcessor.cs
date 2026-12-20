using System;
using System.IO;
using System.Text;
using ManagedBass;
using ManagedBass.Fx;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Rendering;

namespace osu.Game.Rulesets.Replayer.Audio
{
    /// <summary>
    /// Processes extracted beatmap audio tracks offline for fast mode rendering using BASS and BASS_FX,
    /// ensuring deterministic speed, optional pitch adjustment, and precise lead-in silence alignment.
    /// </summary>
    public static class FastAudioTrackProcessor
    {
        public static string? Process(string inputAudioPath, double playbackRate, bool adjustPitch, double startCaptureTime, Action<float>? onProgress = null)
        {
            if (string.IsNullOrEmpty(inputAudioPath) || !File.Exists(inputAudioPath))
                return null;

            int stream = 0;
            int activeStream = 0;
            string? outputPath = null;
            bool success = false;

            try
            {
                if (Bass.CurrentDevice < 0)
                {
                    try { Bass.Init(0, 44100, DeviceInitFlags.Default, IntPtr.Zero); }
                    catch { }
                }

                const int bass_nodevice = 0x20000;
                BassFlags decodeFlags = BassFlags.Decode;
                if (startCaptureTime > 0)
                    decodeFlags |= BassFlags.Prescan;

                stream = Bass.CreateStream(inputAudioPath, 0, 0, decodeFlags);

                if (stream == 0)
                {
                    Logger.Log($"Replayer FastAudio: Failed to load stream from '{inputAudioPath}': {Bass.LastError}", LoggingTarget.Runtime, LogLevel.Debug);
                    return null;
                }

                Bass.ChannelSetDevice(stream, bass_nodevice);

                long sourceLengthBytes = Bass.ChannelGetLength(stream);
                double sourceDurationSec = sourceLengthBytes > 0 ? Bass.ChannelBytes2Seconds(stream, sourceLengthBytes) : 0;

                bool needsSpeedChange = Math.Abs(playbackRate - 1.0) > 0.001 && playbackRate > 0;
                bool useTempo = needsSpeedChange && !adjustPitch;

                if (useTempo)
                {
                    int tempoStream = BassFx.TempoCreate(stream, BassFlags.Decode | BassFlags.FxFreeSource);

                    if (tempoStream == 0)
                    {
                        Logger.Log($"Replayer FastAudio: Failed to create tempo stream: {Bass.LastError}", LoggingTarget.Runtime, LogLevel.Debug);
                        return null;
                    }

                    activeStream = tempoStream;
                    stream = 0; // owned by tempoStream via BassFlags.FxFreeSource
                    Bass.ChannelSetDevice(activeStream, bass_nodevice);
                }
                else
                {
                    activeStream = stream;
                    stream = 0;
                }

                if (!Bass.ChannelGetInfo(activeStream, out var info))
                {
                    Logger.Log($"Replayer FastAudio: Failed to get channel info: {Bass.LastError}", LoggingTarget.Runtime, LogLevel.Debug);
                    return null;
                }

                int sampleRate = info.Frequency;
                int channels = info.Channels;

                if (sampleRate <= 0 || channels <= 0)
                    return null;

                // Configure playback rate and pitch based on mod options
                if (needsSpeedChange)
                {
                    if (adjustPitch)
                    {
                        // Mod specified that pitch should change with speed (or Nightcore / Daycore)
                        float targetFreq = (float)(sampleRate * playbackRate);
                        Bass.ChannelSetAttribute(activeStream, ChannelAttribute.Frequency, targetFreq);
                    }
                    else
                    {
                        // Mod specified that pitch should NOT change with speed (default HalfTime / DoubleTime)
                        float tempoPercent = (float)((playbackRate - 1.0) * 100.0);
                        Bass.ChannelSetAttribute(activeStream, ChannelAttribute.Tempo, tempoPercent);
                    }
                }

                // If recording begins inside the song (startCaptureTime > 0), seek the stream
                if (startCaptureTime > 0)
                {
                    double seekSec = startCaptureTime / 1000.0;
                    long seekBytes = Bass.ChannelSeconds2Bytes(activeStream, seekSec);
                    Bass.ChannelSetPosition(activeStream, seekBytes);
                }

                outputPath = Path.Combine(ReplayRenderSession.GetTempDirectory(), $"osu_replayer_fast_audio_{Guid.NewGuid():N}.wav");

                using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 65536))
                using (var writer = new BinaryWriter(fs, Encoding.UTF8))
                {
                    // Write placeholder WAV header
                    writeWavHeader(writer, sampleRate, channels);

                    long dataBytesWritten = 0;
                    int bytesPerSample = channels * 2; // 16-bit PCM

                    double startOffsetSec = startCaptureTime > 0 ? startCaptureTime / 1000.0 : 0;
                    double effectiveProgressRate = Math.Max(0.01, playbackRate);
                    double leadInDurationSec = startCaptureTime < 0 ? -startCaptureTime / (1000.0 * effectiveProgressRate) : 0;
                    double expectedOutputSec = sourceDurationSec > 0
                        ? Math.Max(0.001, (sourceDurationSec - startOffsetSec) / effectiveProgressRate + leadInDurationSec)
                        : 0;
                    double expectedTotalBytes = expectedOutputSec * sampleRate * bytesPerSample;
                    float lastReportedProgress = 0f;

                    void reportProgress()
                    {
                        if (onProgress == null || expectedTotalBytes <= 0)
                            return;

                        float progress = Math.Clamp((float)(dataBytesWritten / expectedTotalBytes), 0f, 1f);

                        if (progress - lastReportedProgress >= 0.01f || progress >= 1f)
                        {
                            lastReportedProgress = progress;
                            onProgress(progress);
                        }
                    }

                    // If StartCaptureTime < 0, prepend silence lead-in to perfectly align audio with video.
                    // Real video time elapsed during lead-in = (-StartCaptureTime) / (playbackRate * 1000.0)
                    if (startCaptureTime < 0)
                    {
                        double effectiveRate = Math.Max(0.01, playbackRate);
                        double leadInRealSeconds = -startCaptureTime / (1000.0 * effectiveRate);
                        long leadInSamples = (long)Math.Round(leadInRealSeconds * sampleRate);
                        long silenceBytes = leadInSamples * bytesPerSample;

                        byte[] zeroBuffer = new byte[Math.Min(65536, (int)Math.Max(1, silenceBytes))];

                        while (silenceBytes > 0)
                        {
                            int toWrite = (int)Math.Min(silenceBytes, zeroBuffer.Length);
                            writer.Write(zeroBuffer, 0, toWrite);
                            silenceBytes -= toWrite;
                            dataBytesWritten += toWrite;
                        }
                    }

                    // Decode all processed PCM samples
                    byte[] readBuffer = new byte[65536];

                    while (true)
                    {
                        int read = Bass.ChannelGetData(activeStream, readBuffer, readBuffer.Length);

                        if (read <= 0)
                            break;

                        writer.Write(readBuffer, 0, read);
                        dataBytesWritten += read;
                        reportProgress();
                    }

                    onProgress?.Invoke(1f);

                    // Finalize WAV header sizes
                    fs.Seek(4, SeekOrigin.Begin);
                    writer.Write((uint)(36 + dataBytesWritten));
                    fs.Seek(40, SeekOrigin.Begin);
                    writer.Write((uint)dataBytesWritten);
                    fs.Flush();
                }

                success = true;
                Logger.Log($"Replayer FastAudio: Successfully processed track (rate={playbackRate:N2}, adjustPitch={adjustPitch}, tempo={useTempo}, leadIn={startCaptureTime:N0}ms) -> '{outputPath}'",
                    LoggingTarget.Runtime, LogLevel.Debug);
                return outputPath;
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer FastAudio: Exception while processing audio: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                return null;
            }
            finally
            {
                if (activeStream != 0)
                    Bass.StreamFree(activeStream);

                if (stream != 0)
                    Bass.StreamFree(stream);

                if (!success && !string.IsNullOrEmpty(outputPath))
                {
                    try
                    {
                        if (File.Exists(outputPath))
                            File.Delete(outputPath);
                    }
                    catch { }
                }
            }
        }

        private static void writeWavHeader(BinaryWriter writer, int sampleRate, int channels)
        {
            int bytesPerSample = channels * 2;
            writer.Write(new[] { 'R', 'I', 'F', 'F' });
            writer.Write(0); // placeholder FileSize
            writer.Write(new[] { 'W', 'A', 'V', 'E' });
            writer.Write(new[] { 'f', 'm', 't', ' ' });
            writer.Write(16); // Subchunk1Size
            writer.Write((short)1); // PCM
            writer.Write((short)channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * bytesPerSample); // ByteRate
            writer.Write((short)bytesPerSample); // BlockAlign
            writer.Write((short)16); // BitsPerSample
            writer.Write(new[] { 'd', 'a', 't', 'a' });
            writer.Write(0); // placeholder DataSize
        }
    }
}

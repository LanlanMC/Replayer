using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using osu.Framework.Logging;

namespace osu.Game.Rulesets.Replayer.Audio
{
    /// <summary>
    /// Performs 1:1 offline PCM audio mixing between the decoded beatmap music track
    /// and collected hitsound events, strictly adhering to BASS's native linear panning
    /// and 16-bit additive clamping formulas (identical to live osu! playback).
    /// </summary>
    public static class OfflineAudioMixer
    {
        public static bool MixHitsounds(
            string trackWavPath,
            IReadOnlyList<HitsoundEvent> events,
            double startCaptureTime,
            double playbackRate,
            string outputWavPath)
        {
            if (string.IsNullOrEmpty(trackWavPath) || !File.Exists(trackWavPath))
            {
                Logger.Log($"Replayer AudioMixer: Track WAV not found at '{trackWavPath}'", LoggingTarget.Runtime, LogLevel.Error);
                return false;
            }

            try
            {
                int sampleRate;
                int channels;
                short[] trackData;

                // 1. Read master track WAV
                using (var fs = new FileStream(trackWavPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (!readWavHeader(reader, out sampleRate, out channels, out int bitsPerSample, out long dataBytes))
                    {
                        Logger.Log($"Replayer AudioMixer: Invalid WAV header in '{trackWavPath}'", LoggingTarget.Runtime, LogLevel.Error);
                        return false;
                    }

                    if (bitsPerSample != 16 || channels < 1 || sampleRate <= 0)
                    {
                        Logger.Log($"Replayer AudioMixer: Unsupported WAV format ({channels}ch, {bitsPerSample}bit, {sampleRate}Hz)", LoggingTarget.Runtime, LogLevel.Error);
                        return false;
                    }

                    int totalSamples = (int)(dataBytes / 2);
                    trackData = new short[totalSamples];
                    byte[] rawBytes = reader.ReadBytes((int)dataBytes);
                    Buffer.BlockCopy(rawBytes, 0, trackData, 0, Math.Min(rawBytes.Length, totalSamples * 2));
                }

                // If mono, convert to stereo
                if (channels == 1)
                {
                    short[] stereoData = new short[trackData.Length * 2];

                    for (int i = 0; i < trackData.Length; i++)
                    {
                        stereoData[i * 2] = trackData[i];
                        stereoData[i * 2 + 1] = trackData[i];
                    }

                    trackData = stereoData;
                    channels = 2;
                }

                int totalFrames = trackData.Length / 2;
                double effectiveRate = Math.Max(0.01, playbackRate);

                // 2. Pair looping samples (find stop times for looping channels)
                var activeLoops = new Dictionary<long, (int startFrame, HitsoundEvent evt)>();
                var loopingRanges = new List<(int startFrame, int stopFrame, HitsoundEvent evt)>();

                // Sort non-looping events and prepare looping ranges
                var nonLoopingEvents = new List<HitsoundEvent>();

                for (int i = 0; i < events.Count; i++)
                {
                    var evt = events[i];

                    if (evt.IsLooping)
                    {
                        double audioTimeMs = (evt.TimeMs - startCaptureTime) / effectiveRate;
                        int frame = (int)Math.Round(audioTimeMs / 1000.0 * sampleRate);

                        if (!evt.IsStop)
                        {
                            activeLoops[evt.ChannelToken] = (frame, evt);
                        }
                        else
                        {
                            if (activeLoops.TryGetValue(evt.ChannelToken, out var start))
                            {
                                loopingRanges.Add((start.startFrame, frame, start.evt));
                                activeLoops.Remove(evt.ChannelToken);
                            }
                        }
                    }
                    else
                    {
                        nonLoopingEvents.Add(evt);
                    }
                }

                // Any unstopped loops clamp to song end or max 5 seconds
                foreach (var kvp in activeLoops)
                {
                    int maxFrames = (int)(5.0 * sampleRate);
                    int stopFrame = Math.Min(totalFrames, kvp.Value.startFrame + maxFrames);
                    loopingRanges.Add((kvp.Value.startFrame, stopFrame, kvp.Value.evt));
                }

                // 3. Mix one-shot hitsounds
                for (int i = 0; i < nonLoopingEvents.Count; i++)
                {
                    var evt = nonLoopingEvents[i];
                    if (evt.SampleData == null || evt.SampleData.PcmBytes.Length == 0)
                        continue;

                    double audioTimeMs = (evt.TimeMs - startCaptureTime) / effectiveRate;
                    int startFrame = (int)Math.Round(audioTimeMs / 1000.0 * sampleRate);

                    mixSample(trackData, totalFrames, sampleRate, startFrame, int.MaxValue, evt);
                }

                // 4. Mix looping samples (slider slides, spinners)
                for (int i = 0; i < loopingRanges.Count; i++)
                {
                    var range = loopingRanges[i];
                    if (range.evt.SampleData == null || range.evt.SampleData.PcmBytes.Length == 0)
                        continue;

                    mixSample(trackData, totalFrames, sampleRate, range.startFrame, range.stopFrame, range.evt);
                }

                // 5. Write final mixed 16-bit PCM WAV
                using (var fs = new FileStream(outputWavPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                using (var writer = new BinaryWriter(fs, Encoding.UTF8))
                {
                    long dataBytesWritten = trackData.Length * 2;
                    writeWavHeader(writer, sampleRate, channels, dataBytesWritten);

                    byte[] outBuffer = new byte[trackData.Length * 2];
                    Buffer.BlockCopy(trackData, 0, outBuffer, 0, outBuffer.Length);
                    writer.Write(outBuffer);
                    writer.Flush();
                }

                Logger.Log($"Replayer AudioMixer: Successfully mixed {nonLoopingEvents.Count} hitsounds and {loopingRanges.Count} loops -> '{outputWavPath}'",
                    LoggingTarget.Runtime, LogLevel.Debug);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer AudioMixer: Exception while mixing audio: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                return false;
            }
        }

        private static void mixSample(
            short[] trackData,
            int totalTrackFrames,
            int masterSampleRate,
            int startFrame,
            int endFrame,
            HitsoundEvent evt)
        {
            var data = evt.SampleData!;
            byte[] pcm = data.PcmBytes;
            int sampleChans = data.Channels;
            int sampleRate = data.SampleRate;
            int bytesPerSample = data.BitsPerSample / 8;
            int frameBytes = sampleChans * bytesPerSample;

            if (frameBytes <= 0 || pcm.Length < frameBytes)
                return;

            int sampleTotalFrames = pcm.Length / frameBytes;
            if (sampleTotalFrames <= 0)
                return;

            // BASS Linear Panning Law
            float gainL = evt.Volume * MathF.Min(1.0f, 1.0f - evt.Balance);
            float gainR = evt.Volume * MathF.Min(1.0f, 1.0f + evt.Balance);

            if (gainL <= 0.0001f && gainR <= 0.0001f)
                return;

            double step = (double)sampleRate / masterSampleRate * evt.Frequency;
            if (step <= 0)
                step = 1.0;

            int maxRenderFrames = evt.IsLooping
                ? Math.Min(endFrame - startFrame, totalTrackFrames - startFrame)
                : Math.Min((int)Math.Ceiling(sampleTotalFrames / step), totalTrackFrames - startFrame);

            if (maxRenderFrames <= 0)
                return;

            double samplePos = 0;

            for (int k = 0; k < maxRenderFrames; k++)
            {
                int trackFrame = startFrame + k;

                if (trackFrame >= totalTrackFrames)
                    break;

                if (trackFrame >= 0)
                {
                    int srcFrame = (int)samplePos;

                    if (evt.IsLooping)
                    {
                        srcFrame = srcFrame % sampleTotalFrames;
                    }
                    else
                    {
                        if (srcFrame >= sampleTotalFrames)
                            break;
                    }

                    int byteOffset = srcFrame * frameBytes;

                    if (byteOffset + frameBytes <= pcm.Length)
                    {
                        short sL;
                        short sR;

                        if (data.BitsPerSample == 16)
                        {
                            sL = BitConverter.ToInt16(pcm, byteOffset);
                            sR = sampleChans >= 2 ? BitConverter.ToInt16(pcm, byteOffset + 2) : sL;
                        }
                        else if (data.BitsPerSample == 32 && data.IsFloat)
                        {
                            float fL = BitConverter.ToSingle(pcm, byteOffset);
                            float fR = sampleChans >= 2 ? BitConverter.ToSingle(pcm, byteOffset + 4) : fL;
                            sL = (short)Math.Clamp(Math.Round(fL * 32767f), short.MinValue, short.MaxValue);
                            sR = (short)Math.Clamp(Math.Round(fR * 32767f), short.MinValue, short.MaxValue);
                        }
                        else
                        {
                            sL = (short)((pcm[byteOffset] - 128) << 8);
                            sR = sampleChans >= 2 ? (short)((pcm[byteOffset + 1] - 128) << 8) : sL;
                        }

                        int addL = (int)Math.Round(sL * gainL);
                        int addR = (int)Math.Round(sR * gainR);

                        int trackIdx = trackFrame * 2;

                        // 1:1 osu! BASS additive clamping (Math.Clamp to short range)
                        trackData[trackIdx] = (short)Math.Clamp(trackData[trackIdx] + addL, short.MinValue, short.MaxValue);
                        trackData[trackIdx + 1] = (short)Math.Clamp(trackData[trackIdx + 1] + addR, short.MinValue, short.MaxValue);
                    }
                }

                samplePos += step;
            }
        }

        private static bool readWavHeader(
            BinaryReader reader,
            out int sampleRate,
            out int channels,
            out int bitsPerSample,
            out long dataBytes)
        {
            sampleRate = 0;
            channels = 0;
            bitsPerSample = 0;
            dataBytes = 0;

            try
            {
                string riff = new string(reader.ReadChars(4));
                if (riff != "RIFF") return false;

                reader.ReadInt32(); // fileSize
                string wave = new string(reader.ReadChars(4));
                if (wave != "WAVE") return false;

                while (reader.BaseStream.Position < reader.BaseStream.Length)
                {
                    string chunkId = new string(reader.ReadChars(4));
                    int chunkSize = reader.ReadInt32();

                    if (chunkId == "fmt ")
                    {
                        short formatTag = reader.ReadInt16();
                        channels = reader.ReadInt16();
                        sampleRate = reader.ReadInt32();
                        reader.ReadInt32(); // avgBytesPerSec
                        reader.ReadInt16(); // blockAlign
                        bitsPerSample = reader.ReadInt16();

                        int extra = chunkSize - 16;
                        if (extra > 0)
                            reader.BaseStream.Seek(extra, SeekOrigin.Current);
                    }
                    else if (chunkId == "data")
                    {
                        dataBytes = chunkSize;
                        return true;
                    }
                    else
                    {
                        reader.BaseStream.Seek(chunkSize, SeekOrigin.Current);
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static void writeWavHeader(BinaryWriter writer, int sampleRate, int channels, long dataSize)
        {
            int bytesPerSample = channels * 2; // 16-bit PCM
            writer.Write(new[] { 'R', 'I', 'F', 'F' });
            writer.Write((uint)(36 + dataSize));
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
            writer.Write((uint)dataSize);
        }
    }
}

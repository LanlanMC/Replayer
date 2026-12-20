using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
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
        private const int max_io_chunk_shorts = 16 * 1024 * 1024;

        private readonly struct MixEvent : IComparable<MixEvent>
        {
            public readonly long StartFrame;
            public readonly long StopFrame;
            public readonly HitsoundEvent Event;

            public MixEvent(long startFrame, long stopFrame, HitsoundEvent evt)
            {
                StartFrame = startFrame;
                StopFrame = stopFrame;
                Event = evt;
            }

            public int CompareTo(MixEvent other) => StartFrame.CompareTo(other.StartFrame);
        }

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

                // 1. Read master track WAV directly into trackData in bounded chunks (zero extra LOH copies)
                using (var fs = new FileStream(trackWavPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536))
                using (var reader = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true))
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

                    long availableBytes = Math.Max(0L, fs.Length - fs.Position);
                    long effectiveDataBytes = Math.Min(dataBytes, availableBytes);
                    long inputSamples = effectiveDataBytes / 2;

                    if (channels == 1)
                    {
                        trackData = new short[inputSamples * 2];
                        readShortsInChunks(fs, trackData, inputSamples);

                        // Backwards in-place mono-to-stereo expansion
                        for (long i = inputSamples - 1; i >= 0; i--)
                        {
                            short s = trackData[i];
                            long dst = i * 2;
                            trackData[dst] = s;
                            trackData[dst + 1] = s;
                        }

                        channels = 2;
                    }
                    else
                    {
                        trackData = new short[inputSamples];
                        readShortsInChunks(fs, trackData, inputSamples);
                    }
                }

                long totalFrames = trackData.LongLength / 2;
                double effectiveRate = Math.Max(0.01, playbackRate);

                // 2. Pair looping samples and unify one-shot + looping events sorted by startFrame
                var activeLoops = new Dictionary<long, (long startFrame, HitsoundEvent evt)>();
                var mixEvents = new List<MixEvent>(events.Count);
                int oneShotCount = 0;
                int loopCount = 0;

                for (int i = 0; i < events.Count; i++)
                {
                    var evt = events[i];

                    if (evt.IsLooping)
                    {
                        double audioTimeMs = (evt.TimeMs - startCaptureTime) / effectiveRate;
                        long frame = (long)Math.Round(audioTimeMs / 1000.0 * sampleRate);

                        if (!evt.IsStop)
                        {
                            activeLoops[evt.ChannelToken] = (frame, evt);
                        }
                        else if (activeLoops.TryGetValue(evt.ChannelToken, out var start))
                        {
                            if (start.evt.SampleData != null && start.evt.SampleData.PcmBytes.Length > 0)
                            {
                                mixEvents.Add(new MixEvent(start.startFrame, frame, start.evt));
                                loopCount++;
                            }

                            activeLoops.Remove(evt.ChannelToken);
                        }
                    }
                    else
                    {
                        if (evt.SampleData == null || evt.SampleData.PcmBytes.Length == 0)
                            continue;

                        double audioTimeMs = (evt.TimeMs - startCaptureTime) / effectiveRate;
                        long startFrame = (long)Math.Round(audioTimeMs / 1000.0 * sampleRate);
                        mixEvents.Add(new MixEvent(startFrame, long.MaxValue, evt));
                        oneShotCount++;
                    }
                }

                // Any unstopped loops clamp to song end or max 5 seconds
                long maxLoopFrames = (long)(5.0 * sampleRate);

                foreach (var kvp in activeLoops)
                {
                    if (kvp.Value.evt.SampleData == null || kvp.Value.evt.SampleData.PcmBytes.Length == 0)
                        continue;

                    long stopFrame = Math.Min(totalFrames, kvp.Value.startFrame + maxLoopFrames);
                    mixEvents.Add(new MixEvent(kvp.Value.startFrame, stopFrame, kvp.Value.evt));
                    loopCount++;
                }

                mixEvents.Sort();

                // 3. Mix all events in chronological startFrame order
                for (int i = 0; i < mixEvents.Count; i++)
                {
                    var mixEvt = mixEvents[i];
                    mixSample(trackData, totalFrames, sampleRate, mixEvt.StartFrame, mixEvt.StopFrame, mixEvt.Event);
                }

                // 4. Write final mixed 16-bit PCM WAV directly from trackData in bounded chunks
                using (var fs = new FileStream(outputWavPath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 65536))
                using (var writer = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true))
                {
                    long dataBytesWritten = trackData.LongLength * 2L;
                    writeWavHeader(writer, sampleRate, channels, dataBytesWritten);
                    writer.Flush();

                    long shortsRemaining = trackData.LongLength;
                    long shortOffset = 0;

                    while (shortsRemaining > 0)
                    {
                        int shortsThisChunk = (int)Math.Min(max_io_chunk_shorts, shortsRemaining);
                        ReadOnlySpan<byte> srcBytes = MemoryMarshal.AsBytes(trackData.AsSpan((int)shortOffset, shortsThisChunk));
                        fs.Write(srcBytes);
                        shortOffset += shortsThisChunk;
                        shortsRemaining -= shortsThisChunk;
                    }

                    fs.Flush();
                }

                Logger.Log($"Replayer AudioMixer: Successfully mixed {oneShotCount} hitsounds and {loopCount} loops -> '{outputWavPath}'",
                    LoggingTarget.Runtime, LogLevel.Debug);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer AudioMixer: Exception while mixing audio: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                return false;
            }
        }

        private static void readShortsInChunks(FileStream fs, short[] dst, long totalShorts)
        {
            long shortsRemaining = totalShorts;
            long shortOffset = 0;

            while (shortsRemaining > 0)
            {
                int shortsThisChunk = (int)Math.Min(max_io_chunk_shorts, shortsRemaining);
                // Slice short span before MemoryMarshal.AsBytes so byte length never exceeds int.MaxValue
                Span<byte> dstBytes = MemoryMarshal.AsBytes(dst.AsSpan((int)shortOffset, shortsThisChunk));
                int bytesRead = fs.ReadAtLeast(dstBytes, dstBytes.Length, throwOnEndOfStream: false);
                if (bytesRead <= 0)
                    break;

                int shortsRead = bytesRead / 2;
                shortOffset += shortsRead;
                shortsRemaining -= shortsRead;

                if (bytesRead < dstBytes.Length)
                    break;
            }
        }

        private static void mixSample(
            short[] trackData,
            long totalTrackFrames,
            int masterSampleRate,
            long startFrame,
            long endFrame,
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

            bool isLooping = evt.IsLooping;
            long maxRenderFrames = isLooping
                ? Math.Min(endFrame - startFrame, totalTrackFrames - startFrame)
                : Math.Min((long)Math.Ceiling(sampleTotalFrames / step), totalTrackFrames - startFrame);

            if (maxRenderFrames <= 0)
                return;

            long kStart = startFrame < 0 ? -startFrame : 0;
            long kEnd = maxRenderFrames;

            if (kStart >= kEnd)
                return;

            double samplePos = kStart * step;

            if (isLooping)
            {
                if (samplePos >= sampleTotalFrames)
                    samplePos %= sampleTotalFrames;
            }
            else if (samplePos >= sampleTotalFrames)
            {
                return;
            }

            long trackIdx = (startFrame + kStart) * 2;
            long count = kEnd - kStart;
            int validBytes = sampleTotalFrames * frameBytes;

            if (data.BitsPerSample == 16)
            {
                ReadOnlySpan<short> src = MemoryMarshal.Cast<byte, short>(pcm.AsSpan(0, validBytes));

                if (sampleChans == 1)
                    mix16Mono(trackData, trackIdx, count, src, sampleTotalFrames, step, isLooping, samplePos, gainL, gainR);
                else
                    mix16Stereo(trackData, trackIdx, count, src, sampleChans, sampleTotalFrames, step, isLooping, samplePos, gainL, gainR);
            }
            else if (data.BitsPerSample == 32 && data.IsFloat)
            {
                ReadOnlySpan<float> src = MemoryMarshal.Cast<byte, float>(pcm.AsSpan(0, validBytes));

                if (sampleChans == 1)
                    mixFloatMono(trackData, trackIdx, count, src, sampleTotalFrames, step, isLooping, samplePos, gainL, gainR);
                else
                    mixFloatStereo(trackData, trackIdx, count, src, sampleChans, sampleTotalFrames, step, isLooping, samplePos, gainL, gainR);
            }
            else
            {
                ReadOnlySpan<byte> src = pcm.AsSpan(0, validBytes);

                if (sampleChans == 1)
                    mix8Mono(trackData, trackIdx, count, src, sampleTotalFrames, step, isLooping, samplePos, gainL, gainR);
                else
                    mix8Stereo(trackData, trackIdx, count, src, sampleChans, sampleTotalFrames, step, isLooping, samplePos, gainL, gainR);
            }
        }

        private static void mix16Mono(short[] trackData, long trackIdx, long count, ReadOnlySpan<short> src,
                                      int sampleTotalFrames, double step, bool isLooping, double samplePos, float gainL, float gainR)
        {
            for (long i = 0; i < count; i++, trackIdx += 2)
            {
                short s = src[(int)samplePos];
                int addL = (int)Math.Round(s * gainL);
                int addR = (int)Math.Round(s * gainR);

                trackData[trackIdx] = (short)Math.Clamp(trackData[trackIdx] + addL, short.MinValue, short.MaxValue);
                trackData[trackIdx + 1] = (short)Math.Clamp(trackData[trackIdx + 1] + addR, short.MinValue, short.MaxValue);

                samplePos += step;

                if (samplePos >= sampleTotalFrames)
                {
                    if (!isLooping) break;
                    samplePos = step < sampleTotalFrames ? samplePos - sampleTotalFrames : samplePos % sampleTotalFrames;
                }
            }
        }

        private static void mix16Stereo(short[] trackData, long trackIdx, long count, ReadOnlySpan<short> src,
                                        int sampleChans, int sampleTotalFrames, double step, bool isLooping, double samplePos, float gainL, float gainR)
        {
            for (long i = 0; i < count; i++, trackIdx += 2)
            {
                int srcIdx = (int)samplePos * sampleChans;
                int addL = (int)Math.Round(src[srcIdx] * gainL);
                int addR = (int)Math.Round(src[srcIdx + 1] * gainR);

                trackData[trackIdx] = (short)Math.Clamp(trackData[trackIdx] + addL, short.MinValue, short.MaxValue);
                trackData[trackIdx + 1] = (short)Math.Clamp(trackData[trackIdx + 1] + addR, short.MinValue, short.MaxValue);

                samplePos += step;

                if (samplePos >= sampleTotalFrames)
                {
                    if (!isLooping) break;
                    samplePos = step < sampleTotalFrames ? samplePos - sampleTotalFrames : samplePos % sampleTotalFrames;
                }
            }
        }

        private static void mixFloatMono(short[] trackData, long trackIdx, long count, ReadOnlySpan<float> src,
                                         int sampleTotalFrames, double step, bool isLooping, double samplePos, float gainL, float gainR)
        {
            for (long i = 0; i < count; i++, trackIdx += 2)
            {
                short s = (short)Math.Clamp(Math.Round(src[(int)samplePos] * 32767f), short.MinValue, short.MaxValue);
                int addL = (int)Math.Round(s * gainL);
                int addR = (int)Math.Round(s * gainR);

                trackData[trackIdx] = (short)Math.Clamp(trackData[trackIdx] + addL, short.MinValue, short.MaxValue);
                trackData[trackIdx + 1] = (short)Math.Clamp(trackData[trackIdx + 1] + addR, short.MinValue, short.MaxValue);

                samplePos += step;

                if (samplePos >= sampleTotalFrames)
                {
                    if (!isLooping) break;
                    samplePos = step < sampleTotalFrames ? samplePos - sampleTotalFrames : samplePos % sampleTotalFrames;
                }
            }
        }

        private static void mixFloatStereo(short[] trackData, long trackIdx, long count, ReadOnlySpan<float> src,
                                           int sampleChans, int sampleTotalFrames, double step, bool isLooping, double samplePos, float gainL, float gainR)
        {
            for (long i = 0; i < count; i++, trackIdx += 2)
            {
                int srcIdx = (int)samplePos * sampleChans;
                short sL = (short)Math.Clamp(Math.Round(src[srcIdx] * 32767f), short.MinValue, short.MaxValue);
                short sR = (short)Math.Clamp(Math.Round(src[srcIdx + 1] * 32767f), short.MinValue, short.MaxValue);
                int addL = (int)Math.Round(sL * gainL);
                int addR = (int)Math.Round(sR * gainR);

                trackData[trackIdx] = (short)Math.Clamp(trackData[trackIdx] + addL, short.MinValue, short.MaxValue);
                trackData[trackIdx + 1] = (short)Math.Clamp(trackData[trackIdx + 1] + addR, short.MinValue, short.MaxValue);

                samplePos += step;

                if (samplePos >= sampleTotalFrames)
                {
                    if (!isLooping) break;
                    samplePos = step < sampleTotalFrames ? samplePos - sampleTotalFrames : samplePos % sampleTotalFrames;
                }
            }
        }

        private static void mix8Mono(short[] trackData, long trackIdx, long count, ReadOnlySpan<byte> src,
                                     int sampleTotalFrames, double step, bool isLooping, double samplePos, float gainL, float gainR)
        {
            for (long i = 0; i < count; i++, trackIdx += 2)
            {
                short s = (short)((src[(int)samplePos] - 128) << 8);
                int addL = (int)Math.Round(s * gainL);
                int addR = (int)Math.Round(s * gainR);

                trackData[trackIdx] = (short)Math.Clamp(trackData[trackIdx] + addL, short.MinValue, short.MaxValue);
                trackData[trackIdx + 1] = (short)Math.Clamp(trackData[trackIdx + 1] + addR, short.MinValue, short.MaxValue);

                samplePos += step;

                if (samplePos >= sampleTotalFrames)
                {
                    if (!isLooping) break;
                    samplePos = step < sampleTotalFrames ? samplePos - sampleTotalFrames : samplePos % sampleTotalFrames;
                }
            }
        }

        private static void mix8Stereo(short[] trackData, long trackIdx, long count, ReadOnlySpan<byte> src,
                                       int sampleChans, int sampleTotalFrames, double step, bool isLooping, double samplePos, float gainL, float gainR)
        {
            for (long i = 0; i < count; i++, trackIdx += 2)
            {
                int srcIdx = (int)samplePos * sampleChans;
                short sL = (short)((src[srcIdx] - 128) << 8);
                short sR = (short)((src[srcIdx + 1] - 128) << 8);
                int addL = (int)Math.Round(sL * gainL);
                int addR = (int)Math.Round(sR * gainR);

                trackData[trackIdx] = (short)Math.Clamp(trackData[trackIdx] + addL, short.MinValue, short.MaxValue);
                trackData[trackIdx + 1] = (short)Math.Clamp(trackData[trackIdx + 1] + addR, short.MinValue, short.MaxValue);

                samplePos += step;

                if (samplePos >= sampleTotalFrames)
                {
                    if (!isLooping) break;
                    samplePos = step < sampleTotalFrames ? samplePos - sampleTotalFrames : samplePos % sampleTotalFrames;
                }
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
                    uint chunkSize = reader.ReadUInt32();

                    if (chunkId == "fmt ")
                    {
                        short formatTag = reader.ReadInt16();
                        channels = reader.ReadInt16();
                        sampleRate = reader.ReadInt32();
                        reader.ReadInt32(); // avgBytesPerSec
                        reader.ReadInt16(); // blockAlign
                        bitsPerSample = reader.ReadInt16();

                        long extra = (long)chunkSize - 16 + (chunkSize & 1L);

                        if (extra > 0)
                        {
                            long remaining = Math.Max(0L, reader.BaseStream.Length - reader.BaseStream.Position);
                            reader.BaseStream.Seek(Math.Min(extra, remaining), SeekOrigin.Current);
                        }
                    }
                    else if (chunkId == "data")
                    {
                        dataBytes = chunkSize;
                        return true;
                    }
                    else
                    {
                        long skipBytes = chunkSize + (chunkSize & 1L);
                        long remaining = Math.Max(0L, reader.BaseStream.Length - reader.BaseStream.Position);
                        reader.BaseStream.Seek(Math.Min(skipBytes, remaining), SeekOrigin.Current);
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

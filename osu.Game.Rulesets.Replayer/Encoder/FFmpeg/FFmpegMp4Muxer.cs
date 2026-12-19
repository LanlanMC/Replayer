using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Threading.Tasks;
using FFmpeg.AutoGen;
using osu.Framework.Logging;

namespace osu.Game.Rulesets.Replayer.Encoder.FFmpeg
{
    public static unsafe class FFmpegMp4Muxer
    {
        private static bool isInitialized;
        private static readonly object initLock = new();

        public static bool EnsureInitialized(string? customPath = null)
        {
            if (isInitialized)
                return true;

            lock (initLock)
            {
                if (isInitialized)
                    return true;

                string? root = detectFFmpegRoot(customPath);

                if (string.IsNullOrEmpty(root))
                {
                    log("Replayer FFmpeg: Could not locate FFmpeg native libraries (avcodec, avformat, avutil).", LogLevel.Debug);
                    return false;
                }

                try
                {
                    EmbeddedFFmpegExtractor.ConfigureDllSearchPath(root);
                    ffmpeg.RootPath = root;
                    log($"Replayer FFmpeg: Initialized native libraries from '{root}'. Version: {ffmpeg.av_version_info()}", LogLevel.Debug);
                    isInitialized = true;
                    return true;
                }
                catch (Exception ex)
                {
                    log($"Replayer FFmpeg: Failed to initialize native libraries: {ex.Message}", LogLevel.Debug);
                    return false;
                }
            }
        }

        public static string GetFFmpegErrorMessage(int errorCode)
        {
            byte* buffer = stackalloc byte[1024];
            ffmpeg.av_strerror(errorCode, buffer, 1024);
            return Marshal.PtrToStringUTF8((IntPtr)buffer) ?? $"Error code {errorCode}";
        }

        public static void ApplyMetadata(AVFormatContext* outCtx, IReadOnlyDictionary<string, string>? metadata)
        {
            if (outCtx == null || metadata == null)
                return;

            foreach (var kv in metadata)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                    ffmpeg.av_dict_set(&outCtx->metadata, kv.Key, kv.Value, 0);
            }
        }

        private static string? detectFFmpegRoot(string? customPath)
        {
            string? detected = FFmpegLocator.DetectFFmpegPath(customPath);
            if (string.IsNullOrEmpty(detected))
                return null;

            string dir = Directory.Exists(detected) ? detected : Path.GetDirectoryName(detected) ?? string.Empty;
            if (isValidFFmpegDir(dir))
                return dir;

            return null;
        }

        private static bool isValidFFmpegDir(string? dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return false;

            // Look for avcodec-*.dll and avformat-*.dll
            var codecs = Directory.GetFiles(dir, "avcodec-*.dll");
            var formats = Directory.GetFiles(dir, "avformat-*.dll");

            return codecs.Length > 0 && formats.Length > 0;
        }

        private static void log(string message, LogLevel level = LogLevel.Debug)
        {
            try
            {
                // outputToListeners: false prevents osu! from forwarding logs to on-screen toast notifications
                Logger.Log(message, LoggingTarget.Runtime, level, outputToListeners: false);
            }
            catch
            {
                Console.WriteLine($"[{level}] {message}");
            }
        }

        public static Task MuxVideoAndAudioAsync(string videoMp4Path, string? audioPath, VideoEncoderOptions options, Action<float>? onProgress = null)
        {
            return Task.Run(() =>
            {
                if (!EnsureInitialized(options.FFmpegPath))
                    throw new FileNotFoundException("FFmpeg native libraries could not be loaded.");

                if (!File.Exists(videoMp4Path))
                    throw new FileNotFoundException("Source video file does not exist.", videoMp4Path);

                string outputDir = Path.GetDirectoryName(options.OutputPath) ?? string.Empty;
                if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
                    Directory.CreateDirectory(outputDir);

                bool hasAudio = !options.VideoOnly && !string.IsNullOrEmpty(audioPath) && File.Exists(audioPath) && new FileInfo(audioPath).Length > 44;

                if (!hasAudio)
                {
                    // Video only: direct file move or copy (4.3: Try File.Move first, fallback to File.Copy)
                    Logger.Log($"Replayer Muxer: Fast-path video-only output directly to '{options.OutputPath}'",
                        LoggingTarget.Runtime, LogLevel.Debug);

                    if (File.Exists(options.OutputPath))
                        File.Delete(options.OutputPath);

                    try
                    {
                        File.Move(videoMp4Path, options.OutputPath, true);
                    }
                    catch
                    {
                        File.Copy(videoMp4Path, options.OutputPath, true);

                        try { File.Delete(videoMp4Path); }
                        catch { }
                    }

                    return;
                }

                Logger.Log($"Replayer Muxer: Remuxing video and audio in-process -> '{options.OutputPath}'",
                    LoggingTarget.Runtime, LogLevel.Debug);

                muxVideoAndAudioInternal(videoMp4Path, audioPath!, options, onProgress);

                try
                {
                    if (File.Exists(videoMp4Path)) File.Delete(videoMp4Path);
                }
                catch { }

                try
                {
                    if (File.Exists(audioPath) && audioPath.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
                        File.Delete(audioPath);
                }
                catch { }

                try
                {
                    if (!string.IsNullOrEmpty(options.ResultsAudioPath) && File.Exists(options.ResultsAudioPath) &&
                        options.ResultsAudioPath.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(options.ResultsAudioPath);
                    }
                }
                catch { }
            });
        }

        private static void muxVideoAndAudioInternal(string videoInPath, string audioInPath, VideoEncoderOptions options, Action<float>? onProgress = null)
        {
            string outputMp4Path = options.OutputPath;
            int audioBitrateKbps = options.AudioBitrate;

            if (File.Exists(outputMp4Path))
                File.Delete(outputMp4Path);

            AVFormatContext* inVideoCtx = null;
            AVFormatContext* inAudioCtx = null;
            AVFormatContext* outCtx = null;
            AVCodecContext* aacCtx = null;

            VideoPacketFeeder? videoFeeder = null;
            AVPacket* audioOutPkt = null;
            AVFrame* aacFrame = null;

            bool headerWritten = false;

            try
            {
                int res = ffmpeg.avformat_open_input(&inVideoCtx, videoInPath, null, null);
                if (res < 0)
                    throw new InvalidOperationException($"avformat_open_input failed on video '{videoInPath}': {res} ({GetFFmpegErrorMessage(res)})");

                res = ffmpeg.avformat_find_stream_info(inVideoCtx, null);
                if (res < 0)
                    throw new InvalidOperationException($"avformat_find_stream_info failed on video: {res} ({GetFFmpegErrorMessage(res)})");

                int inVideoStreamIdx = -1;

                for (int i = 0; i < inVideoCtx->nb_streams; i++)
                {
                    if (inVideoCtx->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
                    {
                        inVideoStreamIdx = i;
                        break;
                    }
                }

                if (inVideoStreamIdx < 0)
                    throw new InvalidOperationException("No video stream found in temporary video file.");

                res = ffmpeg.avformat_open_input(&inAudioCtx, audioInPath, null, null);
                if (res < 0)
                    throw new InvalidOperationException($"avformat_open_input failed on audio '{audioInPath}': {res} ({GetFFmpegErrorMessage(res)})");

                res = ffmpeg.avformat_find_stream_info(inAudioCtx, null);
                if (res < 0 || inAudioCtx->nb_streams == 0)
                    throw new InvalidOperationException("No audio stream found in audio file.");

                int inAudioStreamIdx = -1;

                for (int i = 0; i < inAudioCtx->nb_streams; i++)
                {
                    if (inAudioCtx->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                    {
                        inAudioStreamIdx = i;
                        break;
                    }
                }

                if (inAudioStreamIdx < 0)
                    throw new InvalidOperationException("No audio stream found in audio file.");

                var inAudioPar = inAudioCtx->streams[inAudioStreamIdx]->codecpar;
                int inSampleRate = inAudioPar->sample_rate > 0 ? inAudioPar->sample_rate : 44100;
                int inChannels = inAudioPar->ch_layout.nb_channels > 0 ? inAudioPar->ch_layout.nb_channels : 2;

                int outSampleRate = inSampleRate == 48000 || inSampleRate == 44100 || inSampleRate == 32000 || inSampleRate == 24000 || inSampleRate == 22050
                    ? inSampleRate
                    : 44100;
                const int out_channels = 2;

                ffmpeg.avformat_close_input(&inAudioCtx);
                inAudioCtx = null;

                AVFormatContext* tempOutCtx = null;
                res = ffmpeg.avformat_alloc_output_context2(&tempOutCtx, null, "mp4", outputMp4Path);
                if (res < 0 || tempOutCtx == null)
                    throw new InvalidOperationException($"avformat_alloc_output_context2 failed: {res} ({GetFFmpegErrorMessage(res)})");
                outCtx = tempOutCtx;

                // 1. Setup output video stream (copy parameters from input video)
                AVStream* inVideoStream = inVideoCtx->streams[inVideoStreamIdx];
                AVStream* outVideoStream = ffmpeg.avformat_new_stream(outCtx, null);
                if (outVideoStream == null)
                    throw new InvalidOperationException("avformat_new_stream failed for video stream.");

                ffmpeg.avcodec_parameters_copy(outVideoStream->codecpar, inVideoStream->codecpar);
                if (outVideoStream->codecpar->color_range == AVColorRange.AVCOL_RANGE_UNSPECIFIED)
                    outVideoStream->codecpar->color_range = AVColorRange.AVCOL_RANGE_MPEG;
                if (outVideoStream->codecpar->color_space == AVColorSpace.AVCOL_SPC_UNSPECIFIED)
                    outVideoStream->codecpar->color_space = AVColorSpace.AVCOL_SPC_BT709;
                if (outVideoStream->codecpar->color_primaries == AVColorPrimaries.AVCOL_PRI_UNSPECIFIED)
                    outVideoStream->codecpar->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
                if (outVideoStream->codecpar->color_trc == AVColorTransferCharacteristic.AVCOL_TRC_UNSPECIFIED)
                    outVideoStream->codecpar->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
                outVideoStream->time_base = inVideoStream->time_base;

                // 2. Setup output audio stream with AAC encoder
                AVCodec* aacCodec = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_AAC);
                if (aacCodec == null)
                    throw new InvalidOperationException("In-process AAC encoder not available.");

                aacCtx = ffmpeg.avcodec_alloc_context3(aacCodec);
                if (aacCtx == null)
                    throw new InvalidOperationException("avcodec_alloc_context3 failed for AAC encoder.");

                aacCtx->sample_rate = outSampleRate;
                aacCtx->bit_rate = audioBitrateKbps * 1000;
                aacCtx->sample_fmt = AVSampleFormat.AV_SAMPLE_FMT_FLTP;
                ffmpeg.av_channel_layout_default(&aacCtx->ch_layout, out_channels);
                aacCtx->time_base = new AVRational { num = 1, den = outSampleRate };

                res = ffmpeg.avcodec_open2(aacCtx, aacCodec, null);
                if (res < 0)
                    throw new InvalidOperationException($"avcodec_open2 for AAC failed: {res} ({GetFFmpegErrorMessage(res)})");

                AVStream* outAudioStream = ffmpeg.avformat_new_stream(outCtx, null);
                if (outAudioStream == null)
                    throw new InvalidOperationException("avformat_new_stream failed for audio stream.");

                ffmpeg.avcodec_parameters_from_context(outAudioStream->codecpar, aacCtx);
                outAudioStream->time_base = aacCtx->time_base;

                res = ffmpeg.avio_open(&outCtx->pb, outputMp4Path, ffmpeg.AVIO_FLAG_WRITE);
                if (res < 0)
                    throw new InvalidOperationException($"avio_open failed on '{outputMp4Path}': {res} ({GetFFmpegErrorMessage(res)})");

                ApplyMetadata(outCtx, options.Metadata);

                AVDictionary* muxOpts = null;
                ffmpeg.av_dict_set(&muxOpts, "movflags", "+faststart", 0);

                try
                {
                    res = ffmpeg.avformat_write_header(outCtx, &muxOpts);
                }
                finally
                {
                    ffmpeg.av_dict_free(&muxOpts);
                }

                if (res < 0)
                    throw new InvalidOperationException($"avformat_write_header failed: {res} ({GetFFmpegErrorMessage(res)})");
                headerWritten = true;

                // Interleave video and audio packets in DTS order to prevent large non-interleaved blocks
                // (which exceed FFmpeg's default 10s max_interleave_delta and cause severe stutter in players like PotPlayer).
                videoFeeder = new VideoPacketFeeder(inVideoCtx, inVideoStreamIdx, inVideoStream, outCtx, outVideoStream);
                videoFeeder.Advance();

                audioOutPkt = ffmpeg.av_packet_alloc();
                aacFrame = ffmpeg.av_frame_alloc();
                int frameSize = aacCtx->frame_size > 0 ? aacCtx->frame_size : 1024;
                aacFrame->nb_samples = frameSize;
                aacFrame->format = (int)aacCtx->sample_fmt;
                ffmpeg.av_channel_layout_copy(&aacFrame->ch_layout, &aacCtx->ch_layout);
                ffmpeg.av_frame_get_buffer(aacFrame, 0);

                long audioPts = 0;
                var pcmBuffer = new float[out_channels, frameSize];
                int bufferedSamples = 0;

                double estimatedDurationSec = videoFeeder.MaxDurationSeconds > 0
                    ? videoFeeder.MaxDurationSeconds
                    : inVideoCtx->duration > 0
                        ? (double)inVideoCtx->duration / ffmpeg.AV_TIME_BASE
                        : 0;
                long expectedTotalSamples = estimatedDurationSec > 0
                    ? (long)Math.Round(estimatedDurationSec * aacCtx->sample_rate)
                    : 0;
                float lastReportedProgress = 0f;

                Action<long>? reportMuxProgress = onProgress != null && expectedTotalSamples > 0
                    ? currentPts =>
                    {
                        float progress = Math.Clamp((float)currentPts / expectedTotalSamples, 0f, 0.95f);

                        if (progress - lastReportedProgress >= 0.01f)
                        {
                            lastReportedProgress = progress;
                            onProgress(progress);
                        }
                    }
                    : null;

                long gameplayTargetSamples = !string.IsNullOrEmpty(options.ResultsAudioPath) && File.Exists(options.ResultsAudioPath) && options.GameplayDurationSeconds > 0
                    ? (long)Math.Round(options.GameplayDurationSeconds * aacCtx->sample_rate)
                    : -1;

                // 1. Append gameplay audio (interleaved with video)
                appendAudioFile(audioInPath, aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, pcmBuffer, ref bufferedSamples, frameSize, out_channels, ref audioPts, gameplayTargetSamples, true,
                    options, videoFeeder, reportMuxProgress);

                // 2. Append results screen audio if present
                if (!string.IsNullOrEmpty(options.ResultsAudioPath) && File.Exists(options.ResultsAudioPath))
                {
                    Logger.Log($"Replayer Muxer: Appending results audio '{options.ResultsAudioPath}' starting at PTS sample {audioPts + bufferedSamples}",
                        LoggingTarget.Runtime, LogLevel.Debug);

                    appendAudioFile(options.ResultsAudioPath, aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, pcmBuffer, ref bufferedSamples, frameSize, out_channels, ref audioPts, -1, false,
                        options, videoFeeder, reportMuxProgress);
                }

                // 3. If video duration exceeds total audio samples, pad trailing silence to align durations
                if (videoFeeder.MaxDurationSeconds > 0)
                {
                    long targetSamples = (long)Math.Round(videoFeeder.MaxDurationSeconds * aacCtx->sample_rate);

                    while (audioPts + bufferedSamples < targetSamples)
                    {
                        appendSample(0f, 0f, pcmBuffer, ref bufferedSamples, frameSize, out_channels, aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, ref audioPts, videoFeeder,
                            reportMuxProgress);
                    }
                }

                // 4. Flush remaining audio in buffer
                if (bufferedSamples > 0)
                {
                    sendAacFrame(aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, pcmBuffer, bufferedSamples, frameSize, out_channels, ref audioPts, videoFeeder, reportMuxProgress);
                    bufferedSamples = 0;
                }

                // 5. Flush AAC encoder
                ffmpeg.avcodec_send_frame(aacCtx, null);

                while (ffmpeg.avcodec_receive_packet(aacCtx, audioOutPkt) == 0)
                {
                    audioOutPkt->stream_index = outAudioStream->index;
                    ffmpeg.av_packet_rescale_ts(audioOutPkt, aacCtx->time_base, outAudioStream->time_base);
                    writeVideoBeforeAudio(outAudioStream, audioOutPkt, videoFeeder);
                    int writeRet = ffmpeg.av_interleaved_write_frame(outCtx, audioOutPkt);
                    if (writeRet < 0)
                        throw new InvalidOperationException($"av_interleaved_write_frame failed flushing AAC packet: {writeRet} ({GetFFmpegErrorMessage(writeRet)})");
                    ffmpeg.av_packet_unref(audioOutPkt);
                }

                // 6. Write any remaining trailing video packets
                videoFeeder.WriteUpTo(double.PositiveInfinity);

                videoFeeder.Dispose();
                videoFeeder = null;

                ffmpeg.av_frame_free(&aacFrame);
                aacFrame = null;
                ffmpeg.av_packet_free(&audioOutPkt);
                audioOutPkt = null;
            }
            finally
            {
                if (aacFrame != null)
                    ffmpeg.av_frame_free(&aacFrame);
                videoFeeder?.Dispose();
                videoFeeder = null;
                if (audioOutPkt != null)
                    ffmpeg.av_packet_free(&audioOutPkt);

                if (headerWritten && outCtx != null)
                {
                    headerWritten = false;

                    try
                    {
                        int trailerRet = ffmpeg.av_write_trailer(outCtx);
                        if (trailerRet < 0)
                            log($"Replayer FFmpeg: av_write_trailer returned {trailerRet} ({GetFFmpegErrorMessage(trailerRet)})", LogLevel.Debug);
                    }
                    catch (Exception ex)
                    {
                        log($"Replayer FFmpeg: Exception in av_write_trailer: {ex.Message}", LogLevel.Debug);
                    }
                }

                if (outCtx != null && outCtx->pb != null)
                {
                    try
                    {
                        ffmpeg.avio_closep(&outCtx->pb);
                    }
                    catch (Exception ex)
                    {
                        log($"Replayer FFmpeg: Exception in avio_closep: {ex.Message}", LogLevel.Debug);
                    }
                }

                if (aacCtx != null)
                {
                    ffmpeg.avcodec_free_context(&aacCtx);
                    aacCtx = null;
                }

                if (outCtx != null)
                {
                    ffmpeg.avformat_free_context(outCtx);
                    outCtx = null;
                }

                if (inVideoCtx != null)
                {
                    ffmpeg.avformat_close_input(&inVideoCtx);
                    inVideoCtx = null;
                }

                if (inAudioCtx != null)
                {
                    ffmpeg.avformat_close_input(&inAudioCtx);
                    inAudioCtx = null;
                }
            }

            Logger.Log($"Replayer Muxer: Mux completed successfully. Output size: {new FileInfo(outputMp4Path).Length} bytes",
                LoggingTarget.Runtime, LogLevel.Debug);
            onProgress?.Invoke(1f);
        }

        private sealed unsafe class VideoPacketFeeder : IDisposable
        {
            private readonly AVFormatContext* inVideoCtx;
            private readonly int inVideoStreamIdx;
            private readonly AVStream* inVideoStream;
            private readonly AVFormatContext* outCtx;
            private readonly AVStream* outVideoStream;
            private AVPacket* videoPkt;
            private bool hasPacket;
            private double nextDtsSec;

            public double MaxDurationSeconds { get; private set; }

            public VideoPacketFeeder(AVFormatContext* inVideoCtx, int inVideoStreamIdx, AVStream* inVideoStream, AVFormatContext* outCtx, AVStream* outVideoStream)
            {
                this.inVideoCtx = inVideoCtx;
                this.inVideoStreamIdx = inVideoStreamIdx;
                this.inVideoStream = inVideoStream;
                this.outCtx = outCtx;
                this.outVideoStream = outVideoStream;

                videoPkt = ffmpeg.av_packet_alloc();
                if (videoPkt == null)
                    throw new InvalidOperationException("av_packet_alloc failed for video packet.");

                if (inVideoStream->duration > 0 && inVideoStream->time_base.den > 0)
                    MaxDurationSeconds = (double)inVideoStream->duration * inVideoStream->time_base.num / inVideoStream->time_base.den;
            }

            public void Advance()
            {
                hasPacket = false;
                if (videoPkt == null)
                    return;

                while (ffmpeg.av_read_frame(inVideoCtx, videoPkt) >= 0)
                {
                    if (videoPkt->stream_index == inVideoStreamIdx)
                    {
                        long dts = videoPkt->dts != ffmpeg.AV_NOPTS_VALUE ? videoPkt->dts : videoPkt->pts;
                        if (dts != ffmpeg.AV_NOPTS_VALUE && inVideoStream->time_base.den > 0)
                            nextDtsSec = (double)dts * inVideoStream->time_base.num / inVideoStream->time_base.den;

                        long pts = videoPkt->pts != ffmpeg.AV_NOPTS_VALUE ? videoPkt->pts : videoPkt->dts;

                        if (pts != ffmpeg.AV_NOPTS_VALUE && inVideoStream->time_base.den > 0)
                        {
                            double curSec = (double)pts * inVideoStream->time_base.num / inVideoStream->time_base.den;
                            if (curSec > MaxDurationSeconds)
                                MaxDurationSeconds = curSec;
                        }

                        hasPacket = true;
                        return;
                    }

                    ffmpeg.av_packet_unref(videoPkt);
                }
            }

            public void WriteUpTo(double targetDtsSeconds)
            {
                while (hasPacket && videoPkt != null && nextDtsSec <= targetDtsSeconds)
                {
                    videoPkt->stream_index = outVideoStream->index;
                    ffmpeg.av_packet_rescale_ts(videoPkt, inVideoStream->time_base, outVideoStream->time_base);
                    int writeRet = ffmpeg.av_interleaved_write_frame(outCtx, videoPkt);
                    if (writeRet < 0)
                        throw new InvalidOperationException($"av_interleaved_write_frame failed on video packet: {writeRet} ({GetFFmpegErrorMessage(writeRet)})");

                    ffmpeg.av_packet_unref(videoPkt);
                    Advance();
                }
            }

            public void Dispose()
            {
                if (videoPkt != null)
                {
                    fixed (AVPacket** ppPkt = &videoPkt)
                        ffmpeg.av_packet_free(ppPkt);
                    videoPkt = null;
                }
            }
        }

        private static void appendAudioFile(
            string audioPath,
            AVCodecContext* aacCtx,
            AVFormatContext* outCtx,
            AVStream* outAudioStream,
            AVFrame* aacFrame,
            AVPacket* audioOutPkt,
            float[,] pcmBuffer,
            ref int bufferedSamples,
            int frameSize,
            int outChannels,
            ref long audioPts,
            long maxTargetSamples,
            bool applyLeadIn,
            VideoEncoderOptions options,
            VideoPacketFeeder videoFeeder,
            Action<long>? onAudioPtsProgress = null)
        {
            if (string.IsNullOrEmpty(audioPath) || !File.Exists(audioPath))
                return;

            AVFormatContext* inAudioCtx = null;
            AVCodecContext* decCtx = null;
            SwrContext* swrCtx = null;
            AVPacket* audioInPkt = null;
            AVFrame* decFrame = null;
            AVFrame* swrFrame = null;
            AVChannelLayout inLayout = default;
            AVChannelLayout aacLayout = default;
            bool inLayoutInitialized = false;
            bool aacLayoutInitialized = false;

            int localBufferedSamples = bufferedSamples;
            long localAudioPts = audioPts;

            try
            {
                int res = ffmpeg.avformat_open_input(&inAudioCtx, audioPath, null, null);

                if (res < 0)
                {
                    Logger.Log($"Replayer Muxer: Failed to open audio input '{audioPath}': {res} ({GetFFmpegErrorMessage(res)})", LoggingTarget.Runtime, LogLevel.Error);
                    return;
                }

                res = ffmpeg.avformat_find_stream_info(inAudioCtx, null);

                if (res < 0 || inAudioCtx->nb_streams == 0)
                {
                    Logger.Log($"Replayer Muxer: Failed to find stream info in '{audioPath}'", LoggingTarget.Runtime, LogLevel.Error);
                    return;
                }

                int inAudioStreamIdx = -1;

                for (int i = 0; i < inAudioCtx->nb_streams; i++)
                {
                    if (inAudioCtx->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                    {
                        inAudioStreamIdx = i;
                        break;
                    }
                }

                if (inAudioStreamIdx < 0)
                {
                    Logger.Log($"Replayer Muxer: No audio stream found in '{audioPath}'", LoggingTarget.Runtime, LogLevel.Error);
                    return;
                }

                var inAudioPar = inAudioCtx->streams[inAudioStreamIdx]->codecpar;
                int inSampleRate = inAudioPar->sample_rate > 0 ? inAudioPar->sample_rate : 44100;
                int inChannels = inAudioPar->ch_layout.nb_channels > 0 ? inAudioPar->ch_layout.nb_channels : 2;

                AVCodec* decCodec = ffmpeg.avcodec_find_decoder(inAudioPar->codec_id);

                if (decCodec != null)
                {
                    decCtx = ffmpeg.avcodec_alloc_context3(decCodec);

                    if (decCtx != null)
                    {
                        ffmpeg.avcodec_parameters_to_context(decCtx, inAudioPar);

                        if (ffmpeg.avcodec_open2(decCtx, decCodec, null) < 0)
                        {
                            ffmpeg.avcodec_free_context(&decCtx);
                            decCtx = null;
                        }
                    }
                }

                if (decCtx != null)
                {
                    int inRate = decCtx->sample_rate > 0 ? decCtx->sample_rate : inSampleRate;
                    int swrInRate = inRate;

                    if (applyLeadIn && !options.AudioPreprocessed && Math.Abs(options.AudioPlaybackRate - 1.0) > 0.001 && options.AudioPlaybackRate > 0)
                    {
                        if (options.AdjustPitch)
                            swrInRate = (int)Math.Round(inRate * options.AudioPlaybackRate);
                    }

                    if (decCtx->ch_layout.nb_channels > 0)
                        ffmpeg.av_channel_layout_copy(&inLayout, &decCtx->ch_layout);
                    else
                        ffmpeg.av_channel_layout_default(&inLayout, inChannels);
                    inLayoutInitialized = true;

                    ffmpeg.av_channel_layout_default(&aacLayout, outChannels);
                    aacLayoutInitialized = true;

                    SwrContext* tempSwrCtx = null;
                    res = ffmpeg.swr_alloc_set_opts2(&tempSwrCtx,
                        &aacLayout, AVSampleFormat.AV_SAMPLE_FMT_FLTP, aacCtx->sample_rate,
                        &inLayout, decCtx->sample_fmt, swrInRate,
                        0, null);

                    if (res == 0 && tempSwrCtx != null)
                    {
                        if (ffmpeg.swr_init(tempSwrCtx) >= 0)
                            swrCtx = tempSwrCtx;
                        else
                            ffmpeg.swr_free(&tempSwrCtx);
                    }
                }

                audioInPkt = ffmpeg.av_packet_alloc();

                // Prepend silence lead-in if StartCaptureTime is negative and not already preprocessed
                if (applyLeadIn && !options.AudioPreprocessed && options.StartCaptureTime < 0)
                {
                    double effectiveRate = Math.Max(0.01, options.AudioPlaybackRate);
                    double leadInRealSeconds = -options.StartCaptureTime / (1000.0 * effectiveRate);
                    int leadInSamples = (int)Math.Round(leadInRealSeconds * aacCtx->sample_rate);

                    for (int i = 0; i < leadInSamples; i++)
                    {
                        if (maxTargetSamples > 0 && localAudioPts + localBufferedSamples >= maxTargetSamples)
                            break;

                        appendSample(0f, 0f, pcmBuffer, ref localBufferedSamples, frameSize, outChannels, aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, ref localAudioPts, videoFeeder,
                            onAudioPtsProgress);
                    }
                }

                void feedSample(float l, float r)
                {
                    if (maxTargetSamples > 0)
                    {
                        long currentTotal = localAudioPts + localBufferedSamples;
                        if (currentTotal >= maxTargetSamples)
                            return;

                        const int fade_samples = 512;
                        long remaining = maxTargetSamples - currentTotal;

                        if (remaining < fade_samples)
                        {
                            float fade = (float)remaining / fade_samples;
                            l *= fade;
                            r *= fade;
                        }
                    }

                    appendSample(l, r, pcmBuffer, ref localBufferedSamples, frameSize, outChannels, aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, ref localAudioPts, videoFeeder,
                        onAudioPtsProgress);
                }

                if (decCtx != null && swrCtx != null)
                {
                    decFrame = ffmpeg.av_frame_alloc();
                    swrFrame = ffmpeg.av_frame_alloc();
                    const int swr_frame_size = 4096;
                    swrFrame->nb_samples = swr_frame_size;
                    swrFrame->format = (int)AVSampleFormat.AV_SAMPLE_FMT_FLTP;
                    ffmpeg.av_channel_layout_default(&swrFrame->ch_layout, outChannels);
                    ffmpeg.av_frame_get_buffer(swrFrame, 0);

                    bool keepReading = true;

                    while (keepReading && ffmpeg.av_read_frame(inAudioCtx, audioInPkt) >= 0)
                    {
                        if (audioInPkt->stream_index == inAudioStreamIdx)
                        {
                            ffmpeg.avcodec_send_packet(decCtx, audioInPkt);

                            while (keepReading && ffmpeg.avcodec_receive_frame(decCtx, decFrame) == 0)
                            {
                                ffmpeg.av_frame_make_writable(swrFrame);
                                int outSamples = ffmpeg.swr_convert(swrCtx, swrFrame->extended_data, swr_frame_size, decFrame->extended_data, decFrame->nb_samples);

                                if (outSamples > 0)
                                {
                                    float* l = (float*)swrFrame->data[0];
                                    float* r = outChannels > 1 ? (float*)swrFrame->data[1] : l;

                                    for (int s = 0; s < outSamples; s++)
                                    {
                                        if (maxTargetSamples > 0 && audioPts + bufferedSamples >= maxTargetSamples)
                                        {
                                            keepReading = false;
                                            break;
                                        }

                                        feedSample(l[s], r[s]);
                                    }
                                }
                            }
                        }

                        ffmpeg.av_packet_unref(audioInPkt);
                    }

                    // Flush decoder
                    if (keepReading)
                    {
                        ffmpeg.avcodec_send_packet(decCtx, null);

                        while (keepReading && ffmpeg.avcodec_receive_frame(decCtx, decFrame) == 0)
                        {
                            ffmpeg.av_frame_make_writable(swrFrame);
                            int outSamples = ffmpeg.swr_convert(swrCtx, swrFrame->extended_data, swr_frame_size, decFrame->extended_data, decFrame->nb_samples);

                            if (outSamples > 0)
                            {
                                float* l = (float*)swrFrame->data[0];
                                float* r = outChannels > 1 ? (float*)swrFrame->data[1] : l;

                                for (int s = 0; s < outSamples; s++)
                                {
                                    if (maxTargetSamples > 0 && audioPts + bufferedSamples >= maxTargetSamples)
                                    {
                                        keepReading = false;
                                        break;
                                    }

                                    feedSample(l[s], r[s]);
                                }
                            }
                        }
                    }

                    // Flush swresample
                    if (keepReading)
                    {
                        int flushSamples;

                        while (keepReading && (flushSamples = ffmpeg.swr_convert(swrCtx, swrFrame->extended_data, swr_frame_size, null, 0)) > 0)
                        {
                            float* l = (float*)swrFrame->data[0];
                            float* r = outChannels > 1 ? (float*)swrFrame->data[1] : l;

                            for (int s = 0; s < flushSamples; s++)
                            {
                                if (maxTargetSamples > 0 && audioPts + bufferedSamples >= maxTargetSamples)
                                {
                                    keepReading = false;
                                    break;
                                }

                                feedSample(l[s], r[s]);
                            }
                        }
                    }

                    ffmpeg.av_frame_free(&swrFrame);
                    swrFrame = null;
                    ffmpeg.av_frame_free(&decFrame);
                    decFrame = null;
                }
                else
                {
                    // Fallback for raw 16-bit PCM WAV (if native decoder unavailable)
                    bool keepReading = true;

                    while (keepReading && ffmpeg.av_read_frame(inAudioCtx, audioInPkt) >= 0)
                    {
                        if (audioInPkt->stream_index == inAudioStreamIdx)
                        {
                            short* pcm16 = (short*)audioInPkt->data;
                            int totalSamplesInPacket = audioInPkt->size / (inChannels * sizeof(short));

                            for (int i = 0; i < totalSamplesInPacket; i++)
                            {
                                if (maxTargetSamples > 0 && localAudioPts + localBufferedSamples >= maxTargetSamples)
                                {
                                    keepReading = false;
                                    break;
                                }

                                float l = pcm16[i * inChannels] / 32768.0f;
                                float r = inChannels > 1 ? pcm16[i * inChannels + 1] / 32768.0f : l;
                                feedSample(l, r);
                            }
                        }

                        ffmpeg.av_packet_unref(audioInPkt);
                    }
                }

                // Pad silence up to maxTargetSamples if input stream ended early
                if (maxTargetSamples > 0)
                {
                    while (localAudioPts + localBufferedSamples < maxTargetSamples)
                    {
                        appendSample(0f, 0f, pcmBuffer, ref localBufferedSamples, frameSize, outChannels, aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, ref localAudioPts, videoFeeder,
                            onAudioPtsProgress);
                    }
                }
            }
            finally
            {
                bufferedSamples = localBufferedSamples;
                audioPts = localAudioPts;

                if (decFrame != null)
                    ffmpeg.av_frame_free(&decFrame);
                if (swrFrame != null)
                    ffmpeg.av_frame_free(&swrFrame);
                if (audioInPkt != null)
                    ffmpeg.av_packet_free(&audioInPkt);

                if (inLayoutInitialized)
                    ffmpeg.av_channel_layout_uninit(&inLayout);
                if (aacLayoutInitialized)
                    ffmpeg.av_channel_layout_uninit(&aacLayout);

                if (swrCtx != null)
                    ffmpeg.swr_free(&swrCtx);
                if (decCtx != null)
                    ffmpeg.avcodec_free_context(&decCtx);
                if (inAudioCtx != null)
                    ffmpeg.avformat_close_input(&inAudioCtx);
            }
        }

        private static void writeVideoBeforeAudio(AVStream* outAudioStream, AVPacket* audioOutPkt, VideoPacketFeeder videoFeeder)
        {
            long audioTs = audioOutPkt->dts != ffmpeg.AV_NOPTS_VALUE ? audioOutPkt->dts : audioOutPkt->pts;
            double audioSec = audioTs != ffmpeg.AV_NOPTS_VALUE && outAudioStream->time_base.den > 0
                ? (double)audioTs * outAudioStream->time_base.num / outAudioStream->time_base.den
                : double.PositiveInfinity;

            videoFeeder.WriteUpTo(audioSec);
        }

        private static void sendAacFrame(
            AVCodecContext* aacCtx,
            AVFormatContext* outCtx,
            AVStream* outAudioStream,
            AVFrame* aacFrame,
            AVPacket* audioOutPkt,
            float[,] pcmBuffer,
            int count,
            int frameSize,
            int outChannels,
            ref long audioPts,
            VideoPacketFeeder videoFeeder,
            Action<long>? onAudioPtsProgress = null)
        {
            if (count <= 0) return;

            ffmpeg.av_frame_make_writable(aacFrame);

            for (int ch = 0; ch < outChannels; ch++)
            {
                float* channelPtr = (float*)aacFrame->data[(uint)ch];
                for (int s = 0; s < frameSize; s++)
                    channelPtr[s] = s < count ? pcmBuffer[ch, s] : 0f;
            }

            aacFrame->pts = audioPts;
            audioPts += count;
            onAudioPtsProgress?.Invoke(audioPts);

            int sendRet = ffmpeg.avcodec_send_frame(aacCtx, aacFrame);
            if (sendRet < 0)
                throw new InvalidOperationException($"avcodec_send_frame failed: {sendRet} ({GetFFmpegErrorMessage(sendRet)})");

            while (ffmpeg.avcodec_receive_packet(aacCtx, audioOutPkt) == 0)
            {
                audioOutPkt->stream_index = outAudioStream->index;
                ffmpeg.av_packet_rescale_ts(audioOutPkt, aacCtx->time_base, outAudioStream->time_base);
                writeVideoBeforeAudio(outAudioStream, audioOutPkt, videoFeeder);
                int writeRet = ffmpeg.av_interleaved_write_frame(outCtx, audioOutPkt);
                if (writeRet < 0)
                    throw new InvalidOperationException($"av_interleaved_write_frame failed in sendAacFrame: {writeRet} ({GetFFmpegErrorMessage(writeRet)})");
                ffmpeg.av_packet_unref(audioOutPkt);
            }
        }

        private static void appendSample(
            float left,
            float right,
            float[,] pcmBuffer,
            ref int bufferedSamples,
            int frameSize,
            int outChannels,
            AVCodecContext* aacCtx,
            AVFormatContext* outCtx,
            AVStream* outAudioStream,
            AVFrame* aacFrame,
            AVPacket* audioOutPkt,
            ref long audioPts,
            VideoPacketFeeder videoFeeder,
            Action<long>? onAudioPtsProgress = null)
        {
            pcmBuffer[0, bufferedSamples] = left;
            pcmBuffer[1, bufferedSamples] = right;
            bufferedSamples++;

            if (bufferedSamples == frameSize)
            {
                sendAacFrame(aacCtx, outCtx, outAudioStream, aacFrame, audioOutPkt, pcmBuffer, frameSize, frameSize, outChannels, ref audioPts, videoFeeder, onAudioPtsProgress);
                bufferedSamples = 0;
            }
        }
    }

    /// <summary>
    /// Writes live H.264 video packets into a temporary MP4 file in real-time.
    /// Video packets are queued and written asynchronously to avoid blocking render threads with disk I/O.
    /// </summary>
    public sealed unsafe class FFmpegMp4Writer : IDisposable
    {
        private AVFormatContext* outCtx;
        private AVStream* videoStream;
        private AVPacket* pkt;
        private AVRational inputTimeBase;
        private bool isDisposed;

        private readonly Channel<QueuedVideoPacket> writeChannel;
        private readonly Task writeTask;

        private readonly struct QueuedVideoPacket
        {
            public readonly byte[] Data;
            public readonly int Length;
            public readonly long FrameIndex;
            public readonly bool IsKeyframe;

            public QueuedVideoPacket(byte[] data, int length, long frameIndex, bool isKeyframe)
            {
                Data = data;
                Length = length;
                FrameIndex = frameIndex;
                IsKeyframe = isKeyframe;
            }
        }

        public FFmpegMp4Writer(string outputPath, int width, int height, int fps, string? customFFmpegPath = null, IReadOnlyDictionary<string, string>? metadata = null)
            : this(outputPath, width, height, fps, AVCodecID.AV_CODEC_ID_H264, customFFmpegPath, metadata)
        {
        }

        public FFmpegMp4Writer(string outputPath, int width, int height, int fps, AVCodecID codecId, string? customFFmpegPath = null, IReadOnlyDictionary<string, string>? metadata = null)
        {
            if (!FFmpegMp4Muxer.EnsureInitialized(customFFmpegPath))
                throw new InvalidOperationException("Failed to initialize in-process FFmpeg native libraries.");

            string dir = Path.GetDirectoryName(outputPath) ?? string.Empty;
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            if (File.Exists(outputPath))
                File.Delete(outputPath);

            AVFormatContext* ctx = null;
            int res = ffmpeg.avformat_alloc_output_context2(&ctx, null, "mp4", outputPath);
            if (res < 0 || ctx == null)
                throw new InvalidOperationException($"avformat_alloc_output_context2 failed: {res} ({FFmpegMp4Muxer.GetFFmpegErrorMessage(res)})");

            outCtx = ctx;

            inputTimeBase = new AVRational { num = 1, den = fps };

            videoStream = ffmpeg.avformat_new_stream(outCtx, null);

            if (videoStream == null)
            {
                ffmpeg.avformat_free_context(outCtx);
                outCtx = null;
                throw new InvalidOperationException("avformat_new_stream failed for video stream.");
            }

            videoStream->codecpar->codec_type = AVMediaType.AVMEDIA_TYPE_VIDEO;
            videoStream->codecpar->codec_id = codecId;
            videoStream->codecpar->width = width;
            videoStream->codecpar->height = height;
            videoStream->codecpar->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            videoStream->codecpar->color_space = AVColorSpace.AVCOL_SPC_BT709;
            videoStream->codecpar->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
            videoStream->codecpar->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
            videoStream->time_base = inputTimeBase;
            videoStream->r_frame_rate = new AVRational { num = fps, den = 1 };
            videoStream->avg_frame_rate = new AVRational { num = fps, den = 1 };

            res = ffmpeg.avio_open(&outCtx->pb, outputPath, ffmpeg.AVIO_FLAG_WRITE);

            if (res < 0)
            {
                ffmpeg.avformat_free_context(outCtx);
                outCtx = null;
                throw new InvalidOperationException($"avio_open failed on '{outputPath}': {res} ({FFmpegMp4Muxer.GetFFmpegErrorMessage(res)})");
            }

            FFmpegMp4Muxer.ApplyMetadata(outCtx, metadata);

            res = ffmpeg.avformat_write_header(outCtx, null);

            if (res < 0)
            {
                ffmpeg.avio_closep(&outCtx->pb);
                ffmpeg.avformat_free_context(outCtx);
                outCtx = null;
                throw new InvalidOperationException($"avformat_write_header failed: {res} ({FFmpegMp4Muxer.GetFFmpegErrorMessage(res)})");
            }

            pkt = ffmpeg.av_packet_alloc();

            if (pkt == null)
            {
                ffmpeg.avio_closep(&outCtx->pb);
                ffmpeg.avformat_free_context(outCtx);
                outCtx = null;
                throw new InvalidOperationException("av_packet_alloc failed.");
            }

            writeChannel = Channel.CreateBounded<QueuedVideoPacket>(new BoundedChannelOptions(2048)
            {
                SingleWriter = true,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });

            writeTask = Task.Run(processWriteQueue);
        }

        public void WriteVideoPacket(ReadOnlySpan<byte> naluData, long frameIndex, bool isKeyframe)
        {
            if (isDisposed || outCtx == null || naluData.IsEmpty)
                return;

            byte[] rented = ArrayPool<byte>.Shared.Rent(naluData.Length);
            naluData.CopyTo(rented);
            var packet = new QueuedVideoPacket(rented, naluData.Length, frameIndex, isKeyframe);

            if (!writeChannel.Writer.TryWrite(packet))
            {
                writeChannel.Writer.WriteAsync(packet).AsTask().GetAwaiter().GetResult();
            }
        }

        private void processWriteQueue()
        {
            var reader = writeChannel.Reader;

            try
            {
                while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                {
                    while (reader.TryRead(out var packet))
                    {
                        try
                        {
                            if (outCtx != null && pkt != null)
                            {
                                fixed (byte* pData = packet.Data)
                                {
                                    pkt->data = pData;
                                    pkt->size = packet.Length;
                                    pkt->pts = packet.FrameIndex;
                                    pkt->dts = packet.FrameIndex;
                                    pkt->duration = 1;
                                    pkt->stream_index = videoStream->index;
                                    pkt->flags = packet.IsKeyframe ? ffmpeg.AV_PKT_FLAG_KEY : 0;

                                    ffmpeg.av_packet_rescale_ts(pkt, inputTimeBase, videoStream->time_base);
                                    int ret = ffmpeg.av_write_frame(outCtx, pkt);

                                    if (ret < 0)
                                    {
                                        Logger.Log($"Replayer FFmpegWriter: av_write_frame failed: {ret} ({FFmpegMp4Muxer.GetFFmpegErrorMessage(ret)})",
                                            LoggingTarget.Runtime, LogLevel.Error);
                                    }

                                    ffmpeg.av_packet_unref(pkt);
                                }
                            }
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(packet.Data);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer FFmpegWriter: Worker exception in processWriteQueue: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        ~FFmpegMp4Writer()
        {
            Dispose(false);
        }

        private void Dispose(bool disposing)
        {
            if (isDisposed)
                return;

            isDisposed = true;

            if (disposing)
            {
                try
                {
                    writeChannel.Writer.Complete();
                    writeTask.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer FFmpegWriter: Error waiting for write queue completion: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                }

                if (outCtx != null)
                {
                    try
                    {
                        int trailerRet = ffmpeg.av_write_trailer(outCtx);

                        if (trailerRet < 0)
                        {
                            Logger.Log($"Replayer FFmpegWriter: av_write_trailer returned {trailerRet} ({FFmpegMp4Muxer.GetFFmpegErrorMessage(trailerRet)})",
                                LoggingTarget.Runtime, LogLevel.Debug);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer FFmpegWriter: Error writing trailer: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                    }
                }
            }

            // Drain any remaining rented buffers from write channel
            while (writeChannel.Reader.TryRead(out var packet))
            {
                ArrayPool<byte>.Shared.Return(packet.Data);
            }

            if (pkt != null)
            {
                fixed (AVPacket** ppPkt = &pkt)
                    ffmpeg.av_packet_free(ppPkt);
                pkt = null;
            }

            if (outCtx != null)
            {
                if (outCtx->pb != null)
                {
                    try
                    {
                        ffmpeg.avio_closep(&outCtx->pb);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer FFmpegWriter: Error closing avio: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                    }
                }

                ffmpeg.avformat_free_context(outCtx);
                outCtx = null;
            }
        }
    }
}

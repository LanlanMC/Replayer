using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using ManagedBass;
using osu.Framework.Audio.Sample;
using osu.Framework.Logging;

namespace osu.Game.Rulesets.Replayer.Audio
{
    public class CachedSampleData
    {
        public int SampleRate { get; set; } = 44100;
        public int Channels { get; set; } = 2;
        public int BitsPerSample { get; set; } = 16;
        public bool IsFloat { get; set; }
        public byte[] PcmBytes { get; set; } = Array.Empty<byte>();
    }

    public struct HitsoundEvent
    {
        public int SampleId;
        public CachedSampleData? SampleData;
        public double TimeMs;
        public float Volume;
        public float Balance;
        public float Frequency;
        public bool IsLooping;
        public bool IsStop;
        public long ChannelToken;
    }

    /// <summary>
    /// Collects hitsound triggers directly from BASS sample channels during offline video rendering,
    /// capturing exact BASS volume, pan, and PCM data without playing to physical audio devices.
    /// </summary>
    public static class OfflineHitsoundCollector
    {
        private static readonly ConcurrentDictionary<int, CachedSampleData> sample_cache = new();
        private static readonly Lock sample_load_lock = new Lock();
        private static List<HitsoundEvent> events = new(1024);
        private static readonly object events_lock = new();

        private static Func<object, int>? sample_id_getter;
        private static volatile bool isCollecting;

        public static bool IsCollecting => isCollecting;

        public static double CurrentTime { get; set; }
        public static double StartCaptureTime { get; private set; }
        public static double PlaybackRate { get; private set; } = 1.0;

        static OfflineHitsoundCollector()
        {
            initReflection();
        }

        private static void initReflection()
        {
            try
            {
                var sampleChannelBassType = typeof(SampleChannel).Assembly.GetType("osu.Framework.Audio.Sample.SampleChannelBass");
                var sampleBassType = typeof(SampleChannel).Assembly.GetType("osu.Framework.Audio.Sample.SampleBass");

                if (sampleChannelBassType != null && sampleBassType != null)
                {
                    var sampleField = sampleChannelBassType.GetField("sample", BindingFlags.Instance | BindingFlags.NonPublic);
                    var sampleIdProp = sampleBassType.GetProperty("SampleId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                    if (sampleField != null && sampleIdProp != null && sampleIdProp.PropertyType == typeof(int))
                    {
                        var channelParam = Expression.Parameter(typeof(object), "channel");
                        var isSampleChannelBass = Expression.TypeIs(channelParam, sampleChannelBassType);
                        var castedChannel = Expression.Convert(channelParam, sampleChannelBassType);
                        Expression sampleExpr = Expression.Field(castedChannel, sampleField);
                        if (sampleField.FieldType != sampleBassType)
                            sampleExpr = Expression.Convert(sampleExpr, sampleBassType);

                        var sampleVar = Expression.Variable(sampleBassType, "sample");
                        var assignSample = Expression.Assign(sampleVar, sampleExpr);
                        var notNull = Expression.NotEqual(sampleVar, Expression.Constant(null, sampleBassType));
                        var sampleIdExpr = Expression.Property(sampleVar, sampleIdProp);

                        var body = Expression.Condition(
                            isSampleChannelBass,
                            Expression.Block(
                                new[] { sampleVar },
                                assignSample,
                                Expression.Condition(notNull, sampleIdExpr, Expression.Constant(0))
                            ),
                            Expression.Constant(0)
                        );

                        sample_id_getter = Expression.Lambda<Func<object, int>>(body, channelParam).Compile();
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to initialize reflection for OfflineHitsoundCollector: {ex.Message}",
                    LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public static void Start(double startCaptureTime, double playbackRate)
        {
            ClearCache();

            lock (events_lock)
            {
                events.Clear();
                CurrentTime = startCaptureTime;
                StartCaptureTime = startCaptureTime;
                PlaybackRate = playbackRate > 0 ? playbackRate : 1.0;
                isCollecting = true;
            }

            Logger.Log($"Replayer: OfflineHitsoundCollector started (startCaptureTime={startCaptureTime:N0}ms, rate={playbackRate:N2})",
                LoggingTarget.Runtime, LogLevel.Debug);
        }

        public static IReadOnlyList<HitsoundEvent> Stop()
        {
            List<HitsoundEvent> list;

            lock (events_lock)
            {
                isCollecting = false;
                list = events;
                events = new List<HitsoundEvent>(1024);
            }

            ClearCache();

            Logger.Log($"Replayer: OfflineHitsoundCollector stopped. Collected {list.Count} hitsound events.",
                LoggingTarget.Runtime, LogLevel.Debug);
            return list;
        }

        public static void OnChannelPlay(object channel, bool restart)
        {
            if (!IsCollecting)
                return;

            try
            {
                if (channel is not SampleChannel sampleChannel)
                    return;

                int sampleId = getSampleId(channel);
                if (sampleId == 0)
                    return;

                var data = getOrLoadSampleData(sampleId);
                if (data == null || data.PcmBytes.Length == 0)
                    return;

                float vol = (float)Math.Clamp(sampleChannel.AggregateVolume.Value, 0.0, 1.0);
                float pan = (float)Math.Clamp(sampleChannel.AggregateBalance.Value, -1.0, 1.0);
                float freq = (float)Math.Max(0.1, sampleChannel.AggregateFrequency.Value);
                bool looping = sampleChannel.Looping;
                long token = sampleChannel.GetHashCode();

                var evt = new HitsoundEvent
                {
                    SampleId = sampleId,
                    SampleData = data,
                    TimeMs = CurrentTime,
                    Volume = vol,
                    Balance = pan,
                    Frequency = freq,
                    IsLooping = looping,
                    IsStop = false,
                    ChannelToken = token
                };

                lock (events_lock)
                {
                    events.Add(evt);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Error in OnChannelPlay: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public static void OnChannelPause(object channel)
        {
            if (!IsCollecting)
                return;

            try
            {
                if (channel is not SampleChannel sampleChannel)
                    return;

                if (!sampleChannel.Looping)
                    return;

                long token = sampleChannel.GetHashCode();

                var evt = new HitsoundEvent
                {
                    SampleId = 0,
                    SampleData = null,
                    TimeMs = CurrentTime,
                    Volume = 0,
                    Balance = 0,
                    Frequency = 1,
                    IsLooping = true,
                    IsStop = true,
                    ChannelToken = token
                };

                lock (events_lock)
                {
                    events.Add(evt);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Error in OnChannelPause: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        internal static int getSampleId(object? channel)
        {
            if (channel == null || sample_id_getter == null)
                return 0;

            try
            {
                return sample_id_getter(channel);
            }
            catch
            {
                return 0;
            }
        }

        private static CachedSampleData? getOrLoadSampleData(int sampleId)
        {
            if (sample_cache.TryGetValue(sampleId, out var existing))
                return existing;

            lock (sample_load_lock)
            {
                if (sample_cache.TryGetValue(sampleId, out existing))
                    return existing;

                try
                {
                    var info = new SampleInfo();

                    if (Bass.SampleGetInfo(sampleId, info) && info.Length > 0)
                    {
                        byte[] pcm = new byte[info.Length];

                        if (Bass.SampleGetData(sampleId, pcm))
                        {
                            bool isFloat = (info.Flags & BassFlags.Float) != 0;
                            bool isByte = (info.Flags & BassFlags.Byte) != 0;

                            var data = new CachedSampleData
                            {
                                SampleRate = info.Frequency > 0 ? info.Frequency : 44100,
                                Channels = info.Channels > 0 ? info.Channels : 2,
                                IsFloat = isFloat,
                                BitsPerSample = isFloat ? 32 : isByte ? 8 : 16,
                                PcmBytes = pcm
                            };

                            sample_cache.TryAdd(sampleId, data);
                            return data;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Failed to get BASS sample data for sample {sampleId}: {ex.Message}",
                        LoggingTarget.Runtime, LogLevel.Debug);
                }

                return null;
            }
        }

        public static void ClearCache()
        {
            lock (sample_load_lock)
                sample_cache.Clear();
        }
    }
}

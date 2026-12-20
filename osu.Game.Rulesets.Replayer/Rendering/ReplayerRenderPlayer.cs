using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Configuration;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.UserInterface;
using osu.Game.Input.Bindings;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Replayer.Audio;
using osu.Game.Rulesets.Replayer.Configuration;
using osu.Game.Rulesets.Replayer.Encoder;
using osu.Game.Rulesets.Replayer.Encoder.FFmpeg;
using osu.Game.Rulesets.Replayer.Encoder.Mft;
using osu.Game.Rulesets.Replayer.Encoder.Nvenc;
using osu.Game.Rulesets.Replayer.Patches;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Screens.Backgrounds;
using osu.Game.Screens.Play;
using osu.Game.Screens.Play.HUD;
using osu.Game.Skinning;
using osuTK;
using SharpGen.Runtime;
using Veldrid;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using AVCodecID = FFmpeg.AutoGen.AVCodecID;
using GraphicsBackend = Veldrid.GraphicsBackend;
using ID3D11Device = Vortice.Direct3D11.ID3D11Device;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    public partial class ReplayerRenderPlayer : ReplayPlayer, IKeyBindingHandler<GlobalAction>
    {
        internal static readonly Func<Renderer, GraphicsDevice?>? GetVeldridDevice = createVeldridDeviceAccessor();
        internal static readonly Func<object, ID3D11Texture2D?>? GetDeviceTexture = createDeviceTextureAccessor();

        private static readonly FieldInfo? game_fps_counter_field = typeof(OsuGame).GetField("fpsCounter", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? game_osd_field = typeof(OsuGame).GetField("onScreenDisplay", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? game_overlay_content_field = typeof(Framework.Game).GetField("overlayContent", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? hud_main_components_field = typeof(HUDOverlay).GetField("mainComponents", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? hud_ruleset_components_field = typeof(HUDOverlay).GetField("rulesetComponents", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? hud_hide_targets_field = typeof(HUDOverlay).GetField("hideTargets", BindingFlags.Instance | BindingFlags.NonPublic);

        private static Func<Renderer, GraphicsDevice?>? createVeldridDeviceAccessor()
        {
            try
            {
                var asm = typeof(Renderer).Assembly;
                // Support both standard VeldridRenderer and DeferredRenderer (Direct3D 11 Experimental) via IVeldridRenderer
                var veldridInterfaceType = asm.GetType("osu.Framework.Graphics.Veldrid.IVeldridRenderer")
                                           ?? asm.GetType("osu.Framework.Graphics.Veldrid.VeldridRenderer");
                var prop = veldridInterfaceType?.GetProperty("Device", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

                if (veldridInterfaceType != null && prop != null)
                {
                    var param = Expression.Parameter(typeof(Renderer), "renderer");
                    var isVeldrid = Expression.TypeIs(param, veldridInterfaceType);
                    var castParam = Expression.Convert(param, veldridInterfaceType);
                    var propAccess = Expression.Property(castParam, prop);
                    var nullConst = Expression.Constant(null, typeof(GraphicsDevice));
                    var condition = Expression.Condition(isVeldrid, propAccess, nullConst);
                    var lambda = Expression.Lambda<Func<Renderer, GraphicsDevice?>>(condition, param);
                    return lambda.Compile();
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to create Veldrid Device accessor: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
            }

            return null;
        }

        private static Func<object, ID3D11Texture2D?>? createDeviceTextureAccessor()
        {
            try
            {
                var asm = typeof(GraphicsDevice).Assembly;
                var texType = asm.GetType("Veldrid.D3D11.D3D11Texture");
                var prop = texType?.GetProperty("DeviceTexture", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

                if (texType != null && prop != null)
                {
                    var param = Expression.Parameter(typeof(object), "obj");
                    var castParam = Expression.Convert(param, texType);
                    var propAccess = Expression.Property(castParam, prop);
                    var castResult = Expression.TypeAs(propAccess, typeof(ID3D11Texture2D));
                    var lambda = Expression.Lambda<Func<object, ID3D11Texture2D?>>(castResult, param);
                    return lambda.Compile();
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to create DeviceTexture accessor: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
            }

            return null;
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

        private readonly ReplayRenderSession session;
        private readonly RenderPass pass;
        private readonly VideoEncoderOptions options;
        private IVideoEncoder? videoEncoder;
        private FFmpegMp4Writer? mp4Writer;
        private ReplayerGameplayClockContainer? offlineClockContainer;
        private OfflineFramedClock? cursorVideoClock;
        private AudioRecorder? audioRecorder;
        private double? completionTargetTime;
        private bool hasCompleted;
        private bool hasExited;
        private bool hasInitializedCaptureTime;
        private bool showHud;
        private bool hudReady;
        private long? hudWaitStartTimestamp;
        private volatile bool framePendingCapture;
        private volatile int totalFramesSent;
        private bool isRecording;
        private double startCaptureTime;
        private double currentTargetFrameTime;
        private int lastSteppedFrameIndex = -1;
        private ExecutionMode? originalExecutionMode;
        private FrameSync? originalFrameSync;
        private double? originalMaximumInactiveHz;
        private FrameIndicator? frameIndicator;
        private StreamWriter? debugLogWriter;
        private RenderInputBlocker? inputBlocker;
        private BackgroundScreenBeatmap? currentBackground;

        private struct HiddenDrawableState
        {
            public Drawable Drawable;
            public float OriginalAlpha;
            public bool OriginalAlwaysPresent;
        }

        private readonly List<HiddenDrawableState> hiddenFpsDrawables = new List<HiddenDrawableState>();

        public override bool CursorVisible => false;
        protected override OverlayActivation InitialOverlayActivationMode => OverlayActivation.Disabled;
        protected override bool PauseOnFocusLost => false;

        public ReplayerRenderPlayer(Score score, VideoEncoderOptions options)
            : this(new ReplayRenderSession(score, null!, options), RenderPass.Video)
        {
        }

        public ReplayerRenderPlayer(ReplayRenderSession session, RenderPass pass)
            : base(session.Score, new PlayerConfiguration
            {
                AllowPause = false,
                ShowResults = false,
                AllowRestart = false,
                AllowUserInteraction = false,
                ShowLeaderboard = false,
                ShowFailingOverlay = false,
                AllowSkipping = !session.Options.SkipIntro,
                AutomaticallySkipIntro = false
            })
        {
            this.session = session;
            this.pass = pass;
            options = session.Options;
        }

        [Resolved]
        private GameHost host { get; set; } = null!;

        [Resolved]
        private AudioManager audioManager { get; set; } = null!;

        [Resolved]
        private INotificationOverlay? notificationOverlay { get; set; }

        [Resolved]
        private FrameworkConfigManager? frameworkConfig { get; set; }

        [Resolved(canBeNull: true)]
        private OsuGame? game { get; set; }

        [Resolved(canBeNull: true)]
        private OnScreenDisplay? onScreenDisplay { get; set; }

        protected override GameplayClockContainer CreateGameplayClockContainer(WorkingBeatmap beatmap, double gameplayStart)
        {
            if (pass == RenderPass.Video)
            {
                offlineClockContainer = new ReplayerGameplayClockContainer(beatmap, gameplayStart);
                return offlineClockContainer;
            }

            return base.CreateGameplayClockContainer(beatmap, gameplayStart);
        }

        protected override IReadOnlyDependencyContainer CreateChildDependencies(IReadOnlyDependencyContainer parent)
        {
            var dependencies = new DependencyContainer(base.CreateChildDependencies(parent));

            if (pass == RenderPass.Video && (session.RequiresSecondPassForAudio || options.VideoOnly))
            {
                dependencies.CacheAs<ISamplePlaybackDisabler>(MuteSamplePlaybackDisabler.Instance);
            }
            else
            {
                dependencies.CacheAs<ISamplePlaybackDisabler>(RenderSamplePlaybackDisabler.Instance);
            }

            return dependencies;
        }

        public override void OnEntering(ScreenTransitionEvent e)
        {
            base.OnEntering(e);

            FinishTransforms(false);
            Alpha = 1f;
            Scale = Vector2.One;

            if (GameplayClockContainer != null)
            {
                GameplayClockContainer.FinishTransforms(false);
                GameplayClockContainer.Alpha = 1f;
            }

            showHud = ReplayerConfig.Get(ReplayerSetting.ShowHUD, true);
            prepareHud(HUDOverlay, showHud);

            applyVisualSettings(true);
            hideFpsDisplay();
        }

        protected override bool CheckModsAllowFailure()
        {
            return false;
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            if (!LoadedBeatmapSuccessfully)
                return;

            AddInternal(inputBlocker = new RenderInputBlocker(onAbortShortcutTriggered)
            {
                RelativeSizeAxes = Axes.Both,
                Depth = float.MinValue
            });

            ReplayOverlay?.Hide();

            if (ReplayOverlay != null)
            {
                ReplayOverlay.Alpha = 0;
                ReplayOverlay.AlwaysPresent = false;
                ReplayOverlay.Expire();
            }

            showHud = ReplayerConfig.Get(ReplayerSetting.ShowHUD, true);
            prepareHud(HUDOverlay, showHud);
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            hideFpsDisplay();

            OverlayActivationMode.Value = OverlayActivation.Disabled;

            if (ReplayOverlay != null)
            {
                ReplayOverlay.Hide();
                ReplayOverlay.Alpha = 0;
                ReplayOverlay.AlwaysPresent = false;
                ReplayOverlay.Expire();
            }

            showHud = ReplayerConfig.Get(ReplayerSetting.ShowHUD, true);
            prepareHud(HUDOverlay, showHud);

            IsBreakTime.BindValueChanged(_ => updateBackgroundDim());
            if (ScoreProcessor != null)
                ScoreProcessor.HasCompleted.BindValueChanged(_ => updateBackgroundDim());

            if (pass == RenderPass.Video)
            {
                originalMaximumInactiveHz = host.MaximumInactiveHz;
                host.MaximumInactiveHz = 0;

                var config = frameworkConfig ?? host.Dependencies.Get<FrameworkConfigManager>();

                if (config != null)
                {
                    originalExecutionMode = config.Get<ExecutionMode>(FrameworkSetting.ExecutionMode);
                    originalFrameSync = config.Get<FrameSync>(FrameworkSetting.FrameSync);

                    config.SetValue(FrameworkSetting.ExecutionMode, ExecutionMode.SingleThread);
                    config.SetValue(FrameworkSetting.FrameSync, FrameSync.Unlimited);
                    Logger.Log($"Replayer: Switched to SingleThread execution mode and Unlimited frame sync for deterministic video rendering", LoggingTarget.Runtime, LogLevel.Verbose);
                }

                if (options.Debug)
                {
                    frameIndicator = new FrameIndicator(options.FPS);
                    AddInternal(frameIndicator);

                    if (!string.IsNullOrEmpty(options.OutputPath))
                    {
                        try
                        {
                            string logPath = Path.ChangeExtension(options.OutputPath, ".log");
                            string? dir = Path.GetDirectoryName(logPath);

                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                                Directory.CreateDirectory(dir);

                            debugLogWriter = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
                            {
                                AutoFlush = false
                            };
                            session.DebugLogWriter = debugLogWriter;
                            Logger.Log($"Replayer: Debug frame log enabled -> {logPath}", LoggingTarget.Runtime, LogLevel.Verbose);
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"Replayer: Failed to create debug frame log file: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                        }
                    }
                }

                if (HUDOverlay != null && offlineClockContainer != null)
                {
                    HUDOverlay.Clock = offlineClockContainer.BeatmapClock;
                    HUDOverlay.ProcessCustomClock = false;
                }

                cursorVideoClock = new OfflineFramedClock(new ManualClock(), 0);
                CursorTrailPatch.VideoClock = cursorVideoClock;

                ReplayerRuntime.Install("osu.Game.Rulesets.Replayer");
                FrameStabilityHelper.IsOfflineRendering = true;
                GameHostSwapPatch.OnBeforeSwap = onBeforeSwap;

                try
                {
                    var veldridDevice = host.Renderer is Renderer r && GetVeldridDevice != null ? GetVeldridDevice(r) : null;

                    if (veldridDevice == null || veldridDevice.BackendType != GraphicsBackend.Direct3D11)
                    {
                        string currentBackend = veldridDevice != null ? veldridDevice.BackendType.ToString() : host.Renderer?.GetType().Name ?? "Unknown";
                        throw new NotSupportedException(
                            $"Replayer zero-copy encoding requires Direct3D 11 renderer (current: {currentBackend}). Please switch your renderer in osu! graphics settings to 'Direct3D 11' or 'Direct3D 11 (Experimental)'.");
                    }

                    var info = veldridDevice.GetD3D11Info();
                    var d3d11Device = MarshallingHelpers.FromPointer<ID3D11Device>(info.Device)
                                      ?? throw new InvalidOperationException("Failed to obtain ID3D11Device pointer.");
                    var d3d11Context = d3d11Device.ImmediateContext;

                    var swapchainTex = veldridDevice.SwapchainFramebuffer.ColorTargets[0].Target;
                    if (GetDeviceTexture == null)
                        throw new InvalidOperationException("Could not obtain DeviceTexture accessor from Veldrid.");

                    var d3d11Tex = GetDeviceTexture(swapchainTex)
                                   ?? throw new InvalidOperationException("Failed to obtain ID3D11Texture2D from Veldrid swapchain.");
                    var desc = d3d11Tex.Description;

                    int fps = Math.Max(1, options.FPS);
                    options.Width = desc.Width;
                    options.Height = desc.Height;

                    // Build prioritized fallback candidate codecs
                    var candidates = new List<(string Name, Guid Guid, AVCodecID CodecId)>();

                    bool requestedAv1 = options.EncoderType is ReplayerEncoderType.NvencAv1 or ReplayerEncoderType.AmfAv1 or ReplayerEncoderType.QsvAv1;
                    bool requestedHevc = options.EncoderType is ReplayerEncoderType.NvencHevc or ReplayerEncoderType.AmfHevc or ReplayerEncoderType.QsvHevc;

                    if (requestedAv1)
                    {
                        candidates.Add(("AV1", HardwareEncoderDetector.GUID_AV1, AVCodecID.AV_CODEC_ID_AV1));
                        candidates.Add(("HEVC", HardwareEncoderDetector.GUID_HEVC, AVCodecID.AV_CODEC_ID_HEVC));
                        candidates.Add(("H.264", VideoFormatGuids.H264, AVCodecID.AV_CODEC_ID_H264));
                    }
                    else if (requestedHevc)
                    {
                        candidates.Add(("HEVC", HardwareEncoderDetector.GUID_HEVC, AVCodecID.AV_CODEC_ID_HEVC));
                        candidates.Add(("H.264", VideoFormatGuids.H264, AVCodecID.AV_CODEC_ID_H264));
                    }
                    else
                    {
                        candidates.Add(("H.264", VideoFormatGuids.H264, AVCodecID.AV_CODEC_ID_H264));
                    }

                    IVideoEncoder? createdEncoder = null;
                    FFmpegMp4Writer? createdWriter = null;
                    string? fallbackWarning = null;

                    string? preferredVendor = options.EncoderType switch
                    {
                        ReplayerEncoderType.AmfH264 or ReplayerEncoderType.AmfHevc or ReplayerEncoderType.AmfAv1 => "AMD",
                        ReplayerEncoderType.NvencH264 or ReplayerEncoderType.NvencHevc or ReplayerEncoderType.NvencAv1 => "NVIDIA",
                        ReplayerEncoderType.QsvH264 or ReplayerEncoderType.QsvHevc or ReplayerEncoderType.QsvAv1 => "INTEL",
                        _ => null
                    };

                    for (int i = 0; i < candidates.Count; i++)
                    {
                        var candidate = candidates[i];
                        FFmpegMp4Writer? writer = null;

                        try
                        {
                            writer = new FFmpegMp4Writer(session.TempVideoPath, desc.Width, desc.Height, fps, candidate.CodecId, options.FFmpegPath, options.Metadata);

                            // Primary: Windows Media Foundation (MFT) hardware encoder for universal N/A/I GPU support
                            try
                            {
                                createdEncoder = new MftD3D11Encoder(
                                    d3d11Device,
                                    d3d11Context,
                                    (uint)desc.Width,
                                    (uint)desc.Height,
                                    fps,
                                    options.CRF,
                                    candidate.Guid,
                                    (naluSpan, frameIdx, isKey) =>
                                    {
                                        writer.WriteVideoPacket(naluSpan, frameIdx, isKey);
                                    },
                                    preferredVendor
                                );
                            }
                            catch (Exception mftEx)
                            {
                                Logger.Log($"Replayer: MFT encoder initialization note for {candidate.Name}: {mftEx.Message}", LoggingTarget.Runtime, LogLevel.Debug);

                                if (preferredVendor == "NVIDIA" || getDeviceVendor(d3d11Device) == "NVIDIA")
                                {
                                    // Secondary fallback: native NVENC
                                    Guid nvencGuid = candidate.CodecId switch
                                    {
                                        AVCodecID.AV_CODEC_ID_HEVC => NvencNative.NV_ENC_CODEC_HEVC_GUID,
                                        AVCodecID.AV_CODEC_ID_AV1 => NvencNative.NV_ENC_CODEC_AV1_GUID,
                                        _ => NvencNative.NV_ENC_CODEC_H264_GUID
                                    };

                                    createdEncoder = new NvencD3D11Encoder(
                                        d3d11Device,
                                        d3d11Context,
                                        (uint)desc.Width,
                                        (uint)desc.Height,
                                        fps,
                                        options.CRF,
                                        desc.Format,
                                        (naluSpan, frameIdx, isKey) =>
                                        {
                                            writer.WriteVideoPacket(naluSpan, frameIdx, isKey);
                                        },
                                        nvencGuid
                                    );
                                }
                                else
                                {
                                    throw;
                                }
                            }

                            createdWriter = writer;

                            if (i > 0)
                            {
                                fallbackWarning = $"显卡硬件不支持所选编码格式，已自动降级为 {candidate.Name}。";
                                Logger.Log($"Replayer: Hardware fallback triggered -> {candidate.Name}", LoggingTarget.Runtime, LogLevel.Important);
                            }

                            break;
                        }
                        catch (Exception candEx)
                        {
                            Logger.Log($"Replayer: Candidate {candidate.Name} failed: {candEx.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                            writer?.Dispose();
                            createdWriter?.Dispose();
                            createdWriter = null;
                            createdEncoder?.Dispose();
                            createdEncoder = null;
                        }
                    }

                    if (createdEncoder == null || createdWriter == null)
                        throw new NotSupportedException("No compatible hardware video encoder (MFT / NVENC) could be initialized.");

                    videoEncoder = createdEncoder;
                    mp4Writer = createdWriter;

                    if (!string.IsNullOrEmpty(fallbackWarning))
                    {
                        Schedule(() =>
                        {
                            notificationOverlay?.Post(new SimpleNotification
                            {
                                Text = fallbackWarning
                            });
                        });
                    }

                    isRecording = true;
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Failed to initialize hardware zero-copy encoder: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                    Schedule(() =>
                    {
                        notificationOverlay?.Post(new SimpleErrorNotification
                        {
                            Text = $"Hardware encoder initialization error: {ex.Message}"
                        });
                    });
                    abortRender();
                }
            }
            else
            {
                isRecording = true;
            }
        }

        private void restoreExecutionMode()
        {
            if (originalMaximumInactiveHz != null)
            {
                host.MaximumInactiveHz = originalMaximumInactiveHz.Value;
                originalMaximumInactiveHz = null;
            }

            var config = frameworkConfig ?? host.Dependencies.Get<FrameworkConfigManager>();

            if (config != null)
            {
                if (originalExecutionMode != null)
                {
                    config.SetValue(FrameworkSetting.ExecutionMode, originalExecutionMode.Value);
                    Logger.Log($"Replayer: Restored execution mode to {originalExecutionMode.Value}", LoggingTarget.Runtime, LogLevel.Verbose);
                    originalExecutionMode = null;
                }

                if (originalFrameSync != null)
                {
                    config.SetValue(FrameworkSetting.FrameSync, originalFrameSync.Value);
                    Logger.Log($"Replayer: Restored frame sync to {originalFrameSync.Value}", LoggingTarget.Runtime, LogLevel.Verbose);
                    originalFrameSync = null;
                }
            }
        }

        private void onBeforeSwap(GameHost gameHost)
        {
            var encoder = videoEncoder;
            if (!isRecording || pass != RenderPass.Video || encoder == null)
                return;

            if (!framePendingCapture)
                return;

            try
            {
                var veldridDevice = gameHost.Renderer is Renderer r && GetVeldridDevice != null ? GetVeldridDevice(r) : null;
                var colorTargets = veldridDevice?.SwapchainFramebuffer?.ColorTargets;

                if (colorTargets != null && colorTargets.Count > 0 && GetDeviceTexture != null)
                {
                    var swapchainTex = colorTargets[0].Target;

                    if (swapchainTex != null)
                    {
                        var d3d11Tex = GetDeviceTexture(swapchainTex);

                        if (d3d11Tex != null)
                        {
                            encoder.EncodeFrame(d3d11Tex, totalFramesSent);

                            if (debugLogWriter != null)
                            {
                                double frameTime = frameIndicator != null ? frameIndicator.CurrentTime : currentTargetFrameTime;
                                debugLogWriter.WriteLine(frameTime.ToString("F1", CultureInfo.InvariantCulture));
                                if (totalFramesSent % 600 == 0)
                                    debugLogWriter.Flush();
                            }

                            totalFramesSent++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to encode frame {totalFramesSent}: {ex}", LoggingTarget.Runtime, LogLevel.Debug);
            }
            finally
            {
                framePendingCapture = false;
            }
        }

        protected override void StartGameplay()
        {
            if (options.SkipIntro && GameplayClockContainer is MasterGameplayClockContainer masterClock)
            {
                double skipTarget = masterClock.GameplayStartTime - MasterGameplayClockContainer.MINIMUM_SKIP_TIME;

                if (skipTarget > masterClock.StartTime)
                {
                    Logger.Log($"Replayer: Automatically skipping intro ({pass} pass) from {masterClock.StartTime:N0}ms to {skipTarget:N0}ms",
                        LoggingTarget.Runtime, LogLevel.Debug);
                    masterClock.Reset(skipTarget);
                }
            }

            base.StartGameplay();

            if (pass == RenderPass.Video)
            {
                try
                {
                    Beatmap.Value?.Track?.Stop();
                }
                catch { }
            }
            else
            {
                if (Beatmap.Value?.Track != null)
                {
                    Beatmap.Value.Track.Volume.Value = 1.0;
                }

                if (Math.Abs(options.AudioPlaybackRate - 1.0) > 0.001)
                {
                    bool hasTrackRateMod = (GameplayState?.Mods ?? session.Score.ScoreInfo.Mods)?
                        .OfType<IApplicableToTrack>().Any() == true;

                    if (!hasTrackRateMod && Math.Abs(GameplayClockContainer.Rate - options.AudioPlaybackRate) > 0.05)
                    {
                        var prop = options.AdjustPitch ? AdjustableProperty.Frequency : AdjustableProperty.Tempo;
                        GameplayClockContainer.AdjustmentsFromMods.AddAdjustment(
                            prop,
                            new BindableDouble(options.AudioPlaybackRate));
                        Logger.Log($"Replayer: Forcing audio pass track rate to {options.AudioPlaybackRate:N2}x (fallback, prop={prop})",
                            LoggingTarget.Runtime, LogLevel.Debug);
                    }
                }
            }
        }

        public override bool UpdateSubTree()
        {
            if (!isRecording || pass != RenderPass.Video || !hasInitializedCaptureTime || hasCompleted)
                return base.UpdateSubTree();

            if (framePendingCapture)
            {
                offlineClockContainer?.Hold();
                cursorVideoClock?.Hold();
                return base.UpdateSubTree();
            }

            if (offlineClockContainer == null)
                return base.UpdateSubTree();

            // Sample current clock playback rate per frame (Audit 3.4)
            double currentPlaybackRate = offlineClockContainer.Rate;
            if (currentPlaybackRate <= 0)
                currentPlaybackRate = options.AudioPlaybackRate > 0 ? options.AudioPlaybackRate : 1.0;

            double videoFrameDurationMs = 1000.0 / Math.Max(1, options.FPS);
            double frameDurationMs = videoFrameDurationMs * currentPlaybackRate;

            while (lastSteppedFrameIndex < totalFramesSent)
            {
                currentTargetFrameTime += frameDurationMs;
                lastSteppedFrameIndex++;
            }

            double targetFrameTime = currentTargetFrameTime;
            double targetVideoTime = totalFramesSent * videoFrameDurationMs;

            double currentSimTime = offlineClockContainer.BeatmapClock.CurrentTime;

            if (currentSimTime >= targetFrameTime - 1e-5)
            {
                offlineClockContainer.Hold();
                cursorVideoClock?.Hold();
                frameIndicator?.UpdateFrame(totalFramesSent, targetFrameTime, frameDurationMs);
                framePendingCapture = true;
                return base.UpdateSubTree();
            }

            if (options.FPS >= 50)
            {
                // FrameStabilityContainer only needs sub-stepping if frame time > 20ms.
                // For >= 50 FPS recording, frame time <= 20ms, so 1 step is completely stable (Audit 2.1)
                offlineClockContainer.AdvanceTo(targetFrameTime);
                cursorVideoClock?.StepTo(targetVideoTime);

                OfflineHitsoundCollector.CurrentTime = targetFrameTime;

                if (!base.UpdateSubTree())
                    return false;
            }
            else
            {
                // For < 50 FPS, cap sub-step to 16ms to avoid exceeding FrameStabilityContainer threshold (Audit 2.1)
                const double max_sub_step_ms = 16.0;

                while (currentSimTime < targetFrameTime - 1e-5)
                {
                    double step = Math.Min(max_sub_step_ms, targetFrameTime - currentSimTime);
                    currentSimTime += step;

                    offlineClockContainer.AdvanceTo(currentSimTime);

                    double currentVideoTime = currentPlaybackRate > 0
                        ? (currentSimTime - startCaptureTime) / currentPlaybackRate
                        : targetVideoTime;

                    cursorVideoClock?.StepTo(currentVideoTime);

                    OfflineHitsoundCollector.CurrentTime = currentSimTime;

                    if (!base.UpdateSubTree())
                        return false;

                    if (hasCompleted)
                        return true;
                }

                cursorVideoClock?.StepTo(targetVideoTime);
            }

            // Redundant offlineClockContainer.AdvanceTo(targetFrameTime) removed! (Audit 2.7)

            frameIndicator?.UpdateFrame(totalFramesSent, targetFrameTime, frameDurationMs);
            framePendingCapture = true;

            return true;
        }

        protected override void Update()
        {
            if (hiddenFpsDrawables.Count > 0)
            {
                for (int i = 0; i < hiddenFpsDrawables.Count; i++)
                {
                    var d = hiddenFpsDrawables[i].Drawable;

                    if (d.Alpha > 0)
                    {
                        d.ClearTransforms();
                        d.Alpha = 0;
                    }
                }
            }

            if (!isRecording || !LoadedBeatmapSuccessfully || GameplayClockContainer == null)
            {
                base.Update();
                return;
            }

            if (pass == RenderPass.Video && offlineClockContainer != null && !offlineClockContainer.IsOffline)
            {
                startCaptureTime = offlineClockContainer.StartTime;
                options.StartCaptureTime = startCaptureTime;
                totalFramesSent = 0;
                offlineClockContainer.SwitchToOffline(startCaptureTime, options.AudioPlaybackRate);
                cursorVideoClock?.SeekTo(0);

                if (DimmableStoryboard != null)
                {
                    DimmableStoryboard.Clock = offlineClockContainer.BeatmapClock;
                    DimmableStoryboard.ProcessCustomClock = false;
                }

                if (HUDOverlay != null)
                {
                    HUDOverlay.Clock = offlineClockContainer.BeatmapClock;
                    HUDOverlay.ProcessCustomClock = false;
                }
            }

            if (!hasInitializedCaptureTime)
            {
                if (showHud && !hudReady)
                {
                    hudWaitStartTimestamp ??= Stopwatch.GetTimestamp();

                    if (isHudReady(HUDOverlay) || Stopwatch.GetElapsedTime(hudWaitStartTimestamp.Value).TotalMilliseconds > 2000)
                    {
                        hudReady = true;
                        prepareHud(HUDOverlay, true);
                    }
                    else
                    {
                        offlineClockContainer?.Hold();
                        cursorVideoClock?.Hold();
                        base.Update();
                        return;
                    }
                }

                hasInitializedCaptureTime = true;
                currentTargetFrameTime = startCaptureTime;
                lastSteppedFrameIndex = 0;
                applyVisualSettings(true);

                if (pass == RenderPass.Video)
                {
                    if (DrawableRuleset?.FrameStableClock is FrameStabilityContainer fsc)
                        FrameStabilityHelper.ResetFrameStabilityContainer(fsc, startCaptureTime);

                    double initialFrameDurationMs = 1000.0 / Math.Max(1, options.FPS) * options.AudioPlaybackRate;
                    frameIndicator?.UpdateFrame(0, startCaptureTime, initialFrameDurationMs);
                    framePendingCapture = true;

                    if (!session.RequiresSecondPassForAudio && !options.VideoOnly)
                    {
                        OfflineHitsoundCollector.Start(startCaptureTime, options.AudioPlaybackRate);
                    }

                    Logger.Log($"Replayer: Switched to offline deterministic clock at {startCaptureTime:N0}ms, rate={options.AudioPlaybackRate:N2}",
                        LoggingTarget.Runtime, LogLevel.Verbose);
                }
                else if (pass == RenderPass.Audio)
                {
                    startCaptureTime = GameplayClockContainer.CurrentTime;
                    options.StartCaptureTime = startCaptureTime;
                    totalFramesSent = 0;

                    try
                    {
                        audioRecorder = new AudioRecorder(audioManager, session.TempAudioPath);
                        audioRecorder.Start();
                        Logger.Log($"Replayer: Audio recorder started for audio pass: {session.TempAudioPath}",
                            LoggingTarget.Runtime, LogLevel.Debug);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Failed to start audio recorder: {ex.Message}", LoggingTarget.Runtime,
                            LogLevel.Error);
                    }
                }

                base.Update();
                return;
            }

            if (pass == RenderPass.Video && !hasCompleted)
            {
                if (showHud && hudReady && HUDOverlay != null && HUDOverlay.Alpha < 1f)
                {
                    HUDOverlay.ClearTransforms();
                    HUDOverlay.Alpha = 1f;
                }
            }

            base.Update();

            double currentTime = GameplayClockContainer.CurrentTime;

            if (hasInitializedCaptureTime && !hasCompleted)
            {
                if (ScoreProcessor.HasCompleted.Value || GameplayState?.HasFailed == true || (completionTargetTime != null && currentTime >= completionTargetTime.Value))
                {
                    if (completionTargetTime == null)
                    {
                        updateBackgroundDim();

                        double lastHitObjectEndTime = GameplayState?.Beatmap?.HitObjects?.LastOrDefault()?.GetEndTime()
                                                      ?? Beatmap.Value?.Beatmap?.HitObjects?.LastOrDefault()
                                                                ?.GetEndTime()
                                                      ?? currentTime;
                        double trackLength = Beatmap.Value?.Track?.Length ?? 0;

                        double targetTime = lastHitObjectEndTime + 2500;
                        if (trackLength > 0 && targetTime > trackLength)
                            targetTime = trackLength;
                        if (targetTime < currentTime + 1000)
                            targetTime = currentTime + 1000;

                        completionTargetTime = targetTime;
                        Logger.Log(
                            $"Replayer: Score completed ({pass} pass). Finishing render at clock time {completionTargetTime:N0}ms (current: {currentTime:N0}ms)",
                            LoggingTarget.Runtime, LogLevel.Debug);
                    }

                    bool storyboardStillRunning = DimmableStoryboard?.ContentDisplayed == true &&
                                                  !DimmableStoryboard.HasStoryboardEnded.Value;

                    if (currentTime >= completionTargetTime.Value && !storyboardStillRunning)
                    {
                        if (options.RecordResultsScreen && GameplayState?.HasFailed != true)
                        {
                            transitionToResultsScreen();
                            return;
                        }

                        finishRender();
                        return;
                    }
                }

                if (pass == RenderPass.Audio && Beatmap.Value?.Track?.HasCompleted == true && currentTime > 0)
                {
                    if (options.RecordResultsScreen && GameplayState?.HasFailed != true)
                    {
                        // Wait for completionTargetTime to transition to results screen rather than finishing early
                    }
                    else
                    {
                        Logger.Log($"Replayer: Track finished playing (Audio pass). Completing pass.", LoggingTarget.Runtime,
                            LogLevel.Debug);
                        finishRender();
                        return;
                    }
                }
            }
        }

        private void transitionToResultsScreen()
        {
            if (hasCompleted)
                return;

            hasCompleted = true;
            isRecording = false;
            framePendingCapture = false;

            restoreVisualSettings();

            GameHostSwapPatch.ResetAndWait();

            var hitsoundEvents = OfflineHitsoundCollector.IsCollecting
                ? OfflineHitsoundCollector.Stop()
                : null;

            if (pass == RenderPass.Video && !session.RequiresSecondPassForAudio && !options.VideoOnly)
            {
                session.AudioSynthesisTask = Task.Run(() => synthesizeSinglePassAudio(hitsoundEvents));
            }

            int framesSent = totalFramesSent;
            session.GameplayFramesSent = totalFramesSent;

            ValidForResume = false;

            Schedule(() =>
            {
                var encoder = Interlocked.Exchange(ref videoEncoder, null);
                var writer = Interlocked.Exchange(ref mp4Writer, null);
                var recorder = Interlocked.Exchange(ref audioRecorder, null);
                var logWriter = Interlocked.Exchange(ref debugLogWriter, null);

                if (!hasExited && this.IsCurrentScreen())
                {
                    Logger.Log($"Replayer: Gameplay complete. Transitioning to results screen ({pass} pass, duration: {options.ResultsScreenDuration}s)",
                        LoggingTarget.Runtime, LogLevel.Debug);

                    var resultsScreen = new ReplayerResultsScreen(
                        session,
                        pass,
                        encoder,
                        writer,
                        recorder,
                        framesSent,
                        logWriter
                    );
                    this.Push(resultsScreen);
                }
                else
                {
                    try
                    {
                        logWriter?.Flush();
                        logWriter?.Dispose();
                    }
                    catch { }

                    session.CloseDebugLog();
                    OfflineHitsoundCollector.ClearCache();

                    if (encoder != null || writer != null || recorder != null)
                    {
                        var cleanupTask = Task.Run(() =>
                        {
                            try { encoder?.Dispose(); }
                            catch { }

                            try { writer?.Dispose(); }
                            catch { }

                            try { recorder?.Dispose(); }
                            catch { }
                        });
                        session.RegisterPendingCleanup(cleanupTask);
                    }
                }
            });
        }

        private void finishRender()
        {
            if (hasCompleted)
                return;

            hasCompleted = true;
            isRecording = false;
            framePendingCapture = false;

            closeDebugLog();

            restoreExecutionMode();
            restoreFpsDisplay();
            restoreVisualSettings();

            if (pass == RenderPass.Video)
            {
                FrameStabilityHelper.IsOfflineRendering = false;
                GameHostSwapPatch.ResetAndWait();

                var encoder = Interlocked.Exchange(ref videoEncoder, null);
                var writer = Interlocked.Exchange(ref mp4Writer, null);

                var hitsoundEvents = OfflineHitsoundCollector.IsCollecting
                    ? OfflineHitsoundCollector.Stop()
                    : null;

                var completionTask = Task.Run(() =>
                {
                    try
                    {
                        encoder?.Flush();
                        encoder?.Dispose();
                        writer?.Dispose();

                        synthesizeSinglePassAudio(hitsoundEvents);

                        session.VideoPassCompleted = true;
                        Logger.Log($"Replayer: Video pass completed. Temp video saved: {session.TempVideoPath}");
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Error during video encoding completion: {ex.Message}", LoggingTarget.Runtime,
                            LogLevel.Error);
                        session.Aborted = true;
                    }

                    Schedule(() =>
                    {
                        if (!hasExited && this.IsCurrentScreen())
                        {
                            hasExited = true;
                            this.Exit();
                        }
                    });
                });

                session.RegisterPendingCleanup(completionTask);
            }
            else
            {
                var recorder = Interlocked.Exchange(ref audioRecorder, null);

                var completionTask = Task.Run(async () =>
                {
                    try
                    {
                        if (recorder != null)
                        {
                            await recorder.StopAsync().ConfigureAwait(false);

                            if (recorder.BytesRecorded > 44)
                            {
                                session.AudioPassCompleted = true;
                                Logger.Log(
                                    $"Replayer: Audio pass completed. Temp audio saved: {session.TempAudioPath} ({recorder.BytesRecorded} bytes)",
                                    LoggingTarget.Runtime, LogLevel.Debug);
                            }

                            recorder.Dispose();
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Error stopping audio recorder: {ex.Message}", LoggingTarget.Runtime,
                            LogLevel.Error);
                        session.Aborted = true;
                    }

                    Schedule(() =>
                    {
                        if (!hasExited && this.IsCurrentScreen())
                        {
                            hasExited = true;
                            this.Exit();
                        }
                    });
                });

                session.RegisterPendingCleanup(completionTask);
            }
        }

        private void synthesizeSinglePassAudio(IReadOnlyList<HitsoundEvent>? hitsoundEvents)
        {
            if (session.RequiresSecondPassForAudio || options.VideoOnly)
                return;

            try
            {
                var extractionTask = session.AudioExtractionTask;

                if (extractionTask != null)
                {
                    try
                    {
                        extractionTask.GetAwaiter().GetResult();
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Background audio extraction task failed: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                    }
                }

                string? rawAudioPath = options.AudioFilePath;

                if (string.IsNullOrEmpty(rawAudioPath) || !File.Exists(rawAudioPath))
                {
                    rawAudioPath = ReplayRenderPipeline.ExtractBeatmapAudioTrack(session.WorkingBeatmap ?? Beatmap.Value);
                }

                if (string.IsNullOrEmpty(rawAudioPath) || !File.Exists(rawAudioPath))
                {
                    Logger.Log("Replayer: Could not locate beatmap audio track for offline audio synthesis.", LoggingTarget.Runtime, LogLevel.Error);
                    return;
                }

                string? decodedTrack = FastAudioTrackProcessor.Process(
                    rawAudioPath,
                    options.AudioPlaybackRate,
                    options.AdjustPitch,
                    options.StartCaptureTime);

                if (string.IsNullOrEmpty(decodedTrack) || !File.Exists(decodedTrack))
                {
                    Logger.Log("Replayer: FastAudioTrackProcessor failed to decode beatmap track.", LoggingTarget.Runtime, LogLevel.Error);
                    return;
                }

                if (hitsoundEvents != null && hitsoundEvents.Count > 0)
                {
                    bool ok = OfflineAudioMixer.MixHitsounds(
                        decodedTrack,
                        hitsoundEvents,
                        options.StartCaptureTime,
                        options.AudioPlaybackRate,
                        session.TempAudioPath);

                    if (ok && File.Exists(session.TempAudioPath))
                    {
                        session.AudioPassCompleted = true;
                        options.AudioPreprocessed = true;
                        options.AudioFilePath = session.TempAudioPath;
                        Logger.Log($"Replayer: Single-pass audio synthesis completed: {session.TempAudioPath}", LoggingTarget.Runtime, LogLevel.Debug);
                    }
                }
                else
                {
                    File.Copy(decodedTrack, session.TempAudioPath, true);
                    session.AudioPassCompleted = true;
                    options.AudioPreprocessed = true;
                    options.AudioFilePath = session.TempAudioPath;
                    Logger.Log($"Replayer: Single-pass track copied (no hitsounds): {session.TempAudioPath}", LoggingTarget.Runtime, LogLevel.Debug);
                }

                try { File.Delete(decodedTrack); }
                catch { }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Error during single-pass audio synthesis: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
            }
            finally
            {
                OfflineHitsoundCollector.ClearCache();
            }
        }

        private void abortRender(bool requestExit = true)
        {
            if (hasCompleted && !isRecording)
                return;

            if (OfflineHitsoundCollector.IsCollecting)
                OfflineHitsoundCollector.Stop();

            OfflineHitsoundCollector.ClearCache();
            closeDebugLog();

            session.Aborted = true;
            isRecording = false;
            hasCompleted = true;
            framePendingCapture = false;

            restoreExecutionMode();
            restoreFpsDisplay();
            restoreVisualSettings();
            FrameStabilityHelper.IsOfflineRendering = false;
            CursorTrailPatch.VideoClock = null;
            cursorVideoClock = null;

            detachAndDisposeResourcesAsync(deleteAbortedLog: true);

            if (requestExit && !hasExited)
                Schedule(() =>
                {
                    if (!hasExited && this.IsCurrentScreen())
                    {
                        hasExited = true;
                        this.Exit();
                    }
                });
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            hasExited = true;
            restoreExecutionMode();
            restoreFpsDisplay();
            restoreVisualSettings();
            FrameStabilityHelper.IsOfflineRendering = false;
            CursorTrailPatch.VideoClock = null;
            cursorVideoClock = null;
            abortRender(false);
            return base.OnExiting(e);
        }

        protected override void Dispose(bool isDisposing)
        {
            if (isDisposing)
            {
                if (OfflineHitsoundCollector.IsCollecting)
                    OfflineHitsoundCollector.Stop();

                OfflineHitsoundCollector.ClearCache();
                closeDebugLog();
                restoreExecutionMode();
                restoreFpsDisplay();
                restoreVisualSettings();
                FrameStabilityHelper.IsOfflineRendering = false;
                CursorTrailPatch.VideoClock = null;
                cursorVideoClock = null;
                abortRender(false);
                detachAndDisposeResourcesAsync();
            }

            base.Dispose(isDisposing);
        }

        private void detachAndDisposeResourcesAsync(bool deleteAbortedLog = false)
        {
            GameHostSwapPatch.ResetAndWait();

            var encoder = Interlocked.Exchange(ref videoEncoder, null);
            var writer = Interlocked.Exchange(ref mp4Writer, null);
            var recorder = Interlocked.Exchange(ref audioRecorder, null);

            string? logPathToDelete = deleteAbortedLog && options.Debug && !string.IsNullOrEmpty(options.OutputPath)
                ? Path.ChangeExtension(options.OutputPath, ".log")
                : null;

            if (encoder == null && writer == null && recorder == null && string.IsNullOrEmpty(logPathToDelete))
                return;

            var cleanupTask = Task.Run(() =>
            {
                if (!string.IsNullOrEmpty(logPathToDelete))
                {
                    try
                    {
                        if (File.Exists(logPathToDelete))
                            File.Delete(logPathToDelete);
                    }
                    catch { }
                }

                try { encoder?.Dispose(); }
                catch { }

                try { writer?.Dispose(); }
                catch { }

                try { recorder?.Dispose(); }
                catch { }
            });

            session.RegisterPendingCleanup(cleanupTask);
        }

        private void closeDebugLog()
        {
            try
            {
                debugLogWriter?.Flush();
                debugLogWriter?.Dispose();
            }
            catch
            {
            }
            finally
            {
                debugLogWriter = null;
                session.CloseDebugLog();
            }
        }

        private void onAbortShortcutTriggered()
        {
            Logger.Log("Replayer: Aborting render upon user request.");
            abortRender();
        }

        bool IKeyBindingHandler<GlobalAction>.OnPressed(KeyBindingPressEvent<GlobalAction> e)
        {
            if (e.Action == GlobalAction.Back)
            {
                inputBlocker?.BeginHold();
            }

            return true;
        }

        void IKeyBindingHandler<GlobalAction>.OnReleased(KeyBindingReleaseEvent<GlobalAction> e)
        {
            if (e.Action == GlobalAction.Back)
            {
                inputBlocker?.CancelHold();
            }
        }

        private class RenderSamplePlaybackDisabler : ISamplePlaybackDisabler
        {
            public static readonly RenderSamplePlaybackDisabler Instance = new RenderSamplePlaybackDisabler();
            private static readonly IBindable<bool> disabled_singleton = new Bindable<bool>(false);

            public IBindable<bool> SamplePlaybackDisabled => disabled_singleton;
        }

        private class MuteSamplePlaybackDisabler : ISamplePlaybackDisabler
        {
            public static readonly MuteSamplePlaybackDisabler Instance = new MuteSamplePlaybackDisabler();
            private static readonly IBindable<bool> disabled_singleton = new Bindable<bool>(true);

            public IBindable<bool> SamplePlaybackDisabled => disabled_singleton;
        }

        private static bool isHudReady(HUDOverlay? hud)
        {
            if (hud == null || !hud.IsLoaded)
                return false;

            try
            {
                if (hud_main_components_field?.GetValue(hud) is SkinnableContainer mainComp && !mainComp.ComponentsLoaded)
                    return false;

                if (hud_ruleset_components_field?.GetValue(hud) is SkinnableContainer rulesetComp && !rulesetComp.ComponentsLoaded)
                    return false;
            }
            catch
            {
            }

            return true;
        }

        private void prepareHud(HUDOverlay? hud, bool showHud)
        {
            if (hud == null)
                return;

            if (pass == RenderPass.Video && offlineClockContainer != null)
            {
                hud.Clock = offlineClockContainer.BeatmapClock;
                hud.ProcessCustomClock = false;
            }

            if (!showHud)
            {
                hud.ShowHud.Disabled = false;
                hud.ShowHud.Value = false;
                hud.ShowHud.Disabled = true;
                hud.Alpha = 0;
                return;
            }

            hud.ShowHud.Disabled = false;
            hud.ShowHud.Value = true;
            hud.ShowHud.Disabled = true;

            hud.FinishTransforms(true);
            hud.Alpha = 1f;

            try
            {
                if (hud_hide_targets_field?.GetValue(hud) is List<Drawable> targets)
                {
                    foreach (var target in targets)
                    {
                        target.ClearTransforms();
                        target.Alpha = 1f;
                        target.AlwaysPresent = true;
                    }
                }

                if (hud_main_components_field?.GetValue(hud) is SkinnableContainer mainComp)
                {
                    mainComp.ClearTransforms();
                    mainComp.Alpha = 1f;
                    mainComp.AlwaysPresent = true;

                    foreach (var comp in mainComp.Components.OfType<Drawable>())
                    {
                        comp.ClearTransforms();
                        comp.Alpha = 1f;
                    }
                }

                if (hud_ruleset_components_field?.GetValue(hud) is SkinnableContainer rulesetComp)
                {
                    rulesetComp.ClearTransforms();
                    rulesetComp.Alpha = 1f;
                    rulesetComp.AlwaysPresent = true;

                    foreach (var comp in rulesetComp.Components.OfType<Drawable>())
                    {
                        comp.ClearTransforms();
                        comp.Alpha = 1f;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to prepare HUD targets: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }

            if (hud.ModDisplay != null)
            {
                hud.ModDisplay.ClearTransforms();
                hud.ModDisplay.Alpha = 1f;
                hud.ModDisplay.AlwaysPresent = true;
                hud.ModDisplay.ExpansionMode = ExpansionMode.AlwaysExpanded;
            }

            if (hud.TopRightElements != null)
            {
                hud.TopRightElements.ClearTransforms();
                hud.TopRightElements.Alpha = 1f;
                hud.TopRightElements.AlwaysPresent = true;
            }

            if (hud.TopLeftElements != null)
            {
                hud.TopLeftElements.ClearTransforms();
                hud.TopLeftElements.Alpha = 1f;
                hud.TopLeftElements.AlwaysPresent = true;
            }
        }

        private float calculateTargetDim()
        {
            float baseDim = (float)options.BackgroundDim;
            bool shouldLighten = IsBreakTime.Value || ScoreProcessor?.HasCompleted.Value == true;

            if (shouldLighten)
                return Math.Max(0f, baseDim - UserDimContainer.BREAK_LIGHTEN_AMOUNT);

            return baseDim;
        }

        private void updateBackgroundDim()
        {
            if (hasCompleted || hasExited)
                return;

            float targetDim = calculateTargetDim();

            try
            {
                if (currentBackground != null)
                {
                    currentBackground.DimWhenUserSettingsIgnored.Value = targetDim;
                }
                else
                {
                    ApplyToBackground(b =>
                    {
                        currentBackground = b;
                        b.DimWhenUserSettingsIgnored.Value = targetDim;
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to update background dim: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }

            if (DimmableStoryboard != null)
            {
                DimmableStoryboard.DimWhenUserSettingsIgnored.Value = targetDim;
            }
        }

        private void applyVisualSettings(bool initial = false)
        {
            float targetDim = calculateTargetDim();

            try
            {
                ApplyToBackground(b =>
                {
                    currentBackground = b;

                    b.IgnoreUserSettings.Value = true;
                    b.DimWhenUserSettingsIgnored.Value = targetDim;
                    b.BlurAmount.Value = 0;
                    b.FadeColour(Colour4.White);

                    if (initial)
                        b.FinishTransforms(true);
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to apply background dim: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }

            if (DimmableStoryboard != null)
            {
                DimmableStoryboard.IgnoreUserSettings.Value = true;
                DimmableStoryboard.DimWhenUserSettingsIgnored.Value = targetDim;

                if (initial)
                    DimmableStoryboard.FinishTransforms(true);
            }
        }

        private void restoreVisualSettings()
        {
            try
            {
                if (currentBackground != null)
                {
                    currentBackground.IgnoreUserSettings.Value = false;
                    currentBackground = null;
                }
                else
                {
                    ApplyToBackground(b =>
                    {
                        b.IgnoreUserSettings.Value = false;
                    });
                }
            }
            catch (Exception)
            {
            }

            try
            {
                if (DimmableStoryboard != null)
                {
                    DimmableStoryboard.IgnoreUserSettings.Value = false;
                }
            }
            catch (Exception)
            {
            }
        }

        private void hideFpsDisplay()
        {
            try
            {
                if (game != null)
                {
                    addHiddenFpsDrawable(game_fps_counter_field?.GetValue(game) as Drawable);

                    var osd = onScreenDisplay ?? game_osd_field?.GetValue(game) as Drawable;
                    addHiddenFpsDrawable(osd);

                    var overlayContent = game_overlay_content_field?.GetValue(game) as Container;
                    var perfOverlay = overlayContent?.Children.FirstOrDefault(c => c.GetType().Name == "PerformanceOverlay");
                    addHiddenFpsDrawable(perfOverlay);
                }
                else
                {
                    Drawable? root = this.FindClosestParent<OsuGameBase>() ?? (Drawable?)Parent;

                    if (root != null)
                    {
                        var fps = game_fps_counter_field?.GetValue(root) as Drawable;

                        if (fps != null)
                            addHiddenFpsDrawable(fps);
                        else
                        {
                            foreach (var d in root.ChildrenOfType<FPSCounter>())
                                addHiddenFpsDrawable(d);
                        }

                        var osd = onScreenDisplay ?? game_osd_field?.GetValue(root) as Drawable;

                        if (osd != null)
                            addHiddenFpsDrawable(osd);
                        else
                        {
                            foreach (var d in root.ChildrenOfType<OnScreenDisplay>())
                                addHiddenFpsDrawable(d);
                        }

                        var overlayContent = game_overlay_content_field?.GetValue(root) as Container;
                        var perfOverlay = overlayContent?.Children.FirstOrDefault(c => c.GetType().Name == "PerformanceOverlay");
                        addHiddenFpsDrawable(perfOverlay);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to suppress FPS display: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        private void addHiddenFpsDrawable(Drawable? d)
        {
            if (d == null || hiddenFpsDrawables.Any(h => h.Drawable == d))
                return;

            hiddenFpsDrawables.Add(new HiddenDrawableState
            {
                Drawable = d,
                OriginalAlpha = d.Alpha,
                OriginalAlwaysPresent = d.AlwaysPresent
            });

            d.ClearTransforms();
            d.Hide();
            d.Alpha = 0;
        }

        private void restoreFpsDisplay()
        {
            try
            {
                foreach (var state in hiddenFpsDrawables)
                {
                    try
                    {
                        var d = state.Drawable;
                        d.AlwaysPresent = state.OriginalAlwaysPresent;

                        if (d is FPSCounter fps)
                        {
                            fps.Show();
                        }
                        else if (d is OnScreenDisplay osd)
                        {
                            osd.Alpha = state.OriginalAlpha > 0 ? state.OriginalAlpha : 1;
                        }
                        else
                        {
                            d.Alpha = state.OriginalAlpha > 0 ? state.OriginalAlpha : 1;
                        }
                    }
                    catch
                    {
                    }
                }

                hiddenFpsDrawables.Clear();
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to restore FPS display: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }
    }
}

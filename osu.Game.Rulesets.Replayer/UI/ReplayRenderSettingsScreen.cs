// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Colour;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Cursor;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;
using osu.Framework.Localisation;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Framework.Utils;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Drawables;
using osu.Game.Graphics;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Localisation;
using osu.Game.Online.API.Requests.Responses;
using osu.Game.Online.Leaderboards;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.Replayer.Audio;
using osu.Game.Rulesets.Replayer.Configuration;
using osu.Game.Rulesets.Replayer.Encoder;
using osu.Game.Rulesets.Replayer.Encoder.FFmpeg;
using osu.Game.Rulesets.Replayer.Localisation;
using osu.Game.Rulesets.Replayer.Rendering;
using osu.Game.Scoring;
using osu.Game.Screens.Footer;
using osu.Game.Screens.Play;
using osu.Game.Screens.Play.HUD;
using osu.Game.Users.Drawables;
using osuTK;

namespace osu.Game.Rulesets.Replayer.UI
{
    public partial class ReplayRenderSettingsScreen : ScreenWithBeatmapBackground
    {
        private Score? score;
        private WorkingBeatmap? workingBeatmap;
        private WorkingBeatmap? originalBeatmap;
        private ReplayRenderSession? renderSession;

        [Resolved]
        private GameHost host { get; set; } = null!;

        public override bool DisallowExternalBeatmapRulesetChanges => true;
        public override bool HideOverlaysOnEnter => true;

        public ReplayRenderSettingsScreen(Score score, WorkingBeatmap workingBeatmap)
        {
            this.score = score;
            this.workingBeatmap = workingBeatmap;

            FooterContent.Value = ScreenFooterContent.Argon();
        }

        [Resolved]
        private INotificationOverlay? notificationOverlay { get; set; }

        [Resolved(canBeNull: true)]
        private UserProfileOverlay? userProfile { get; set; }

        [Resolved]
        private RulesetStore? rulesetStore { get; set; }

        [Resolved]
        private OsuColour colours { get; set; } = null!;

        [Cached]
        private OverlayColourProvider colourProvider = new OverlayColourProvider(OverlayColourScheme.Purple);

        private BindableNumber<double>? dimBindable;
        private Bindable<bool>? videoOnlyBindable;
        private BindableNumber<int>? audioBitrateBindable;
        private Bindable<bool>? debugBindable;
        private BindableNumber<int>? framerateBindable;
        private Bindable<ReplayerEncoderType>? encoderBindable;
        private BindableNumber<int>? crfBindable;
        private Bindable<string>? outputDirBindable;
        private Bindable<bool>? showHudBindable;
        private Bindable<bool>? recordResultsBindable;
        private BindableNumber<int>? resultsDurationBindable;
        private Bindable<bool>? skipIntroBindable;

        public override void OnEntering(ScreenTransitionEvent e)
        {
            if (score == null || workingBeatmap == null)
                return;
            ReplayRenderPipeline.EnsureScoreResolved(score, rulesetStore);

            originalBeatmap = Beatmap.Value;

            Ruleset.Value = score.ScoreInfo.Ruleset;
            Beatmap.Value = workingBeatmap;
            if (score.ScoreInfo.Mods.Length > 0)
                Mods.Value = score.ScoreInfo.Mods;

            base.OnEntering(e);

            this.FadeInFromZero(300, Easing.OutQuint);
            updateBackgroundDim();
        }

        public override void OnSuspending(ScreenTransitionEvent e)
        {
            base.OnSuspending(e);
            FinishTransforms(true);
            Alpha = 0;
        }

        public override void OnResuming(ScreenTransitionEvent e)
        {
            base.OnResuming(e);

            if (renderSession != null)
            {
                if (renderSession.Aborted)
                {
                    var sessionToCleanup = renderSession;
                    renderSession = null;
                    offloadSessionCleanup(sessionToCleanup);
                    this.Exit();
                    return;
                }

                if (renderSession.CurrentPass == RenderPass.Video && renderSession.VideoPassCompleted)
                {
                    if (renderSession.Options.VideoOnly || !renderSession.RequiresSecondPassForAudio)
                    {
                        finalizeRender(renderSession);
                        renderSession = null;
                        this.Exit();
                        return;
                    }

                    renderSession.CurrentPass = RenderPass.Audio;

                    if (renderSession.WorkingBeatmap.TrackLoaded)
                    {
                        renderSession.WorkingBeatmap.Track.Volume.Value = 1.0;
                        renderSession.WorkingBeatmap.Track.Seek(0);
                    }

                    this.Push(new ReplayerPlayerLoader(renderSession));
                    return;
                }

                if (renderSession.CurrentPass == RenderPass.Audio && renderSession.AudioPassCompleted)
                {
                    finalizeRender(renderSession);
                    renderSession = null;
                    this.Exit();
                    return;
                }

                var fallbackSession = renderSession;
                renderSession = null;
                offloadSessionCleanup(fallbackSession);
                this.Exit();
                return;
            }

            Alpha = 1;
            this.FadeIn(300, Easing.OutQuint);
            updateBackgroundDim();
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);

            dimBindable?.UnbindAll();
            videoOnlyBindable?.UnbindAll();
            audioBitrateBindable?.UnbindAll();
            debugBindable?.UnbindAll();
            framerateBindable?.UnbindAll();
            encoderBindable?.UnbindAll();
            crfBindable?.UnbindAll();
            outputDirBindable?.UnbindAll();
            showHudBindable?.UnbindAll();
            recordResultsBindable?.UnbindAll();
            resultsDurationBindable?.UnbindAll();
            skipIntroBindable?.UnbindAll();

            try
            {
                ApplyToBackground(b =>
                {
                    b.IgnoreUserSettings.Value = false;
                });
            }
            catch (Exception)
            {
            }

            if (renderSession != null)
            {
                var sessionToCleanup = renderSession;
                renderSession = null;
                sessionToCleanup.Aborted = true;

                if (isDisposing)
                    offloadSessionCleanup(sessionToCleanup);
            }

            score = null;
            workingBeatmap = null;
            originalBeatmap = null;

            if (isDisposing)
                Task.Run(() => ReplayRenderPipeline.CleanupStaleTempFiles());
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            if (originalBeatmap != null && !ReferenceEquals(Beatmap.Value, originalBeatmap))
            {
                try
                {
                    Beatmap.Value = originalBeatmap;
                }
                catch (InvalidOperationException)
                {
                }
            }

            originalBeatmap = null;

            try
            {
                ApplyToBackground(b =>
                {
                    b.IgnoreUserSettings.Value = false;
                });
            }
            catch (InvalidOperationException)
            {
            }

            return base.OnExiting(e);
        }

        private void updateBackgroundDim()
        {
            if (!this.IsCurrentScreen())
                return;

            double dim = dimBindable?.Value ?? ReplayerConfig.Get(ReplayerSetting.BackgroundDim, 0.8);

            try
            {
                ApplyToBackground(b =>
                {
                    b.IgnoreUserSettings.Value = true;
                    b.DimWhenUserSettingsIgnored.Value = (float)dim;
                });
            }
            catch (InvalidOperationException)
            {
            }
        }

        public override bool OnBackButton()
        {
            if (renderSession != null)
            {
                var sessionToCleanup = renderSession;
                renderSession = null;
                sessionToCleanup.Aborted = true;
                offloadSessionCleanup(sessionToCleanup);
            }

            this.Exit();
            return true;
        }

        private static void offloadSessionCleanup(ReplayRenderSession session)
        {
            Task.Run(async () =>
            {
                try
                {
                    await session.WaitPendingCleanupAsync().ConfigureAwait(false);
                }
                catch
                {
                }

                session.Cleanup();
            });
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            if (score == null || workingBeatmap == null)
                return;

            ReplayRenderPipeline.EnsureScoreResolved(score, rulesetStore);

            var config = ReplayerConfig.GetOrCreateManager(Dependencies);

            LocalisableString beatmapTitle = score.ScoreInfo.BeatmapInfo?.GetDisplayTitleRomanisable() ?? ReplayerStrings.UnknownBeatmap;
            string username = score.ScoreInfo.User.Username;

            InternalChildren =
            [
                new Box
                {
                    RelativeSizeAxes = Axes.Both,
                    Colour = Colour4.Black.Opacity(0.55f)
                },
                new PopoverContainer
                {
                    RelativeSizeAxes = Axes.Both,
                    Child = new Container
                    {
                        Anchor = Anchor.TopCentre,
                        Origin = Anchor.TopCentre,
                        RelativeSizeAxes = Axes.Y,
                        Width = 720,
                        Padding = new MarginPadding { Top = 16, Bottom = 66 },
                        Child = new Container
                        {
                            RelativeSizeAxes = Axes.Both,
                            Masking = true,
                            CornerRadius = 16,
                            Children =
                            [
                                new Box
                                {
                                    RelativeSizeAxes = Axes.Both,
                                    Colour = colourProvider.Background5.Opacity(0.95f)
                                },
                                new GridContainer
                                {
                                    RelativeSizeAxes = Axes.Both,
                                    ColumnDimensions = [new Dimension()],
                                    RowDimensions =
                                    [
                                        new Dimension(GridSizeMode.AutoSize),
                                        new Dimension(),
                                        new Dimension(GridSizeMode.AutoSize)
                                    ],
                                    Content = new[]
                                    {
                                        new Drawable[]
                                        {
                                            createHeader(beatmapTitle, username)
                                        },
                                        new Drawable[]
                                        {
                                            // Solid backdrop prevents header background bleed below the header area
                                            new Container
                                            {
                                                RelativeSizeAxes = Axes.Both,
                                                Children =
                                                [
                                                    new Box
                                                    {
                                                        RelativeSizeAxes = Axes.Both,
                                                        Colour = colourProvider.Background5
                                                    },
                                                    // Scrollable Grouped Settings
                                                    new SettingsScrollContainer
                                                    {
                                                        RelativeSizeAxes = Axes.Both,
                                                        ScrollbarVisible = true,
                                                        Child = new FillFlowContainer
                                                        {
                                                            RelativeSizeAxes = Axes.X,
                                                            AutoSizeAxes = Axes.Y,
                                                            Direction = FillDirection.Vertical,
                                                            LayoutDuration = 200,
                                                            LayoutEasing = Easing.OutQuint,
                                                            Padding = new MarginPadding { Horizontal = 20, Top = 14, Bottom = 16 },
                                                            Spacing = new Vector2(0, 14),
                                                            Children = createSettingsSections(config)
                                                        }
                                                    }
                                                ]
                                            }
                                        },
                                        new Drawable[]
                                        {
                                            createFooter()
                                        }
                                    }
                                }
                            ]
                        }
                    }
                }
            ];
        }

        private Drawable createHeader(LocalisableString beatmapTitle, string username)
        {
            var mods = score!.ScoreInfo.Mods;
            var user = score.ScoreInfo.User;
            var ruleset = score.ScoreInfo.Ruleset;
            bool canOpenProfile = user.OnlineID > APIUser.SYSTEM_USER_ID && userProfile != null;

            // Keep CornerRadius = 16 on the masking container (osu.Framework nested Masking = true
            // overrides the parent's CornerRadius uniform), and extend it 16px downward so its
            // rounded bottom corners stay tucked behind the opaque scroll-area backdrop below.
            return new Container
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Children =
                [
                    new Container
                    {
                        RelativeSizeAxes = Axes.Both,
                        Padding = new MarginPadding { Bottom = -16 },
                        Child = new Container
                        {
                            RelativeSizeAxes = Axes.Both,
                            Masking = true,
                            CornerRadius = 16,
                            Children =
                            [
                                new BeatmapBackgroundSprite(workingBeatmap!)
                                {
                                    RelativeSizeAxes = Axes.Both,
                                    FillMode = FillMode.Fill,
                                    Anchor = Anchor.Centre,
                                    Origin = Anchor.Centre,
                                    Alpha = 0.48f
                                },
                                new Box
                                {
                                    RelativeSizeAxes = Axes.Both,
                                    Colour = ColourInfo.GradientVertical(
                                        colourProvider.Background5.Opacity(0.55f),
                                        colourProvider.Background5)
                                }
                            ]
                        }
                    },
                    new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        Padding = new MarginPadding { Horizontal = 24, Top = 18, Bottom = 16 },
                        Spacing = new Vector2(0, 8),
                        Children =
                        [
                            new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new Vector2(8, 0),
                                Children =
                                [
                                    new SpriteIcon
                                    {
                                        Icon = FontAwesome.Solid.Film,
                                        Size = new Vector2(20),
                                        Colour = colourProvider.Light1,
                                        Anchor = Anchor.CentreLeft,
                                        Origin = Anchor.CentreLeft
                                    },
                                    new OsuSpriteText
                                    {
                                        Text = ReplayerStrings.SettingsHeader,
                                        Font = OsuFont.Torus.With(size: 20, weight: FontWeight.Bold),
                                        Colour = colourProvider.Content1,
                                        Anchor = Anchor.CentreLeft,
                                        Origin = Anchor.CentreLeft
                                    }
                                ]
                            },
                            new TruncatingSpriteText
                            {
                                RelativeSizeAxes = Axes.X,
                                Text = beatmapTitle,
                                Font = OsuFont.GetFont(size: 16, weight: FontWeight.SemiBold),
                                Colour = colourProvider.Content1
                            },
                            new FillFlowContainer
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Horizontal,
                                Spacing = new Vector2(12, 6),
                                Children =
                                [
                                    new Container
                                    {
                                        Size = new Vector2(36, 18),
                                        Anchor = Anchor.CentreLeft,
                                        Origin = Anchor.CentreLeft,
                                        Child = new DrawableRank(score.ScoreInfo.Rank)
                                    },
                                    new OsuSpriteText
                                    {
                                        Text = score.ScoreInfo.DisplayAccuracy.ToString(),
                                        Font = OsuFont.GetFont(size: 14, weight: FontWeight.SemiBold),
                                        Colour = colourProvider.Content2,
                                        Anchor = Anchor.CentreLeft,
                                        Origin = Anchor.CentreLeft
                                    },
                                    createPlayerLink(user, username, canOpenProfile ? () => userProfile!.ShowUser(user, ruleset) : null),
                                    mods.Length > 0
                                        ? new Container
                                        {
                                            AutoSizeAxes = Axes.Both,
                                            Anchor = Anchor.CentreLeft,
                                            Origin = Anchor.CentreLeft,
                                            Child = new ModDisplay(showExtendedInformation: true)
                                            {
                                                ExpansionMode = ExpansionMode.AlwaysExpanded,
                                                Scale = new Vector2(0.42f),
                                                Current = { Value = mods }
                                            }
                                        }
                                        : Empty()
                                ]
                            }
                        ]
                    }
                ]
            };
        }

        private Drawable createPlayerLink(APIUser user, string username, Action? onClick)
        {
            return new PlayerLink(user, username, onClick, colourProvider)
            {
                Anchor = Anchor.CentreLeft,
                Origin = Anchor.CentreLeft
            };
        }

        private partial class PlayerLink : OsuClickableContainer
        {
            private readonly OsuSpriteText nameText;
            private readonly OverlayColourProvider colourProvider;

            public PlayerLink(APIUser user, string username, Action? onClick, OverlayColourProvider colourProvider)
            {
                this.colourProvider = colourProvider;
                AutoSizeAxes = Axes.Both;
                Action = onClick;

                Child = new FillFlowContainer
                {
                    AutoSizeAxes = Axes.Both,
                    Direction = FillDirection.Horizontal,
                    Spacing = new Vector2(6, 0),
                    Children =
                    [
                        new UpdateableAvatar(user, isInteractive: false, showUserPanelOnHover: false, showGuestOnNull: true)
                        {
                            Size = new Vector2(22),
                            Masking = true,
                            CornerRadius = 11,
                            DelayedLoad = false,
                            Anchor = Anchor.CentreLeft,
                            Origin = Anchor.CentreLeft
                        },
                        nameText = new OsuSpriteText
                        {
                            Text = username,
                            Font = OsuFont.GetFont(size: 14, weight: FontWeight.SemiBold),
                            Colour = colourProvider.Content1,
                            Anchor = Anchor.CentreLeft,
                            Origin = Anchor.CentreLeft
                        }
                    ]
                };
            }

            protected override bool OnHover(HoverEvent e)
            {
                if (Enabled.Value)
                    nameText.FadeColour(colourProvider.Light1, 150, Easing.OutQuint);

                return base.OnHover(e);
            }

            protected override void OnHoverLost(HoverLostEvent e)
            {
                nameText.FadeColour(colourProvider.Content1, 150, Easing.OutQuint);
                base.OnHoverLost(e);
            }
        }

        private partial class SettingsScrollContainer : OsuScrollContainer
        {
            private const float scrollbar_vertical_margin = 6;
            private const float overscroll_shrink_divisor = 200;
            private bool wasOverscrolling;

            protected override void UpdateAfterChildren()
            {
                base.UpdateAfterChildren();

                if (DrawHeight <= 0)
                    return;

                const float min_dim_size = SCROLL_BAR_WIDTH * 3;
                float maxScrollbarHeight = Math.Max(0, DrawHeight - scrollbar_vertical_margin * 2);
                float minScrollbarHeight = Math.Min(min_dim_size, maxScrollbarHeight);
                float naturalRatio = AvailableContent > 0 ? DisplayableContent / AvailableContent : 1f;
                float minRatio = Math.Min(min_dim_size / DrawHeight, 1f);
                float baseHeight = Math.Min(Math.Clamp(naturalRatio, minRatio, 1f) * DrawHeight, maxScrollbarHeight);

                double overscroll = Current < 0
                    ? -Current
                    : Current > ScrollableExtent
                        ? Current - ScrollableExtent
                        : 0;

                if (overscroll > 0.5)
                {
                    // Rubber-band compression anchored to the hit edge while keeping rounded caps intact.
                    float shrinkFactor = 1f / (1f + (float)(overscroll / overscroll_shrink_divisor));
                    float displayHeight = Math.Max(minScrollbarHeight, baseHeight * shrinkFactor);

                    Scrollbar.ClearTransforms(false, nameof(Scrollbar.Height));
                    Scrollbar.Height = displayHeight / DrawHeight;
                    Scrollbar.Y = Current < 0
                        ? scrollbar_vertical_margin
                        : DrawHeight - scrollbar_vertical_margin - displayHeight;

                    wasOverscrolling = true;
                    return;
                }

                if (wasOverscrolling)
                {
                    Scrollbar.Height = baseHeight / DrawHeight;
                    wasOverscrolling = false;
                }
                else if (Scrollbar.DrawHeight > maxScrollbarHeight)
                {
                    Scrollbar.Height = maxScrollbarHeight / DrawHeight;
                }

                // Re-apply after clamping height so rounded caps never touch or clip at the edges.
                Scrollbar.Y = ToScrollbarPosition(Current);
            }

            protected override float ToScrollbarPosition(double scrollPosition)
            {
                if (Precision.AlmostEquals(0, ScrollableExtent))
                    return scrollbar_vertical_margin;

                float t = (float)Math.Clamp(scrollPosition / ScrollableExtent, 0, 1);
                float travel = Math.Max(0, DrawHeight - scrollbar_vertical_margin * 2 - Scrollbar.DrawHeight);
                return scrollbar_vertical_margin + travel * t;
            }

            protected override float FromScrollbarPosition(float scrollbarPosition)
            {
                float travel = Math.Max(0, DrawHeight - scrollbar_vertical_margin * 2 - Scrollbar.DrawHeight);
                if (Precision.AlmostEquals(0, travel))
                    return 0;

                float t = Math.Clamp((scrollbarPosition - scrollbar_vertical_margin) / travel, 0, 1);
                return (float)(ScrollableExtent * t);
            }
        }

        private Drawable createFooter()
        {
            return new Container
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Children =
                [
                    new Box
                    {
                        RelativeSizeAxes = Axes.Both,
                        Colour = colourProvider.Background5.Opacity(0.98f)
                    },
                    new Box
                    {
                        RelativeSizeAxes = Axes.X,
                        Height = 1,
                        Colour = colourProvider.Background3.Opacity(0.6f)
                    },
                    new Container
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Padding = new MarginPadding { Horizontal = 20, Vertical = 14 },
                        Child = new RoundedButton
                        {
                            RelativeSizeAxes = Axes.X,
                            Height = 46,
                            Text = ReplayerStrings.StartRender,
                            Action = startRender
                        }
                    }
                ]
            };
        }

        private Drawable createSectionCard(LocalisableString title, IconUsage icon, params Drawable[] items)
        {
            return new FillFlowContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Direction = FillDirection.Vertical,
                Spacing = new Vector2(0, 6),
                Children =
                [
                    new FillFlowContainer
                    {
                        AutoSizeAxes = Axes.Both,
                        Direction = FillDirection.Horizontal,
                        Margin = new MarginPadding { Left = 6 },
                        Spacing = new Vector2(6, 0),
                        Children =
                        [
                            new SpriteIcon
                            {
                                Icon = icon,
                                Size = new Vector2(13),
                                Colour = colourProvider.Light2,
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft
                            },
                            new OsuSpriteText
                            {
                                Text = title,
                                Font = OsuFont.Torus.With(size: 14, weight: FontWeight.Bold),
                                Colour = colourProvider.Content2,
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft
                            }
                        ]
                    },
                    new Container
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Children =
                        [
                            // Separate rounded background so FormDropdown menus and revert buttons are never clipped
                            new Container
                            {
                                RelativeSizeAxes = Axes.Both,
                                Masking = true,
                                CornerRadius = 12,
                                Child = new Box
                                {
                                    RelativeSizeAxes = Axes.Both,
                                    Colour = colourProvider.Background4
                                }
                            },
                            new FillFlowContainer
                            {
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                Direction = FillDirection.Vertical,
                                LayoutDuration = 200,
                                LayoutEasing = Easing.OutQuint,
                                Padding = new MarginPadding { Vertical = 8, Left = 4, Right = 4 },
                                Spacing = new Vector2(0, 6),
                                Children = items
                            }
                        ]
                    }
                ]
            };
        }

        private static Drawable createCollapsibleRow(Drawable content, IBindable<bool> expanded)
        {
            var wrapper = new Container
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Child = content
            };

            expanded.BindValueChanged(e =>
            {
                bool show = e.NewValue;
                wrapper.BypassAutoSizeAxes = show ? Axes.None : Axes.Y;
                wrapper.FadeTo(show ? 1f : 0f, 180, Easing.OutQuint);
            }, true);

            wrapper.FinishTransforms(true);
            return wrapper;
        }

        private Drawable[] createSettingsSections(ReplayerConfigManager config)
        {
            dimBindable = getDoubleBindable(config, ReplayerSetting.BackgroundDim, 0.8, 0.0, 1.0, 0.05);
            dimBindable.BindValueChanged(_ => updateBackgroundDim());

            videoOnlyBindable = new BindableBool();
            config.BindWith(ReplayerSetting.VideoOnly, videoOnlyBindable);

            audioBitrateBindable = getIntBindable(config, ReplayerSetting.AudioBitrate, 320, 64, 320);
            var showAudioBitrate = new BindableBool(!videoOnlyBindable.Value);
            videoOnlyBindable.BindValueChanged(e =>
            {
                audioBitrateBindable.Disabled = e.NewValue;
                showAudioBitrate.Value = !e.NewValue;
            }, true);

            encoderBindable = new Bindable<ReplayerEncoderType>(ReplayerEncoderType.Auto);
            config.BindWith(ReplayerSetting.VideoEncoder, encoderBindable);

            var cachedEncoders = HardwareEncoderDetector.TryGetCachedEncoders();
            IReadOnlyList<ReplayerEncoderType> availableEncoders;

            if (cachedEncoders != null)
            {
                availableEncoders = cachedEncoders;
                if (!availableEncoders.Contains(encoderBindable.Value))
                    encoderBindable.Value = ReplayerEncoderType.Auto;
            }
            else
            {
                var initialEncoders = new List<ReplayerEncoderType> { ReplayerEncoderType.Auto };
                if (encoderBindable.Value != ReplayerEncoderType.Auto)
                    initialEncoders.Add(encoderBindable.Value);
                availableEncoders = initialEncoders;
            }

            outputDirBindable = new Bindable<string>(string.Empty);
            config.BindWith(ReplayerSetting.OutputDirectory, outputDirBindable);

            showHudBindable = new BindableBool(true);
            config.BindWith(ReplayerSetting.ShowHUD, showHudBindable);

            skipIntroBindable = new BindableBool(false);
            config.BindWith(ReplayerSetting.SkipIntro, skipIntroBindable);

            recordResultsBindable = new BindableBool(false);
            config.BindWith(ReplayerSetting.RecordResultsScreen, recordResultsBindable);

            resultsDurationBindable = getIntBindable(config, ReplayerSetting.ResultsScreenDuration, 5, 3, 10);
            recordResultsBindable.BindValueChanged(e =>
            {
                resultsDurationBindable.Disabled = !e.NewValue;
            }, true);

            debugBindable = new BindableBool(false);
            config.BindWith(ReplayerSetting.Debug, debugBindable);

            framerateBindable = getIntBindable(config, ReplayerSetting.Framerate, 60, 15, 240);
            crfBindable = getIntBindable(config, ReplayerSetting.VideoCRF, 18, 0, 51);

            return
            [
                createSectionCard(ReplayerStrings.SectionVideo, FontAwesome.Solid.Video,
                    new SettingsItemV2(new FormSliderBar<int>
                    {
                        Caption = ReplayerStrings.TargetFramerate,
                        Current = framerateBindable,
                        KeyboardStep = 10
                    }),
                    new SettingsItemV2(CreateEncoderDropdown(availableEncoders, cachedEncoders == null)),
                    new SettingsItemV2(new FormSliderBar<int>
                    {
                        Caption = ReplayerStrings.VideoQuality,
                        Current = crfBindable,
                        KeyboardStep = 1
                    })
                ),
                createSectionCard(ReplayerStrings.SectionAudio, FontAwesome.Solid.VolumeUp,
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = ReplayerStrings.VideoOnly,
                        Current = videoOnlyBindable
                    }),
                    createCollapsibleRow(
                        new SettingsItemV2(new FormSliderBar<int>
                        {
                            Caption = ReplayerStrings.AudioBitrate,
                            Current = audioBitrateBindable,
                            KeyboardStep = 32,
                            TransferValueOnCommit = true
                        }),
                        showAudioBitrate
                    )
                ),
                createSectionCard(ReplayerStrings.SectionDisplayAndResults, FontAwesome.Solid.Tv,
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = ReplayerStrings.ShowHUD,
                        Current = showHudBindable
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = ReplayerStrings.SkipIntro,
                        Current = skipIntroBindable
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = ReplayerStrings.RecordResultsScreen,
                        Current = recordResultsBindable
                    }),
                    createCollapsibleRow(
                        new SettingsItemV2(new FormSliderBar<int>
                        {
                            Caption = ReplayerStrings.ResultsScreenDuration,
                            Current = resultsDurationBindable,
                            KeyboardStep = 1,
                            TransferValueOnCommit = true
                        }),
                        recordResultsBindable
                    ),
                    new SettingsItemV2(new FormSliderBar<double>
                    {
                        Caption = GameplaySettingsStrings.BackgroundDim,
                        Current = dimBindable,
                        KeyboardStep = 0.05f,
                        DisplayAsPercentage = true
                    })
                ),
                createSectionCard(ReplayerStrings.SectionOutputAndAdvanced, FontAwesome.Solid.FolderOpen,
                    new SettingsItemV2(new FormDirectorySelector
                    {
                        Caption = ReplayerStrings.OutputDirectory,
                        Current = outputDirBindable
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = ReplayerStrings.Debug,
                        Current = debugBindable
                    })
                )
            ];
        }

        private FormDropdown<ReplayerEncoderType> CreateEncoderDropdown(IReadOnlyList<ReplayerEncoderType> initialItems, bool detectAsync)
        {
            var dropdown = new FormDropdown<ReplayerEncoderType>
            {
                Caption = ReplayerStrings.VideoEncoder,
                Current = encoderBindable!,
                Items = initialItems
            };

            if (detectAsync)
            {
                Task.Run(HardwareEncoderDetector.GetAvailableEncoders).ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully)
                        return;

                    var detected = t.Result;
                    Schedule(() =>
                    {
                        if (IsDisposed)
                            return;

                        dropdown.Items = detected;

                        if (encoderBindable != null && !detected.Contains(encoderBindable.Value))
                            encoderBindable.Value = ReplayerEncoderType.Auto;
                    });
                }, TaskScheduler.Default);
            }

            return dropdown;
        }

        private static BindableNumber<int> getIntBindable(ReplayerConfigManager config, ReplayerSetting setting, int fallback, int min, int max)
        {
            var bindable = new BindableInt(fallback)
            {
                MinValue = min,
                MaxValue = max,
                Default = fallback
            };

            config.BindWith(setting, bindable);
            return bindable;
        }

        private static BindableNumber<double> getDoubleBindable(ReplayerConfigManager config, ReplayerSetting setting, double fallback, double min, double max, double precision)
        {
            var bindable = new BindableDouble(fallback)
            {
                MinValue = min,
                MaxValue = max,
                Precision = precision,
                Default = fallback
            };

            config.BindWith(setting, bindable);
            return bindable;
        }

        private void startRender()
        {
            if (renderSession != null || score == null || workingBeatmap == null)
                return;

            ReplayRenderPipeline.EnsureScoreResolved(score, rulesetStore);

            Ruleset.Value = score.ScoreInfo.Ruleset;
            Beatmap.Value = workingBeatmap;
            if (score.ScoreInfo.Mods.Length > 0)
                Mods.Value = score.ScoreInfo.Mods;

            var options = ReplayRenderPipeline.PrepareOptions(score, workingBeatmap, Dependencies, notificationOverlay, extractAudio: false);
            if (options == null)
                return;

            if (videoOnlyBindable != null)
                options.VideoOnly = videoOnlyBindable.Value;

            if (debugBindable != null)
                options.Debug = debugBindable.Value;

            if (recordResultsBindable != null)
                options.RecordResultsScreen = recordResultsBindable.Value;

            if (resultsDurationBindable != null)
                options.ResultsScreenDuration = resultsDurationBindable.Value;

            if (skipIntroBindable != null)
                options.SkipIntro = skipIntroBindable.Value;

            options.Metadata = ReplayRenderPipeline.BuildExportMetadata(score, workingBeatmap, options);

            renderSession = new ReplayRenderSession(score, workingBeatmap, options)
            {
                CurrentPass = RenderPass.Video
            };

            if (!options.VideoOnly)
            {
                if (ReplayRenderPipeline.HasDynamicRateMod(score.ScoreInfo))
                {
                    Logger.Log("Replayer: Dynamic rate mod detected (Wind Up / Wind Down / Adaptive Speed). Reusing native osu! audio pass for exact variable tempo.",
                        LoggingTarget.Runtime, LogLevel.Debug);
                }
                else
                {
                    var beatmapForExtraction = workingBeatmap;
                    var sessionForExtraction = renderSession;
                    renderSession.AudioExtractionTask = Task.Run(() =>
                    {
                        string? extracted = ReplayRenderPipeline.ExtractBeatmapAudioTrack(beatmapForExtraction);
                        if (!string.IsNullOrEmpty(extracted))
                            sessionForExtraction.Options.AudioFilePath = extracted;
                    });
                }
            }

            this.Push(new ReplayerPlayerLoader(renderSession));
        }

        private void finalizeRender(ReplayRenderSession session)
        {
            string videoPath = session.TempVideoPath;
            var options = session.Options;
            var overlay = notificationOverlay;
            var gameHost = host;

            score = null;
            workingBeatmap = null;
            renderSession = null;

            Task.Run(async () =>
            {
                await session.WaitPendingCleanupAsync().ConfigureAwait(false);

                // Null out Score & WorkingBeatmap references after background extraction/synthesis tasks finish (Audit 4.1)
                try
                {
                    typeof(ReplayRenderSession).GetField("<Score>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(session, null);
                    typeof(ReplayRenderSession).GetField("<WorkingBeatmap>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(session, null);
                }
                catch
                {
                }

                string? audioPath = session.AudioPassCompleted
                    ? session.TempAudioPath
                    : !string.IsNullOrEmpty(options.AudioFilePath)
                        ? options.AudioFilePath
                        : null;

                if (session.ResultsAudioRecorded && !string.IsNullOrEmpty(session.TempResultsAudioPath) && File.Exists(session.TempResultsAudioPath))
                {
                    options.ResultsAudioPath = session.TempResultsAudioPath;
                    options.GameplayDurationSeconds = session.GameplayDurationSeconds;
                }

                bool needsAudioPreprocess = !options.AudioPreprocessed && !string.IsNullOrEmpty(audioPath);
                bool hasMuxAudio = !options.VideoOnly && !string.IsNullOrEmpty(audioPath) && File.Exists(audioPath) && new FileInfo(audioPath).Length > 44;
                bool showProgressToast = overlay != null && (needsAudioPreprocess || hasMuxAudio);
                string outputFilename = Path.GetFileName(options.OutputPath);

                ProgressNotification? progressNotification = null;

                if (showProgressToast)
                {
                    progressNotification = new ProgressNotification
                    {
                        IsImportant = true,
                        State = ProgressNotificationState.Active,
                        Text = needsAudioPreprocess
                            ? ReplayerStrings.ProcessingOfflineAudio
                            : ReplayerStrings.MuxingVideoAndAudio,
                        Progress = 0f,
                        CompletionText = ReplayerStrings.RenderCompletedSavedTo(outputFilename),
                        CompletionClickAction = () =>
                        {
                            gameHost.PresentFileExternally(options.OutputPath);
                            return true;
                        }
                    };

                    gameHost.UpdateThread.Scheduler.Add(() => overlay!.Post(progressNotification));
                }

                string? processedAudioPath = null;

                try
                {
                    if (needsAudioPreprocess)
                    {
                        processedAudioPath = FastAudioTrackProcessor.Process(
                            audioPath!,
                            options.AudioPlaybackRate,
                            options.AdjustPitch,
                            options.StartCaptureTime,
                            progressNotification != null
                                ? p =>
                                {
                                    float totalProgress = p * 0.4f;
                                    gameHost.UpdateThread.Scheduler.Add(() => progressNotification.Progress = totalProgress);
                                }
                                : null
                        );

                        if (!string.IsNullOrEmpty(processedAudioPath))
                        {
                            audioPath = processedAudioPath;
                            options.AudioPreprocessed = true;
                        }

                        if (progressNotification != null)
                        {
                            gameHost.UpdateThread.Scheduler.Add(() =>
                            {
                                progressNotification.Text = ReplayerStrings.MuxingVideoAndAudio;
                                progressNotification.Progress = 0.4f;
                            });
                        }
                    }

                    await FFmpegMp4Muxer.MuxVideoAndAudioAsync(
                        videoPath,
                        audioPath,
                        options,
                        progressNotification != null
                            ? p =>
                            {
                                float totalProgress = needsAudioPreprocess ? 0.4f + p * 0.6f : p;
                                gameHost.UpdateThread.Scheduler.Add(() => progressNotification.Progress = totalProgress);
                            }
                            : null
                    ).ConfigureAwait(false);

                    bool fileCreated = File.Exists(options.OutputPath);

                    if (fileCreated)
                    {
                        gameHost.UpdateThread.Scheduler.Add(() =>
                        {
                            if (progressNotification != null)
                            {
                                progressNotification.Progress = 1f;
                                progressNotification.State = ProgressNotificationState.Completed;
                            }
                            else
                            {
                                overlay?.Post(new ProgressCompletionNotification
                                {
                                    Text = ReplayerStrings.RenderCompletedSavedTo(outputFilename),
                                    Activated = () =>
                                    {
                                        gameHost.PresentFileExternally(options.OutputPath);
                                        return true;
                                    }
                                });
                            }
                        });
                    }
                    else
                    {
                        gameHost.UpdateThread.Scheduler.Add(() =>
                        {
                            progressNotification?.CompleteSilently();
                            overlay?.Post(new SimpleErrorNotification
                            {
                                Text = ReplayerStrings.RenderFinishedNoFile
                            });
                        });
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Error during audio/video merge: {ex.Message}", LoggingTarget.Runtime,
                        LogLevel.Error);
                    gameHost.UpdateThread.Scheduler.Add(() =>
                    {
                        progressNotification?.CompleteSilently();
                        overlay?.Post(new SimpleErrorNotification
                        {
                            Text = ReplayerStrings.VideoMergeError(ex.Message)
                        });
                    });
                }
                finally
                {
                    if (!string.IsNullOrEmpty(processedAudioPath))
                    {
                        try { File.Delete(processedAudioPath); }
                        catch { }
                    }

                    session.Cleanup();
                    ReplayRenderPipeline.CleanupStaleTempFiles();
                }
            });
        }
    }
}

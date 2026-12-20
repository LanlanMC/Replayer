using System;
using System.Diagnostics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    /// <summary>
    /// A high-visibility visual frame indicator for offline rendering and frame-cadence diagnosis.
    /// Displays the exact encoded frame index, target clock time, delta time,
    /// real-time rendering speed (FPS and speed multiplier),
    /// a ping-pong moving ticker, and a 4-color cycling dot that changes every frame.
    /// </summary>
    public partial class FrameIndicator : CompositeDrawable
    {
        public double CurrentTime { get; private set; }
        public double CurrentFps => currentFps;
        public double CurrentSpeed => currentSpeed;

        private static readonly Color4[] cycle_colors =
        {
            Color4.Lime,
            Color4.Cyan,
            Color4.Magenta,
            Color4.Yellow
        };

        private readonly OsuSpriteText text;
        private readonly Box ticker;
        private readonly Circle dot;

        private const float bar_width = 420f;
        private const float ticker_width = 28f;

        private readonly int targetFps;
        private long windowStartTimestamp;
        private int windowStartFrame;
        private double currentFps;
        private double currentSpeed;
        private bool hasStarted;
        private string fpsSuffix = "0.0 fps (0.00x)";
        private int lastTextFrameIndex = int.MinValue;
        private double lastTextRoundedTime = double.NaN;
        private double lastTextRoundedDelta = double.NaN;
        private string lastTextFpsSuffix = string.Empty;

        public FrameIndicator(int targetFps = 60)
        {
            this.targetFps = Math.Max(1, targetFps);

            AutoSizeAxes = Axes.Both;
            Anchor = Anchor.BottomLeft;
            Origin = Anchor.BottomLeft;
            Margin = new MarginPadding { Bottom = 25, Left = 20 };

            InternalChildren = new Drawable[]
            {
                new Container
                {
                    AutoSizeAxes = Axes.Both,
                    CornerRadius = 6,
                    Masking = true,
                    Children = new Drawable[]
                    {
                        new Box
                        {
                            RelativeSizeAxes = Axes.Both,
                            Colour = Color4.Black,
                            Alpha = 0.85f
                        },
                        new FillFlowContainer
                        {
                            AutoSizeAxes = Axes.Both,
                            Direction = FillDirection.Vertical,
                            Spacing = new Vector2(0, 4),
                            Padding = new MarginPadding(8),
                            Children = new Drawable[]
                            {
                                new FillFlowContainer
                                {
                                    AutoSizeAxes = Axes.Both,
                                    Direction = FillDirection.Horizontal,
                                    Spacing = new Vector2(8, 0),
                                    Children = new Drawable[]
                                    {
                                        dot = new Circle
                                        {
                                            Size = new Vector2(14),
                                            Colour = cycle_colors[0],
                                            Anchor = Anchor.CentreLeft,
                                            Origin = Anchor.CentreLeft
                                        },
                                        text = new OsuSpriteText
                                        {
                                            Font = OsuFont.GetFont(size: 16, weight: FontWeight.Bold, fixedWidth: true),
                                            Colour = Color4.White,
                                            Text = "F: #00000 | 0.0ms | 0.0 fps (0.00x)",
                                            Anchor = Anchor.CentreLeft,
                                            Origin = Anchor.CentreLeft
                                        }
                                    }
                                },
                                new Container
                                {
                                    Size = new Vector2(bar_width, 6),
                                    CornerRadius = 3,
                                    Masking = true,
                                    Children = new Drawable[]
                                    {
                                        new Box
                                        {
                                            RelativeSizeAxes = Axes.Both,
                                            Colour = new Color4(50, 50, 50, 255)
                                        },
                                        ticker = new Box
                                        {
                                            Size = new Vector2(ticker_width, 6),
                                            Colour = Color4.White,
                                            X = 0
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            };
        }

        public void UpdateFrame(int frameIndex, double currentTime, double deltaMs)
        {
            CurrentTime = currentTime;
            dot.Colour = cycle_colors[Math.Abs(frameIndex) % cycle_colors.Length];

            long now = Stopwatch.GetTimestamp();

            if (!hasStarted)
            {
                windowStartTimestamp = now;
                windowStartFrame = frameIndex;
                hasStarted = true;
                currentFps = 0.0;
                currentSpeed = 0.0;
                fpsSuffix = "0.0 fps (0.00x)";
            }
            else
            {
                double elapsedSeconds = (double)(now - windowStartTimestamp) / Stopwatch.Frequency;

                // Reset window on pause/stall (> 2s) or clock discontinuity
                if (elapsedSeconds > 2.0 || frameIndex < windowStartFrame)
                {
                    windowStartTimestamp = now;
                    windowStartFrame = frameIndex;
                }
                else if (elapsedSeconds >= 0.25)
                {
                    int frameDelta = Math.Abs(frameIndex - windowStartFrame);
                    double instantFps = frameDelta / elapsedSeconds;
                    double effectiveTargetFps = targetFps > 0 ? targetFps : deltaMs > 0 ? 1000.0 / deltaMs : 60.0;
                    if (effectiveTargetFps <= 0)
                        effectiveTargetFps = 60.0;

                    double instantSpeed = instantFps / effectiveTargetFps;

                    if (currentFps <= 0.001)
                    {
                        currentFps = instantFps;
                        currentSpeed = instantSpeed;
                    }
                    else
                    {
                        currentFps = currentFps * 0.5 + instantFps * 0.5;
                        currentSpeed = currentSpeed * 0.5 + instantSpeed * 0.5;
                    }

                    fpsSuffix = $"{currentFps:F1} fps ({currentSpeed:F2}x)";
                    windowStartTimestamp = now;
                    windowStartFrame = frameIndex;
                }
            }

            double roundedTime = Math.Round(currentTime, 1);
            double roundedDelta = Math.Round(deltaMs, 1);

            if (frameIndex != lastTextFrameIndex
                || roundedTime != lastTextRoundedTime
                || roundedDelta != lastTextRoundedDelta
                || !ReferenceEquals(fpsSuffix, lastTextFpsSuffix))
            {
                lastTextFrameIndex = frameIndex;
                lastTextRoundedTime = roundedTime;
                lastTextRoundedDelta = roundedDelta;
                lastTextFpsSuffix = fpsSuffix;
                text.Text = $"F: #{frameIndex:D5} | {currentTime:F1}ms | Δ{deltaMs:F1}ms | {fpsSuffix}";
            }

            float range = bar_width - ticker_width;
            float step = 4f;
            float totalSteps = range / step;
            float currentStep = Math.Abs(frameIndex) % ((int)totalSteps * 2);

            ticker.X = currentStep <= totalSteps
                ? currentStep * step
                : (totalSteps * 2 - currentStep) * step;
        }
    }
}

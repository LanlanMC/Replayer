using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Cursor;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.UserInterface;
using osu.Framework.Input.Events;
using osu.Framework.Localisation;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Rulesets.Replayer.Localisation;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Replayer.UI
{
    public partial class FormDirectorySelector : CompositeDrawable, IHasCurrentValue<string>, IHasPopover, IFormControl, IHasTooltip
    {
        public Bindable<string> Current
        {
            get => current.Current;
            set => current.Current = value;
        }

        private readonly BindableWithCurrent<string> current = new BindableWithCurrent<string>(string.Empty);
        private readonly Bindable<Visibility> popoverState = new Bindable<Visibility>();

        public LocalisableString Caption { get; init; }
        public LocalisableString HintText { get; init; }
        public LocalisableString PlaceholderText { get; init; } = ReplayerStrings.SelectDirectoryPlaceholder;
        public LocalisableString SelectButtonText { get; init; } = ReplayerStrings.SelectDirectory;

        public LocalisableString TooltipText => Current.Value;

        private FormControlBackground background = null!;
        private FormFieldCaption caption = null!;
        private TruncatingSpriteText placeholderText = null!;
        private TruncatingSpriteText directoryText = null!;

        [Resolved]
        private OverlayColourProvider colourProvider { get; set; } = null!;

        public event Action? ValueChanged;
        public bool IsDefault => current.IsDefault;
        public void SetDefault() => current.SetDefault();
        public bool IsDisabled => current.Disabled;
        public float MainDrawHeight => background.DrawHeight;
        public IEnumerable<LocalisableString> FilterTerms => [Caption];

        [BackgroundDependencyLoader]
        private void load()
        {
            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;

            InternalChildren = new Drawable[]
            {
                background = new FormControlBackground(),
                new Container
                {
                    RelativeSizeAxes = Axes.X,
                    AutoSizeAxes = Axes.Y,
                    Anchor = Anchor.BottomLeft,
                    Origin = Anchor.BottomLeft,
                    Padding = new MarginPadding(9),
                    Children = new Drawable[]
                    {
                        new FillFlowContainer
                        {
                            RelativeSizeAxes = Axes.X,
                            AutoSizeAxes = Axes.Y,
                            Direction = FillDirection.Vertical,
                            Spacing = new Vector2(0f, 4f),
                            Padding = new MarginPadding { Right = 28 },
                            Children = new Drawable[]
                            {
                                caption = new FormFieldCaption
                                {
                                    Caption = Caption,
                                    TooltipText = HintText,
                                },
                                new Container
                                {
                                    RelativeSizeAxes = Axes.X,
                                    AutoSizeAxes = Axes.Y,
                                    Children = new[]
                                    {
                                        placeholderText = new TruncatingSpriteText
                                        {
                                            RelativeSizeAxes = Axes.X,
                                            Width = 1,
                                            Text = PlaceholderText,
                                            Colour = colourProvider.Foreground1,
                                        },
                                        directoryText = new TruncatingSpriteText
                                        {
                                            RelativeSizeAxes = Axes.X,
                                            Width = 1,
                                        },
                                    }
                                }
                            }
                        },
                        new SpriteIcon
                        {
                            Anchor = Anchor.BottomRight,
                            Origin = Anchor.BottomRight,
                            Icon = FontAwesome.Solid.FolderOpen,
                            Size = new Vector2(16),
                            Colour = colourProvider.Light1,
                        }
                    },
                },
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            popoverState.BindValueChanged(_ => updateState());
            current.BindDisabledChanged(_ => updateState());
            current.BindValueChanged(_ =>
            {
                updateState();
                onDirectoryChanged();
                ValueChanged?.Invoke();
            }, true);
            FinishTransforms(true);
        }

        private void onDirectoryChanged()
        {
            bool hasValue = !string.IsNullOrWhiteSpace(Current.Value);
            placeholderText.Alpha = hasValue ? 0 : 1;
            directoryText.Text = Current.Value ?? string.Empty;
            background.FlashOnCommit();
        }

        protected override bool OnClick(ClickEvent e)
        {
            if (!Current.Disabled)
                this.ShowPopover();
            return true;
        }

        protected override bool OnHover(HoverEvent e)
        {
            updateState();
            return true;
        }

        protected override void OnHoverLost(HoverLostEvent e)
        {
            base.OnHoverLost(e);
            updateState();
        }

        private void updateState()
        {
            caption.Colour = Current.Disabled ? colourProvider.Foreground1 : colourProvider.Content2;
            directoryText.Colour = Current.Disabled || string.IsNullOrWhiteSpace(Current.Value) ? colourProvider.Foreground1 : colourProvider.Content1;

            if (Current.Disabled)
                background.VisualStyle = VisualStyle.Disabled;
            else if (popoverState.Value == Visibility.Visible)
                background.VisualStyle = VisualStyle.Focused;
            else if (IsHovered)
                background.VisualStyle = VisualStyle.Hovered;
            else
                background.VisualStyle = VisualStyle.Normal;
        }

        public Popover GetPopover()
        {
            var popover = new DirectoryChooserPopover(Current, SelectButtonText);
            popoverState.UnbindBindings();
            popoverState.BindTo(popover.State);
            return popover;
        }

        public partial class DirectoryChooserPopover : OsuPopover
        {
            protected override string PopInSampleName => "UI/overlay-big-pop-in";
            protected override string PopOutSampleName => "UI/overlay-big-pop-out";

            private readonly Bindable<string> current;

            private OsuDirectorySelector directorySelector = null!;
            private RoundedButton selectButton = null!;
            private CancellationTokenSource? resolveCts;
            private bool userNavigated;
            private bool isProgrammaticNavigation;
            private bool sawInitialFrameworkPath;

            public DirectoryChooserPopover(Bindable<string> current, LocalisableString? selectButtonText = null)
                : base(false)
            {
                this.current = current;

                Child = new Container
                {
                    Size = new Vector2(600, 420),
                    Padding = new MarginPadding { Bottom = 1 },
                    Child = new GridContainer
                    {
                        RelativeSizeAxes = Axes.Both,
                        RowDimensions = new[]
                        {
                            new Dimension(),
                            new Dimension(GridSizeMode.Absolute, 55),
                        },
                        Content = new[]
                        {
                            new Drawable[]
                            {
                                directorySelector = new OsuDirectorySelector
                                {
                                    RelativeSizeAxes = Axes.Both,
                                }
                            },
                            new Drawable[]
                            {
                                new Container
                                {
                                    RelativeSizeAxes = Axes.Both,
                                    Child = selectButton = new RoundedButton
                                    {
                                        Anchor = Anchor.Centre,
                                        Origin = Anchor.Centre,
                                        Width = 260,
                                        Height = 40,
                                        Text = selectButtonText ?? ReplayerStrings.SelectDirectory,
                                        Action = () =>
                                        {
                                            if (directorySelector.CurrentPath.Value != null)
                                            {
                                                current.Value = directorySelector.CurrentPath.Value.FullName;
                                                this.HidePopover();
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                };
            }

            [BackgroundDependencyLoader]
            private void load(OverlayColourProvider colourProvider)
            {
                Add(new Container
                {
                    RelativeSizeAxes = Axes.Both,
                    Masking = true,
                    BorderThickness = 2,
                    CornerRadius = 10,
                    BorderColour = colourProvider.Highlight1,
                    Child = new Box
                    {
                        Colour = Color4.Transparent,
                        RelativeSizeAxes = Axes.Both,
                    }
                });
            }

            protected override void LoadComplete()
            {
                base.LoadComplete();

                sawInitialFrameworkPath = directorySelector.CurrentPath.Value != null;
                selectButton.Enabled.Value = directorySelector.CurrentPath.Value != null;

                directorySelector.CurrentPath.ValueChanged += e =>
                {
                    selectButton.Enabled.Value = e.NewValue != null;

                    if (isProgrammaticNavigation)
                        return;

                    if (!sawInitialFrameworkPath && e.OldValue == null)
                    {
                        sawInitialFrameworkPath = true;
                        return;
                    }

                    userNavigated = true;
                };

                string? targetPath = current.Value;

                if (!string.IsNullOrWhiteSpace(targetPath))
                {
                    resolveCts = new CancellationTokenSource();
                    CancellationToken ct = resolveCts.Token;

                    Task.Run(() =>
                    {
                        if (ct.IsCancellationRequested)
                            return;

                        string? resolved = null;

                        try
                        {
                            if (Directory.Exists(targetPath))
                            {
                                resolved = targetPath;
                            }
                            else
                            {
                                string? parent = Path.GetDirectoryName(targetPath);
                                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                                    resolved = parent;
                            }
                        }
                        catch
                        {
                        }

                        if (ct.IsCancellationRequested || string.IsNullOrEmpty(resolved))
                            return;

                        Schedule(() =>
                        {
                            if (IsDisposed || ct.IsCancellationRequested || userNavigated)
                                return;

                            isProgrammaticNavigation = true;

                            try
                            {
                                directorySelector.CurrentPath.Value = new DirectoryInfo(resolved);
                            }
                            finally
                            {
                                isProgrammaticNavigation = false;
                            }
                        });
                    }, ct);
                }
            }

            protected override void Dispose(bool isDisposing)
            {
                if (isDisposing)
                {
                    resolveCts?.Cancel();
                    resolveCts?.Dispose();
                    resolveCts = null;
                }

                base.Dispose(isDisposing);
            }
        }
    }
}

using System;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Screens;
using osu.Game.Beatmaps;
using osu.Game.Overlays;
using osu.Game.Rulesets.Replayer.Encoder;
using osu.Game.Rulesets.Replayer.Patches;
using osu.Game.Scoring;
using osu.Game.Screens.Footer;
using osu.Game.Screens.Menu;
using osu.Game.Screens.Play;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    public partial class ReplayerPlayerLoader : PlayerLoader
    {
        public ScoreInfo Score => session.Score.ScoreInfo;
        private readonly ReplayRenderSession session;

        public override bool CursorVisible => false;
        protected override OverlayActivation InitialOverlayActivationMode => OverlayActivation.Disabled;
        protected override bool ReadyForGameplay => true;

        [Resolved]
        private RulesetStore? rulesetStore { get; set; }

        [Resolved(canBeNull: true)]
        private OsuLogo? osuLogo { get; set; }

        public ReplayerPlayerLoader(Score score, WorkingBeatmap workingBeatmap, VideoEncoderOptions options)
            : this(new ReplayRenderSession(score, workingBeatmap, options))
        {
        }

        public ReplayerPlayerLoader(ReplayRenderSession session)
            : base(session.CreatePlayer)
        {
            if (session.Score.Replay == null)
                throw new ArgumentException($"{nameof(session.Score)} must have a non-null {nameof(session.Score.Replay)}.",
                    nameof(session.Score));

            this.session = session;
            WindowShouldBeActiveForGameplayStart = false;
            FooterContent.Value = ScreenFooterContent.None;
        }

        public override void OnEntering(ScreenTransitionEvent e)
        {
            ReplayerRuntime.Install("osu.Game.Rulesets.Replayer");
            CursorExposurePatch.Reset();
            FrameStabilityHelper.IsOfflineRendering = session.CurrentPass == RenderPass.Video;

            ReplayRenderPipeline.EnsureScoreResolved(session.Score, rulesetStore);

            Ruleset.Value = session.Score.ScoreInfo.Ruleset;
            Beatmap.Value = session.WorkingBeatmap;
            Mods.Value = Score.Mods;

            base.OnEntering(e);

            FooterContent.Value = ScreenFooterContent.None;

            if (Footer != null)
            {
                Footer.FinishTransforms(true);
                Footer.Hide();
                Footer.Alpha = 0;
            }
        }

        public override void OnSuspending(ScreenTransitionEvent e)
        {
            base.OnSuspending(e);

            FinishTransforms(true);
            Alpha = 0;

            if (osuLogo != null)
            {
                osuLogo.FinishTransforms(false);
                osuLogo.FadeOut();
                osuLogo.Alpha = 0;
            }

            if (Footer != null)
            {
                Footer.FinishTransforms(true);
                Footer.Hide();
                Footer.Alpha = 0;
            }
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            FrameStabilityHelper.IsOfflineRendering = false;
            CursorExposurePatch.Reset();
            return base.OnExiting(e);
        }

        protected override void LogoSuspending(OsuLogo logo)
        {
            base.LogoSuspending(logo);

            logo?.FinishTransforms(false);
            logo?.FadeOut();
            if (logo != null)
                logo.Alpha = 0;
        }

        protected override void LogoExiting(OsuLogo logo)
        {
            base.LogoExiting(logo);

            logo?.FinishTransforms(false);
            logo?.FadeOut();
            if (logo != null)
                logo.Alpha = 0;
        }
    }
}

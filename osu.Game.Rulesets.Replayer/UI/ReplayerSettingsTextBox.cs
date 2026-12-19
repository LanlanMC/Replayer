// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Localisation;
using osu.Game.Overlays.Settings;

namespace osu.Game.Rulesets.Replayer.UI
{
    public partial class ReplayerSettingsTextBox : SettingsTextBox
    {
        public LocalisableString PlaceholderText
        {
            get => Control is OutlinedTextBox outlined ? outlined.PlaceholderText : string.Empty;
            set
            {
                if (Control is OutlinedTextBox outlined)
                    outlined.PlaceholderText = value;
            }
        }
    }
}

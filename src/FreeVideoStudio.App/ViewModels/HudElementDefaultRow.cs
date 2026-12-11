using System.Collections.Generic;
using FreeVideoStudio.App.Infrastructure;

namespace FreeVideoStudio.App.ViewModels;

public sealed class HudElementDefaultRow : ViewModelBase
{
    public static IReadOnlyList<string> BehaviorNames { get; } = new[] { "Always on", "Always off", "Remember my last choice" };

    public static IReadOnlyList<string> TeamBehaviorNames { get; } = new[] { "Always on", "Always off", "Remember my last choice", "Auto: find teammates in each video" };

    public const int AutoIndex = 3;

    private readonly DefaultValues _defaults;

    public HudElementDefaultRow(DefaultValues defaults, string profile, string key, string label)
    {
        _defaults = defaults;
        Profile = profile;
        Key = key;
        Label = label;
    }

    public string Profile { get; }

    public string Key { get; }

    public string Label { get; }

    public bool IsTeam => string.Equals(Key, DefaultValues.HudTeamKey, System.StringComparison.OrdinalIgnoreCase);

    public string Tip => IsTeam
        ? $"\"{Label}\" in new videos with this profile.\n\nAlways on: starts shown.\nAlways off: starts hidden.\nRemember my last choice: starts the way you last switched it in the main window.\nAuto: the app looks at the teammates spot in each new video for a moment and turns this on only if teammates are there. If it can't tell, it starts the way it did before you picked Auto."
        : $"\"{Label}\" in new videos with this profile.\n\nAlways on: starts shown.\nAlways off: starts hidden.\nRemember my last choice: starts the way you last switched it in the main window.";

    public IReadOnlyList<string> Behaviors => IsTeam ? TeamBehaviorNames : BehaviorNames;

    public static int ToIndex(CheckboxDefaultBehavior b) => b switch
    {
        CheckboxDefaultBehavior.AlwaysOn => 0,
        CheckboxDefaultBehavior.AlwaysOff => 1,
        _ => 2,
    };

    public static CheckboxDefaultBehavior FromIndex(int i) => i switch
    {
        0 => CheckboxDefaultBehavior.AlwaysOn,
        1 => CheckboxDefaultBehavior.AlwaysOff,
        _ => CheckboxDefaultBehavior.RememberLast,
    };

    public int BehaviorIndex
    {
        get => IsTeam && _defaults.TeammatesAuto ? AutoIndex : ToIndex(_defaults.HudBehavior(Profile, Key));
        set
        {
            int max = IsTeam ? AutoIndex : 2;
            if (value < 0 || value > max || value == BehaviorIndex) return;
            if (value == AutoIndex) _defaults.TeammatesAuto = true;
            else
            {
                if (IsTeam) _defaults.TeammatesAuto = false;
                _defaults.SetHudBehavior(Profile, Key, FromIndex(value));
            }
            OnPropertyChanged();
        }
    }
}

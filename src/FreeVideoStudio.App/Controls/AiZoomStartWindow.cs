using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;

namespace FreeVideoStudio.App.Controls;

public enum AiZoomStartChoice
{
    Cancel,
    Reframe,
    FollowBox,
    FindForMe,
    LocalSelect,
    MultiBlock,
    AiChanged,
}

public sealed record AiZoomStartOptions(
    bool CanReframe,
    bool HasBox,
    bool BoxRunsOnThisPc,
    string? PreviousDescription,
    string FollowBoxCost,
    string FindCost,
    AiMode Mode = AiMode.Hybrid,
    bool NeuralPackReady = false,
    int EligibleMultiBlockCount = 0,
    bool CanUseCloudDiscovery = true,
    string? MultiBlockSummary = null,
    bool HasWorkingKey = true,
    bool PcAiAvailable = true,
    bool PcAiReady = true,
    int ModelChoice = AiZoomModels.Both);

public sealed record AiZoomStartResult(AiZoomStartChoice Choice, string Description);

public sealed class AiZoomStartWindow : Window
{
    public const string FixTag = "AIZOOMSTART_01";
    public const string FreeLine = "Free. Nothing is sent online.";
    public const string CloudTrackerHeading = "Cloud AI Model";
    public const string LocalSelectHeading = "Local AI Model (100% Free)";

    internal const string WhatTag = "AIZOOMWHAT_01";

    public const string CloudWhatLine = "The AI finds who to follow.";

    public const string LocalWhatLine = "You click the player in a few pictures.";

    public static string LocalSelectCost(bool pcAiReady, string packSize)
        => pcAiReady ? FreeLine : $"Free. Needs a one-time download of the PC AI first{(packSize.Length > 0 ? $" ({packSize})" : string.Empty)}.";

    public const string OneChoiceTag = "AIZOOMSTART_02";

    private readonly List<(RadioButton Radio, AiZoomStartChoice Choice, string Cost)> _choices = new();

    internal int ChoiceCount => _choices.Count;

    public AiZoomStartResult Result { get; private set; } = new(AiZoomStartChoice.Cancel, string.Empty);

    public static AiZoomStartChoice DefaultChoice(AiZoomStartOptions o)
    {
        if (o.HasBox) return AiZoomStartChoice.FollowBox;
        if (o.CanReframe) return AiZoomStartChoice.Reframe;
        bool hasCloud = o.CanUseCloudDiscovery && o.HasWorkingKey && AiSetup.UsesOnline(o.Mode) && !string.IsNullOrWhiteSpace(o.FindCost);
        if (hasCloud) return AiZoomStartChoice.FindForMe;
        if (o.HasWorkingKey && AiSetup.UsesOnline(o.Mode) && !string.IsNullOrWhiteSpace(o.FindCost) && !o.BoxRunsOnThisPc)
            return AiZoomStartChoice.FindForMe;
        return o.PcAiAvailable ? AiZoomStartChoice.LocalSelect : AiZoomStartChoice.FindForMe;
    }

    public AiZoomStartWindow(AiZoomStartOptions options)
    {
        Title = "AI Zoom";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeResources.Brush(this, "AppSurfaceBrush", Brushes.Black);
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = DialogChrome.TitleBarHeight;

        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };

        if (options.CanReframe)
        {
            Add(root, AiZoomStartChoice.Reframe,
                "Re-aim existing AI zoom",
                "Instant · " + FreeLine);
        }

        if (options.HasBox)
        {
            Add(root, AiZoomStartChoice.FollowBox,
                "Follow my zoom box",
                string.IsNullOrWhiteSpace(options.FollowBoxCost) ? FreeLine : options.FollowBoxCost);
        }

        bool cloudPossible = options.CanUseCloudDiscovery && options.HasWorkingKey
            && (AiSetup.UsesOnline(options.Mode) || (options.Mode == AiMode.NotChosen && !string.IsNullOrWhiteSpace(options.FindCost)));
        var (showCloudDiscovery, showLocal) = AiZoomModels.Visible(options.ModelChoice, cloudPossible, options.PcAiAvailable);
        if (showCloudDiscovery)
        {
            string findCost = string.IsNullOrWhiteSpace(options.FindCost)
                ? "Sends 3 pictures of this block to your online AI."
                : options.FindCost;
            Add(root, AiZoomStartChoice.FindForMe,
                CloudTrackerHeading,
                findCost, CloudWhatLine);
        }

        if (showLocal)
        {
            Add(root, AiZoomStartChoice.LocalSelect,
                LocalSelectHeading,
                LocalSelectCost(options.PcAiReady, AiSetup.PackSizeText()), LocalWhatLine);
        }

        if (options.EligibleMultiBlockCount >= 2)
        {
            Add(root, AiZoomStartChoice.MultiBlock,
                $"Zoom all {options.EligibleMultiBlockCount} blocks…",
                "Review estimate before tracking. One Undo reverts the whole batch.");
        }

        if (options.CanUseCloudDiscovery)
        {
            var chooser = new AiChooserButton { Margin = new Thickness(0, 6, 0, 0) };
            chooser.AiChanged += () =>
            {
                Result = new AiZoomStartResult(AiZoomStartChoice.AiChanged, string.Empty);
                Close();
            };
            root.Children.Add(chooser);
        }

        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancel.Classes.Add("Secondary");
        var start = new Button { Content = "Start", IsDefault = true, MinWidth = 110 };
        start.Classes.Add("Primary");
        start.Classes.Add("AiFeature");
        cancel.Click += (_, _) => Close();
        start.Click += (_, _) => Accept();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(start);
        root.Children.Add(buttons);

        AiZoomStartChoice preset = DefaultChoice(options);
        foreach (var c in _choices)
            if (c.Choice == preset) c.Radio.IsChecked = true;
        if (_choices.TrueForAll(c => c.Radio.IsChecked != true) && _choices.Count > 0)
            _choices[0].Radio.IsChecked = true;

        Content = DialogChrome.Wrap(this, "AI Zoom", root);
        DialogFit.Apply(this);
    }

    private RadioButton Add(StackPanel root, AiZoomStartChoice choice, string heading, string cost, string? what = null)
    {
        var label = new StackPanel { Spacing = 2 };
        label.Children.Add(new TextBlock
        {
            Text = heading,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White),
        });
        if (!string.IsNullOrWhiteSpace(what))
            label.Children.Add(new TextBlock
            {
                Text = what,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeResources.Brush(this, "AppTextPrimaryBrush", Brushes.White),
            });
        if (!string.IsNullOrWhiteSpace(cost))
        {
            label.Children.Add(new TextBlock
            {
                Text = cost,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeResources.Brush(this, "AppTextMutedBrush", Brushes.Gray),
                [!TextBlock.FontSizeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppFontSize12"),
            });
        }
        var radio = new RadioButton
        {
            GroupName = "AiZoomStart",
            Content = label,
            Padding = new Thickness(6, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        Avalonia.Automation.AutomationProperties.SetName(radio, heading);
        Avalonia.Automation.AutomationProperties.SetHelpText(radio, string.IsNullOrWhiteSpace(what) ? cost : what + " " + cost);
        radio.DoubleTapped += (_, _) => { radio.IsChecked = true; Accept(); };
        _choices.Add((radio, choice, cost));
        root.Children.Add(radio);
        return radio;
    }

    private AiZoomStartChoice Selected()
    {
        foreach (var c in _choices)
            if (c.Radio.IsChecked == true) return c.Choice;
        return AiZoomStartChoice.Cancel;
    }

    private void Accept()
    {
        AiZoomStartChoice selected = Selected();
        if (selected == AiZoomStartChoice.Cancel) return;
        Result = new AiZoomStartResult(selected, string.Empty);
        Close();
    }

    public static async Task<AiZoomStartResult> AskAsync(Window owner, AiZoomStartOptions options)
    {
        var dlg = new AiZoomStartWindow(options);
        if (dlg._choices.Count == 1)
        {
            RuntimeLog.Info("AI", $"{OneChoiceTag}: only one way to zoom ({dlg._choices[0].Choice}); the start dialog is skipped.");
            return new AiZoomStartResult(dlg._choices[0].Choice, string.Empty);
        }
        await dlg.ShowDialog(owner);
        return dlg.Result;
    }
}

public static class AiZoomModels
{
    public const string Tag = "AIZOOMMODELS_01";

    public const int Both = 0;

    public const int LocalOnly = 1;

    public const int CloudOnly = 2;

    public static readonly string[] Labels = { "Both: Local AI Model and Cloud AI Model", "Local AI Model only (100% Free)", "Cloud AI Model only" };

    public static int Normalize(int choice) => choice is LocalOnly or CloudOnly ? choice : Both;

    public static (bool Cloud, bool Local) Visible(int choice, bool cloudPossible, bool localPossible)
    {
        bool cloud = cloudPossible && Normalize(choice) != LocalOnly;
        bool local = localPossible && Normalize(choice) != CloudOnly;
        if (!cloud && !local) return (cloudPossible, localPossible);
        return (cloud, local);
    }
}

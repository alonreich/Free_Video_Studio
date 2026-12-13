using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

internal static class AiDialogParts
{
    internal static void Setup(Window w, string title, double width)
    {
        w.Title = title;
        w.Width = width;
        w.SizeToContent = SizeToContent.Height;
        w.CanResize = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.Background = ThemeResources.Brush(w, "AppSurfaceBrush", Brushes.Black);
        w.ExtendClientAreaToDecorationsHint = true;
        w.ExtendClientAreaTitleBarHeightHint = 30;
    }

    internal static TextBlock Text(Window w, string text, bool bold = false, string brush = "AppTextPrimaryBrush", string? size = null)
    {
        var t = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = ThemeResources.Brush(w, brush, Brushes.White),
        };
        if (size != null) t[!TextBlock.FontSizeProperty] = new DynamicResourceExtension(size);
        return t;
    }

    internal static Button Button(string text, string cls, bool isDefault = false, bool ai = false)
    {
        var b = new Button { Content = text, IsDefault = isDefault, Margin = new Thickness(8, 0, 0, 0) };
        b.Classes.Add(cls);
        if (ai) b.Classes.Add(AiIcon.ButtonClass);
        return b;
    }

    internal static StackPanel Row(params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    internal static void Finish(Window w, string title, Control body)
    {
        w.Content = DialogChrome.Wrap(w, title, body);
        DialogFit.Apply(w);
    }

    internal static Window? Owner() => WindowPlacement.ActiveAppWindow();
}

public sealed class AiSubscriptionConsentWindow : Window
{
    internal const string Title1 = "Use my own AI plan";

    public static readonly string[] Points =
    {
        "Free Video Studio runs the AI company's own tool (Claude Code, Codex or Gemini CLI) on this PC for you. It uses the plan you already pay for. No key and no extra bill from us.",
        "The AI company's rules may not allow other apps to use your plan this way. The company could slow down, limit or block your AI account.",
        "You use this at your own risk. Free Video Studio and its makers are not responsible for any limit, block, charge or lost access on your AI account.",
        "Pictures (and for Gemini, short clips) from your video are sent to the AI company, the same as with a key.",
        "We do not make or check these tools or Node.js. If you press Update in a banner, the app runs the maker's own official update command.",
    };

    public bool Accepted { get; private set; }

    public AiSubscriptionConsentWindow()
    {
        AiDialogParts.Setup(this, Title1, 560);
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        root.Children.Add(AiDialogParts.Text(this, "Before you use your own AI plan", true, size: "AppFontSize18"));
        foreach (string p in Points) root.Children.Add(AiDialogParts.Text(this, "• " + p));
        var tick = new CheckBox { Content = "I understand and accept these terms.", Margin = new Thickness(0, 8, 0, 0) };
        var accept = AiDialogParts.Button("Accept", "Primary", true);
        accept.IsEnabled = false;
        var cancel = AiDialogParts.Button("Cancel", "Secondary");
        tick.IsCheckedChanged += (_, _) => accept.IsEnabled = tick.IsChecked == true;
        accept.Click += (_, _) => { Accepted = true; Close(); };
        cancel.Click += (_, _) => Close();
        root.Children.Add(tick);
        root.Children.Add(AiDialogParts.Row(cancel, accept));
        AiDialogParts.Finish(this, Title1, root);
    }

    public static async Task<bool> EnsureAsync(Window owner)
    {
        if (AiProviderSwitch.HasConsent(AiProviderSwitch.Store.Current)) return true;
        var w = new AiSubscriptionConsentWindow();
        await w.ShowDialog(owner);
        if (!w.Accepted) return false;
        RuntimeLog.Info("AI", $"{AiProviderSwitch.ConsentTag}: user accepted the own-plan terms.");
        return await SettingsManager.UpdateOrReportAsync(s => s.AiSubscriptionConsentAt = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture), "Your AI plan agreement");
    }
}

public sealed class AiConnectWindow : Window
{
    internal const string Title1 = "Choose Your AI";
    private readonly StackPanel _companies = new() { Spacing = 6 };
    private readonly StackPanel _ways = new() { Spacing = 6 };
    private readonly TextBlock _summary;
    private readonly TextBlock _status;
    private readonly Button _done;
    private readonly bool _firstRun;
    private readonly string? _reason;
    private AiVendor _vendor;
    private bool _subscription;

    public bool Changed { get; private set; }

    public AiConnectWindow(bool firstRun = false, AiVendor? prefer = null, string? reason = null, AiVendor? avoid = null)
    {
        _firstRun = firstRun;
        _reason = reason;
        AiDialogParts.Setup(this, Title1, 600);
        var options = AiProviderSwitch.Options(AiProviderSwitch.Store.Current);
        var start = StartOption(options, firstRun, prefer, avoid);
        _vendor = start?.Vendor ?? AiVendor.Anthropic;
        _subscription = start?.Subscription ?? true;

        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        if (!string.IsNullOrWhiteSpace(reason))
            root.Children.Add(AiDialogParts.Text(this, reason, true, "AppWarningBrush"));
        root.Children.Add(AiDialogParts.Text(this, "Which AI should the whole app use?", true, size: "AppFontSize18"));
        root.Children.Add(AiDialogParts.Text(this, IntroLine, brush: "AppTextSecondaryBrush"));
        root.Children.Add(AiDialogParts.Text(this, "1. Pick a company", true));
        root.Children.Add(_companies);
        root.Children.Add(AiDialogParts.Text(this, "2. Pick how to connect", true));
        root.Children.Add(_ways);
        _summary = AiDialogParts.Text(this, string.Empty, true, "AppAccentBrush");
        _status = AiDialogParts.Text(this, string.Empty, brush: "AppWarningBrush");
        root.Children.Add(_summary);
        root.Children.Add(_status);
        var refresh = AiDialogParts.Button("Look again", "Secondary");
        refresh.Click += (_, _) => { AiCliBridge.ForgetDetection(); Fill(); };
        var cancel = AiDialogParts.Button(firstRun ? "Not now" : "Cancel", "Secondary");
        cancel.Click += (_, _) => Close();
        _done = AiDialogParts.Button("Done", "Primary", true, ai: true);
        _done.MinWidth = 110;
        _done.Click += (_, _) => DoneAsync().Forget("Could not switch the AI.");
        root.Children.Add(AiDialogParts.Row(refresh, cancel, _done));
        AiDialogParts.Finish(this, Title1, root);
        Fill();
    }

    internal const string IntroLine = "AI looks at a few pictures of your video to zoom, write captions and find your kills. Pick one way to connect. You only do this once, and every screen uses it.";

    internal const string EasyTag = "AICHOOSER_03";

    internal const string FreeStartBadge = "★ Free — best to start";

    internal static bool ShowsInUse(AiConnectionOption o) => o.InUse && o.Ready;

    internal static bool NoPlanFound(IReadOnlyList<AiConnectionOption> options) => !options.Any(o => o.Subscription && o.Ready);

    internal static string WayTitle(AiConnectionOption o, IReadOnlyList<AiConnectionOption> options)
    {
        if (o.Subscription)
            return o.Vendor switch
            {
                AiVendor.Anthropic => "I already pay for Claude — no key, no extra cost",
                AiVendor.OpenAI => "I already pay for ChatGPT — no key, no extra cost",
                _ => "My Google account — no key",
            };
        if (o.Vendor == AiVendor.Google)
            return "Paste a key — free with Google" + (NoPlanFound(options) ? "   " + FreeStartBadge : string.Empty);
        return "Paste a key — pay per use";
    }

    internal static AiConnectionOption? StartOption(IReadOnlyList<AiConnectionOption> options, bool firstRun, AiVendor? prefer, AiVendor? avoid)
    {
        if (prefer is { } p)
        {
            var mine = options.Where(o => o.Vendor == p).ToList();
            return mine.FirstOrDefault(o => o.InUse) ?? mine.FirstOrDefault(o => o.Subscription && o.Ready) ?? mine.FirstOrDefault(o => o.Ready) ?? mine.FirstOrDefault(o => !o.Subscription);
        }
        if (avoid is { } a)
            return AiProviderSwitch.Recommended(options.Where(o => o.Vendor != a).ToList())
                ?? options.FirstOrDefault(o => o.Vendor != a && o.Vendor == AiVendor.Google && !o.Subscription);
        var start = options.FirstOrDefault(o => o.InUse);
        if (firstRun || start == null || !start.Ready)
            start = AiProviderSwitch.Recommended(options) ?? options.FirstOrDefault(o => o.Vendor == AiVendor.Google && !o.Subscription) ?? start;
        return start;
    }

    internal static string CompanyName(AiVendor v) => v switch
    {
        AiVendor.Anthropic => "Claude (Anthropic)",
        AiVendor.OpenAI => "ChatGPT (OpenAI)",
        _ => "Gemini (Google)",
    };

    private void Fill()
    {
        var options = AiProviderSwitch.Options(AiProviderSwitch.Store.Current);
        _companies.Children.Clear();
        var row = new UniformGrid { Columns = 3 };
        foreach (AiVendor v in AiProviderSwitch.Order)
        {
            bool inUse = options.Any(o => o.Vendor == v && ShowsInUse(o));
            var rb = new RadioButton
            {
                GroupName = "AiCompany",
                Content = CompanyName(v) + (inUse ? "  ✓" : string.Empty),
                IsChecked = v == _vendor,
                Margin = new Thickness(0, 0, 8, 0),
            };
            AiVendor captured = v;
            rb.IsCheckedChanged += (_, _) =>
            {
                if (rb.IsChecked != true || _vendor == captured) return;
                _vendor = captured;
                var ways = options.Where(o => o.Vendor == captured).ToList();
                _subscription = (ways.FirstOrDefault(o => o.InUse) ?? ways.FirstOrDefault(o => o.Ready) ?? ways[0]).Subscription;
                FillWays(options);
            };
            row.Children.Add(rb);
        }
        _companies.Children.Add(row);
        FillWays(options);
    }

    private void FillWays(IReadOnlyList<AiConnectionOption> options)
    {
        _ways.Children.Clear();
        _status.Text = string.Empty;
        foreach (AiConnectionOption o in options.Where(o => o.Vendor == _vendor))
        {
            var body = new StackPanel { Spacing = 2 };
            string title = WayTitle(o, options);
            body.Children.Add(AiDialogParts.Text(this, title + (ShowsInUse(o) ? "  (in use now)" : string.Empty), true));
            body.Children.Add(AiDialogParts.Text(this, o.Detail, brush: o.Ready ? "AppTextSecondaryBrush" : "AppWarningBrush", size: "AppFontSize11"));
            var rb = new RadioButton { GroupName = "AiWay", Content = body, IsChecked = o.Subscription == _subscription, HorizontalAlignment = HorizontalAlignment.Stretch };
            bool sub = o.Subscription;
            rb.IsCheckedChanged += (_, _) => { if (rb.IsChecked == true) { _subscription = sub; UpdateSummary(); } };
            _ways.Children.Add(new Border
            {
                Child = rb,
                Padding = new Thickness(10, 6),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = ThemeResources.Brush(this, ShowsInUse(o) ? "AppSuccessBrush" : "AppBorderBrush", Brushes.Gray),
            });
        }
        UpdateSummary();
    }

    private AiConnectionOption Selected()
        => AiProviderSwitch.Options(AiProviderSwitch.Store.Current).First(o => o.Vendor == _vendor && o.Subscription == _subscription);

    private void UpdateSummary()
    {
        var o = Selected();
        AiCliTool tool = AiCliBridge.ToolFor(o.Vendor);
        if (o.InUse && o.Ready)
        {
            _summary.Text = $"In use now: {CompanyName(o.Vendor)}, {(o.Subscription ? "your own plan" : "an API key")}. Press Done to keep it.";
            _done.Content = "Done";
        }
        else if (o.Subscription && !o.Ready)
        {
            _summary.Text = InstallFirstLine(AiCliBridge.ToolName(tool));
            _done.Content = $"Get {AiCliBridge.ToolName(tool)}";
        }
        else if (!o.Subscription && !o.Ready)
        {
            _summary.Text = $"Done asks you to paste your {CompanyName(o.Vendor)} key, then switches every feature to it.";
            _done.Content = "Paste key…";
        }
        else
        {
            _summary.Text = $"Press Done to use {CompanyName(o.Vendor)} with {(o.Subscription ? "your own plan" : "your saved key")} everywhere.";
            _done.Content = "Done";
        }
    }

    private async Task DoneAsync()
    {
        var o = Selected();
        if (o.InUse && o.Ready) { Close(); return; }
        AiCliTool tool = AiCliBridge.ToolFor(o.Vendor);
        if (o.Subscription && !o.Ready)
        {
            ShellLauncher.TryOpen(AiCliBridge.InstallPageUrl(tool), "AI tool install page");
            _status.Text = $"The {AiCliBridge.ToolName(tool)} page is open in your browser. After installing and signing in with {AiCliBridge.PlanName(tool)}, press Look again.";
            return;
        }
        if (o.Subscription && !await AiSubscriptionConsentWindow.EnsureAsync(this)) return;
        if (o.Subscription)
        {
            _done.IsEnabled = false;
            _status.Text = $"Checking that {AiCliBridge.ToolName(tool)} is signed in…";
            bool? signedIn;
            try { signedIn = await AiCliBridge.IsSignedInAsync(tool, CancellationToken.None); }
            finally { _done.IsEnabled = true; }
            if (signedIn == false)
            {
                bool opened = AiCliBridge.OpenSignIn(tool);
                _status.Text = opened
                    ? $"{AiCliBridge.ToolName(tool)} is installed but not signed in. A window opened: sign in there with {AiCliBridge.PlanName(tool)}, close it, then press Done again."
                    : $"{AiCliBridge.ToolName(tool)} is installed but not signed in. Open it, sign in with {AiCliBridge.PlanName(tool)}, then press Done again.";
                return;
            }
            _status.Text = string.Empty;
        }
        AiVendor useVendor = o.Vendor;
        if (!o.Subscription && !o.Ready)
        {
            var wizard = new AiSetupWizardWindow(o.Vendor, null, chooseCompanyFirst: false, _reason);
            await wizard.ShowDialog<bool?>(this);
            AiVendor? saved = KeySavedBy(wizard.ConnectedVendor, o.Vendor, v => AiAccountFix.IsUsable(SettingsManager.Instance, v) || (v == AiVendor.OpenAI && ChatGptAuth.IsSignedIn));
            if (saved == null)
            {
                _status.Text = "No key was saved, so nothing changed.";
                Fill();
                return;
            }
            useVendor = saved.Value;
        }
        if (await AiProviderSwitch.UseAsync(useVendor, o.Subscription && useVendor == o.Vendor))
        {
            Changed = true;
            if (o.Subscription) AiToolUpdateWindow.CheckSoon();
            FloatingNotice.Show(Owner as Window ?? this, $"Every AI feature now uses {AiFallback.ConnectionName(AiProviderSwitch.Store.Current, useVendor)}.", NoticeKind.Info);
            Close();
        }
    }

    internal static string InstallFirstLine(string tool)
        => $"{tool} is needed first. Press Get {tool} to open its download page. Install it, open it once, sign in, then press Look again.";

    internal const string SavedVendorTag = "AICONNECTTRUE_01";

    internal static AiVendor? KeySavedBy(AiVendor? connectedInWizard, AiVendor asked, Func<AiVendor, bool> usable)
    {
        if (connectedInWizard is { } connected && usable(connected)) return connected;
        return usable(asked) ? asked : null;
    }

    internal const string FirstTimeTag = "AIFIRSTKEY_01";

    internal static bool GoesStraightToKey(AppSettings s, bool anyToolFound)
        => !anyToolFound && !AiSetup.HasStoredKey(s) && !AiProviderSwitch.Order.Any(s.UsesSubscription);

    public static async Task<bool> ConnectFirstTimeAsync(Window owner, string? reason = null)
    {
        AppSettings s = AiProviderSwitch.Store.Current;
        bool anyTool = await Task.Run(() => AiCliBridge.AllTools.Any(t => AiCliBridge.Find(t) != null));
        if (!GoesStraightToKey(s, anyTool)) return await OpenAsync(owner, firstRun: true);
        RuntimeLog.Info("AiSetup", $"{FirstTimeTag}: nothing connected and no plan tool found; opening the Google key steps directly.");
        var wizard = new AiSetupWizardWindow(AiVendor.Google, null, chooseCompanyFirst: false, reason) { OffersOtherWays = true };
        await wizard.ShowDialog<bool?>(owner);
        if (wizard.WantsOtherWays) return await OpenAsync(owner, firstRun: true);
        AiVendor? saved = KeySavedBy(wizard.ConnectedVendor, AiVendor.Google, v => AiAccountFix.IsUsable(SettingsManager.Instance, v) || (v == AiVendor.OpenAI && ChatGptAuth.IsSignedIn));
        if (saved == null) return false;
        return await AiProviderSwitch.UseAsync(saved.Value, false);
    }

    public static async Task<bool> OpenAsync(Window? owner, bool firstRun = false)
    {
        owner ??= AiDialogParts.Owner();
        var w = new AiConnectWindow(firstRun);
        if (owner == null) { w.Show(); return false; }
        await w.ShowDialog(owner);
        return w.Changed;
    }

    public static async Task<bool> ConnectForAsync(Window owner, AiVendor vendor, AiUsage? usage, string? reason, bool chooseOther = false)
    {
        RuntimeLog.Info("AiSetup", $"{AiProviderSwitch.BrokenKeyTag}: opening the AI chooser for {vendor} ({(chooseOther ? "pick another company" : "same company")}).");
        var s = SettingsManager.Instance;
        if (!chooseOther && reason == null && !AiSetup.HasStoredKey(s))
        {
            await ConnectFirstTimeAsync(owner);
        }
        else
        {
            var w = new AiConnectWindow(!AiSetup.HasStoredKey(s), chooseOther ? null : vendor, reason, chooseOther ? vendor : null);
            await w.ShowDialog(owner);
        }
        s = SettingsManager.Instance;
        AiVendor now = usage.HasValue ? s.GetUsageConfig(usage.Value).Vendor : AiProviderSwitch.VendorInUse(s);
        return AiSetup.UsesOnline(AiSetup.Current()) && AiAccountFix.IsUsable(s, now);
    }

    internal const string StartupEasyTag = "AISTARTEASY_01";

    internal static bool StartupOpensKeySteps(bool anyToolFound) => !anyToolFound;

    public static void OfferOnceAtStartup(Window owner)
    {
        _ = Task.Run(() =>
        {
            AppSettings s = AiProviderSwitch.Store.Current;
            if (s.AiConnectOffered) return;
            bool anyTool = AiCliBridge.AllTools.Any(t => AiCliBridge.Find(t) != null);
            bool alreadyOnPlan = AiProviderSwitch.Order.Any(s.UsesSubscription);
            bool hasAny = AiSetup.HasStoredKey(s);
            if (alreadyOnPlan || (!anyTool && hasAny)) return;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (!await SettingsManager.UpdateOrReportAsync(x => x.AiConnectOffered = true, "Your AI setup reminder")) return;
                    if (!owner.IsVisible) return;
                    if (StartupOpensKeySteps(anyTool))
                    {
                        RuntimeLog.Info("AiSetup", $"{StartupEasyTag}: first start with nothing connected and no plan tool; offering the free Google key steps.");
                        await ConnectFirstTimeAsync(owner);
                    }
                    else await OpenAsync(owner, firstRun: true);
                }
                catch (Exception ex)
                {
                    RuntimeLog.Swallowed(ex);
                }
            });
        });
    }
}

public sealed class AiFallbackWindow : Window
{
    internal const string Title1 = "AI Stopped — Keep Going?";

    public AiFallbackAnswer Answer { get; private set; } = AiFallbackAnswer.Stop;

    public AiFallbackWindow(AiFallbackQuestion q)
    {
        AiDialogParts.Setup(this, Title1, 560);
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        string head = q.Limit != null ? "Your AI reached its limit in the middle of this job" : "Your AI stopped in the middle of this job";
        root.Children.Add(AiDialogParts.Text(this, head, true, "AppWarningBrush", "AppFontSize18"));
        root.Children.Add(AiDialogParts.Text(this, q.Reason));
        root.Children.Add(AiDialogParts.Text(this, "Nothing is lost. Every finished part is saved on this PC. Pick what to do and the job continues from where it stopped. Only this job moves: your next AI job starts with the AI you chose.", brush: "AppTextSecondaryBrush"));
        if (q.Status.Count > 0)
        {
            root.Children.Add(AiDialogParts.Text(this, "Your AIs right now", true));
            root.Children.Add(AiStatusList.Build(this, q.Status));
        }
        if (q.Choices.Count > 0) root.Children.Add(AiDialogParts.Text(this, "Continue with (best first)", true));
        foreach (AiFallbackChoice c in q.Choices)
        {
            var b = AiDialogParts.Button($"{c.Title}  ·  {c.Detail}", "Primary", ai: true);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(0, 2);
            string id = c.ConnectionId.Length > 0 ? c.ConnectionId : AiConnections.MainId(c.Vendor);
            b.Click += (_, _) => { Answer = AiFallbackAnswer.Use(id); Close(); };
            root.Children.Add(b);
        }
        if (q.Choices.Count == 0)
            root.Children.Add(AiDialogParts.Text(this, "Every connected AI is out of its limit right now.", true, "AppWarningBrush"));
        if (q.WaitUntilUtc is { } until)
        {
            var wait = AiDialogParts.Button($"Wait until {until.ToLocalTime():ddd t}, then continue by itself", q.Choices.Count == 0 ? "Primary" : "Secondary");
            wait.HorizontalAlignment = HorizontalAlignment.Stretch;
            wait.Margin = new Thickness(0, 2);
            wait.Click += (_, _) => { Answer = AiFallbackAnswer.Wait(until); Close(); };
            root.Children.Add(wait);
        }
        var stop = AiDialogParts.Button("Stop this job", "Secondary", true);
        stop.Click += (_, _) => { Answer = AiFallbackAnswer.Stop; Close(); };
        var accounts = AiDialogParts.Button("AI accounts…", "Secondary", ai: true);
        accounts.Click += (_, _) => AiAccountsWindow.OpenAsync(this).Forget("The AI accounts window could not open.");
        root.Children.Add(AiDialogParts.Row(accounts, stop));
        AiDialogParts.Finish(this, Title1, root);
    }

    public static void Register()
    {
        AiFallback.Asker = (q, ct) => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            Window? owner = AiDialogParts.Owner();
            if (owner == null || ct.IsCancellationRequested) return AiFallbackAnswer.Stop;
            var w = new AiFallbackWindow(q);
            await w.ShowDialog(owner);
            return w.Answer;
        });
    }
}

public sealed class AiToolUpdateWindow : Window
{
    internal const string Title1 = "Update Available";
    private static int _checking;

    public AiToolUpdateWindow(AiToolUpdate u)
    {
        AiDialogParts.Setup(this, Title1, 480);
        var root = new StackPanel { Spacing = 8 };
        var banner = new Border
        {
            Background = ThemeResources.Brush(this, "AppDangerBrush", Brushes.DarkRed),
            Padding = new Thickness(14, 10),
            Child = new TextBlock { Text = $"⚠ {u.Name} is out of date ({u.Installed} → {u.Latest})", Foreground = Brushes.White, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
        };
        root.Children.Add(banner);
        var inner = new StackPanel { Margin = new Thickness(16, 4, 16, 16), Spacing = 6 };
        inner.Children.Add(AiDialogParts.Text(this, u.Why));
        inner.Children.Add(AiDialogParts.Text(this, "Update installs the newest version with the maker's own official command. Skip hides this until a newer version comes out.", brush: "AppTextSecondaryBrush", size: "AppFontSize11"));
        var status = AiDialogParts.Text(this, string.Empty, brush: "AppTextSecondaryBrush");
        inner.Children.Add(status);
        var skip = AiDialogParts.Button("Skip this version", "Secondary");
        var update = AiDialogParts.Button("Update", "Primary", true);
        async Task SkipAsync()
        {
            await SettingsManager.UpdateOrReportAsync(s => s.SkipToolVersion(u.Key, u.Latest), "Your skipped update");
            Close();
        }
        async Task UpdateAsync()
        {
            update.IsEnabled = skip.IsEnabled = false;
            status.Text = "Updating… this can take a minute.";
            bool ok = await AiToolUpdates.RunUpdateAsync(u.Key, CancellationToken.None);
            status.Text = ok ? "Updated." : "Could not update by itself. The download page is open in your browser.";
            if (ok) Close(); else skip.IsEnabled = true;
        }
        skip.Click += (_, _) => SkipAsync().Forget("Could not save your choice.");
        update.Click += (_, _) => UpdateAsync().Forget("The update could not run.");
        inner.Children.Add(AiDialogParts.Row(skip, update));
        root.Children.Add(inner);
        AiDialogParts.Finish(this, Title1, root);
    }

    public static void CheckSoon()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var updates = await AiToolUpdates.CheckAsync(AiProviderSwitch.Store.Current, CancellationToken.None).ConfigureAwait(false);
                foreach (AiToolUpdate u in updates)
                {
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        Window? owner = AiDialogParts.Owner();
                        if (owner != null) await new AiToolUpdateWindow(u).ShowDialog(owner);
                    });
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Swallowed(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _checking, 0);
            }
        });
    }
}

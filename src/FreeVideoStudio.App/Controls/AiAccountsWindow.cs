using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

internal static class AiStatusList
{
    internal static string Dot(AiConnectionState s) => s switch
    {
        AiConnectionState.Ready => "●  Ready",
        AiConnectionState.Capped => "✖  Out",
        AiConnectionState.NotSignedIn => "✖  Not signed in",
        AiConnectionState.NotWorking => "✖  Not working",
        _ => "○  Not checked",
    };

    internal static string BrushFor(AiConnectionState s) => s switch
    {
        AiConnectionState.Ready => "AppSuccessBrush",
        AiConnectionState.Unknown => "AppTextSecondaryBrush",
        _ => "AppWarningBrush",
    };

    internal static Control Build(Window w, IReadOnlyList<AiConnectionStatus> list)
    {
        var p = new StackPanel { Spacing = 2 };
        int rank = 1;
        foreach (AiConnectionStatus st in list)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*,Auto") };
            var n = AiDialogParts.Text(w, $"{rank++}.", brush: "AppTextSecondaryBrush");
            var name = AiDialogParts.Text(w, st.Connection.Name + (st.Connection.IsWeak ? " · weaker model" : string.Empty));
            var state = AiDialogParts.Text(w, $"{Dot(st.State)}{(st.State is AiConnectionState.Ready or AiConnectionState.Unknown ? string.Empty : " · " + st.Line)}", brush: BrushFor(st.State));
            state.HorizontalAlignment = HorizontalAlignment.Right;
            state.MaxWidth = 300;
            Grid.SetColumn(name, 1);
            Grid.SetColumn(state, 2);
            row.Children.Add(n);
            row.Children.Add(name);
            row.Children.Add(state);
            p.Children.Add(row);
        }
        if (list.Count == 0) p.Children.Add(AiDialogParts.Text(w, "No online AI is connected.", brush: "AppTextSecondaryBrush"));
        return p;
    }
}

public sealed class AiAccountsWindow : Window
{
    internal const string Title1 = "AI Accounts And Backup Order";
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly TextBlock _note;
    private readonly TextBox _name = new() { Watermark = "Name for the new Claude account (e.g. Work)", MinWidth = 260 };
    private string? _confirmRemove;

    public AiAccountsWindow()
    {
        AiDialogParts.Setup(this, Title1, 640);
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        root.Children.Add(AiDialogParts.Text(this, "When an AI reaches its 5-hour or weekly limit, or runs out of credits, the app asks which of these to continue with. Best models are at the top; free Flash models are last. Use ▲ ▼ to change the order.", brush: "AppTextSecondaryBrush"));
        root.Children.Add(_rows);
        _note = AiDialogParts.Text(this, string.Empty, brush: "AppTextSecondaryBrush");
        root.Children.Add(AiDialogParts.Text(this, "Add another Claude account", true));
        root.Children.Add(AiDialogParts.Text(this, "Each account signs in once in its own Claude Code window with a different email. The app keeps only the folder Claude Code writes its sign-in to; it never sees your password.", brush: "AppTextSecondaryBrush", size: "AppFontSize11"));
        var add = AiDialogParts.Button("Add and sign in", "Primary", ai: true);
        add.Click += (_, _) => AddAsync().Forget("The Claude account could not be added.");
        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        addRow.Children.Add(_name);
        addRow.Children.Add(add);
        root.Children.Add(addRow);
        root.Children.Add(_note);
        var reset = AiDialogParts.Button("Reset order", "Secondary");
        reset.Click += (_, _) => SaveAsync(s => s.AiBackupOrder = null).Forget("The order could not be saved.");
        var check = AiDialogParts.Button("Check all now", "Secondary", ai: true);
        check.Click += (_, _) => CheckAllAsync().Forget("The check could not run.");
        var close = AiDialogParts.Button("Close", "Primary", true);
        close.Click += (_, _) => Close();
        root.Children.Add(AiDialogParts.Row(reset, check, close));
        AiDialogParts.Finish(this, Title1, new ScrollViewer { Content = root, MaxHeight = 720 });
        Action refresh = () => Dispatcher.UIThread.Post(Refresh);
        AiLimitLedger.Changed += refresh;
        AiReadiness.Changed += refresh;
        Closed += (_, _) =>
        {
            AiLimitLedger.Changed -= refresh;
            AiReadiness.Changed -= refresh;
        };
        Refresh();
    }

    public static async Task OpenAsync(Window? owner)
    {
        owner ??= AiDialogParts.Owner();
        if (owner == null) return;
        RuntimeLog.Info("UI", $"{AiConnections.Tag}: AI accounts window opened.");
        await new AiAccountsWindow().ShowDialog(owner);
    }

    private void Refresh()
    {
        _rows.Children.Clear();
        AppSettings s = AiProviderSwitch.Store.Current;
        IReadOnlyList<AiConnectionStatus> list = AiConnections.Statuses(s);
        for (int i = 0; i < list.Count; i++)
        {
            AiConnectionStatus st = list[i];
            AiConnection c = st.Connection;
            int index = i;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*,Auto,Auto") };
            row.Children.Add(AiDialogParts.Text(this, $"{i + 1}.", brush: "AppTextSecondaryBrush"));
            var info = new StackPanel();
            info.Children.Add(AiDialogParts.Text(this, c.Name + (c.IsWeak ? " · weaker model" : string.Empty), true));
            info.Children.Add(AiDialogParts.Text(this, $"{AiStatusList.Dot(st.State)}{(st.State == AiConnectionState.Ready ? string.Empty : " · " + st.Line)}", brush: AiStatusList.BrushFor(st.State), size: "AppFontSize11"));
            Grid.SetColumn(info, 1);
            row.Children.Add(info);
            var up = AiDialogParts.Button("▲", "Secondary");
            var down = AiDialogParts.Button("▼", "Secondary");
            up.IsEnabled = i > 0;
            down.IsEnabled = i < list.Count - 1;
            up.Click += (_, _) => MoveAsync(list, index, -1).Forget("The order could not be saved.");
            down.Click += (_, _) => MoveAsync(list, index, +1).Forget("The order could not be saved.");
            var moves = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            moves.Children.Add(up);
            moves.Children.Add(down);
            Grid.SetColumn(moves, 2);
            row.Children.Add(moves);
            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var test = AiDialogParts.Button("Check", "Secondary", ai: true);
            test.Click += (_, _) => CheckOneAsync(c).Forget("The check could not run.");
            acts.Children.Add(test);
            if (c.IsExtraAccount)
            {
                var sign = AiDialogParts.Button("Sign in", "Secondary");
                sign.Click += (_, _) => SignIn(c.ClaudeFolder);
                var remove = AiDialogParts.Button(_confirmRemove == c.Id ? "Click again to remove" : "Remove", "Secondary");
                remove.Click += (_, _) => RemoveAsync(c).Forget("The account could not be removed.");
                acts.Children.Add(sign);
                acts.Children.Add(remove);
            }
            Grid.SetColumn(acts, 3);
            row.Children.Add(acts);
            _rows.Children.Add(row);
        }
        if (list.Count == 0) _rows.Children.Add(AiDialogParts.Text(this, "No online AI is connected. Use Connect AI… first.", brush: "AppTextSecondaryBrush"));
    }

    private static Task<bool> SaveAsync(Action<AppSettings> patch) => SettingsManager.UpdateOrReportAsync(patch, "Your AI accounts");

    private async Task MoveAsync(IReadOnlyList<AiConnectionStatus> list, int index, int by)
    {
        int to = index + by;
        if (to < 0 || to >= list.Count) return;
        var ids = list.Select(x => x.Connection.Id).ToList();
        (ids[index], ids[to]) = (ids[to], ids[index]);
        await SaveAsync(s => s.AiBackupOrder = ids);
        RuntimeLog.Info("Settings", $"{AiConnections.RankTag}: backup order set to {string.Join(", ", ids)}.");
        Refresh();
    }

    private async Task AddAsync()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        if (name.Length == 0) name = $"Account {(AiProviderSwitch.Store.Current.AiExtraAccounts?.Count ?? 0) + 2}";
        if (AiCliBridge.Find(AiCliTool.ClaudeCode) == null)
        {
            _note.Text = "Claude Code is not installed on this PC. Install it first (Connect AI… shows how), then add the account.";
            return;
        }
        string id = Guid.NewGuid().ToString("N")[..8];
        string folder = AiConnections.NewAccountFolder(id);
        var entry = new AiExtraAccount(id, nameof(AiVendor.Anthropic), name, folder);
        if (!await SaveAsync(s => s.AiExtraAccounts = (s.AiExtraAccounts ?? new List<AiExtraAccount>()).Append(entry).ToList())) return;
        RuntimeLog.Info("Settings", $"{AiCliBridge.AccountTag}: Claude account '{name}' added.");
        _name.Text = string.Empty;
        SignIn(folder);
        Refresh();
    }

    private void SignIn(string? folder)
    {
        bool ok = AiCliBridge.OpenSignIn(AiCliTool.ClaudeCode, folder);
        _note.Text = ok ? "A Claude Code window opened. Sign in there with the other email, close it, then press Check." : "Claude Code could not be opened.";
    }

    private async Task RemoveAsync(AiConnection c)
    {
        if (_confirmRemove != c.Id)
        {
            _confirmRemove = c.Id;
            Refresh();
            return;
        }
        _confirmRemove = null;
        string accountId = c.Id["anthropic:".Length..];
        if (!await SaveAsync(s =>
        {
            s.AiExtraAccounts = (s.AiExtraAccounts ?? new List<AiExtraAccount>()).Where(a => a.Id != accountId).ToList();
            if (s.AiBackupOrder != null) s.AiBackupOrder = s.AiBackupOrder.Where(x => x != c.Id).ToList();
        })) return;
        AiConnections.RemoveAccountFolder(c.ClaudeFolder ?? string.Empty);
        AiLimitLedger.Clear(c.Id);
        RuntimeLog.Info("Settings", $"{AiCliBridge.AccountTag}: Claude account removed.");
        Refresh();
    }

    private async Task CheckOneAsync(AiConnection c)
    {
        _note.Text = $"Checking {c.Name}…";
        await Task.Run(() => AiReadiness.CheckOneAsync(c, CancellationToken.None));
        _note.Text = string.Empty;
        Refresh();
    }

    private async Task CheckAllAsync()
    {
        foreach (AiConnection c in AiConnections.All(AiProviderSwitch.Store.Current))
            if (AiLimitLedger.Blocked(c.Id) == null) await CheckOneAsync(c);
    }
}

public sealed class AiLeftoverJobsWindow : Window
{
    internal const string Title1 = "Continue Your Unfinished AI Job?";
    private static int _offered;

    public AiLeftoverJobsWindow(IReadOnlyList<AiLeftoverJob> jobs)
    {
        AiDialogParts.Setup(this, Title1, 520);
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        root.Children.Add(AiDialogParts.Text(this, "An AI job stopped before it finished", true, "AppWarningBrush", "AppFontSize18"));
        foreach (AiLeftoverJob j in jobs.Take(5))
            root.Children.Add(AiDialogParts.Text(this, $"• {j.TaskName}: {j.Finished} finished part(s) saved · {j.NewestUtc.ToLocalTime():g}"));
        root.Children.Add(AiDialogParts.Text(this, "Run the same job again on the same video and settings, and the saved parts are used — no new AI request for them; only the unfinished parts are sent. Saved parts are cleared when the job finishes, or after 7 days.", brush: "AppTextSecondaryBrush"));
        var discard = AiDialogParts.Button("Discard saved parts", "Secondary");
        discard.Click += (_, _) => { AiJobSteps.Discard(); Close(); };
        var keep = AiDialogParts.Button("Keep for my next run", "Primary", true);
        keep.Click += (_, _) => Close();
        root.Children.Add(AiDialogParts.Row(discard, keep));
        AiDialogParts.Finish(this, Title1, root);
    }

    public static void OfferOnceAtStartup(Window owner)
    {
        if (Interlocked.Exchange(ref _offered, 1) == 1) return;
        _ = Task.Run(() =>
        {
            IReadOnlyList<AiLeftoverJob> jobs = AiJobSteps.Leftovers();
            if (jobs.Count == 0) return;
            RuntimeLog.Info("AI", $"{AiJobSteps.Tag}: {jobs.Count} unfinished AI job(s) found at start-up.");
            Dispatcher.UIThread.Post(() => new AiLeftoverJobsWindow(jobs).ShowDialog(owner).Forget("The unfinished-job notice could not open."));
        });
    }
}

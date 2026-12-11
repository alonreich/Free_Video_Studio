using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App.Controls;

public enum NoticeKind
{
    Success,
    Info,
    Warning,
    Error
}

public static class FloatingNotice
{
    private static readonly TimeSpan DedupeWindow = TimeSpan.FromMilliseconds(1400);

    private const int HoldMs = 900;

    internal const string ReadableNoticeTag = "NOTICEREAD_01";

    internal static int HoldMsFor(NoticeKind kind, string text)
    {
        int floor = kind switch
        {
            NoticeKind.Error => 6000,
            NoticeKind.Warning => 4500,
            NoticeKind.Success => CalmFloorMs,
            _ => CalmFloorMs
        };
        int reading = 1200 + 60 * Math.Max(0, (text ?? string.Empty).Length);
        return Math.Clamp(Math.Max(floor, reading), HoldMs, 15000);
    }

    internal static Avalonia.Automation.AutomationLiveSetting LiveSettingFor(NoticeKind kind)
        => kind is NoticeKind.Error or NoticeKind.Warning
            ? Avalonia.Automation.AutomationLiveSetting.Assertive
            : Avalonia.Automation.AutomationLiveSetting.Polite;

    private const int FadeFrames = 25;

    internal const int CalmFloorMs = 3000;

    internal const string SolidNoticeTag = "NOTICESOLID_01";

    internal static readonly TimeSpan StickyErrorCap = TimeSpan.FromSeconds(60);

    private const int MaxConcurrent = 3;

    private const string PreferredHostName = "OverlayCanvas";

    public const string StackTag = "NOTICESTACK_01";

    internal static readonly TimeSpan MergeWindow = TimeSpan.FromMilliseconds(1000);

    internal const int MaxMergedLines = 4;

    internal const double CentredFontSize = 16;

    internal const double TopOffset = 56;

    internal const double StackGap = 8;

    internal const double FadeRise = 0;

    private sealed class NoticeItem
    {
        public required Border Pill;
        public required TextBlock Label;
        public bool Sticky;
        public NoticeKind Kind;
        public Control? Anchor;
        public DateTime Born;
        public DateTime HideAt;
        public bool Fading;
        public double BaseY;
        public int Lines = 1;
    }

    private sealed class HostState
    {
        public Canvas? Canvas;
        public string LastText = "";
        public DateTime LastShown = DateTime.MinValue;
        public DateTime LastInput = DateTime.MinValue;
        public bool InputHooked;
        public readonly List<NoticeItem> Live = new();
    }

    private static readonly ConditionalWeakTable<Window, HostState> Hosts = new();

    internal static Action<Window, string, NoticeKind>? NoticeHookForTesting { get; set; }

    internal static IReadOnlyList<(string Text, double Top)> LiveForTesting(Window window)
    {
        if (!Hosts.TryGetValue(window, out HostState? st) || st == null) return Array.Empty<(string, double)>();
        var list = new List<(string, double)>();
        foreach (var item in st.Live) list.Add((item.Label.Text ?? "", item.BaseY));
        return list;
    }

    public static void Show(Window? window, string text, NoticeKind kind = NoticeKind.Warning)
    {
        if (window == null || string.IsNullOrWhiteSpace(text)) return;

        try
        {
            if (Dispatcher.UIThread.CheckAccess()) ShowCore(window, text, kind, null);
            else Dispatcher.UIThread.Post(() => ShowCore(window, text, kind, null));
        }
        catch (Exception ex) { SafeLog($"Show failed: {ex.Message}"); }
    }

    public static void ShowAt(Window? window, Control? anchor, string text, NoticeKind kind = NoticeKind.Warning)
    {
        if (window == null || string.IsNullOrWhiteSpace(text)) return;

        try
        {
            if (Dispatcher.UIThread.CheckAccess()) ShowCore(window, text, kind, anchor);
            else Dispatcher.UIThread.Post(() => ShowCore(window, text, kind, anchor));
        }
        catch (Exception ex) { SafeLog($"ShowAt failed: {ex.Message}"); }
    }

    public static void Success(Window? window, string text) => Show(window, text, NoticeKind.Success);
    public static void Info(Window? window, string text) => Show(window, text, NoticeKind.Info);
    public static void Warn(Window? window, string text)
    {
        if (window != null && !string.IsNullOrWhiteSpace(text)) UiSoundEffect.PlayWarning();
        Show(window, text, NoticeKind.Warning);
    }

    public static void Error(Window? window, string text)
    {
        if (window != null && !string.IsNullOrWhiteSpace(text)) UiSoundEffect.PlayError();
        Show(window, text, NoticeKind.Error);
    }

    public static void Clear(Window? window)
    {
        if (window == null) return;
        try
        {
            if (!Hosts.TryGetValue(window, out HostState? st) || st == null) return;
            if (st.Canvas != null)
            {
                foreach (var item in st.Live.ToArray()) st.Canvas.Children.Remove(item.Pill);
            }
            st.Live.Clear();
            st.LastText = "";
            st.LastShown = DateTime.MinValue;
        }
        catch (Exception ex) { SafeLog($"Clear failed: {ex.Message}"); }
    }

    private static void ShowCore(Window window, string text, NoticeKind kind, Control? anchor)
    {
        try
        {
            HostState st = Hosts.GetValue(window, _ => new HostState());

            DateTime now = DateTime.UtcNow;
            if (string.Equals(st.LastText, text, StringComparison.Ordinal) && now - st.LastShown < DedupeWindow) return;
            st.LastText = text;
            st.LastShown = now;
            NoticeHookForTesting?.Invoke(window, text, kind);

            Canvas? host = EnsureHost(window, st);
            if (host == null) return;
            int hold = HoldMsFor(kind, text);

            if (anchor == null && TryMerge(st, host, text, kind, now, hold)) return;

            while (st.Live.Count >= MaxConcurrent)
            {
                var oldest = st.Live[0];
                st.Live.RemoveAt(0);
                host.Children.Remove(oldest.Pill);
            }

            HookInput(window, st);
            (IBrush accent, IBrush fill, IBrush ink) = Palette(window, kind);
            double size = Infrastructure.ThemeManager.ScaledFontSize(anchor != null ? 12 : CentredFontSize);

            var label = new TextBlock
            {
                Foreground = ink,
                FontSize = size,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };

            var icon = new TextBlock
            {
                Text = IconFor(kind),
                Foreground = accent,
                FontSize = size + 2,
                FontWeight = FontWeight.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            Grid.SetColumn(label, 1);
            row.Children.Add(icon);
            row.Children.Add(label);

            Color shadow = Infrastructure.ThemeResources.Colour(window, "AppPopupShadowColor", Color.FromArgb(0x66, 0, 0, 0));
            var pill = new Border
            {
                Background = fill,
                BorderBrush = accent,
                BorderThickness = new Thickness(4, 1, 1, 1),
                CornerRadius = new CornerRadius(8),
                Padding = anchor != null ? new Thickness(12, 7) : new Thickness(14, 10, 18, 10),
                MaxWidth = anchor != null ? 340 : 560,
                BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 4, Blur = 14, Color = shadow }),
                IsHitTestVisible = false,
                Opacity = 0,
                Child = row
            };

            Avalonia.Automation.AutomationProperties.SetLiveSetting(label, LiveSettingFor(kind));
            Avalonia.Automation.AutomationProperties.SetLiveSetting(pill, LiveSettingFor(kind));
            host.Children.Add(pill);
            var item = new NoticeItem
            {
                Pill = pill,
                Label = label,
                Kind = kind,
                Anchor = anchor,
                Born = now,
                HideAt = now + TimeSpan.FromMilliseconds(hold),
                Sticky = anchor == null && StaysUntilInput(kind),
            };
            st.Live.Add(item);
            label.Text = text;
            Avalonia.Automation.AutomationProperties.SetName(pill, text);
            if (anchor != null) item.BaseY = PlaceAnchored(host, pill, anchor);
            else Restack(st, host);
            pill.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.DoubleTransition { Property = Canvas.TopProperty, Duration = TimeSpan.FromMilliseconds(180) },
                new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) }
            };
            AnimateAsync(st, host, item).Forget();
        }
        catch (Exception ex) { SafeLog($"ShowCore failed: {ex.Message}"); }
    }

    private static bool TryMerge(HostState st, Canvas host, string text, NoticeKind kind, DateTime now, int hold)
    {
        NoticeItem? recent = null;
        for (int i = st.Live.Count - 1; i >= 0; i--)
        {
            if (st.Live[i].Anchor != null) continue;
            recent = st.Live[i];
            break;
        }
        if (recent == null || recent.Fading || recent.Kind != kind || now - recent.Born > MergeWindow || recent.Lines >= MaxMergedLines) return false;
        recent.Label.Text = recent.Label.Text + Environment.NewLine + text;
        recent.Lines++;
        recent.Born = now;
        DateTime until = now + TimeSpan.FromMilliseconds(hold);
        if (until > recent.HideAt) recent.HideAt = until;
        Avalonia.Automation.AutomationProperties.SetName(recent.Pill, recent.Label.Text);
        Restack(st, host);
        return true;
    }

    internal static IReadOnlyList<double> StackTops(IReadOnlyList<double> heightsOldestFirst, double hostHeight)
    {
        var tops = new double[heightsOldestFirst.Count];
        double y = Math.Min(TopOffset, Math.Max(8, hostHeight / 4));
        for (int i = 0; i < heightsOldestFirst.Count; i++)
        {
            tops[i] = y;
            y += heightsOldestFirst[i] + StackGap;
        }
        return tops;
    }

    private static void Restack(HostState st, Canvas host)
    {
        double hostW = host.Bounds.Width;
        double hostH = host.Bounds.Height;
        var centred = st.Live.FindAll(i => i.Anchor == null);
        var heights = new List<double>(centred.Count);
        foreach (var item in centred)
        {
            item.Pill.Measure(new Size(hostW > 0 ? hostW : 900, double.PositiveInfinity));
            heights.Add(item.Pill.DesiredSize.Height);
        }
        double hh = hostH > 0 ? hostH : Math.Max(200, heights.Count * 60);
        var tops = StackTops(heights, hh);
        for (int i = 0; i < centred.Count; i++)
        {
            var item = centred[i];
            double pw = item.Pill.DesiredSize.Width;
            Canvas.SetLeft(item.Pill, Math.Max(8, ((hostW > 0 ? hostW : pw) - pw) / 2));
            item.BaseY = tops[i];
            if (!item.Fading) Canvas.SetTop(item.Pill, tops[i]);
        }
    }

    private static double PlaceAnchored(Canvas host, Border pill, Control anchor)
    {
        try
        {
            if (anchor.GetVisualRoot() != null && anchor.Bounds.Width > 0)
            {
                Point? tl = anchor.TranslatePoint(new Point(0, 0), host);
                if (tl.HasValue)
                {
                    double hostWa = host.Bounds.Width;
                    pill.Measure(new Size(hostWa > 0 ? hostWa : 340, double.PositiveInfinity));
                    double pwA = pill.DesiredSize.Width;
                    double phA = pill.DesiredSize.Height;

                    double ax = tl.Value.X + (anchor.Bounds.Width - pwA) / 2.0;
                    double ay = tl.Value.Y - phA - 10;

                    if (ay < 4) ay = tl.Value.Y + anchor.Bounds.Height + 10;

                    if (hostWa > 0) ax = Math.Max(4, Math.Min(hostWa - pwA - 4, ax));
                    else ax = Math.Max(4, ax);

                    double hostHa = host.Bounds.Height;
                    if (hostHa > 0) ay = Math.Max(4, Math.Min(hostHa - phA - 4, ay));
                    else ay = Math.Max(4, ay);

                    Canvas.SetLeft(pill, ax);
                    Canvas.SetTop(pill, ay);
                    return ay;
                }
            }
        }
        catch (Exception ex) { SafeLog($"Anchored placement failed: {ex.Message}"); }
        Canvas.SetLeft(pill, 8);
        Canvas.SetTop(pill, 8);
        return 8;
    }

    private static async Task AnimateAsync(HostState st, Canvas host, NoticeItem item)
    {
        try
        {
            item.Pill.Opacity = 1;

            await Task.Delay(1);
            if (!st.Live.Contains(item)) return;
            if (item.Anchor != null) item.BaseY = PlaceAnchored(host, item.Pill, item.Anchor);
            else Restack(st, host);

            while (DateTime.UtcNow < item.HideAt)
            {
                int wait = (int)Math.Clamp((item.HideAt - DateTime.UtcNow).TotalMilliseconds, 16, 120);
                await Task.Delay(wait);
                if (!st.Live.Contains(item)) return;
            }

            while (item.Sticky && st.LastInput <= item.Born && DateTime.UtcNow - item.Born < StickyErrorCap)
            {
                await Task.Delay(120);
                if (!st.Live.Contains(item)) return;
            }

            item.Fading = true;
            item.Pill.Transitions = null;
            for (int i = 1; i <= FadeFrames; i++)
            {
                if (!st.Live.Contains(item)) return;

                double progress = (double)i / FadeFrames;
                double eased = 1.0 - Math.Pow(1.0 - progress, 2.0);
                item.Pill.Opacity = 1.0 - progress;
                Canvas.SetTop(item.Pill, item.BaseY - FadeRise * eased);
                await Task.Delay(16);
            }
        }
        catch (Exception ex) { SafeLog($"Animation failed: {ex.Message}"); }
        finally
        {
            try
            {
                bool wasLive = st.Live.Remove(item);
                host.Children.Remove(item.Pill);
                if (wasLive && item.Anchor == null) Restack(st, host);
            }
            catch (Exception ex) { SafeLog($"Notice cleanup failed: {ex.Message}"); }
        }
    }

    private static Canvas? EnsureHost(Window window, HostState st)
    {
        if (st.Canvas != null && st.Canvas.Parent != null) return st.Canvas;

        Canvas? declared = window.FindControl<Canvas>(PreferredHostName);
        if (declared != null)
        {
            declared.IsHitTestVisible = false;
            st.Canvas = declared;
            return declared;
        }

        Panel? root = ResolveHostPanel(window);
        if (root == null)
        {
            SafeLog("No host panel — notice suppressed.");
            return null;
        }

        var created = new Canvas
        {
            Name = PreferredHostName,
            IsHitTestVisible = false,
            ZIndex = int.MaxValue - 1000
        };
        CoverWholeHost(root, created);
        root.Children.Add(created);
        st.Canvas = created;
        return created;
    }

    private static Panel? ResolveHostPanel(Window window) => OverlayHostLayout.ResolveHostPanel(window);

    private static void CoverWholeHost(Panel host, Control child) => OverlayHostLayout.CoverWholeHost(host, child);

    internal static string IconFor(NoticeKind kind) => kind switch
    {
        NoticeKind.Success => "\u2713",
        NoticeKind.Info => "\u2139",
        NoticeKind.Error => "\u2715",
        _ => "\u26A0"
    };

    internal static bool StaysUntilInput(NoticeKind kind) => kind == NoticeKind.Error;

    private static void HookInput(Window window, HostState st)
    {
        if (st.InputHooked) return;
        st.InputHooked = true;
        window.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, _) => st.LastInput = DateTime.UtcNow, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        window.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, _) => st.LastInput = DateTime.UtcNow, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
    }

    private static (IBrush Accent, IBrush Fill, IBrush Ink) Palette(Control? host, NoticeKind kind)
    {
        string accentKey = kind switch
        {
            NoticeKind.Success => "AppSuccessBrush",
            NoticeKind.Info => "AppInfoBrush",
            NoticeKind.Error => "AppDangerBrush",
            _ => "AppWarningBrush"
        };

        IBrush accent = Res(host, accentKey, new SolidColorBrush(Color.Parse("#facc15")));
        IBrush fill = Res(host, "AppSurfaceBrush", new SolidColorBrush(Color.Parse("#1e293b")));
        IBrush ink = Res(host, "AppTextPrimaryBrush", Brushes.White);
        return (accent, fill, ink);
    }

    private static IBrush Res(Control? host, string key, IBrush fallback)
        => Infrastructure.ThemeResources.Brush(host, key, fallback);

    private static void SafeLog(string message)
    {
        try { RuntimeLog.Info("NOTICE", message); }
        catch (Exception) { }
    }
}

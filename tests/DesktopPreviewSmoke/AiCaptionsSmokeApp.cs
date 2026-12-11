using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FreeVideoStudio.App;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.DesktopPreviewSmoke;

internal sealed class AiCaptionsSmokeApp : AvaloniaApp
{
    private const double TrimStart = 5, TrimEnd = 39.7;
    private static string _media = "";
    private static string _partOne = "[]", _partTwo = "[]";
    private static string? _refusal;
    private static int _requests;

    private const string Story = """
        {"summary":"A fight that ends well.","events":[],"beats":[
          {"start":0,"end":14,"phase":"beginning","what":"Opening."},{"start":14,"end":22,"phase":"build-up","what":"Crossing."},
          {"start":22,"end":35,"phase":"climax","what":"Ending."}],
         "highlights":[{"t":1,"why":"first contact","kind":"danger"},{"t":14.4,"why":"crosses over","kind":"decision"},{"t":32,"why":"it is over","kind":"payoff"}]}
        """;

    private const string LoudOne = """
        [{"start":1,"end":3,"event":1,"moment":"danger","text":"One two three four five six seven eight","confidence":0.9},
         {"start":6,"end":8,"event":6,"moment":"escape","text":"Green river stones under cold water","confidence":0.9},
         {"start":9,"end":11,"event":9,"moment":"payoff","text":"Bright paper lamps near wooden doors","confidence":0.9}]
        """;

    private const string LoudTwo = """
        [{"start":8,"end":10,"event":8,"moment":"danger","text":"Loud metal drums behind brick walls","confidence":0.9},
         {"start":13,"end":15,"event":13,"moment":"payoff","text":"Soft yellow birds sing loudly","confidence":0.9}]
        """;

    private const string Fits = """[{"start":14.6,"end":16.8,"event":14.4,"moment":"decision","text":"Taking the long way","confidence":0.9}]""";

    internal static void CreateMedia()
    {
        _media = Path.Combine(Program.Work, "ai-captions.mp4");
        var start = new ProcessStartInfo(Path.Combine(Program.Root, "binaries", "ffmpeg.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=45",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=45", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", _media })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000)) { process.Kill(true); throw new TimeoutException("AI captions fixture timeout."); }
        if (process.ExitCode != 0) throw new InvalidOperationException(errors.GetAwaiter().GetResult());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        VideoRenderMode.Initialize();
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var window = new Window { Title = "Free Video Studio — AI captions desktop regression", Width = 500, Height = 300 };
        desktop.MainWindow = window;
        window.Opened += async (_, _) => await RunAsync(desktop, window);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task<T> WaitForAsync<T>(Func<T?> find, int ms, string what) where T : class
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (find() is { } found) return found;
            Require(clock.ElapsedMilliseconds < ms, what);
            await Task.Delay(30);
        }
    }

    private static void SetStatic(Type type, string name, object? value)
        => (type.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Update the desktop test: {type.Name}.{name} is gone.")).SetValue(null, value);

    private static void UseScriptedAi()
    {
        SettingsManager.Update(s =>
        {
            s.AiMode = AiMode.OnlineOnly;
            s.SetUsesSubscription(AiVendor.Anthropic, true);
            s.AiDefaultUsage = new AiUsageConfig { Vendor = AiVendor.Anthropic, Model = "sonnet" };
            s.AiUsageOverrides = [];
            s.AiCommentaryCloudConsent = true;
            s.AiCommentaryCloudConsentVendor = AiVendor.Anthropic;
        });
        AiCliBridge.WorkRoot = Path.Combine(Program.Work, "cli");
        SetStatic(typeof(AiCliBridge), "FindOverride", (Func<AiCliTool, AiCliLaunch?>)(t => new AiCliLaunch(t, "scripted-ai.exe", [], "scripted", false)));
        SetStatic(typeof(AiCliBridge), "ExecOverride",
            (Func<AiCliLaunch, IReadOnlyList<string>, string, string, TimeSpan, CancellationToken, Task<AiCliRunResult>>)AnswerAsync);
        SetStatic(typeof(CommentarySound), "ProbeForTests", (Func<string, double, double, CancellationToken, Task<SoundEvidence>>)((_, from, length, _) =>
        {
            double gapStart = TrimStart + 14.4 - from, gapEnd = TrimStart + 16.95 - from;
            var loud = new List<TimeSpanSec>();
            if (gapStart > 0) loud.Add(new(0, Math.Min(length, gapStart)));
            if (gapEnd < length) loud.Add(new(Math.Max(0, gapEnd), length));
            return Task.FromResult(new SoundEvidence(loud, SoundEvidenceSource.Measured));
        }));
    }

    private static async Task<AiCliRunResult> AnswerAsync(AiCliLaunch launch, IReadOnlyList<string> args, string stdin, string work, TimeSpan wait, CancellationToken ct)
    {
        if (stdin.Contains("connection check", StringComparison.Ordinal)) return Reply("""{"ok":true}""");
        Interlocked.Increment(ref _requests);
        if (_refusal is { } refusal) return new AiCliRunResult(1, string.Empty, refusal, string.Empty);
        if (stdin.Contains("This clip is part 1 of 2", StringComparison.Ordinal))
        {
            await Task.Delay(600, ct);
            return Reply(_partOne);
        }
        if (stdin.Contains("This clip is part 2 of 2", StringComparison.Ordinal)) return Reply(_partTwo);
        return Reply(Story);
    }

    private static AiCliRunResult Reply(string answer) => new(0, JsonSerializer.Serialize(new object[]
    {
        new { type = "result", subtype = "success", is_error = false, result = answer, usage = new { input_tokens = 10, cache_creation_input_tokens = 9000, output_tokens = 400 } }
    }), string.Empty, string.Empty);

    private static IEnumerable<Window> Windows(IClassicDesktopStyleApplicationLifetime desktop) => desktop.Windows.Where(w => w.IsVisible).ToList();

    private static Button FindButton(Window window, string content) =>
        window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == content)
        ?? throw new InvalidOperationException($"Update the desktop test: no \"{content}\" button in {window.GetType().Name}.");

    private static void Press(Button button)
    {
        Require(button.IsEffectivelyEnabled, $"The \"{button.Content ?? button.Name}\" button is disabled.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (button.Command is { } command && command.CanExecute(button.CommandParameter)) command.Execute(button.CommandParameter);
    }

    private static void Picture(Window window, string name)
    {
        var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
        using var picture = new RenderTargetBitmap(size);
        picture.Render(window);
        picture.Save(Path.Combine(Program.Work, name + ".png"));
    }

    private static async Task<Window> GenerateAsync(IClassicDesktopStyleApplicationLifetime desktop, GranularSpeedEditorWindow editor, bool speak)
    {
        var button = editor.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "AiCommentaryBtn")
            ?? throw new InvalidOperationException("Update the desktop test: AiCommentaryBtn is gone.");
        Press(button);
        var setup = await WaitForAsync(() => Windows(desktop).OfType<AiCommentaryDialogWindow>().FirstOrDefault(), 10000,
            "The captions window did not open. Open windows: " + string.Join(", ", Windows(desktop).Select(w => w.GetType().Name)));
        await Task.Delay(300);
        if (setup.FindControl<ToggleSwitch>("SpeakItSwitch") is { } speakIt) speakIt.IsChecked = speak;
        Press(FindButton(setup, "GENERATE CAPTIONS"));
        return await WaitForAsync(() =>
        {
            foreach (var w in Windows(desktop).OfType<ConfirmDialogWindow>())
                if (w.FindControl<Button>(_refusal == null ? "YesBtn" : "NoBtn") is { IsVisible: true } answer) Press(answer);
            return Windows(desktop).FirstOrDefault(w => w is ErrorDialogWindow || w.GetType().Name.Contains("CaptionReview", StringComparison.Ordinal));
        }, 45000, "AI captions did not finish with a message or a review.");
    }

    private static async Task RunAsync(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        int code = 1;
        try
        {
            UseScriptedAi();
            var mine = new CaptionTrack(CaptionStyle.Karaoke, CaptionPosition.BottomContent, CaptionTone.Hype, "English", [new CaptionLine(1, 6, 8, "My own line")]);
            var editor = await GranularSpeedEditorWindow.CreateAsync(_media, TrimStart * 1000, TrimEnd * 1000, null, 1.1, existingCaptions: mine);
            editor.Show(window);
            await WaitForAsync(() => editor.FindControl<MpvVideoView>("GranularVideoHost")?.IpcClient is { Duration: > 0 } ipc ? ipc : null, 15000, "The Speed Editor's preview never opened the clip.");
            CoachOverlay.Cancel(editor);
            var editField = typeof(GranularSpeedEditorWindow).GetField("_edit", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Update the desktop test: _edit is gone.");
            CaptionTrack? Applied() => ((FreeVideoStudio.Core.Editing.GranularEditSession)editField.GetValue(editor)!).CaptionTrack;
            string Text(Window w, string name) => w.FindControl<TextBlock>(name)?.Text ?? string.Empty;

            async Task CheckMessageAsync(string picture, string title, string[] has, string[] hasNot)
            {
                var dialog = await GenerateAsync(desktop, editor, speak: false);
                await Task.Delay(300);
                Picture(dialog, picture);
                Require(dialog is ErrorDialogWindow, $"{picture}: a review opened instead of a message.");
                string message = Text(dialog, "MessageText");
                Console.WriteLine($"--- {picture}: {Text(dialog, "DialogTitle")}\n{message}\n[usage] {dialog.FindControl<SelectableTextBlock>("UsageText")?.Text}");
                Require(Text(dialog, "DialogTitle") == title, $"{picture}: the title is \"{Text(dialog, "DialogTitle")}\".");
                foreach (string part in has) Require(message.Contains(part, StringComparison.Ordinal), $"{picture}: the message does not say \"{part}\".");
                foreach (string part in hasNot) Require(!message.Contains(part, StringComparison.Ordinal), $"{picture}: the message wrongly says \"{part}\".");
                string cause = dialog.FindControl<Border>("DetailContainer") is { IsVisible: true } ? dialog.FindControl<SelectableTextBlock>("DetailText")?.Text ?? "" : "";
                Require(!cause.Contains("Allowance", StringComparison.Ordinal), $"{picture}: the allowance is shown as the root cause.");
                Press(FindButton(dialog, "OKAY"));
                await WaitForAsync(() => Windows(desktop).Contains(dialog) ? null : desktop, 5000, $"{picture}: OKAY did not close the message.");
                Require(ReferenceEquals(Applied(), mine), $"{picture}: the existing captions were changed.");
                var button = editor.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AiCommentaryBtn");
                await WaitForAsync(() => button.IsEffectivelyEnabled ? button : null, 5000, $"{picture}: the AI captions button stayed disabled.");
            }

            (_partOne, _partTwo) = (LoudOne, LoudTwo);
            await CheckMessageAsync("none-fit", "No Caption Fit This Part",
                ["suggested 5 captions, but none of them fit", "Your existing captions were not changed.", "Selected block only"], ["Allowance", "SPEAK IT", "voice"]);
            (_partOne, _partTwo) = ("[]", "[]");
            await CheckMessageAsync("none-suggested", "The AI Suggested No Captions", ["suggested no captions", "Your existing captions were not changed."], ["Allowance"]);
            _refusal = "The scripted AI crashed.";
            await CheckMessageAsync("ai-failed", "AI Commentary Stopped", ["could not finish"], ["Allowance"]);
            _refusal = null;

            (_partOne, _partTwo) = (Fits, "[]");
            var review = await GenerateAsync(desktop, editor, speak: false);
            await Task.Delay(500);
            Picture(review, "one-fits");
            Require(review is not ErrorDialogWindow, "The line that fits was refused.");
            Require(ReferenceEquals(Applied(), mine), "The new captions replaced the old ones before they were accepted.");
            Require(review.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text == "Taking the long way")
                || review.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Taking the long way", StringComparison.Ordinal) == true), "The review does not show the new line.");

            Console.WriteLine($"PASS: AI captions show what happened for none-fit, none-suggested, failed and one-fits runs; own captions kept; {_requests} scripted requests, nothing sent online. Pictures: {Program.Work}");
            code = 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: AI captions desktop: " + (ex is TargetInvocationException { InnerException: { } inner } ? inner : ex));
        }
        Environment.ExitCode = code;
        Console.Out.Flush();
        desktop.Shutdown(code);
        await Task.Delay(5000);
        Environment.Exit(code);
    }
}

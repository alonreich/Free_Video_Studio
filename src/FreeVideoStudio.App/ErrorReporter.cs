using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public static class ErrorReporter
{
    private static bool _dialogOpen;

    private static readonly string[] NoisePrefixes =
    {
        "frame=", "size=", "bitrate=", "speed=", "video:", "audio:", "Press [q]",
        "built with", "configuration:", "libav", "libsw", "libpost", "Input #", "Output #",
        "Stream #", "Metadata:", "encoder ", "  ", "Duration:"
    };

    private static readonly (string Needle, string PlainEnglish)[] KnownCauses =
    {
        ("No space left on device",
            "The drive ran out of free space while writing the video."),
        ("Disk quota exceeded",
            "The drive ran out of free space while writing the video."),
        ("moov atom not found",
            "The source video file is incomplete or corrupt, so it could not be read."),
        ("Invalid data found when processing input",
            "The source file is corrupt or is not a video format the app can read."),
        ("Impossible to convert between the formats",
            "The video filter chain could not process the frames it was given. This is an internal pipeline error, not a problem with your file."),
        ("Unknown encoder",
            "The requested video encoder is not available in this build of FFmpeg."),
        ("Cannot load nvcuda",
            "The NVIDIA driver could not be loaded, so the graphics card cannot be used for this export."),
        ("OpenEncodeSessionEx failed",
            "The graphics card refused a new encoding session. Close other apps that are recording or streaming and try again."),
        ("No NVENC capable devices found",
            "No NVIDIA encoder was found on this machine."),
        ("Permission denied",
            "Windows blocked access to a file or folder needed for this operation."),
        ("Access is denied",
            "Windows blocked access to a file or folder needed for this operation."),
        ("No such file or directory",
            "A file the app needed was missing or had been moved."),
        ("Output file is empty",
            "FFmpeg produced an empty file — nothing was encoded."),
        ("Conversion failed",
            "FFmpeg stopped before it finished encoding."),
        ("Error initializing",
            "A component of the encoding pipeline failed to start."),
        ("Error opening",
            "A file or device could not be opened."),
        ("Error while",
            "FFmpeg hit an error part-way through the job."),
        ("Invalid argument",
            "FFmpeg rejected one of the settings the app sent it."),
        ("Google servers are temporarily overloaded",
            "Google AI servers are temporarily experiencing high demand or rate limits. Please wait a moment and try again."),
        ("temporarily overloaded",
            "Google AI servers are temporarily experiencing high demand. Please wait a moment and try again."),
        ("rate limit reached",
            "Gemini free rate limit has been reached (15 requests/min). Please wait 30 seconds before retrying."),
        ("Resource has been exhausted",
            "Gemini API quota or rate limit has been exhausted. Check your Google AI Studio plan or wait before retrying."),
        ("Invalid Gemini API Key",
            "The Gemini API key is invalid or unauthorized. Please verify your API key in Settings > AI Tracking."),
        ("API_KEY_INVALID",
            "The Gemini API key is invalid or unauthorized. Please verify your API key in Settings > AI Tracking."),
    };

    public static async Task ShowNoticeAsync(Window? owner, string title, string message, string? usageDetail = null)
    {
        RuntimeLog.Info(title.ToUpperInvariant(), message);
        if (Dispatcher.UIThread.CheckAccess())
            await ShowCoreAsync(owner, title, message, null, usageDetail, notice: true);
        else
            await Dispatcher.UIThread.InvokeAsync(() => ShowCoreAsync(owner, title, message, null, usageDetail, notice: true));
    }

    public static async Task ShowAsync(Window? owner, string title, string message, string? rawDetail = null, string? usageDetail = null)
    {
        string rootCause = ExtractRootCause(rawDetail);
        string explanation = TranslateCause(rawDetail, rootCause);

        string fullMessage = string.IsNullOrEmpty(explanation)
            ? message
            : message + Environment.NewLine + Environment.NewLine + explanation;

        RuntimeLog.Fail(title.ToUpperInvariant(), message);
        if (!string.IsNullOrWhiteSpace(rootCause))
        {
            RuntimeLog.Fail(title.ToUpperInvariant(), $"Root cause: {rootCause}");
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            await ShowCoreAsync(owner, title, fullMessage, rootCause, usageDetail);
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(
                () => ShowCoreAsync(owner, title, fullMessage, rootCause, usageDetail));
        }
    }

    public static async Task ShowAsync(Window? owner, FreeVideoStudio.Core.Media.ExportFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        string title = failure.Category switch
        {
            FreeVideoStudio.Core.Media.ExportFailureCategory.Cancellation => "Export cancelled",
            FreeVideoStudio.Core.Media.ExportFailureCategory.Timeout => "Export timed out",
            _ => failure.Stage == FreeVideoStudio.Core.Media.ExportStage.Finalizing ? "Save failed" : "Export failed"
        };

        string message = failure.Summary;
        string detail = failure.FormatDiagnosticReport();
        string rootCause = failure.SpecificCause ?? failure.Category.ToString();

        RuntimeLog.Fail(title.ToUpperInvariant(), message);
        if (!string.IsNullOrWhiteSpace(rootCause))
        {
            RuntimeLog.Fail(title.ToUpperInvariant(), $"Root cause: {rootCause}");
        }
        if (!string.IsNullOrWhiteSpace(detail))
        {
            RuntimeLog.Debug(title.ToUpperInvariant(), $"Diagnostic details:\n{detail}");
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            await ShowCoreAsync(owner, title, message, detail);
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(
                () => ShowCoreAsync(owner, title, message, detail));
        }
    }

    public static void Show(Window? owner, FreeVideoStudio.Core.Media.ExportFailure failure)
    {
        ShowAsync(owner, failure).Forget();
    }

    public static void Show(Window? owner, string title, string message, string? rawDetail = null)
    {
        ShowAsync(owner, title, message, rawDetail).Forget();
    }

    private static async Task ShowCoreAsync(Window? owner, string title, string message, string? rootCause, string? usageDetail = null, bool notice = false)
    {
        if (_dialogOpen)
        {
            RuntimeLog.Info("ErrorDialog", $"Suppressed a second failure dialog while one was open: {title}");
            return;
        }

        _dialogOpen = true;
        try
        {
            var dlg = new Controls.ErrorDialogWindow();
            dlg.SetTitle(title);
            dlg.SetMessage(message);
            dlg.SetDetail(rootCause);
            dlg.SetUsage(usageDetail);
            if (notice) dlg.ShowAsNotice();
            dlg.SetLogPath(RuntimeLog.LogPath);

            if (owner != null && owner.IsVisible)
            {
                await dlg.ShowDialog(owner);
            }
            else
            {
                dlg.Show();
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Fail("ErrorDialog", $"Failed to display the error dialog: {ex.Message}");
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    public static string ExtractRootCause(string? rawDetail)
    {
        string? fromRaw = ScanForCause(rawDetail);
        if (!string.IsNullOrWhiteSpace(fromRaw)) return Truncate(fromRaw!);

        string? lastLine = LastMeaningfulLine(rawDetail);
        return lastLine != null ? Truncate(lastLine) : string.Empty;
    }

    private static string? ScanForCause(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                             .Select(l => l.TrimEnd('\r').Trim())
                             .Where(l => l.Length > 0 && !IsNoise(l))
                             .ToArray();
        if (lines.Length == 0) return null;

        foreach ((string needle, _) in KnownCauses)
        {
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if (lines[i].Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    return lines[i];
                }
            }
        }

        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string l = lines[i];
            if (l.Contains("[FAIL]", StringComparison.Ordinal) ||
                l.Contains("[FATAL]", StringComparison.Ordinal) ||
                l.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("failed", StringComparison.OrdinalIgnoreCase))
            {
                return l;
            }
        }

        return null;
    }

    private static string? LastMeaningfulLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                   .Select(l => l.TrimEnd('\r').Trim())
                   .LastOrDefault(l => l.Length > 0 && !IsNoise(l));
    }

    private static bool IsNoise(string line)
    {
        foreach (string p in NoisePrefixes)
        {
            if (line.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static string TranslateCause(string? rawDetail, string rootCause)
    {
        string haystack = (rawDetail ?? string.Empty) + "\n" + rootCause;
        foreach ((string needle, string plain) in KnownCauses)
        {
            if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase)) return plain;
        }
        return string.Empty;
    }

    private static string Truncate(string value)
    {
        const int max = 600;
        value = value.Trim();
        return value.Length <= max ? value : value[..max] + " …";
    }
}

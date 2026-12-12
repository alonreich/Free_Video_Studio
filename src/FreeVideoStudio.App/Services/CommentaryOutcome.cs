using System;
using System.Collections.Generic;
using System.Linq;

namespace FreeVideoStudio.App.Services;

public sealed record CommentaryOutcome(int Suggested, int Unsure, IReadOnlyList<string> LeftOutReasons, int FitWithoutVoice, bool ForVoice)
{
    public const string Tag = "AIOUTCOME_01";

    public int Skipped { get; init; }
    public IReadOnlyList<string> Rejected { get; init; } = [];
    public int NoRoom => LeftOutReasons.Count(r => r.StartsWith(CommentaryEditorial.NoRoomReason, StringComparison.Ordinal));

    public static (string Title, string Message) DescribeNoCaptions(CommentaryResult result, bool selectedBlock, bool hadCaptions)
    {
        ArgumentNullException.ThrowIfNull(result);
        var o = result.Outcome ?? new CommentaryOutcome(0, 0, Array.Empty<string>(), 0, false);
        string title, what, next;
        string calmer = selectedBlock
            ? "Try a calmer or longer speed block with \"Selected block only\"."
            : "Try a calmer part of the video: select a speed block there, then choose \"Selected block only\".";
        if (o.Suggested == 0 && o.Skipped > 0)
        {
            title = "No Space for a Caption";
            what = $"Skipped {o.Skipped} part(s) because there was no readable gap before a scene change, the end of the selection or protected sound. No caption request was sent for those parts.";
            next = calmer;
        }
        else if (o.Suggested == 0)
        {
            title = "The AI Suggested No Captions";
            what = result.FailedChunks > 0 ? "The AI suggested no captions for the parts it could check." : "The AI checked this part of the video and suggested no captions.";
            next = "Try a part where more happens, or tell the AI what to look for in EXTRA NOTES FOR THE AI.";
        }
        else
        {
            title = "No Caption Fit This Part";
            string lines = o.Suggested == 1 ? "1 caption, but it did not fit" : $"{o.Suggested} captions, but none of them fit";
            what = $"The AI suggested {lines}.";
            if (o.NoRoom > 0)
            {
                what += o.ForVoice
                    ? " There was no free moment long enough to say them without covering talking or important sound, or running into the next scene."
                    : " There was no free moment long enough to read them without covering talking or important sound, or running into the next scene.";
                next = o.FitWithoutVoice > 0
                    ? $"Without the voice there is room for {(o.FitWithoutVoice == 1 ? "1 caption" : $"{o.FitWithoutVoice} captions")} like these. Turn off SPEAK IT and generate again."
                    : (o.ForVoice ? "Turning off the voice would not have helped here. " : "") + calmer;
            }
            else
            {
                string? why = o.LeftOutReasons.FirstOrDefault();
                what += why != null ? $" Main reason: {why}." : o.Unsure > 0 ? " The AI was not sure enough about what it saw." : string.Empty;
                next = "Try another part of the video, or tell the AI what to look for in EXTRA NOTES FOR THE AI.";
            }
        }
        if (o.Rejected.Count > 0)
            what += "\n\nSuggestions left out\n" + string.Join("\n", o.Rejected.Select(t => "• " + (t.Length > 110 ? t[..107] + "…" : t)));
        if (result.FailedChunks > 0)
            what += $" {result.FailedChunks} of {result.TotalChunks} parts could not be checked, so running it again may help.";
        string kept = hadCaptions ? "Your existing captions were not changed." : "Nothing was added to your video.";
        return (title, $"{what}\n\n{next}\n\n{kept}");
    }
}

using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FreeVideoStudio.Core.Media;

public static partial class AudioLayout
{
    public const string Tag = "AUDIOLAYOUT_01";

    public const string MonoToStereo = "pan=stereo|c0=c0|c1=c0";

    public const string SurroundToStereo = "aformat=sample_fmts=fltp:channel_layouts=stereo";

    public static readonly double MonoLoudnessOffsetLu = 10.0 * Math.Log10(2.0);

    public static string? ToStereo(int channels) => channels switch
    {
        1 => MonoToStereo,
        > 2 => SurroundToStereo,
        _ => null,
    };

    public static string Prefix(int channels) => ToStereo(channels) is { } f ? f + "," : "";

    public static string Input(string label, int channels, string outLabel, out string? filter)
    {
        filter = ToStereo(channels) is { } f ? $"{label}{f}{outLabel}" : null;
        return filter != null ? outLabel : label;
    }

    public static bool WantsMonoUpmix(int sourceChannels, int outputChannels) => sourceChannels == 1 && outputChannels != 1;

    public static bool IsMonoOutputOption(string? audioChannels)
    {
        string v = (audioChannels ?? "").Trim();
        return v.Equals("mono", StringComparison.OrdinalIgnoreCase) || v == "1" || v == "1.0"
            || v.Equals("fc", StringComparison.OrdinalIgnoreCase);
    }

    public static string MpvAf(int channels, int outputChannels = 0)
    {
        if (!WantsMonoUpmix(channels, outputChannels)) return "";
        return $"@fvsmono:lavfi=graph=%{Encoding.UTF8.GetByteCount(MonoToStereo)}%{MonoToStereo}";
    }

    public static string JoinAf(string first, string second) =>
        first.Length == 0 ? second : second.Length == 0 ? first : first + "," + second;

    public static string Describe(int channels) => channels switch
    {
        1 => "mono source played on both speakers at its own level (like VLC)",
        > 2 => $"{channels}-channel source mixed down to stereo like VLC and the live preview",
        _ => "stereo source passed through",
    };

    public static int ChannelsOfTrackToPlay(string? trackListJson, string? aid)
    {
        if (string.IsNullOrWhiteSpace(trackListJson)) return 0;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(trackListJson) is not System.Text.Json.Nodes.JsonArray tracks) return 0;
            var audio = tracks.OfType<System.Text.Json.Nodes.JsonObject>().Where(t => t["type"]?.ToString() == "audio").ToList();
            if (audio.Count == 0) return 0;
            System.Text.Json.Nodes.JsonObject? pick = null;
            if (int.TryParse(aid, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int id))
                pick = audio.FirstOrDefault(t => t["id"]?.GetValue<int>() == id);
            else if (aid is "no" or "false") return 0;
            pick ??= audio.FirstOrDefault(t => t["default"]?.GetValue<bool>() == true) ?? audio[0];
            return pick["demux-channel-count"]?.GetValue<int>() ?? 0;
        }
        catch (Exception ex) { Infrastructure.CoreLogger.Swallowed(ex); return 0; }
    }

    public static bool FirstAudioIsMono(string? ffmpegLog)
    {
        if (string.IsNullOrEmpty(ffmpegLog)) return false;
        int output = ffmpegLog.IndexOf("Output #", StringComparison.Ordinal);
        string input = output > 0 ? ffmpegLog[..output] : ffmpegLog;
        var m = AudioStreamLine().Match(input);
        return m.Success && m.Groups[1].Value == "mono";
    }

    [GeneratedRegex(@"Stream #\d+:\d+[^\n]*?: Audio: [^\n]*?, \d+ Hz, ([a-z0-9.()]+)")]
    private static partial Regex AudioStreamLine();
}

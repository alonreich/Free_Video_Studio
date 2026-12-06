using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace FreeVideoStudio.Core.Media;

public sealed record AudioStreamInfo(int Ordinal, int Channels, string? Language, string? Title, bool IsDefault)
{
    public string Label
    {
        get
        {
            string name = !string.IsNullOrWhiteSpace(Title) ? Title!.Trim() : $"Track {Ordinal + 1}";
            string layout = Channels switch { 1 => "mono", 2 => "stereo", > 2 => $"{Channels} channels", _ => "" };
            string extra = string.Join(", ", new[] { layout, string.IsNullOrWhiteSpace(Language) || Language == "und" ? "" : Language! }.Where(x => x.Length > 0));
            return extra.Length > 0 ? $"{name} ({extra})" : name;
        }
    }

    public static IReadOnlyList<AudioStreamInfo> FromProbe(JsonObject? data)
    {
        var list = new List<AudioStreamInfo>();
        if (data?["streams"] is not JsonArray streams) return list;
        foreach (var node in streams)
        {
            if (node is not JsonObject s || s["codec_type"]?.ToString() != "audio") continue;
            int channels = 2;
            try { if (s["channels"] is JsonNode c) channels = c.GetValue<int>(); }
            catch (System.Exception ex) { Infrastructure.CoreLogger.Swallowed(ex); }
            bool isDefault = false;
            try { isDefault = s["disposition"]?["default"]?.GetValue<int>() == 1; }
            catch (System.Exception ex) { Infrastructure.CoreLogger.Swallowed(ex); }
            list.Add(new AudioStreamInfo(list.Count, channels, s["tags"]?["language"]?.ToString(), s["tags"]?["title"]?.ToString(), isDefault));
        }
        return list;
    }
}

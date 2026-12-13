using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.Core.Project;

public static class ProjectSerializer
{
    private const string KeyFormat = "format";
    private const string KeySchema = "schema_version";
    private const string KeyTitle = "title";
    private const string KeyCreated = "created_utc";
    private const string KeyModified = "modified_utc";
    private const string KeySource = "source";
    private const string KeyBaseSpeed = "base_speed";
    private const string KeyCutStart = "source_cut_start_ms";
    private const string KeyTrimmed = "trimmed_duration_ms";
    private const string KeySegments = "segments";
    private const string KeyCuts = "cuts";
    private const string KeyMemes = "memes";
    private const string KeyAudio = "audio";
    private const string KeyExport = "export";

    private const string KeyMask = "mask";
    private const string KeyMerge = "merge";

    private const string KeyCaptions = "captions";

    private const string KeyFreeze = "freeze";

    private const string KeyOverlayText = "overlay_text";

    private const string KeyHudToggles = "hud_toggles";

    private const string KeyThumbnail = "thumbnail";

    private const string KeyFades = "fades";

    private const string KeyAudioTrack = "audio_track";

    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        KeyFormat, KeySchema, KeyTitle, KeyCreated, KeyModified, KeySource, KeyBaseSpeed,
        KeyCutStart, KeyTrimmed, KeySegments, KeyCuts, KeyMemes, KeyAudio, KeyExport,
        KeyMask, KeyMerge, KeyCaptions, KeyFreeze, KeyOverlayText, KeyHudToggles,
        KeyThumbnail, KeyFades, KeyAudioTrack,
    };

    public static JsonObject Write(ProjectDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);

        JsonObject root = new();

        if (doc.UnknownFields != null)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in doc.UnknownFields)
            {
                if (KnownKeys.Contains(kv.Key)) continue;
                root[kv.Key] = kv.Value?.DeepClone();
            }
        }

        root[KeyFormat] = ProjectDocument.FormatId;
        root[KeySchema] = ProjectDocument.SchemaVersion;
        root[KeyTitle] = doc.Title;
        root[KeyCreated] = doc.CreatedUtc.ToUnixTimeSeconds();
        root[KeyModified] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        root[KeySource] = new JsonObject
        {
            ["path"] = doc.Source.FilePath,
            ["duration_ms"] = doc.Source.DurationMs,
            ["width"] = doc.Source.Width,
            ["height"] = doc.Source.Height,
            ["fps"] = doc.Source.Fps,
            ["size_bytes"] = doc.Source.SizeBytes,
            ["modified_utc_seconds"] = doc.Source.ModifiedUtcSeconds,
        };

        root[KeyBaseSpeed] = doc.BaseSpeed;
        root[KeyCutStart] = doc.SourceCutStartMs;
        root[KeyTrimmed] = doc.TrimmedDurationMs;
        root[KeyFreeze] = new JsonObject { ["time_ms"] = doc.FreezeTimeMs, ["duration_s"] = doc.FreezeDurationS };
        root[KeyOverlayText] = doc.OverlayText ?? string.Empty;
        if (doc.ThumbnailMs >= 0) root[KeyThumbnail] = new JsonObject { ["time_ms"] = doc.ThumbnailMs };
        if (doc.EnableFade is bool fades) root[KeyFades] = fades;
        if (doc.Source.AudioTrack is int track && track >= 0) root[KeyAudioTrack] = track;
        if (doc.HudToggles is { Count: > 0 } toggles)
        {
            var togglesObj = new JsonObject();
            foreach (var pair in toggles.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(pair.Key)) togglesObj[pair.Key] = pair.Value;
            }
            root[KeyHudToggles] = togglesObj;
        }

        JsonArray segments = new();
        foreach (SpeedSegment s in doc.Segments)
        {
            JsonObject o = new()
            {
                ["start_ms"] = s.StartMs,
                ["end_ms"] = s.EndMs,
                ["speed"] = s.Speed,
                ["zoom_slow"] = s.ZoomSlow,
            };
            if (s.ZoomX.HasValue) o["zoom_x"] = s.ZoomX.Value;
            if (s.ZoomY.HasValue) o["zoom_y"] = s.ZoomY.Value;
            if (s.ZoomW.HasValue) o["zoom_w"] = s.ZoomW.Value;
            if (s.ZoomH.HasValue) o["zoom_h"] = s.ZoomH.Value;
            if (s.ZoomOrigRes != null) o["zoom_orig_res"] = s.ZoomOrigRes;
            if (s.ZoomStartMs.HasValue) o["zoom_start_ms"] = s.ZoomStartMs.Value;
            if (s.ZoomEndMs.HasValue) o["zoom_end_ms"] = s.ZoomEndMs.Value;
            segments.AddNode(o);
        }
        root[KeySegments] = segments;

        JsonArray cuts = new();
        foreach (OutputTimeline.Cut c in doc.Cuts)
            cuts.AddNode(new JsonObject { ["start_sec"] = c.StartSec, ["end_sec"] = c.EndSec });
        root[KeyCuts] = cuts;

        JsonArray memes = new();
        foreach (MemePlacement m in doc.Memes)
        {
            var memeObj = new JsonObject
            {
                ["path"] = m.FilePath,
                ["at_source_sec"] = m.AtSourceSecRelative,
                ["duration_sec"] = m.DurationSec,
                ["id"] = m.Id,
            };
            MemePresentationJson.Write(memeObj, m);
            memes.AddNode(memeObj);
        }
        root[KeyMemes] = memes;

        root[KeyAudio] = new JsonObject
        {
            ["music_path"] = doc.Audio.MusicFilePath,
            ["music_start_sec"] = doc.Audio.MusicStartSec,
            ["music_volume"] = doc.Audio.MusicVolume,
            ["video_volume"] = doc.Audio.VideoVolume,
            ["sidechain_ducking"] = doc.Audio.SidechainDucking,
            ["voice_over_path"] = doc.Audio.VoiceOverFilePath,
            ["voice_over_at_output_sec"] = doc.Audio.VoiceOverAtOutputSec,
            ["voice_over_volume"] = doc.Audio.VoiceOverVolume,
            ["voice_over_takes"] = VoiceOverTakeJson.Write(doc.Audio.VoiceOverTakes),
            ["voice_over_duck_audio"] = doc.Audio.VoiceOverDuckAudio,
            ["voice_over_protect_music"] = doc.Audio.VoiceOverProtectFromMusic,
            ["music_songs"] = WriteMusicSongs(doc.Audio.MusicSongs),
            ["music_timeline_start_sec"] = doc.Audio.MusicTimelineStartSec,
            ["music_timeline_end_sec"] = doc.Audio.MusicTimelineEndSec,
            ["music_loop"] = doc.Audio.MusicLoop,
            ["music_carving"] = doc.Audio.MusicCarving,
        };

        root[KeyExport] = new JsonObject
        {
            ["quality_index"] = doc.Export.QualityIndex,
            ["target_megabytes"] = doc.Export.TargetMegabytes,
            ["hardware_mode"] = doc.Export.HardwareMode,
            ["output_directory"] = doc.Export.OutputDirectory,
            ["portrait_mode"] = doc.Export.PortraitMode,
        };

        if (doc.Mask is { } mask)
        {
            root[KeyMask] = new JsonObject
            {
                ["profile_name"] = mask.ProfileName,
                ["fingerprint"] = mask.Fingerprint,
                ["config"] = mask.Config?.DeepClone(),
            };
        }

        if (doc.Merge is { HasClips: true } merge)
        {
            JsonArray clips = new();
            foreach (MergeClip c in merge.Clips)
            {
                JsonNode clip = new JsonObject
                {
                    ["path"] = c.FilePath,
                    ["start_sec"] = c.StartSec,
                    ["end_sec"] = c.EndSec,
                };
                clips.Add(clip);
            }

            var mergeObj = new JsonObject
            {
                ["base_speed"] = merge.BaseSpeed,
                ["clips"] = clips,
            };
            if (merge.Edl is MergeEdl edl && JsonNode.Parse(edl.ToJson()) is JsonNode edlNode)
                mergeObj["edl"] = edlNode;
            root[KeyMerge] = mergeObj;
        }

        if (doc.Captions is { } captions && CaptionTrackJson.Write(captions) is JsonObject captionsObj)
        {
            root[KeyCaptions] = captionsObj;
        }

        return root;
    }

    public static ProjectDocument? Read(JsonObject? root, out string? error)
    {
        error = null;
        if (root == null)
        {
            error = "That file is empty or is not valid JSON.";
            return null;
        }

        string? format = ReadString(root, KeyFormat, null);
        if (!string.Equals(format, ProjectDocument.FormatId, StringComparison.Ordinal))
        {
            error = "That is not a project file.";
            return null;
        }

        long schema = ReadLong(root, KeySchema, 1);
        if (schema > ProjectDocument.SchemaVersion)
        {
            error =
                $"This project was saved by a newer version of the app (format {schema}; " +
                $"this build understands {ProjectDocument.SchemaVersion}). Update the app to open it.";
            return null;
        }
        if (schema < ProjectDocument.MinimumReadableSchemaVersion)
        {
            error = $"This project uses a retired format (version {schema}) that this build can no longer read.";
            return null;
        }

        JsonObject? sourceObj = root[KeySource] as JsonObject;
        string sourcePath = ReadString(sourceObj, "path", string.Empty) ?? string.Empty;

        SourceClip clip = new()
        {
            FilePath = sourcePath,
            DurationMs = ReadDouble(sourceObj, "duration_ms", 0),
            Width = ReadInt(sourceObj, "width", 0),
            Height = ReadInt(sourceObj, "height", 0),
            Fps = ReadDouble(sourceObj, "fps", 0),
            SizeBytes = ReadLong(sourceObj, "size_bytes", 0),
            ModifiedUtcSeconds = ReadLong(sourceObj, "modified_utc_seconds", 0),
            AudioTrack = ReadInt(root, KeyAudioTrack, -1) is int track && track >= 0 ? track : null,
        };

        List<SpeedSegment> segments = new();
        if (root[KeySegments] is JsonArray segArray)
        {
            foreach (JsonNode? node in segArray)
            {
                if (node is not JsonObject o) continue;
                double start = ReadDouble(o, "start_ms", double.NaN);
                double end = ReadDouble(o, "end_ms", double.NaN);
                if (double.IsNaN(start) || double.IsNaN(end)) continue;

                segments.Add(new SpeedSegment(
                    start,
                    end,
                    ReadDouble(o, "speed", 1.0),
                    ReadNullableInt(o, "zoom_x"),
                    ReadNullableInt(o, "zoom_y"),
                    ReadNullableInt(o, "zoom_w"),
                    ReadNullableInt(o, "zoom_h"),
                    ReadString(o, "zoom_orig_res", null),
                    ReadBool(o, "zoom_slow", false),
                    ReadNullableDouble(o, "zoom_start_ms"),
                    ReadNullableDouble(o, "zoom_end_ms")));
            }
        }

        List<OutputTimeline.Cut> cuts = new();
        if (root[KeyCuts] is JsonArray cutArray)
        {
            foreach (JsonNode? node in cutArray)
            {
                if (node is not JsonObject o) continue;
                double start = ReadDouble(o, "start_sec", double.NaN);
                double end = ReadDouble(o, "end_sec", double.NaN);
                if (double.IsNaN(start) || double.IsNaN(end)) continue;
                cuts.Add(new OutputTimeline.Cut(start, end));
            }
        }

        List<MemePlacement> memes = new();
        if (root[KeyMemes] is JsonArray memeArray)
        {
            foreach (JsonNode? node in memeArray)
            {
                if (node is not JsonObject o) continue;
                string? path = ReadString(o, "path", null);
                string? id = ReadString(o, "id", null);
                if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(id)) continue;

                memes.Add(MemePresentationJson.Apply(o, new MemePlacement(
                    path!,
                    ReadDouble(o, "at_source_sec", 0),
                    ReadDouble(o, "duration_sec", MemePlacement.StillImageDurationSec),
                    id!)));
            }
        }

        JsonObject? audioObj = root[KeyAudio] as JsonObject;
        ProjectAudio audio = new()
        {
            MusicFilePath = ReadString(audioObj, "music_path", null),
            MusicStartSec = ReadDouble(audioObj, "music_start_sec", 0),
            MusicVolume = ReadDouble(audioObj, "music_volume", 1.0),
            VideoVolume = ReadDouble(audioObj, "video_volume", 1.0),
            SidechainDucking = ReadBool(audioObj, "sidechain_ducking", false),
            VoiceOverFilePath = ReadString(audioObj, "voice_over_path", null),
            VoiceOverAtOutputSec = ReadDouble(audioObj, "voice_over_at_output_sec", 0),
            VoiceOverVolume = ReadDouble(audioObj, "voice_over_volume", 1.0),
            VoiceOverTakes = VoiceOverTakeJson.Read(audioObj?["voice_over_takes"]),
            VoiceOverDuckAudio = ReadBool(audioObj, "voice_over_duck_audio", false),
            VoiceOverProtectFromMusic = ReadBool(audioObj, "voice_over_protect_music", true),
            MusicSongs = ReadMusicSongs(audioObj?["music_songs"]),
            MusicTimelineStartSec = ReadDouble(audioObj, "music_timeline_start_sec", 0),
            MusicTimelineEndSec = ReadDouble(audioObj, "music_timeline_end_sec", 0),
            MusicLoop = ReadBool(audioObj, "music_loop", false),
            MusicCarving = ReadBool(audioObj, "music_carving", ReadBool(audioObj, "sidechain_ducking", false)),
        };

        JsonObject? exportObj = root[KeyExport] as JsonObject;
        ProjectExport export = new()
        {
            QualityIndex = ReadInt(exportObj, "quality_index", -1),
            TargetMegabytes = ReadNullableDouble(exportObj, "target_megabytes"),
            HardwareMode = ReadString(exportObj, "hardware_mode", "Auto") ?? "Auto",
            OutputDirectory = ReadString(exportObj, "output_directory", null),
            PortraitMode = ReadBool(exportObj, "portrait_mode", true),
        };

        ProjectMask? mask = null;
        if (root[KeyMask] is JsonObject maskObj)
        {
            JsonObject? cfg = maskObj["config"] as JsonObject;
            string profile = ReadString(maskObj, "profile_name", string.Empty) ?? string.Empty;

            string stored = ReadString(maskObj, "fingerprint", string.Empty) ?? string.Empty;
            string actual = ProjectMask.ComputeFingerprint(cfg);

            mask = new ProjectMask(
                profile,
                string.IsNullOrEmpty(stored) || !string.Equals(stored, actual, StringComparison.Ordinal) ? actual : stored,
                cfg is null ? null : (JsonObject)cfg.DeepClone());
        }

        ProjectMerge? merge = null;
        if (root[KeyMerge] is JsonObject mergeObj)
        {
            List<MergeClip> clips = new();
            if (mergeObj["clips"] is JsonArray clipArray)
            {
                foreach (JsonNode? node in clipArray)
                {
                    if (node is not JsonObject o) continue;
                    string clipPath = ReadString(o, "path", string.Empty) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(clipPath)) continue;
                    clips.Add(new MergeClip(clipPath, ReadDouble(o, "start_sec", 0), ReadDouble(o, "end_sec", 0)));
                }
            }

            MergeEdl? edl = mergeObj["edl"] is JsonObject edlObj ? MergeEdl.FromJson(edlObj.ToJsonString()) : null;
            if (edl is { Clips.Count: 0 }) edl = null;

            if (clips.Count > 0 || edl is not null)
                merge = new ProjectMerge { Clips = clips, BaseSpeed = ReadDouble(mergeObj, "base_speed", 1.0), Edl = edl };
        }

        JsonObject? unknown = null;
        foreach (KeyValuePair<string, JsonNode?> kv in root)
        {
            if (KnownKeys.Contains(kv.Key)) continue;
            unknown ??= new JsonObject();
            unknown[kv.Key] = kv.Value?.DeepClone();
        }

        CaptionTrack? captions = CaptionTrackJson.Read(root[KeyCaptions]);
        JsonObject? freezeObj = root[KeyFreeze] as JsonObject;
        double freezeMs = ReadDouble(freezeObj, "time_ms", -1);
        double freezeSec = ReadDouble(freezeObj, "duration_s", 1.0);
        double thumbnailMs = ReadDouble(root[KeyThumbnail] as JsonObject, "time_ms", -1);
        bool? fades = root[KeyFades] is JsonValue fadeValue && fadeValue.TryGetValue(out bool fadeOn) ? fadeOn : null;

        return ProjectDocumentRepair.Normalize(new ProjectDocument
        {
            Source = clip,
            Title = ReadString(root, KeyTitle, "Untitled") ?? "Untitled",
            CreatedUtc = ReadTimestamp(root, KeyCreated),
            ModifiedUtc = ReadTimestamp(root, KeyModified),
            BaseSpeed = ReadDouble(root, KeyBaseSpeed, 1.0),
            SourceCutStartMs = ReadDouble(root, KeyCutStart, 0),
            TrimmedDurationMs = ReadDouble(root, KeyTrimmed, 0),
            Mask = mask,
            Merge = merge,
            Captions = captions,
            FreezeTimeMs = double.IsFinite(freezeMs) && freezeMs >= 0 ? freezeMs : -1,
            FreezeDurationS = double.IsFinite(freezeSec) && freezeSec > 0 ? freezeSec : 1.0,
            OverlayText = ReadString(root, KeyOverlayText, string.Empty) ?? string.Empty,
            HudToggles = ReadHudToggles(root[KeyHudToggles] as JsonObject),
            ThumbnailMs = double.IsFinite(thumbnailMs) && thumbnailMs >= 0 ? thumbnailMs : -1,
            EnableFade = fades,
            Segments = segments,
            Cuts = cuts,
            Memes = memes,
            Audio = audio,
            Export = export,
            UnknownFields = unknown,
        });
    }

    private static JsonArray WriteMusicSongs(IReadOnlyList<ProjectMusicSong> songs)
    {
        var array = new JsonArray();
        foreach (var song in songs)
            array.AddNode(new JsonObject
            {
                ["path"] = song.Path,
                ["full_sec"] = song.FullSec,
                ["in_sec"] = song.InSec,
                ["out_sec"] = song.OutSec,
                ["user_trimmed"] = song.UserTrimmed,
            });
        return array;
    }

    private static IReadOnlyList<ProjectMusicSong> ReadMusicSongs(JsonNode? node)
    {
        if (node is not JsonArray array) return Array.Empty<ProjectMusicSong>();
        var songs = new List<ProjectMusicSong>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonObject o) continue;
            string? path = ReadString(o, "path", null);
            if (string.IsNullOrWhiteSpace(path)) continue;
            double full = Math.Max(0.0, ReadDouble(o, "full_sec", 0));
            double inSec = Math.Max(0.0, ReadDouble(o, "in_sec", 0));
            double outSec = Math.Max(0.0, ReadDouble(o, "out_sec", 0));
            songs.Add(new ProjectMusicSong(path!, full, inSec, outSec, ReadBool(o, "user_trimmed", false)));
        }
        return songs;
    }

    private static IReadOnlyDictionary<string, bool>? ReadHudToggles(JsonObject? o)
    {
        if (o == null) return null;
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in o)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is not JsonValue v) continue;
            if (v.TryGetValue(out bool b)) map[pair.Key] = b;
        }
        return map.Count > 0 ? map : null;
    }

    private static string? ReadString(JsonObject? o, string key, string? fallback)
    {
        if (o == null || o[key] is not JsonValue v) return fallback;
        return v.TryGetValue(out string? s) ? s : fallback;
    }

    private static double ReadDouble(JsonObject? o, string key, double fallback)
    {
        if (o == null || o[key] is not JsonValue v) return fallback;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out decimal m)) return (double)m;
        if (v.TryGetValue(out string? s) && double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double parsed)) return parsed;
        return fallback;
    }

    private static long ReadLong(JsonObject? o, string key, long fallback)
    {
        if (o == null || o[key] is not JsonValue v) return fallback;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out double d)) return (long)Math.Round(d);
        if (v.TryGetValue(out decimal m)) return (long)m;
        if (v.TryGetValue(out string? s) && long.TryParse(s, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out long parsed)) return parsed;
        return fallback;
    }

    private static double? ReadNullableDouble(JsonObject? o, string key)
    {
        if (o == null || o[key] is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out decimal m)) return (double)m;
        return null;
    }

    private static int ReadInt(JsonObject? o, string key, int fallback)
    {
        if (o == null || o[key] is not JsonValue v) return fallback;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out long l)) return (int)l;
        if (v.TryGetValue(out double d)) return (int)Math.Round(d);
        if (v.TryGetValue(out string? s) && int.TryParse(s, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int parsed)) return parsed;
        return fallback;
    }

    private static int? ReadNullableInt(JsonObject? o, string key)
    {
        if (o == null || o[key] is not JsonValue v) return null;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out long l)) return (int)l;
        if (v.TryGetValue(out double d)) return (int)Math.Round(d);
        return null;
    }

    private static bool ReadBool(JsonObject? o, string key, bool fallback)
    {
        if (o == null || o[key] is not JsonValue v) return fallback;
        return v.TryGetValue(out bool b) ? b : fallback;
    }

    private static DateTimeOffset ReadTimestamp(JsonObject? o, string key)
    {
        double seconds = ReadDouble(o, key, 0);
        if (seconds <= 0) return DateTimeOffset.UtcNow;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds((long)seconds);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            CoreLogger.Swallowed(ex);
            return DateTimeOffset.UtcNow;
        }
    }
}

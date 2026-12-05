using System;
using System.Collections.Generic;
using System.IO;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public enum NarratorVoice
{
    Female,
    Male,
}

public static class LocalVoicePackManifest
{
    public const string PackVersion = "1";
    public const string ReleaseTag = "localvoice-v1";
    public const string ReleaseBaseUrl = "https://github.com/alonreich/Free_Video_Studio/releases/download/" + ReleaseTag + "/";
    public const string PackName = "AI Voice";

    public const string ModelFile = "kokoro_v1_fp16.onnx";
    public const string FemaleVoiceFile = "voice_female.bin";
    public const string MaleVoiceFile = "voice_male.bin";
    public const string LexiconGoldFile = "lexicon_us_gold.json";
    public const string LexiconSilverFile = "lexicon_us_silver.json";

    public const string InputIds = "input_ids";
    public const string InputStyle = "style";
    public const string InputSpeed = "speed";
    public const string OutputWaveform = "waveform";

    public static IReadOnlyList<LocalAiPackFile> Files => LocalVoicePackFiles.All;

    public static bool IsPublished => LocalVoicePackFiles.Released && Files.Count > 0;

    public static IReadOnlyList<string> RuntimeFiles { get; } = new[] { LocalAiPackManifest.OnnxRuntimeFile, LocalAiPackManifest.DirectMlFile };

    public static IReadOnlyList<string> RequiredNames { get; } = new[]
    {
        LocalAiPackManifest.OnnxRuntimeFile, ModelFile, FemaleVoiceFile, MaleVoiceFile, LexiconGoldFile, LexiconSilverFile,
    };

    public static string VoiceFile(NarratorVoice voice) => voice == NarratorVoice.Male ? MaleVoiceFile : FemaleVoiceFile;

    public static long TotalBytes
    {
        get
        {
            long sum = 0;
            foreach (var f in Files) sum += f.Length;
            return sum;
        }
    }

    public static long BytesToDownload(IReadOnlyCollection<string> alreadyHave)
    {
        long sum = 0;
        foreach (var f in Files)
            if (!alreadyHave.Contains(f.Name)) sum += f.Length;
        return sum;
    }
}

public static class LocalVoicePack
{
    public const string DevFolderOverrideVariable = "FVS_LOCAL_VOICE_PACK_DIR";

    public static string InstallFolder(ApplicationPaths paths) => Path.Combine(paths.LocalAiDirectory, "voice-v" + LocalVoicePackManifest.PackVersion);

    public static LocalAiPackStatus Resolve(ApplicationPaths paths)
    {
        string? devFolder = DevelopmentEnvironment.IsActive ? Environment.GetEnvironmentVariable(DevFolderOverrideVariable) : null;
        if (!string.IsNullOrWhiteSpace(devFolder))
            return LocalAiPack.CheckUnpinned(Path.GetFullPath(devFolder), LocalVoicePackManifest.RequiredNames);
        return LocalAiPack.Check(InstallFolder(paths),
            LocalVoicePackManifest.IsPublished ? LocalVoicePackManifest.Files : Array.Empty<LocalAiPackFile>(),
            LocalVoicePackManifest.PackName);
    }

    public static IReadOnlyList<string> ReusableRuntimeFiles(LocalAiPackStatus trackingPack)
    {
        if (!trackingPack.IsReady || !trackingPack.Verified) return Array.Empty<string>();
        var reusable = new List<string>();
        foreach (string name in LocalVoicePackManifest.RuntimeFiles)
        {
            LocalAiPackFile? voicePin = Find(LocalVoicePackManifest.Files, name);
            LocalAiPackFile? trackPin = Find(LocalAiPackManifest.Files, name);
            if (voicePin == null || trackPin == null) continue;
            if (voicePin.Length == trackPin.Length && string.Equals(voicePin.Sha256, trackPin.Sha256, StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(trackingPack.Folder, name)))
                reusable.Add(name);
        }
        return reusable;
    }

    private static LocalAiPackFile? Find(IReadOnlyList<LocalAiPackFile> files, string name)
    {
        foreach (var f in files)
            if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f;
        return null;
    }
}

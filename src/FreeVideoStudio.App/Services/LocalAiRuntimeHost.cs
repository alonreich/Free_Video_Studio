using System;
using System.IO;
using FreeVideoStudio.Core.LocalAi;

namespace FreeVideoStudio.App.Services;

internal static class LocalAiRuntimeHost
{
    public const string SharedTag = "LOCALAIRUNTIME_01";

    private static readonly object Gate = new();
    private static OrtRuntime? s_runtime;

    public static bool IsLoaded
    {
        get { lock (Gate) return s_runtime != null; }
    }

    public static bool IsLoadedFrom(string folder)
    {
        lock (Gate)
            return s_runtime != null && SameFolder(s_runtime.Folder, folder);
    }

    public static OrtRuntime Acquire(string folder)
    {
        lock (Gate)
        {
            if (s_runtime == null)
            {
                s_runtime = OrtRuntime.Load(folder);
                RuntimeLog.Info("LocalAi", $"{SharedTag}: ONNX Runtime loaded from {folder}; PC tracking and AI Voice share it until exit.");
            }
            return s_runtime;
        }
    }

    internal static bool SameFolder(string a, string b)
        => string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}

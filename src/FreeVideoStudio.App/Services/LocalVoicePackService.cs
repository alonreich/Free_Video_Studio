using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.Infrastructure;
using FreeVideoStudio.Core.LocalAi;
using FreeVideoStudio.Core.LocalAi.Voice;

namespace FreeVideoStudio.App.Services;

internal static class LocalVoicePackService
{
    public const string Tag = "LOCALVOICEPACK_01";
    public static readonly TimeSpan IdleUnload = TimeSpan.FromMinutes(2);

    private static readonly HttpClient Http = CreateHttp();
    private static readonly SemaphoreSlim ModelGate = new(1, 1);
    private static KokoroSynthesizer? s_voice;
    private static string? s_loadedFolder;
    private static Timer? s_idleTimer;

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FreeVideoStudio-LocalVoice/1.0");
        return http;
    }

    public static LocalAiPackStatus Status(ApplicationPaths paths) => LocalVoicePack.Resolve(paths);

    public static bool CanOffer(ApplicationPaths paths) => LocalAiGpu.Current.IsSuitable && (LocalVoicePackManifest.IsPublished || Status(paths).IsReady);

    public static long DownloadBytes()
        => LocalVoicePackManifest.BytesToDownload(new HashSet<string>(
            LocalVoicePack.ReusableRuntimeFiles(LocalAiPackService.Status()), StringComparer.OrdinalIgnoreCase));

    public static async Task<LocalAiPackStatus> InstallAsync(ApplicationPaths paths, Action<LocalAiInstallProgress>? progress, CancellationToken ct)
    {
        string folder = LocalVoicePack.InstallFolder(paths);
        if (!LocalVoicePackManifest.IsPublished)
            return LocalAiPack.Check(folder, Array.Empty<LocalAiPackFile>(), LocalVoicePackManifest.PackName);
        if (LocalAiRuntimeHost.IsLoadedFrom(folder))
            throw new UserFacingIOException("AI Voice is in use. Restart Free Video Studio, then install it again.");

        string staging = folder + ".download";
        Directory.CreateDirectory(staging);
        var trackingPack = LocalAiPackService.Status();
        var reusable = new HashSet<string>(LocalVoicePack.ReusableRuntimeFiles(trackingPack), StringComparer.OrdinalIgnoreCase);
        var files = LocalVoicePackManifest.Files;
        long total = LocalVoicePackManifest.BytesToDownload(reusable);
        long before = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            string target = Path.Combine(staging, f.Name);
            if (reusable.Contains(f.Name))
            {
                File.Copy(Path.Combine(trackingPack.Folder, f.Name), target, overwrite: true);
                continue;
            }
            long offset = before;
            int index = i;
            await UpdateDownloader.DownloadAsync(Http, f.Url, null, target, f.Length, f.Sha256,
                p => progress?.Invoke(new LocalAiInstallProgress(f.Name, index + 1, files.Count, offset + p.Done, total, p.Problem)),
                ct).ConfigureAwait(false);
            before += f.Length;
        }

        var check = LocalAiPack.Check(staging, files, LocalVoicePackManifest.PackName);
        if (!check.IsReady)
            throw new UserFacingIOException("The downloaded AI Voice files did not pass their check. Nothing was installed.");

        await ModelGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            UnloadLocked();
            string old = folder + ".old-" + DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool hadOld = Directory.Exists(folder);
            if (hadOld) Directory.Move(folder, old);
            try
            {
                Directory.Move(staging, folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LocalAiPackService.RestorePreviousPack(folder, old, hadOld, ex);
                throw new UserFacingIOException("The new AI Voice files could not be put in place (another program may be using them). Try again in a minute.", ex);
            }
            TryDeleteFolder(old);
        }
        finally
        {
            ModelGate.Release();
        }
        RuntimeLog.Info("LocalVoice", $"{Tag}: AI Voice pack v{LocalVoicePackManifest.PackVersion} installed ({files.Count} files; {reusable.Count} reused from the PC tracking pack; {total} bytes downloaded).");
        return Status(paths);
    }

    public static async Task<bool> RemoveAsync(ApplicationPaths paths)
    {
        await ModelGate.WaitAsync().ConfigureAwait(false);
        try
        {
            UnloadLocked();
            string folder = LocalVoicePack.InstallFolder(paths);
            TryDeleteFolder(folder + ".download");
            TryDeleteFolder(folder);
            bool gone = !Directory.Exists(folder);
            RuntimeLog.Info("LocalVoice", gone ? "AI Voice pack removed by the user." : "AI Voice pack removal waits for a restart (files in use).");
            return gone;
        }
        finally
        {
            ModelGate.Release();
        }
    }

    public static async Task<T> WithVoiceAsync<T>(ApplicationPaths paths, Func<KokoroSynthesizer, T> work, Action<string>? log, CancellationToken ct)
    {
        var status = Status(paths);
        if (!status.IsReady) throw new OrtException(status.Message);
        var gpu = LocalAiGpu.Current;
        if (!gpu.IsSuitable) throw new OrtException(gpu.Reason);
        await ModelGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            s_idleTimer?.Dispose();
            s_idleTimer = null;
            if (s_voice == null || !string.Equals(s_loadedFolder, status.Folder, StringComparison.OrdinalIgnoreCase))
            {
                UnloadLocked();
                log?.Invoke("Loading the AI voice…");
                OrtRuntime runtime = LocalAiRuntimeHost.Acquire(status.Folder);
                s_voice = await Task.Run(() => new KokoroSynthesizer(runtime, status.Folder, gpu.DeviceId), ct).ConfigureAwait(false);
                s_loadedFolder = status.Folder;
                log?.Invoke($"AI Voice ready on your graphics card ({gpu.Adapter?.Name}).");
            }
            KokoroSynthesizer voice = s_voice;
            try
            {
                return await Task.Run(() => work(voice), ct).ConfigureAwait(false);
            }
            catch (OrtException ex) when (!ct.IsCancellationRequested)
            {
                UnloadLocked();
                RuntimeLog.Info("LocalVoice", $"{LocalAiGpu.FixTag}: the graphics card failed while speaking ({ex.Message}); no processor fallback.");
                throw;
            }
        }
        finally
        {
            if (s_voice != null) s_idleTimer = new Timer(_ => _ = UnloadAfterIdleAsync(), null, IdleUnload, Timeout.InfiniteTimeSpan);
            ModelGate.Release();
        }
    }

    public static async Task UnloadAsync()
    {
        await ModelGate.WaitAsync().ConfigureAwait(false);
        try
        {
            UnloadLocked();
        }
        finally
        {
            ModelGate.Release();
        }
    }

    private static async Task UnloadAfterIdleAsync()
    {
        if (!await ModelGate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            if (s_voice == null) return;
            UnloadLocked();
            RuntimeLog.Info("LocalVoice", $"{Tag}: AI Voice unloaded after {IdleUnload.TotalMinutes:0} idle minutes (graphics memory freed).");
        }
        finally
        {
            ModelGate.Release();
        }
    }

    private static void UnloadLocked()
    {
        s_idleTimer?.Dispose();
        s_idleTimer = null;
        s_voice?.Dispose();
        s_voice = null;
        s_loadedFolder = null;
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RuntimeLog.Swallowed(ex);
        }
    }
}

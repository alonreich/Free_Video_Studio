using System;
using System.Threading;
using System.Threading.Tasks;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.Core.LocalAi;

namespace FreeVideoStudio.App.Services;

internal interface ILocalAiPackInstaller
{
    bool IsPublished { get; }

    bool IsReady { get; }

    Task<LocalAiPackStatus> InstallAsync(Action<LocalAiInstallProgress>? progress, CancellationToken cancellationToken);
}

internal sealed class LocalAiPackInstaller : ILocalAiPackInstaller
{
    public static readonly LocalAiPackInstaller Instance = new();

    public bool IsPublished => LocalAiPackManifest.IsPublished;

    public bool IsReady => LocalAiPackService.IsReady;

    public Task<LocalAiPackStatus> InstallAsync(Action<LocalAiInstallProgress>? progress, CancellationToken cancellationToken)
        => LocalAiPackService.InstallAsync(progress, cancellationToken);
}

internal sealed class AiModeSetupService
{
    private readonly ISettingsStore _settings;
    private readonly ILocalAiPackInstaller _pack;

    public AiModeSetupService(ISettingsStore? settings = null, ILocalAiPackInstaller? pack = null)
    {
        _settings = settings ?? SettingsManagerStore.Instance;
        _pack = pack ?? LocalAiPackInstaller.Instance;
    }

    public bool PackPublished => _pack.IsPublished;

    public bool NeedsPcDownload(AiMode mode) => AiSetup.UsesPc(mode) && !_pack.IsReady && _pack.IsPublished;

    public bool NeedsOnlineKey(AiMode mode) => AiSetup.UsesOnline(mode) && !AiSetup.HasStoredKey(_settings.Current);

    public bool HasOnlineKey => AiSetup.HasStoredKey(_settings.Current);

    public AiVendor PreferredVendor => _settings.Current.AiDefaultUsage?.Vendor ?? AiVendor.Google;

    public Task<LocalAiPackStatus> InstallPackAsync(Action<LocalAiInstallProgress>? progress, CancellationToken cancellationToken)
        => _pack.InstallAsync(progress, cancellationToken);

    public async Task<bool> SaveModeAsync(AiMode mode, CancellationToken cancellationToken = default)
    {
        if (mode == AiMode.NotChosen) throw new ArgumentOutOfRangeException(nameof(mode), mode, "A real AI mode must be chosen before it is saved.");
        bool saved = await _settings.TryUpdateAsync(s => s.AiMode = mode, cancellationToken).ConfigureAwait(true);
        if (!saved) FreeVideoStudio.Core.Abstractions.Faults.Degraded("Settings", SettingsManager.NotSavedMessage("Your AI choice"));
        return saved;
    }
}

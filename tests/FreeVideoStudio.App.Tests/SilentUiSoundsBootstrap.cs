using System.Runtime.CompilerServices;

namespace FreeVideoStudio.App.Tests;

internal static class SilentUiSoundsBootstrap
{
    [ModuleInitializer]
    internal static void Initialize() => UiSoundEffect.SilencedForTests = true;
}

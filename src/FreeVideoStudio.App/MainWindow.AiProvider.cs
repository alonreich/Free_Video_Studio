using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FreeVideoStudio.App.Controls;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;
using FreeVideoStudio.Core.Abstractions;

namespace FreeVideoStudio.App;

public partial class MainWindow
{
    private void WireAiProviderSwitch()
    {
        AiFallbackWindow.Register();
        Opened += (_, _) =>
        {
            AiConnectWindow.OfferOnceAtStartup(this);
            AiToolUpdateWindow.CheckSoon();
            AiLeftoverJobsWindow.OfferOnceAtStartup(this);
        };
    }

    private void OnMenuAiProviderLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item) return;
        item.Header = "_" + AiProviderSwitch.Label(AiProviderSwitch.Store.Current);
        Action<AppSettings> onCommit = s => Dispatcher.UIThread.Post(() => item.Header = "_" + AiProviderSwitch.Label(s));
        SettingsManager.Committed += onCommit;
        Closed += (_, _) => SettingsManager.Committed -= onCommit;
    }

    private void OnMenuAiProviderClick(object? sender, RoutedEventArgs e)
    {
        RuntimeLog.Info("UI", $"{AiProviderSwitch.Tag}: main menu AI switch clicked.");
        AiConnectWindow.OpenAsync(this).Forget("The AI chooser could not open.");
    }
}

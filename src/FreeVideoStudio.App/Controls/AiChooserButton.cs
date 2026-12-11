using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using FreeVideoStudio.App.Infrastructure;
using FreeVideoStudio.App.Services;

namespace FreeVideoStudio.App.Controls;

public sealed class AiChooserButton : Button
{
    internal const string MoveTag = "AICHOOSERMOVE_01";
    private readonly Action<AppSettings> _onCommit;

    protected override Type StyleKeyOverride => typeof(Button);

    public event Action? AiChanged;

    public AiChooserButton()
    {
        Classes.Add("Secondary");
        Classes.Add("AiFeature");
        Cursor = new Cursor(StandardCursorType.Hand);
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(this, "Change which AI is used");
        ToolTip.SetTip(this, "Which AI the whole app uses. Click to switch between your Claude, ChatGPT or Google plan, or a key.");
        _onCommit = s => Dispatcher.UIThread.Post(() => Content = Text(s));
        Content = Text(AiProviderSwitch.Store.Current);
        Click += async (_, _) =>
        {
            RuntimeLog.Info("UI", $"{MoveTag}: AI chooser clicked inside an AI dialog.");
            bool changed = await AiConnectWindow.OpenAsync(TopLevel.GetTopLevel(this) as Window);
            Content = Text(AiProviderSwitch.Store.Current);
            if (changed) AiChanged?.Invoke();
        };
        AttachedToVisualTree += (_, _) => SettingsManager.Committed += _onCommit;
        DetachedFromVisualTree += (_, _) => SettingsManager.Committed -= _onCommit;
    }

    public static string Text(AppSettings settings) => $"{AiProviderSwitch.Label(settings)} · Change…";
}

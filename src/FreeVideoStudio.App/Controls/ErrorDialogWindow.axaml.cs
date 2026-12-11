using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace FreeVideoStudio.App.Controls;

public partial class ErrorDialogWindow : Window
{
    private string _logPath = string.Empty;
    public static readonly StyledProperty<bool> IsNoticeProperty = AvaloniaProperty.Register<ErrorDialogWindow, bool>(nameof(IsNotice));
    public static readonly StyledProperty<string?> UsageDetailProperty = AvaloniaProperty.Register<ErrorDialogWindow, string?>(nameof(UsageDetail));

    public bool IsNotice { get => GetValue(IsNoticeProperty); private set => SetValue(IsNoticeProperty, value); }
    public string? UsageDetail { get => GetValue(UsageDetailProperty); private set => SetValue(UsageDetailProperty, value); }

    public ErrorDialogWindow()
    {
        InitializeComponent();
        DialogFit.Apply(this, drag: true);

        var okayBtn = this.FindControl<Button>("OkayBtn");
        var showLogsBtn = this.FindControl<Button>("ShowLogsBtn");

        if (okayBtn != null) okayBtn.Click += (_, _) => Close();
        if (showLogsBtn != null) showLogsBtn.Click += (_, _) => OpenLogFile();

        Opened += (_, _) => { if (!IsNotice) UiSoundEffect.PlayError(); };
    }

    public void ShowAsNotice() => IsNotice = true;

    public void SetUsage(string? usage) => UsageDetail = string.IsNullOrWhiteSpace(usage) ? null : usage.Trim();

    public void SetTitle(string title)
    {
        var titleTb = this.FindControl<TextBlock>("DialogTitle");
        if (titleTb != null) titleTb.Text = title;
        Title = title;
    }

    public void SetMessage(string message)
    {
        var msg = this.FindControl<TextBlock>("MessageText");
        if (msg != null) msg.Text = message;
    }

    public void SetDetail(string? detail)
    {
        var container = this.FindControl<Border>("DetailContainer");
        var detailTb = this.FindControl<SelectableTextBlock>("DetailText");
        bool hasDetail = !string.IsNullOrWhiteSpace(detail);

        if (detailTb != null) detailTb.Text = hasDetail ? detail!.Trim() : string.Empty;
        if (container != null) container.IsVisible = hasDetail;
    }

    public void SetLogPath(string logPath)
    {
        _logPath = logPath ?? string.Empty;

        var showLogsBtn = this.FindControl<Button>("ShowLogsBtn");
        if (showLogsBtn != null)
        {
            bool exists = !string.IsNullOrWhiteSpace(_logPath) && File.Exists(_logPath);
            showLogsBtn.IsEnabled = exists;
            if (!exists) showLogsBtn.Content = "NO LOG FILE";
        }
    }

    private void OpenLogFile()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_logPath) || !File.Exists(_logPath))
            {
                RuntimeLog.Fail("ErrorDialog", "SHOW LOGS pressed but the log file no longer exists.");
                return;
            }

            Services.ShellLauncher.Launch(new ProcessStartInfo
            {
                FileName = _logPath,
                UseShellExecute = true
            });
            RuntimeLog.Info("ErrorDialog", "User opened the log file from the failure dialog.");
        }
        catch (Exception ex)
        {
            try
            {
                Services.ShellLauncher.Launch(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{_logPath}\"",
                    UseShellExecute = true
                });
            }
            catch
            {
                RuntimeLog.Fail("ErrorDialog", $"Could not open the log file: {ex.Message}");
            }
        }
    }

    private void InitializeComponent() { AvaloniaXamlLoader.Load(this); }
}

using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App;

public partial class VideoMergerWindow
{
    private Border? _canvasTextLayer;
    private Image? _canvasTextImage;
    private string? _canvasTextRendered;
    private bool _canvasTextRenderPosted;
    private ToggleSwitch? _canvasTextSwitch;
    private TextBox? _canvasTextInput;
    private Border? _noVideoOverlay;

    internal string? ReplacementCanvasText
        => _canvasTextSwitch?.IsChecked == true ? _canvasTextInput?.Text ?? "" : null;

    private void InitializeCanvasText()
    {
        var toggle = _canvasTextSwitch = this.FindControl<ToggleSwitch>("CanvasTextSwitch");
        var input = _canvasTextInput = this.FindControl<TextBox>("CanvasTextInput");
        if (toggle == null || input == null) return;
        toggle.IsCheckedChanged += (_, _) =>
        {
            RuntimeLog.Info("MERGER", $"{MergerCanvasText.Tag}: new canvas text {(toggle.IsChecked == true ? "on" : "off")}.");
            QueueCanvasTextRender();
        };
        input.TextChanged += (_, _) => QueueCanvasTextRender();
        if (_playbackTimer != null) _playbackTimer.Tick += (_, _) => UpdateCanvasTextLayer();
    }

    private void QueueCanvasTextRender()
    {
        if (_canvasTextRenderPosted) return;
        _canvasTextRenderPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _canvasTextRenderPosted = false;
            RenderCanvasTextImage();
            UpdateCanvasTextLayer();
        }, DispatcherPriority.Background);
    }

    private void RenderCanvasTextImage()
    {
        string? text = ReplacementCanvasText;
        if (text == null || string.Equals(text, _canvasTextRendered, StringComparison.Ordinal)) return;
        try
        {
            string png = Path.Combine(_paths.TempDirectory, "merger_canvas_text_preview.png");
            TextOverlayGenerator.GeneratePng(text, png);
            Avalonia.Media.Imaging.Bitmap bitmap;
            using (var stream = File.OpenRead(png)) bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
            EnsureCanvasTextLayer();
            var old = _canvasTextImage!.Source as IDisposable;
            _canvasTextImage.Source = bitmap;
            old?.Dispose();
            _canvasTextRendered = text;
        }
        catch (Exception ex)
        {
            RuntimeLog.WarnThrottled("MERGER", $"{MergerCanvasText.Tag}: the canvas text preview could not be drawn: {ex.Message}");
            RuntimeLog.Swallowed(ex);
        }
    }

    private void EnsureCanvasTextLayer()
    {
        if (_canvasTextLayer != null) return;
        if (_videoHost?.Parent is not Grid grid) return;
        _canvasTextImage = new Image { Stretch = Stretch.Fill };
        _canvasTextLayer = new Border
        {
            Name = "CanvasTextPreviewLayer",
            Background = Brushes.Black,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            IsHitTestVisible = false,
            IsVisible = false,
            ZIndex = 40,
            Child = _canvasTextImage,
        };
        Grid.SetRow(_canvasTextLayer, 0);
        grid.Children.Add(_canvasTextLayer);
    }

    private void UpdateCanvasTextLayer()
    {
        var host = _videoHost;
        var ipc = host?.IpcClient;
        bool show = ReplacementCanvasText != null && host is { IsVisible: true } && ipc != null && VideoQueue.Count > 0
                    && _noVideoOverlay?.IsVisible != true
                    && MergerCanvasText.IsPortraitLayout(ipc.VideoWidth, ipc.VideoHeight);
        if (!show)
        {
            if (_canvasTextLayer != null) _canvasTextLayer.IsVisible = false;
            return;
        }
        EnsureCanvasTextLayer();
        if (_canvasTextLayer == null) return;
        if (_canvasTextRendered == null) RenderCanvasTextImage();
        var strip = MergerCanvasText.StripRect(ipc!.VideoWidth, ipc.VideoHeight, (int)Math.Round(host!.Bounds.Width), (int)Math.Round(host.Bounds.Height));
        if (strip is not { } r)
        {
            _canvasTextLayer.IsVisible = false;
            return;
        }
        _canvasTextLayer.Margin = new Thickness(host.Bounds.X + r.X, host.Bounds.Y + r.Y, 0, 0);
        _canvasTextLayer.Width = r.W;
        _canvasTextLayer.Height = r.H;
        _canvasTextLayer.IsVisible = true;
    }
}

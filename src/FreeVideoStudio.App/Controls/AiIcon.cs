using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace FreeVideoStudio.App.Controls;

internal static class AiIcon
{
    internal const string Tag = "AIICONALL_01";
    internal const string ButtonClass = "AiFeature";
    internal const string GeometryKey = "AppAiComputerIconGeometry";

    internal static Control Make(IBrush fill, double size = 14)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Fill = fill,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        if (Avalonia.Application.Current?.TryFindResource(GeometryKey, out object? g) == true && g is Geometry geometry) path.Data = geometry;
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(path, Avalonia.Automation.AccessibilityView.Raw);
        return path;
    }
}

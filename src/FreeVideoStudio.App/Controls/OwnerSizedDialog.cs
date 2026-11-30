using System;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;

namespace FreeVideoStudio.App.Controls;

internal static class OwnerSizedDialog
{
    public const string FixTag = "DIALOG90_01";
    public const double Fraction = 0.9;

    public static Size SizeFor(Size owner, double fraction = Fraction)
        => owner.Width <= 0 || owner.Height <= 0
            ? new Size(0, 0)
            : new Size(Math.Round(owner.Width * fraction), Math.Round(owner.Height * fraction));

    public static bool HasSaved(string key)
    {
        try
        {
            return Services.InProcessSessionState.ReadSnapshot().TryGetPropertyValue(key, out var node) && node is JsonObject;
        }
        catch (Exception ex)
        {
            RuntimeLog.Swallowed(ex);
            return false;
        }
    }

    public static void FitToOwner(Window window, Window owner, double fraction = Fraction)
    {
        var size = SizeFor(owner.Bounds.Size, fraction);
        if (size.Width <= 0 || size.Height <= 0) return;
        window.WindowState = WindowState.Normal;
        window.SizeToContent = SizeToContent.Manual;
        window.MinWidth = Math.Min(window.MinWidth, size.Width);
        window.MinHeight = Math.Min(window.MinHeight, size.Height);
        window.Width = size.Width;
        window.Height = size.Height;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(
            owner.Position.X + (int)Math.Round((owner.Bounds.Width - size.Width) / 2 * owner.RenderScaling),
            owner.Position.Y + (int)Math.Round((owner.Bounds.Height - size.Height) / 2 * owner.RenderScaling));
    }

    public static void Prepare(Window window, Window owner, string boundsKey)
    {
        if (!HasSaved(boundsKey)) FitToOwner(window, owner);
        WindowBoundsHelper.Track(window, boundsKey, capFraction: WindowPlacement.EditorCap);
    }
}

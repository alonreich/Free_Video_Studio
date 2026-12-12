namespace FreeVideoStudio.Core.Media;
public static class FfmpegFilterPath
{
    public static string Escape(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string option = path.Replace('\\', '/').Replace("'", "\\'").Replace(":", "\\:");
        return option.Replace("'", "'\\''");
    }
    public static string Quoted(string path) => "'" + Escape(path) + "'";
}

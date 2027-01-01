namespace ClutterSweep.Core;

public static class FormatHelper
{
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double val = bytes;
        int idx = 0;
        while (val >= 1024.0 && idx < units.Length - 1)
        {
            val /= 1024.0;
            idx++;
        }
        return idx >= 2 ? $"{val:F2} {units[idx]}" : $"{val:F0} {units[idx]}";
    }

    public static string FormatBytesSigned(long bytes)
    {
        if (bytes == 0) return "0 MB";
        string sign = bytes > 0 ? "+" : "-";
        return $"{sign}{FormatBytes(Math.Abs(bytes))}";
    }
}

using System.Globalization;

namespace WallLift.Services;

/// <summary>
/// LOC-12: file sizes are rendered through the language pack instead of a
/// hardcoded megabyte/gigabyte suffix, so ru shows «45 МБ» like every other
/// unit in the UI (the low-disk dialog already used «МБ»).
/// </summary>
public static class SizeFormatter
{
    public static string Format(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            var gb = (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture);
            return LocalizationService.T("common.size.gb", ("value", gb));
        }

        var mb = (bytes / (1024.0 * 1024)).ToString("0", CultureInfo.InvariantCulture);
        return LocalizationService.T("common.size.mb", ("value", mb));
    }
}

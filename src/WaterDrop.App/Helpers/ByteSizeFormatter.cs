using System.Globalization;
using WaterDrop.Core.Transfer;

namespace WaterDrop.App.Helpers;

/// <summary>
/// Formats byte counts, transfer speeds, and durations for display in the UI.
/// </summary>
public static class ByteSizeFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>
    /// Formats a byte count using binary-friendly units (1024-based).
    /// </summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        double value = bytes;
        int unitIndex = 0;

        while (value >= 1024.0 && unitIndex < Units.Length - 1)
        {
            value /= 1024.0;
            unitIndex++;
        }

        return unitIndex == 0
            ? string.Format(CultureInfo.CurrentCulture, "{0} {1}", bytes, Units[unitIndex])
            : string.Format(CultureInfo.CurrentCulture, "{0:0.##} {1}", value, Units[unitIndex]);
    }

    /// <summary>
    /// Formats a transfer rate in bytes per second using either MB/s (KB/s) or Mbps (Kbps).
    /// </summary>
    public static string FormatSpeed(double bytesPerSecond, bool preferMbps = false)
    {
        if (bytesPerSecond <= 0)
        {
            return "—";
        }

        if (preferMbps)
        {
            double bitsPerSecond = bytesPerSecond * 8.0;
            double mbps = bitsPerSecond / 1_000_000.0;
            if (mbps >= 1000.0)
            {
                return string.Format(CultureInfo.CurrentCulture, "{0:0.##} Gbps", mbps / 1000.0);
            }

            if (mbps >= 1.0)
            {
                return string.Format(CultureInfo.CurrentCulture, "{0:0.0} Mbps", mbps);
            }

            return string.Format(CultureInfo.CurrentCulture, "{0:0.0} Kbps", bitsPerSecond / 1_000.0);
        }

        double mbPerSecond = bytesPerSecond / (1024.0 * 1024.0);
        if (mbPerSecond >= 1.0)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB/s", mbPerSecond);
        }

        double kbPerSecond = bytesPerSecond / 1024.0;
        return string.Format(CultureInfo.CurrentCulture, "{0:0.0} KB/s", kbPerSecond);
    }

    /// <summary>
    /// Formats an elapsed duration in compact human-readable form.
    /// </summary>
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return "—";
        }

        if (duration.TotalHours >= 1)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0}h {1:00}m {2:00}s", (int)duration.TotalHours, duration.Minutes, duration.Seconds);
        }

        if (duration.TotalMinutes >= 1)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0}m {1:00}s", duration.Minutes, duration.Seconds);
        }

        if (duration.TotalSeconds >= 10)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0:0.0}s", duration.TotalSeconds);
        }

        return string.Format(CultureInfo.CurrentCulture, "{0:0.##}s", duration.TotalSeconds);
    }

    /// <summary>
    /// Formats an estimated remaining duration or terminal state label.
    /// </summary>
    public static string FormatEta(TimeSpan? eta, TransferState state = TransferState.Transferring)
    {
        if (state == TransferState.Completed)
        {
            return "Complete";
        }

        if (state is TransferState.Declined or TransferState.Cancelled or TransferState.Failed)
        {
            return "—";
        }

        if (eta is null)
        {
            return "—";
        }

        TimeSpan value = eta.Value;
        if (value <= TimeSpan.Zero)
        {
            return "Finishing...";
        }

        if (value.TotalHours >= 1)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0}h {1:00}m", (int)value.TotalHours, value.Minutes);
        }

        if (value.TotalMinutes >= 1)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0}m {1:00}s", value.Minutes, value.Seconds);
        }

        return string.Format(CultureInfo.CurrentCulture, "{0}s", Math.Max(1, (int)Math.Ceiling(value.TotalSeconds)));
    }
}

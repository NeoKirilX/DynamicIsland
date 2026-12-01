using System.Globalization;
using System.IO;

namespace DynamicIsland;

static class LinuxSystemService
{
    static long _prevIdle, _prevTotal;

    public static int ReadCpuPercent()
    {
        try
        {
            string? line = File.ReadLines("/proc/stat").FirstOrDefault();
            if (line == null || !line.StartsWith("cpu ")) return 0;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5) return 0;

            long total = 0;
            for (int i = 1; i < parts.Length; i++)
                if (long.TryParse(parts[i], out long v)) total += v;
            long.TryParse(parts[4], out long idle);

            long diffTotal = total - _prevTotal;
            long diffIdle = idle - _prevIdle;
            _prevTotal = total;
            _prevIdle = idle;

            if (diffTotal <= 0) return 0;
            return (int)Math.Clamp(Math.Round((1.0 - (double)diffIdle / diffTotal) * 100), 0, 100);
        }
        catch { return 0; }
    }

    public static (double UsedGb, double TotalGb, double SwapUsedGb, double SwapTotalGb) ReadMemory()
    {
        try
        {
            long memTotal = 0, memAvail = 0, swapTotal = 0, swapFree = 0;
            foreach (string line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:")) memTotal = ParseKb(line);
                else if (line.StartsWith("MemAvailable:")) memAvail = ParseKb(line);
                else if (line.StartsWith("SwapTotal:")) swapTotal = ParseKb(line);
                else if (line.StartsWith("SwapFree:")) swapFree = ParseKb(line);
            }
            double kbToGb = 1024.0 * 1024.0;
            return (
                (memTotal - memAvail) / kbToGb,
                memTotal / kbToGb,
                (swapTotal - swapFree) / kbToGb,
                swapTotal / kbToGb
            );
        }
        catch { return (0, 0, 0, 0); }
    }

    public static (bool HasBattery, int Percent, bool Plugged) ReadBattery()
    {
        try
        {
            const string dir = "/sys/class/power_supply";
            if (!Directory.Exists(dir)) return (false, 0, false);
            foreach (string bat in Directory.GetDirectories(dir, "BAT*"))
            {
                string capPath = Path.Combine(bat, "capacity");
                string statPath = Path.Combine(bat, "status");
                if (!File.Exists(capPath)) continue;
                int.TryParse(File.ReadAllText(capPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cap);
                string status = File.Exists(statPath) ? File.ReadAllText(statPath).Trim() : "";
                bool plugged = status.Equals("Charging", StringComparison.OrdinalIgnoreCase) ||
                               status.Equals("Full", StringComparison.OrdinalIgnoreCase);
                return (true, Math.Clamp(cap, 0, 100), plugged);
            }
        }
        catch { }
        return (false, 0, false);
    }

    static long ParseKb(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out long kb) ? kb : 0;
    }
}

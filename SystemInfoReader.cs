using System.Management;
using System.Text.RegularExpressions;

namespace X670E_E;

/// <summary>
/// One physical DIMM slot on this board (silkscreen A1/A2/B1/B2).
/// Slot is derived from SMBIOS BankLabel (channel) + DeviceLocator (DIMM 0/1):
/// Channel A DIMM 0→A1, DIMM 1→A2; Channel B DIMM 0→B1, DIMM 1→B2.
/// </summary>
internal sealed record MemoryModule(
    string Slot,                 // "A1", "A2", "B1", "B2"
    string Channel,              // "A" or "B"
    double SizeGB,
    string Manufacturer,
    string PartNumber,
    int SpeedMHz,                // JEDEC / SPD rated
    int ConfiguredSpeedMHz,      // actual running (EXPO/XMP)
    int? Rank,                   // 1 = 1R, 2 = 2R, from SMBIOS Type 17
    bool IsEcc,                  // TotalWidth > DataWidth
    bool ExpoActive);            // configured speed meaningfully above JEDEC

/// <summary>Green = ideal, Yellow = works but suboptimal, Red = likely broken / won't POST well.</summary>
internal enum MemorySeverity
{
    Ok,
    Warn,
    Bad,
}

internal sealed record MemoryAssessment(MemorySeverity Severity, string Notes);

internal static class SystemInfoReader
{
    private static readonly Regex DimmIndexRegex = new(@"DIMM\s*(\d+)", RegexOptions.IgnoreCase);
    // G.Skill DDR5 style: F5-6000J3038F16G → CL from the two digits after J.
    private static readonly Regex GSkillCasRegex = new(@"F\d+-\d+J(\d{2})", RegexOptions.IgnoreCase);

    public static string GetCpuName()
    {
        using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
        foreach (var obj in searcher.Get())
        {
            var name = (string?)obj["Name"];
            if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        }
        return "Unknown CPU";
    }

    /// <summary>
    /// Returns Win32_BaseBoard Manufacturer + Product, e.g.
    /// ("ASUSTeK COMPUTER INC.", "ROG STRIX X670E-E GAMING WIFI").
    /// </summary>
    public static (string Manufacturer, string Product) GetBaseBoard()
    {
        using var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
        foreach (var obj in searcher.Get())
        {
            var mfr = ((string?)obj["Manufacturer"] ?? "").Trim();
            var product = ((string?)obj["Product"] ?? "").Trim();
            if (mfr.Length > 0 || product.Length > 0) return (mfr, product);
        }
        return ("", "");
    }

    /// <summary>
    /// This app's slot map, lane-sharing rules, and DIMM silkscreen layout are
    /// specific to the ROG STRIX X670E-E — refuse anything else.
    /// </summary>
    public static bool IsSupportedBoard(out string detected)
    {
        var (mfr, product) = GetBaseBoard();
        detected = string.IsNullOrWhiteSpace(product)
            ? (string.IsNullOrWhiteSpace(mfr) ? "Unknown motherboard" : mfr)
            : $"{mfr} {product}".Trim();

        var isAsus = mfr.Contains("ASUS", StringComparison.OrdinalIgnoreCase);
        // Match X670E-E specifically — not X670E-F / X670E-A / plain X670E.
        var isX670EE = product.Contains("X670E-E", StringComparison.OrdinalIgnoreCase);
        return isAsus && isX670EE;
    }

    public static List<MemoryModule> GetMemoryModules()
    {
        var smbios = SmbiosReader.ReadType17Memory();
        var modules = new List<MemoryModule>();

        using var searcher = new ManagementObjectSearcher(
            "SELECT Capacity, BankLabel, DeviceLocator, Manufacturer, PartNumber, Speed, ConfiguredClockSpeed, DataWidth, TotalWidth FROM Win32_PhysicalMemory");
        foreach (var obj in searcher.Get())
        {
            var bankLabel = (string?)obj["BankLabel"] ?? "";
            var locator = (string?)obj["DeviceLocator"] ?? "";
            var channel = bankLabel.Contains("CHANNEL A", StringComparison.OrdinalIgnoreCase) ? "A"
                : bankLabel.Contains("CHANNEL B", StringComparison.OrdinalIgnoreCase) ? "B"
                : "?";

            var dimmIndex = 0;
            var m = DimmIndexRegex.Match(locator);
            if (m.Success) dimmIndex = int.Parse(m.Groups[1].Value);

            // ASUS silkscreen A1/A2/B1/B2: DeviceLocator "DIMM 0" is the first
            // slot of that channel (A1/B1), "DIMM 1" is the second (A2/B2).
            var slot = channel is "A" or "B"
                ? $"{channel}{dimmIndex + 1}"
                : locator;

            var capacity = obj["Capacity"] is not null ? Convert.ToDouble(obj["Capacity"]) / 1_073_741_824.0 : 0;
            var manufacturer = ((string?)obj["Manufacturer"] ?? "").Trim();
            var partNumber = ((string?)obj["PartNumber"] ?? "").Trim();
            var speed = obj["Speed"] is not null ? Convert.ToInt32(obj["Speed"]) : 0;
            var configured = obj["ConfiguredClockSpeed"] is not null ? Convert.ToInt32(obj["ConfiguredClockSpeed"]) : 0;
            var dataWidth = obj["DataWidth"] is not null ? Convert.ToInt32(obj["DataWidth"]) : 0;
            var totalWidth = obj["TotalWidth"] is not null ? Convert.ToInt32(obj["TotalWidth"]) : 0;
            var isEcc = totalWidth > 0 && dataWidth > 0 && totalWidth > dataWidth;
            var expoActive = speed > 0 && configured > speed + 200;

            var rank = MatchRank(smbios, locator, bankLabel, partNumber);

            modules.Add(new MemoryModule(
                slot, channel, capacity, manufacturer, partNumber,
                speed, configured, rank, isEcc, expoActive));
        }
        return modules;
    }

    private static int? MatchRank(
        List<SmbiosMemoryDevice> smbios, string locator, string bank, string part)
    {
        var hit = smbios.FirstOrDefault(s =>
            s.DeviceLocator.Equals(locator.Trim(), StringComparison.OrdinalIgnoreCase)
            && s.BankLabel.Equals(bank.Trim(), StringComparison.OrdinalIgnoreCase));
        if (hit?.Rank is not null) return hit.Rank;

        if (!string.IsNullOrWhiteSpace(part))
        {
            hit = smbios.FirstOrDefault(s =>
                s.PartNumber.Equals(part.Trim(), StringComparison.OrdinalIgnoreCase)
                && s.DeviceLocator.Equals(locator.Trim(), StringComparison.OrdinalIgnoreCase));
            if (hit?.Rank is not null) return hit.Rank;
        }

        return null;
    }

    /// <summary>
    /// Grades the live DIMM layout for this board.
    /// Red = configs that often fail to POST or are severely wrong;
    /// Yellow = boots fine but leaves performance on the table;
    /// Green = matched dual-channel in the preferred slots.
    /// </summary>
    public static MemoryAssessment AssessMemory(List<MemoryModule> modules)
    {
        if (modules.Count == 0)
            return new MemoryAssessment(MemorySeverity.Ok, "");

        var bySlot = modules.ToDictionary(m => m.Slot, m => m, StringComparer.OrdinalIgnoreCase);
        var occupied = new HashSet<string>(bySlot.Keys, StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        var severity = MemorySeverity.Ok;

        void Raise(MemorySeverity s) { if (s > severity) severity = s; }

        var total = modules.Sum(m => m.SizeGB);
        var expo = modules.Count(m => m.ExpoActive);
        var expoNote = expo == modules.Count && modules.Count > 0
            ? $" EXPO/XMP-style speed active (~{modules[0].ConfiguredSpeedMHz} MT/s)."
            : expo > 0 && expo < modules.Count
                ? " Mixed EXPO/JEDEC running speeds."
                : $" Running at JEDEC ~{modules[0].SpeedMHz} MT/s.";
        lines.Add($"Total {FormatSize(total)} across {modules.Count} module{(modules.Count == 1 ? "" : "s")}.{expoNote}");

        var allSameSize = modules.Select(m => m.SizeGB).Distinct().Count() <= 1;
        var byChannel = modules.GroupBy(m => m.Channel).ToList();
        var dualChannel = byChannel.Count >= 2;
        var channelsBalanced = dualChannel
            && byChannel.Select(g => g.Sum(m => m.SizeGB)).Distinct().Count() <= 1;

        // --- Population / slot rules (ASUS X670E-E: 1→A2, 2→A2+B2) ---
        var onlyA1B1 = occupied.SetEquals(new[] { "A1", "B1" });
        if (onlyA1B1)
        {
            Raise(MemorySeverity.Bad);
            lines.Add("Bad: sticks are in A1+B1 only. On this board that pair often fails to POST — use A2+B2.");
        }
        else if (modules.Count == 1 && !occupied.Contains("A2"))
        {
            Raise(MemorySeverity.Warn);
            lines.Add("Warning: single stick should be in DIMM_A2 (manual preferred slot).");
        }
        else if (modules.Count == 2)
        {
            var preferred = occupied.SetEquals(new[] { "A2", "B2" });
            if (!preferred)
            {
                Raise(MemorySeverity.Warn);
                lines.Add("Warning: two sticks should use DIMM_A2 + DIMM_B2 for best stability/speed.");
            }
        }
        else if (modules.Count == 3)
        {
            Raise(MemorySeverity.Warn);
            lines.Add("Warning: three sticks is an odd layout — expect flex-mode / uneven dual-channel.");
        }

        // --- Channel topology ---
        if (modules.Count >= 2 && !dualChannel)
        {
            Raise(MemorySeverity.Bad);
            lines.Add("Bad: all modules are on one channel — dual-channel is disabled.");
        }
        else if (!channelsBalanced && dualChannel)
        {
            Raise(MemorySeverity.Warn);
            lines.Add("Warning: channel capacities differ — dual-channel only covers the smaller side; leftover runs single-channel.");
        }

        // --- Capacity match ---
        if (!allSameSize)
        {
            Raise(MemorySeverity.Warn);
            lines.Add("Warning: different module sizes — works, but dual-channel is limited to the smaller capacity per side.");
        }

        // --- Rank / ECC ---
        var ranks = modules.Where(m => m.Rank is not null).Select(m => m.Rank!.Value).Distinct().ToList();
        if (ranks.Count > 1)
        {
            Raise(MemorySeverity.Warn);
            lines.Add($"Warning: mixed ranks ({string.Join(" / ", ranks.Select(r => r + "R"))}) — can limit max stable EXPO speed.");
        }

        var eccFlags = modules.Select(m => m.IsEcc).Distinct().ToList();
        if (eccFlags.Count > 1)
        {
            Raise(MemorySeverity.Warn);
            lines.Add("Warning: mix of ECC and non-ECC modules — not recommended.");
        }

        // --- Speed / timings ---
        var configuredSpeeds = modules.Select(m => m.ConfiguredSpeedMHz).Where(s => s > 0).Distinct().ToList();
        var jedecSpeeds = modules.Select(m => m.SpeedMHz).Where(s => s > 0).Distinct().ToList();
        var parts = modules.Select(m => m.PartNumber).Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var casValues = modules.Select(TryParseCas).Where(c => c is not null).Select(c => c!.Value).Distinct().ToList();

        if (configuredSpeeds.Count > 1)
        {
            Raise(MemorySeverity.Warn);
            lines.Add($"Warning: modules report different running speeds ({string.Join(" / ", configuredSpeeds.Select(s => s + " MT/s"))}).");
        }
        else if (jedecSpeeds.Count > 1)
        {
            Raise(MemorySeverity.Warn);
            lines.Add($"Warning: mixed JEDEC ratings ({string.Join(" / ", jedecSpeeds.Select(s => s + " MT/s"))}) — controller picks a common rate.");
        }

        if (casValues.Count > 1)
        {
            Raise(MemorySeverity.Warn);
            var tight = casValues.Min();
            var loose = casValues.Max();
            lines.Add($"Warning: mixed CAS (CL{tight} tighter vs CL{loose} looser) — all DIMMs share one timing set, so you won't get the benefit of the CL{tight} kit; expect closer to the looser CL{loose} timings. Still fine at the same MT/s.");
        }
        else if (parts.Count > 1 && casValues.Count <= 1)
        {
            Raise(MemorySeverity.Warn);
            lines.Add("Warning: mixed part numbers — prefer a matched kit for easiest EXPO stability.");
        }

        // --- Positive summary when nothing raised ---
        if (severity == MemorySeverity.Ok)
        {
            if (modules.Count == 2)
                lines.Add("A2+B2, matched modules — recommended dual-channel layout.");
            else if (modules.Count == 4)
                lines.Add("All four slots filled with matched modules — dual-channel looks good.");
            else if (modules.Count == 1)
                lines.Add("Single stick in A2 — correct primary slot.");
            else
                lines.Add("Matched sizes, balanced channels — dual-channel looks good.");
        }

        return new MemoryAssessment(severity, string.Join("\n", lines));
    }

    private static int? TryParseCas(MemoryModule m)
    {
        var match = GSkillCasRegex.Match(m.PartNumber ?? "");
        return match.Success && int.TryParse(match.Groups[1].Value, out var cas) ? cas : null;
    }

    private static string FormatSize(double sizeGB) =>
        sizeGB >= 1000 ? $"{sizeGB / 1000:0.0} TB" : $"{sizeGB:0} GB";
}

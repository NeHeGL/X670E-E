using System.Management;
using System.Text.RegularExpressions;

namespace X670E_E;

internal sealed record DriveInfo(
    string Model,
    double SizeGB,
    int? LinkGen = null,
    int? LinkWidth = null,
    int? MaxLinkGen = null);

internal sealed record SlotStatus(
    int Number,
    string ConnectionType,   // static, from the board's documented lane topology
    bool Ambiguous,          // true only when a drive couldn't be pinned to 3 vs 4
    DriveInfo? Drive,
    int ExpectedGen);        // slot capability: 5 for M.2_1/2/3, 4 for M.2_4

/// <summary>
/// Combines live SMBIOS + PCI topology data with the board's documented lane
/// topology (from the ROG STRIX X670E-E Gaming WiFi manual, "Connectors with
/// shared bandwidth" table, p. xii) to report what's installed in each M.2 slot.
/// </summary>
internal static class NvmeSlotMapper
{
    // Static per-slot description -- this doesn't change at runtime, it's a fact
    // about this specific board model. M.2_1/2/3 are wired to the CPU; M.2_3
    // specifically shares its lanes with the primary and secondary PCIe x16
    // slots (populating it drops PCIEX16_1 to x8 and PCIEX16_2 to x4).
    // M.2_4 is wired to the X670E chipset instead, independent of the GPU slots.
    private static readonly Dictionary<int, string> ConnectionTypes = new()
    {
        [1] = "CPU-direct • PCIe 5.0 x4 • independent",
        [2] = "CPU-direct • PCIe 5.0 x4 • independent",
        [3] = "CPU-direct • PCIe 5.0 x4 • shares PCIEX16_1/2",
        [4] = "Chipset • PCIe 4.0 x4 • independent",
    };

    private static readonly Dictionary<int, int> ExpectedGens = new()
    {
        [1] = 5,
        [2] = 5,
        [3] = 5,
        [4] = 4,
    };

    private static readonly Regex M2Regex = new(@"M\.2_(\d)\(SOCKET");

    private sealed record DetectedNvme(
        DriveInfo Drive,
        (int Device, int Function)? RootPort,
        int IntermediateBuses);

    public static List<SlotStatus> GetSlotStatuses()
    {
        var smbiosSlots = SmbiosReader.ReadType9Slots();

        var m2Slots = smbiosSlots
            .Select(s => (Slot: s, Match: M2Regex.Match(s.Designation)))
            .Where(x => x.Match.Success)
            .ToDictionary(x => int.Parse(x.Match.Groups[1].Value), x => x.Slot);

        // Unique root-port keys for M.2_1 / M.2_2 (SMBIOS gives each a distinct BDF).
        // M.2_3 / M.2_4 leave Device/Function as 0xFF (unknown) on this BIOS, so
        // they cannot be matched that way -- see AssignSharedSlots below.
        var uniqueRootToSlot = new Dictionary<string, int>();
        foreach (var (num, slot) in m2Slots)
        {
            if (slot.Device is null || slot.Function is null) continue;
            // Treat 0xFF-decoded 31.7 as unknown — not a real unique root port.
            if (slot.Device == 31 && slot.Function == 7) continue;
            var key = $"{slot.Device}.{slot.Function}";
            var shareCount = m2Slots.Values.Count(s =>
                s.Device == slot.Device && s.Function == slot.Function);
            if (shareCount == 1) uniqueRootToSlot[key] = num;
        }

        var populatedByNumber = new Dictionary<int, DriveInfo>();
        var unmatched = new List<DetectedNvme>();

        using (var diskSearcher = new ManagementObjectSearcher("SELECT Model, PNPDeviceID, Size FROM Win32_DiskDrive"))
        using (var ctrlSearcher = new ManagementObjectSearcher(
                   "SELECT Name, PNPDeviceID, PNPClass FROM Win32_PnPEntity WHERE PNPClass = 'SCSIAdapter' OR PNPClass = 'HDC'"))
        {
            var disks = diskSearcher.Get().Cast<ManagementBaseObject>().ToList();

            var nvmeCtrls = ctrlSearcher.Get().Cast<ManagementBaseObject>()
                .Where(c => ((string?)c["Name"])?.Contains("NVM", StringComparison.OrdinalIgnoreCase) == true)
                .ToList();

            foreach (var ctrl in nvmeCtrls)
            {
                var ctrlId = (string)ctrl["PNPDeviceID"];
                var root = PciTopology.GetBusZeroRootPort(ctrlId);
                var intermediates = PciTopology.CountIntermediatePciBuses(ctrlId);
                var link = PciTopology.GetDeviceLink(ctrlId);

                var disk = disks.FirstOrDefault(d => PciTopology.GetParentId((string)d["PNPDeviceID"]) == ctrlId);
                var model = disk is not null ? (string)disk["Model"] : (string)ctrl["Name"];
                var sizeGB = disk?["Size"] is not null ? Convert.ToDouble(disk["Size"]) / 1_000_000_000.0 : 0;
                var driveInfo = new DriveInfo(model, sizeGB, link?.CurrentGen, link?.CurrentWidth, link?.MaxGen);
                var detected = new DetectedNvme(driveInfo, root, intermediates);

                if (root is not null)
                {
                    var key = $"{root.Value.Device}.{root.Value.Function}";
                    if (uniqueRootToSlot.TryGetValue(key, out var slotNumber))
                    {
                        populatedByNumber[slotNumber] = driveInfo;
                        continue;
                    }
                }

                // Not behind M.2_1 or M.2_2's unique root port -- candidate for 3/4
                // (or a non-M.2 NVMe such as an add-in card; filtered by SMBIOS usage).
                unmatched.Add(detected);
            }
        }

        var ambiguousFlags = AssignSharedSlots(m2Slots, populatedByNumber, unmatched, PciTopology.GetPrimaryGpuLink());

        var result = new List<SlotStatus>();
        for (var n = 1; n <= 4; n++)
        {
            populatedByNumber.TryGetValue(n, out var drive);
            var ambiguous = ambiguousFlags.Contains(n);
            result.Add(new SlotStatus(n, ConnectionTypes[n], ambiguous, drive, ExpectedGens[n]));
        }
        return result;
    }

    /// <summary>
    /// Resolves M.2_3 / M.2_4. SMBIOS points both at the same placeholder BDF, so
    /// matching is: (1) BIOS Current Usage, (2) PCI path depth (chipset vs CPU),
    /// (3) live GPU link width on PCIEX16_1 (x8 ⇒ M.2_3 is stealing lanes; x16 ⇒ not),
    /// (4) remaining uncertainty is flagged Ambiguous.
    /// </summary>
    private static HashSet<int> AssignSharedSlots(
        Dictionary<int, SmbiosSlot> m2Slots,
        Dictionary<int, DriveInfo> populatedByNumber,
        List<DetectedNvme> unmatched,
        GpuLinkInfo? gpuLink)
    {
        var ambiguous = new HashSet<int>();
        var gpuLooksX8 = gpuLink?.CurrentWidth is > 0 and <= 8;
        var gpuLooksX16 = gpuLink?.CurrentWidth is >= 16;

        var slot3InUse = m2Slots.TryGetValue(3, out var s3)
            && s3.CurrentUsage == SmbiosReader.UsageInUse;
        var slot4InUse = m2Slots.TryGetValue(4, out var s4)
            && s4.CurrentUsage == SmbiosReader.UsageInUse;

        // GPU link width can correct/fill in SMBIOS when a drive is present but
        // Current Usage wasn't updated (or the reverse).
        if (!slot3InUse && gpuLooksX8 && unmatched.Count >= 1)
            slot3InUse = true;
        if (slot3InUse && gpuLooksX16 && !slot4InUse && unmatched.Count == 1
            && unmatched[0].IntermediateBuses > 1)
        {
            // GPU still at x16 and the leftover drive is chipset-backed → M.2_4 only.
            slot3InUse = false;
            slot4InUse = true;
        }

        var expected = (slot3InUse ? 1 : 0) + (slot4InUse ? 1 : 0);

        if (expected == 0)
        {
            // BIOS + GPU both say no M.2_3 impact. Leftover NVMe is elsewhere.
            return ambiguous;
        }

        if (unmatched.Count == 0 && expected > 0)
        {
            if (slot3InUse) populatedByNumber[3] = new DriveInfo("NVMe drive (model unavailable)", 0);
            if (slot4InUse) populatedByNumber[4] = new DriveInfo("NVMe drive (model unavailable)", 0);
            return ambiguous;
        }

        var chipset = unmatched.Where(d => d.IntermediateBuses > 1).ToList();
        var cpuDirect = unmatched.Where(d => d.IntermediateBuses <= 1).ToList();

        if (slot3InUse && slot4InUse && unmatched.Count >= 2)
        {
            if (chipset.Count >= 1 && cpuDirect.Count >= 1)
            {
                populatedByNumber[4] = chipset[0].Drive;
                populatedByNumber[3] = cpuDirect[0].Drive;
                return ambiguous;
            }

            populatedByNumber[3] = unmatched[0].Drive;
            populatedByNumber[4] = unmatched[1].Drive;
            // GPU at x8 confirms *someone* is in M.2_3, but not which drive of the two.
            if (!gpuLooksX8)
            {
                ambiguous.Add(3);
                ambiguous.Add(4);
            }
            return ambiguous;
        }

        if (slot3InUse && !slot4InUse && unmatched.Count >= 1)
        {
            var pick = cpuDirect.FirstOrDefault() ?? unmatched[0];
            populatedByNumber[3] = pick.Drive;
            return ambiguous;
        }

        if (slot4InUse && !slot3InUse && unmatched.Count >= 1)
        {
            var pick = chipset.FirstOrDefault() ?? unmatched[0];
            populatedByNumber[4] = pick.Drive;
            return ambiguous;
        }

        // SMBIOS unclear — use path + GPU width.
        if (unmatched.Count == 1)
        {
            if (unmatched[0].IntermediateBuses > 1 && !gpuLooksX8)
            {
                populatedByNumber[4] = unmatched[0].Drive;
            }
            else if (gpuLooksX8 || unmatched[0].IntermediateBuses <= 1)
            {
                populatedByNumber[3] = unmatched[0].Drive;
                if (!gpuLooksX8 && unmatched[0].IntermediateBuses <= 1)
                {
                    ambiguous.Add(3);
                    ambiguous.Add(4);
                }
            }
            else
            {
                populatedByNumber[4] = unmatched[0].Drive;
            }
        }
        else if (unmatched.Count >= 2)
        {
            if (chipset.Count >= 1 && cpuDirect.Count >= 1)
            {
                populatedByNumber[4] = chipset[0].Drive;
                populatedByNumber[3] = cpuDirect[0].Drive;
            }
            else
            {
                populatedByNumber[3] = unmatched[0].Drive;
                populatedByNumber[4] = unmatched[1].Drive;
                ambiguous.Add(3);
                ambiguous.Add(4);
            }
        }

        return ambiguous;
    }

    /// <summary>
    /// Plain-English note about GPU slot bandwidth impact. Keyed off M.2_3 alone --
    /// that is the only M.2 slot that steals lanes from PCIEX16_1/2.
    /// </summary>
    public static string GetBandwidthNote(List<SlotStatus> slots)
    {
        var slot3 = slots.First(s => s.Number == 3);

        if (slot3.Drive is null)
        {
            return "M.2_3 is empty, so PCIEX16_1 (primary graphics slot) runs at full x16.";
        }

        var caveat = slot3.Ambiguous
            ? " (slot 3 vs 4 could not be fully confirmed — treating as M.2_3 as the worst case)"
            : "";

        return "M.2_3 has a drive installed, which drops PCIEX16_1 (primary graphics slot) from x16 to x8, " +
               "and PCIEX16_2 (if used) to x4." + caveat;
    }

    /// <summary>
    /// Actionable suggestion for the M.2_3 GPU bandwidth trade-off: move the drive to
    /// any other free M.2 slot (1, 2, or 4) if one exists, or remove it if all three
    /// are full -- there's nowhere else for it to go.
    /// </summary>
    public static List<string> GetSuggestions(List<SlotStatus> slots)
    {
        var suggestions = new List<string>();
        var slot3 = slots.First(s => s.Number == 3);

        if (slot3.Drive is not null)
        {
            var freeSlot = slots
                .Where(s => s.Number is 1 or 2 or 4 && s.Drive is null)
                .OrderBy(s => s.Number)
                .FirstOrDefault();

            suggestions.Add(freeSlot is not null
                ? $"M.2_3 is limiting PCIEX16_1 to x8. Moving that drive to the free M.2_{freeSlot.Number} slot " +
                  "would restore full x16 and give the drive dedicated, non-shared lanes."
                : "M.2_3 is limiting PCIEX16_1 to x8, and every other M.2 slot is full. Removing the M.2_3 " +
                  "drive is the only way to restore full x16.");
        }

        if (suggestions.Count == 0)
        {
            suggestions.Add("Current layout looks good — no GPU bandwidth conflicts detected.");
        }

        return suggestions;
    }
}

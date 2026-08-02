using System.Runtime.InteropServices;
using System.Text;

namespace X670E_E;

/// <summary>
/// Walks the Windows PnP device tree (via cfgmgr32) to resolve a device's
/// parent chain and PCI bus/device/function -- the same data Device Manager
/// and HWiNFO read, just without going through PowerShell.
/// </summary>
internal static class PciTopology
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    private static readonly DEVPROPKEY DEVPKEY_Device_BusNumber = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 23
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_Address = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 30
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_Parent = new()
    {
        fmtid = new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"),
        pid = 8
    };

    // From pciprop.h — negotiated PCIe link width/speed on the device.
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkSpeed = new()
    {
        fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"),
        pid = 9
    };

    private static readonly DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkWidth = new()
    {
        fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"),
        pid = 10
    };

    private static readonly DEVPROPKEY DEVPKEY_PciDevice_MaxLinkSpeed = new()
    {
        fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"),
        pid = 11
    };

    private static readonly DEVPROPKEY DEVPKEY_PciDevice_MaxLinkWidth = new()
    {
        fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"),
        pid = 12
    };

    private const uint CR_SUCCESS = 0;
    private const uint CR_BUFFER_SMALL = 0x0000001A;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint dnDevInst, StringBuilder buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    private static uint? LocateDevNode(string instanceId)
    {
        var cr = CM_Locate_DevNodeW(out var devInst, instanceId, 0);
        return cr == CR_SUCCESS ? devInst : null;
    }

    private static byte[]? GetProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        var cr = CM_Get_DevNode_PropertyW(devInst, ref key, out _, null, ref size, 0);
        if (cr != CR_BUFFER_SMALL || size == 0) return null;

        var buffer = new byte[size];
        cr = CM_Get_DevNode_PropertyW(devInst, ref key, out _, buffer, ref size, 0);
        return cr == CR_SUCCESS ? buffer : null;
    }

    public static int? GetBusNumber(string instanceId)
    {
        var devInst = LocateDevNode(instanceId);
        if (devInst is null) return null;
        var buf = GetProperty(devInst.Value, DEVPKEY_Device_BusNumber);
        return buf is { Length: >= 4 } ? BitConverter.ToInt32(buf, 0) : null;
    }

    public static (int Device, int Function)? GetAddress(string instanceId)
    {
        var devInst = LocateDevNode(instanceId);
        if (devInst is null) return null;
        var buf = GetProperty(devInst.Value, DEVPKEY_Device_Address);
        if (buf is not { Length: >= 4 }) return null;
        var addr = BitConverter.ToUInt32(buf, 0);
        return ((int)(addr >> 16 & 0xFFFF), (int)(addr & 0xFFFF));
    }

    public static string? GetParentId(string instanceId)
    {
        var devInst = LocateDevNode(instanceId);
        if (devInst is null) return null;
        var cr = CM_Get_Parent(out var parentDevInst, devInst.Value, 0);
        if (cr != CR_SUCCESS) return null;

        var buffer = new StringBuilder(512);
        cr = CM_Get_Device_IDW(parentDevInst, buffer, (uint)buffer.Capacity, 0);
        return cr == CR_SUCCESS ? buffer.ToString() : null;
    }

    /// <summary>
    /// Walks up the parent chain from <paramref name="instanceId"/> until it finds
    /// the ancestor sitting directly on PCI bus 0 (the CPU root complex), and
    /// returns that ancestor's Device/Function -- i.e. which root port it's behind.
    /// </summary>
    public static (int Device, int Function)? GetBusZeroRootPort(string instanceId)
    {
        var currentId = instanceId;
        for (var depth = 0; depth < 10 && currentId is not null; depth++)
        {
            var bus = GetBusNumber(currentId);
            var addr = GetAddress(currentId);
            if (bus == 0 && addr is not null) return addr;

            var parentId = GetParentId(currentId);
            if (parentId is null || parentId == currentId) return null;
            currentId = parentId;
        }
        return null;
    }

    /// <summary>
    /// Counts PCI devices with a non-zero bus number between <paramref name="instanceId"/>
    /// and its bus-0 root port. Chipset-attached devices (M.2_4) sit behind nested
    /// bridges so this is &gt; 0; CPU-direct M.2 slots sit immediately under a root port.
    /// </summary>
    public static int CountIntermediatePciBuses(string instanceId)
    {
        var currentId = instanceId;
        var intermediates = 0;
        for (var depth = 0; depth < 10 && currentId is not null; depth++)
        {
            var bus = GetBusNumber(currentId);
            if (bus == 0) return intermediates;
            if (bus is > 0) intermediates++;

            var parentId = GetParentId(currentId);
            if (parentId is null || parentId == currentId) return intermediates;
            currentId = parentId;
        }
        return intermediates;
    }

    /// <summary>
    /// Live PCIe link for any PCI device instance (NVMe controller, GPU, etc.).
    /// LinkSpeed encoding: 1=Gen1 … 5=Gen5 (PCIe GT/s generation).
    /// </summary>
    public static DeviceLinkInfo? GetDeviceLink(string instanceId)
    {
        var curSpeed = GetUInt32Property(instanceId, DEVPKEY_PciDevice_CurrentLinkSpeed);
        var maxSpeed = GetUInt32Property(instanceId, DEVPKEY_PciDevice_MaxLinkSpeed);
        var curWidth = GetUInt32Property(instanceId, DEVPKEY_PciDevice_CurrentLinkWidth);
        var maxWidth = GetUInt32Property(instanceId, DEVPKEY_PciDevice_MaxLinkWidth);
        if (curSpeed is null && maxSpeed is null && curWidth is null && maxWidth is null)
            return null;
        return new DeviceLinkInfo(
            CurrentGen: (int?)curSpeed,
            MaxGen: (int?)maxSpeed,
            CurrentWidth: (int?)curWidth,
            MaxWidth: (int?)maxWidth);
    }

    /// <summary>
    /// Live PCIe link width for the primary discrete GPU (PCIEX16_1 on this board).
    /// When M.2_3 is populated the GPU should drop from x16 to x8 — a strong signal
    /// for resolving M.2_3 vs M.2_4 ambiguity.
    /// </summary>
    public static GpuLinkInfo? GetPrimaryGpuLink()
    {
        var info = GetPrimaryGpuInfo();
        return info is null ? null : new GpuLinkInfo(info.Name, info.LinkWidth, null);
    }

    /// <summary>
    /// Full primary-GPU details for the PCIEX16_1 overlay. Prefers a discrete PCI
    /// display adapter whose bus-0 root is 1.1 (this board's PCIEX16_1).
    /// </summary>
    public static GpuInfo? GetPrimaryGpuInfo()
    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Name, PNPDeviceID, AdapterCompatibility, AdapterRAM, VideoProcessor FROM Win32_VideoController");

        System.Management.ManagementBaseObject? best = null;
        System.Management.ManagementBaseObject? bestAny = null;
        long bestRam = -1;

        foreach (System.Management.ManagementObject obj in searcher.Get())
        {
            var id = (string?)obj["PNPDeviceID"] ?? "";
            if (!id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) continue;

            var ram = obj["AdapterRAM"] is not null ? Convert.ToInt64(obj["AdapterRAM"]) : 0;
            if (ram >= bestRam)
            {
                bestRam = ram;
                bestAny = obj;
            }

            var root = GetBusZeroRootPort(id);
            // PCIEX16_1 on this board is SMBIOS bus 0, device 1, function 1.
            if (root is { Device: 1, Function: 1 })
                best = obj;
        }

        best ??= bestAny;
        if (best is null) return null;

        var pnpId = (string)best["PNPDeviceID"];
        var fullName = ((string?)best["Name"] ?? "GPU").Trim();
        var vendor = ((string?)best["AdapterCompatibility"] ?? "").Trim();
        if (string.IsNullOrWhiteSpace(vendor))
        {
            vendor = fullName.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "NVIDIA"
                : fullName.StartsWith("AMD", StringComparison.OrdinalIgnoreCase) ? "AMD"
                : fullName.StartsWith("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel"
                : "Unknown";
        }

        var model = ((string?)best["VideoProcessor"] ?? fullName).Trim();
        // Prefer a clean product line without repeating the vendor prefix.
        var name = fullName;
        if (name.StartsWith(vendor + " ", StringComparison.OrdinalIgnoreCase))
            name = name[(vendor.Length + 1)..].Trim();

        var memoryBytes = ReadGpuMemoryBytes(pnpId);
        if (memoryBytes <= 0 && best["AdapterRAM"] is not null)
            memoryBytes = Convert.ToInt64(best["AdapterRAM"]);

        var link = GetDeviceLink(pnpId);
        return new GpuInfo(
            vendor,
            name,
            model,
            memoryBytes / (1024.0 * 1024.0 * 1024.0),
            link?.CurrentGen,
            link?.CurrentWidth,
            pnpId);
    }

    /// <summary>
    /// True VRAM from the display class driver key (qwMemorySize). Win32 AdapterRAM
    /// is often capped near 4 GB on large cards.
    /// </summary>
    private static long ReadGpuMemoryBytes(string pnpDeviceId)
    {
        const string classKey =
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(classKey);
            if (root is null) return 0;

            foreach (var subName in root.GetSubKeyNames())
            {
                if (subName.Equals("Properties", StringComparison.OrdinalIgnoreCase)) continue;
                using var sub = root.OpenSubKey(subName);
                if (sub is null) continue;

                var matching = sub.GetValue("MatchingDeviceId") as string
                    ?? sub.GetValue("MatchingDeviceID") as string
                    ?? "";
                var instance = "";
                if (sub.GetValue("Device Instance Id") is string di) instance = di;
                // Driver keys often store HardwareID list; match on ven/dev from PNP id.
                var shortId = ExtractVenDev(pnpDeviceId);
                var matchOk = (!string.IsNullOrEmpty(shortId) && matching.Contains(shortId, StringComparison.OrdinalIgnoreCase))
                    || instance.Equals(pnpDeviceId, StringComparison.OrdinalIgnoreCase);
                if (!matchOk) continue;

                if (sub.GetValue("HardwareInformation.qwMemorySize") is long qw && qw > 0)
                    return qw;
                if (sub.GetValue("HardwareInformation.qwMemorySize") is byte[] bytes && bytes.Length >= 8)
                    return BitConverter.ToInt64(bytes, 0);
            }
        }
        catch
        {
            // Fall back to AdapterRAM.
        }
        return 0;
    }

    private static string ExtractVenDev(string pnpId)
    {
        // PCI\VEN_10DE&DEV_2B85&...
        var ven = System.Text.RegularExpressions.Regex.Match(pnpId, @"VEN_([0-9A-Fa-f]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var dev = System.Text.RegularExpressions.Regex.Match(pnpId, @"DEV_([0-9A-Fa-f]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!ven.Success || !dev.Success) return "";
        return $"ven_{ven.Groups[1].Value}&dev_{dev.Groups[1].Value}";
    }

    private static uint? GetUInt32Property(string instanceId, DEVPROPKEY key)
    {
        var devInst = LocateDevNode(instanceId);
        if (devInst is null) return null;
        var buf = GetProperty(devInst.Value, key);
        return buf is { Length: >= 4 } ? BitConverter.ToUInt32(buf, 0) : null;
    }
}

internal sealed record DeviceLinkInfo(int? CurrentGen, int? MaxGen, int? CurrentWidth, int? MaxWidth);

internal sealed record GpuLinkInfo(string Name, int? CurrentWidth, int? MaxWidth);

/// <summary>Primary GPU in PCIEX16_1 — vendor, product, VRAM, live PCIe link.</summary>
internal sealed record GpuInfo(
    string Vendor,
    string Name,
    string Model,
    double MemoryGB,
    int? LinkGen,
    int? LinkWidth,
    string PnpDeviceId);

using System.Runtime.InteropServices;

namespace X670E_E;

internal sealed record SmbiosSlot(
    string Designation,
    int? BusNumber,
    int? Device,
    int? Function,
    /// <summary>SMBIOS Type 9 Current Usage: 3 = Available, 4 = In use.</summary>
    int CurrentUsage);

internal static class SmbiosReader
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId, byte[]? buffer, uint bufferSize);

    private const uint RSMB = 0x52534D42;

    // SMBIOS 3.5 System Slot Current Usage
    public const int UsageAvailable = 0x03;
    public const int UsageInUse = 0x04;

    private static byte[] ReadRawTable()
    {
        var size = GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size == 0) throw new InvalidOperationException("GetSystemFirmwareTable returned no data.");

        var buffer = new byte[size];
        GetSystemFirmwareTable(RSMB, 0, buffer, size);

        // RawSMBIOSData header: Used20CallingMethod(1) MajorVersion(1) MinorVersion(1) DmiRevision(1) Length(4)
        return buffer[8..];
    }

    private sealed record RawStructure(byte Type, ushort Handle, byte[] Formatted, List<string> Strings);

    private static List<RawStructure> Parse(byte[] data)
    {
        var result = new List<RawStructure>();
        var i = 0;
        while (i + 4 <= data.Length)
        {
            var type = data[i];
            var len = data[i + 1];
            var handle = BitConverter.ToUInt16(data, i + 2);
            if (type == 127) break;

            var formatted = data[i..(i + len)];
            var sp = i + len;
            var strings = new List<string>();

            int next;
            if (sp + 1 < data.Length && data[sp] == 0 && data[sp + 1] == 0)
            {
                next = sp + 2;
            }
            else
            {
                var cur = new System.Text.StringBuilder();
                var p = sp;
                while (true)
                {
                    var b = data[p];
                    if (b == 0)
                    {
                        strings.Add(cur.ToString());
                        cur = new System.Text.StringBuilder();
                        if (data[p + 1] == 0) { p += 2; break; }
                    }
                    else
                    {
                        cur.Append((char)b);
                    }
                    p++;
                }
                next = p;
            }

            result.Add(new RawStructure(type, handle, formatted, strings));
            i = next;
        }
        return result;
    }

    public static List<SmbiosSlot> ReadType9Slots()
    {
        var data = ReadRawTable();
        var structures = Parse(data);

        var slots = new List<SmbiosSlot>();
        foreach (var s in structures.Where(s => s.Type == 9))
        {
            var f = s.Formatted;
            var designationIdx = f[4];
            var designation = designationIdx > 0 && designationIdx <= s.Strings.Count
                ? s.Strings[designationIdx - 1]
                : "(unnamed)";

            var currentUsage = f.Length > 7 ? f[7] : 0;

            int? busNumber = null, device = null, function = null;
            if (f.Length >= 17)
            {
                busNumber = f[15];
                var devFunc = f[16];
                device = devFunc >> 3;
                function = devFunc & 0x7;
            }

            slots.Add(new SmbiosSlot(designation, busNumber, device, function, currentUsage));
        }
        return slots;
    }

    /// <summary>
    /// SMBIOS Type 17 Memory Device — used for rank (Attributes bits 3:0).
    /// </summary>
    public static List<SmbiosMemoryDevice> ReadType17Memory()
    {
        var data = ReadRawTable();
        var structures = Parse(data);
        var result = new List<SmbiosMemoryDevice>();

        foreach (var s in structures.Where(s => s.Type == 17))
        {
            var f = s.Formatted;
            if (f.Length < 0x1C) continue;

            string Str(int idx) =>
                idx > 0 && idx <= s.Strings.Count ? s.Strings[idx - 1] : "";

            var locator = Str(f[0x10]);
            var bank = Str(f[0x11]);
            var part = f.Length > 0x1A ? Str(f[0x1A]) : "";
            // Attributes: bits 3:0 = rank count (SMBIOS 2.6+). 0 = unknown.
            var attributes = f.Length > 0x1B ? f[0x1B] : (byte)0;
            var rank = attributes & 0x0F;

            result.Add(new SmbiosMemoryDevice(locator.Trim(), bank.Trim(), part.Trim(), rank > 0 ? rank : null));
        }

        return result;
    }
}

internal sealed record SmbiosMemoryDevice(string DeviceLocator, string BankLabel, string PartNumber, int? Rank);

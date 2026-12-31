using System.Runtime.InteropServices;

namespace WinBest;

internal readonly record struct DiskBytes(long Read, long Written, int Parent = 0);

// Windows 11 x64 SYSTEM_EXTENDED_PROCESS_INFORMATION. The disk accounting extension is
// version-dependent. Reject the entire snapshot if any record does not fit the expected layout.
internal sealed class DiskCounters
{
    [DllImport("ntdll.dll")]
    static extern uint NtQuerySystemInformation(int info, nint buffer, int capacity, out int returned);
    byte[] buffer = [];
    bool unavailable = RuntimeInformation.ProcessArchitecture != Architecture.X64 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    internal Dictionary<(int, long), DiskBytes>? Read()
    {
        if (unavailable) return null;
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var address = buffer.Length == 0 ? 0 : Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
                uint status = NtQuerySystemInformation(57, address, buffer.Length, out int length);
                if (status == 0 && length > 0 && length <= buffer.Length)
                    return Parse(buffer.AsSpan(0, length));
                if (status != 0xc0000004 || length <= 0 || length > 16 * 1024 * 1024) break;
                buffer = GC.AllocateUninitializedArray<byte>(length + 65536, pinned: true);
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { }
        unavailable = true;
        buffer = [];
        return null;
    }

    internal static Dictionary<(int, long), DiskBytes>? Parse(ReadOnlySpan<byte> bytes)
    {
        const int header = 256, threadSize = 136, counterBytes = 40;
        Dictionary<(int, long), DiskBytes> result = [];
        bool supported = false;
        while (bytes.Length >= header)
        {
            int next = BitConverter.ToInt32(bytes);
            int size = next == 0 ? bytes.Length : next;
            int threads = BitConverter.ToInt32(bytes[4..]);
            if (size < header + counterBytes || size > bytes.Length || threads < 0 ||
                threads > (size - header - counterBytes) / threadSize) return null;
            int offset = header + threads * threadSize;
            long pid = BitConverter.ToInt64(bytes[80..]), start = BitConverter.ToInt64(bytes[32..]);
            long read = BitConverter.ToInt64(bytes[offset..]), written = BitConverter.ToInt64(bytes[(offset + 8)..]);
            if (pid < 0 || pid > int.MaxValue || read < 0 || written < 0) return null;
            if (pid > 4 && start > 0)
            {
                long parent = BitConverter.ToInt64(bytes[88..]);
                result[((int)pid, start)] = new(read, written, parent is > 4 and <= int.MaxValue ? (int)parent : 0);
                supported |= read > 0 || written > 0;
            }
            if (next == 0) return supported ? result : null;
            bytes = bytes[size..];
        }
        return null;
    }
}

internal readonly record struct EngineLoad(int Pid, string Key, string Type, double Percent)
{
    internal static EngineLoad? Parse(string name, double value)
    {
        // pid_123_luid_0x..._0x..._phys_0_eng_1_engtype_3D
        int key = name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
        int type = name.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
        if (!name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) || key <= 4 || type <= key + 6 ||
            type + 9 >= name.Length || !int.TryParse(name.AsSpan(4, key - 4), out int pid) || pid <= 0 ||
            !double.IsFinite(value) || value <= 0 || value > 101) return null;
        return new(pid, name[key..type], name[(type + 9)..], Math.Min(value, 100));
    }
}

// One PDH query per diagnostic capture. English paths work independently of Windows display language.
internal sealed class DeviceCounters : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, nuint data, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string path, nuint user, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);

    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem { public nint Name; public uint Status; public double Value; }
    nint query, gpu, disk, processors, buffer;
    internal Dictionary<string, double> Cores { get; private set; } = [];
    uint capacity;

    internal DeviceCounters()
    {
        if (PdhOpenQueryW(null, 0, out query) != 0) { query = 0; return; }
        if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out gpu) != 0) gpu = 0;
        if (PdhAddEnglishCounterW(query, @"\PhysicalDisk(*)\Avg. Disk sec/Transfer", 0, out disk) != 0) disk = 0;
        if (PdhAddEnglishCounterW(query, @"\Processor Information(*)\% Processor Time", 0, out processors) != 0) processors = 0;
        PdhCollectQueryData(query);
    }

    bool Read(nint counter, Action<string, double> add)
    {
        if (counter == 0 || IntPtr.Size != 8) return false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint size = capacity;
            uint status = PdhGetFormattedCounterArrayW(counter, 0x200, ref size, out uint count, buffer);
            if (status == 0x800007d2 && size > 0 && size < 8 * 1024 * 1024)
            {
                capacity = Math.Max(size + 4096, capacity * 2);
                buffer = buffer == 0 ? Marshal.AllocHGlobal((int)capacity) : Marshal.ReAllocHGlobal(buffer, (nint)capacity);
                continue;
            }
            int stride = Marshal.SizeOf<CounterItem>();
            if (status != 0 || count > capacity / stride) return false;
            bool valid = false;
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + stride * i);
                if (item.Status > 1 || !double.IsFinite(item.Value) || item.Value < 0 || item.Name == 0) continue;
                valid = true;
                if ((item.Value > 0 || counter == processors) && Marshal.PtrToStringUni(item.Name) is string name) add(name, item.Value);
            }
            return valid;
        }
        return false;
    }

    internal (List<EngineLoad>? Engines, double? DiskMs) Sample()
    {
        Cores = [];
        if (query == 0 || PdhCollectQueryData(query) != 0) return (null, null);
        Read(processors, (name, value) =>
        {
            int comma = name.IndexOf(',');
            if (comma > 0 && int.TryParse(name.AsSpan(0, comma), out int group) &&
                int.TryParse(name.AsSpan(comma + 1), out int processor) && group >= 0 && processor >= 0)
                Cores[$"{group}/{processor}"] = Math.Min(100, value);
        });
        var loads = new List<EngineLoad>();
        bool graphics = Read(gpu, (name, value) =>
        {
            if (EngineLoad.Parse(name, value) is { } entry) loads.Add(entry);
        });
        double latency = 0;
        bool physical = Read(disk, (name, value) =>
        {
            if (name.Length > 0 && char.IsAsciiDigit(name[0])) latency = Math.Max(latency, value * 1000);
        });
        return (graphics ? loads : null, physical ? latency : null);
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        if (buffer != 0) Marshal.FreeHGlobal(buffer);
        query = buffer = 0;
    }
}

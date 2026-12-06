#pragma warning disable CS0649, CS0169 // fields are filled in by the native call
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Nexus.Hook;

/// <summary>Who and what launched this process: user, integrity level, parent process.</summary>
internal static class ProcessInfo
{
    public static string? UserName() => WindowsIdentity.GetCurrent().Name;

    /// <summary>Mandatory label SID, e.g. S-1-16-8192 (medium), S-1-16-12288 (high), S-1-16-16384 (system).</summary>
    public static string? IntegrityLevel()
    {
        using var identity = WindowsIdentity.GetCurrent();
        IntPtr token = identity.Token;

        _ = GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int length);
        if (length <= 0)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _))
            {
                return null;
            }

            // TOKEN_MANDATORY_LABEL starts with SID_AND_ATTRIBUTES, whose first field is the SID pointer.
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            var value = new SecurityIdentifier(sid).Value;
            return value switch
            {
                "S-1-16-4096" => $"{value} (low)",
                "S-1-16-8192" => $"{value} (medium)",
                "S-1-16-8448" => $"{value} (medium plus)",
                "S-1-16-12288" => $"{value} (high)",
                "S-1-16-16384" => $"{value} (system)",
                _ => value,
            };
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Parent process ID and executable name, and the grandparent's, from a process snapshot.</summary>
    public static string? ParentDescription()
    {
        var table = ReadProcessTable();
        if (!table.TryGetValue((uint)Environment.ProcessId, out var self))
        {
            return null;
        }

        string Describe(uint pid) => table.TryGetValue(pid, out var p) ? $"{p.ExeFile} ({pid})" : $"exited ({pid})";

        var parent = Describe(self.ParentId);
        var grandparent = table.TryGetValue(self.ParentId, out var p1) ? Describe(p1.ParentId) : "unknown";
        return $"{parent} <- {grandparent}";
    }

    private static Dictionary<uint, (uint ParentId, string ExeFile)> ReadProcessTable()
    {
        var table = new Dictionary<uint, (uint, string)>();
        IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE)
        {
            return table;
        }

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>(), szExeFile = string.Empty };
            if (!Process32FirstW(snapshot, ref entry))
            {
                return table;
            }

            do
            {
                table[entry.th32ProcessID] = (entry.th32ParentProcessID, entry.szExeFile);
            }
            while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            _ = CloseHandle(snapshot);
        }

        return table;
    }

    private const int TokenIntegrityLevel = 25;
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}

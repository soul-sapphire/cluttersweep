using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ClutterSweep.Core;

public enum RamMapAction
{
    EmptyWorkingSets,
    EmptySystemWorkingSet,
    EmptyModifiedPageList,
    EmptyStandbyList,
    EmptyPriority0StandbyList,
    CombineMemoryLists
}

public sealed class MemorySnapshot
{
    public ulong TotalPhysicalBytes { get; init; }
    public ulong AvailablePhysicalBytes { get; init; }
    public ulong UsedPhysicalBytes => TotalPhysicalBytes > AvailablePhysicalBytes
        ? TotalPhysicalBytes - AvailablePhysicalBytes : 0;
    public uint MemoryLoadPercent { get; init; }
    public ulong SystemCacheBytes { get; init; }
    public ulong KernelPagedBytes { get; init; }
    public ulong KernelNonPagedBytes { get; init; }
    public ulong CommitTotalBytes { get; init; }
    public ulong CommitLimitBytes { get; init; }
    public uint ProcessCount { get; init; }
    public uint ThreadCount { get; init; }
    public uint HandleCount { get; init; }
}

public sealed class ProcessRamInfo
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public long WorkingSetBytes { get; init; }
    public string FormattedRam => FormatHelper.FormatBytes(WorkingSetBytes);
}

public sealed class RamActionResult
{
    public RamMapAction Action { get; init; }
    public bool Succeeded { get; init; }
    public string Message { get; init; } = "";
    public long BytesFreed { get; init; }
}

/// <summary>
/// Implements the exact Windows NT kernel memory-list commands used by Sysinternals RAMMap:
/// NtSetSystemInformation(SystemMemoryListInformation), SetSystemFileCacheSize,
/// NtSetSystemInformation(SystemCombinePhysicalMemoryInformation), and EmptyWorkingSet.
/// </summary>
public static class RamOptimizer
{
    private const int SystemMemoryListInformation = 80;              // 0x50
    private const int SystemCombinePhysicalMemoryInformation = 130;  // 0x82

    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;
    private const int MemoryPurgeLowPriorityStandbyList = 5;

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    public static bool IsRunningAsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static MemorySnapshot GetMemorySnapshot()
    {
        var memStatus = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref memStatus);

        var perfInfo = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        bool hasPerf = GetPerformanceInfo(out perfInfo, perfInfo.cb);
        ulong pageSize = hasPerf ? (ulong)perfInfo.PageSize.ToInt64() : 4096UL;

        return new MemorySnapshot
        {
            TotalPhysicalBytes = memStatus.ullTotalPhys,
            AvailablePhysicalBytes = memStatus.ullAvailPhys,
            MemoryLoadPercent = memStatus.dwMemoryLoad,
            SystemCacheBytes = hasPerf ? (ulong)perfInfo.SystemCache.ToInt64() * pageSize : 0,
            KernelPagedBytes = hasPerf ? (ulong)perfInfo.KernelPaged.ToInt64() * pageSize : 0,
            KernelNonPagedBytes = hasPerf ? (ulong)perfInfo.KernelNonpaged.ToInt64() * pageSize : 0,
            CommitTotalBytes = hasPerf ? (ulong)perfInfo.CommitTotal.ToInt64() * pageSize : 0,
            CommitLimitBytes = hasPerf ? (ulong)perfInfo.CommitLimit.ToInt64() * pageSize : 0,
            ProcessCount = hasPerf ? perfInfo.ProcessCount : 0,
            ThreadCount = hasPerf ? perfInfo.ThreadCount : 0,
            HandleCount = hasPerf ? perfInfo.HandleCount : 0
        };
    }

    public static List<ProcessRamInfo> GetTopProcesses(int count = 12)
    {
        var list = new List<ProcessRamInfo>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                list.Add(new ProcessRamInfo
                {
                    Pid = proc.Id,
                    Name = proc.ProcessName,
                    WorkingSetBytes = proc.WorkingSet64
                });
            }
            catch
            {
                // Skip protected or exited processes
            }
            finally
            {
                proc.Dispose();
            }
        }
        return list
            .OrderByDescending(p => p.WorkingSetBytes)
            .Take(count)
            .ToList();
    }

    public static RamActionResult ExecuteAction(RamMapAction action)
    {
        var before = GetMemorySnapshot();
        bool isAdmin = IsRunningAsAdmin();

        bool ok = false;
        string msg = "";

        switch (action)
        {
            case RamMapAction.EmptyWorkingSets:
                if (isAdmin && TryEnablePrivilege("SeProfileSingleProcessPrivilege"))
                {
                    int status = InvokeMemoryListCommand(MemoryEmptyWorkingSets);
                    ok = status == 0;
                    msg = ok
                        ? "Emptied all process working sets (kernel)."
                        : $"NTSTATUS 0x{status:X8}";
                }
                else
                {
                    int trimmed = TrimAccessibleUserProcesses();
                    ok = trimmed > 0;
                    msg = $"Trimmed working sets for {trimmed} user processes (run as Admin for system-wide).";
                }
                break;

            case RamMapAction.EmptySystemWorkingSet:
                if (!isAdmin)
                {
                    msg = "Requires Administrator privileges (SeIncreaseQuotaPrivilege).";
                }
                else
                {
                    TryEnablePrivilege("SeIncreaseQuotaPrivilege");
                    ok = SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0);
                    msg = ok
                        ? "Emptied System Working Set / File Cache."
                        : $"Win32 error {Marshal.GetLastWin32Error()}";
                }
                break;

            case RamMapAction.EmptyModifiedPageList:
                if (!isAdmin)
                {
                    msg = "Requires Administrator privileges (SeProfileSingleProcessPrivilege).";
                }
                else
                {
                    TryEnablePrivilege("SeProfileSingleProcessPrivilege");
                    int status = InvokeMemoryListCommand(MemoryFlushModifiedList);
                    ok = status == 0;
                    msg = ok
                        ? "Flushed Modified Page List to disk."
                        : $"NTSTATUS 0x{status:X8}";
                }
                break;

            case RamMapAction.EmptyStandbyList:
                if (!isAdmin)
                {
                    msg = "Requires Administrator privileges (SeProfileSingleProcessPrivilege).";
                }
                else
                {
                    TryEnablePrivilege("SeProfileSingleProcessPrivilege");
                    int status = InvokeMemoryListCommand(MemoryPurgeStandbyList);
                    ok = status == 0;
                    msg = ok
                        ? "Purged Standby List (RAMMap Empty Standby List)."
                        : $"NTSTATUS 0x{status:X8}";
                }
                break;

            case RamMapAction.EmptyPriority0StandbyList:
                if (!isAdmin)
                {
                    msg = "Requires Administrator privileges (SeProfileSingleProcessPrivilege).";
                }
                else
                {
                    TryEnablePrivilege("SeProfileSingleProcessPrivilege");
                    int status = InvokeMemoryListCommand(MemoryPurgeLowPriorityStandbyList);
                    ok = status == 0;
                    msg = ok
                        ? "Purged Priority-0 Standby List."
                        : $"NTSTATUS 0x{status:X8}";
                }
                break;

            case RamMapAction.CombineMemoryLists:
                if (!isAdmin)
                {
                    msg = "Requires Administrator privileges.";
                }
                else
                {
                    TryEnablePrivilege("SeProfileSingleProcessPrivilege");
                    var combine = new MEMORY_COMBINE_INFORMATION_EX();
                    int size = Marshal.SizeOf<MEMORY_COMBINE_INFORMATION_EX>();
                    IntPtr ptr = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.StructureToPtr(combine, ptr, false);
                        int status = NtSetSystemInformation(SystemCombinePhysicalMemoryInformation, ptr, size);
                        combine = Marshal.PtrToStructure<MEMORY_COMBINE_INFORMATION_EX>(ptr);
                        ok = status == 0;
                        long combinedBytes = (long)combine.PagesCombined.ToUInt64() * 4096L;
                        msg = ok
                            ? $"Combined duplicate physical memory pages ({FormatHelper.FormatBytes(combinedBytes)})."
                            : $"NTSTATUS 0x{status:X8}";
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }
                }
                break;
        }

        // Brief settle so OS counters reflect the reclaimed memory
        Thread.Sleep(120);
        var after = GetMemorySnapshot();
        long freed = (long)after.AvailablePhysicalBytes - (long)before.AvailablePhysicalBytes;
        if (freed < 0) freed = 0;

        return new RamActionResult
        {
            Action = action,
            Succeeded = ok,
            Message = msg,
            BytesFreed = freed
        };
    }

    public static List<RamActionResult> RunRecommendedOneClickRamClean()
    {
        var results = new List<RamActionResult>
        {
            ExecuteAction(RamMapAction.EmptyWorkingSets),
            ExecuteAction(RamMapAction.EmptySystemWorkingSet),
            ExecuteAction(RamMapAction.EmptyModifiedPageList),
            ExecuteAction(RamMapAction.EmptyStandbyList)
        };
        return results;
    }

    private static int InvokeMemoryListCommand(int command)
    {
        IntPtr ptr = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(ptr, command);
            return NtSetSystemInformation(SystemMemoryListInformation, ptr, sizeof(int));
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static int TrimAccessibleUserProcesses()
    {
        int trimmed = 0;
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id > 4 && EmptyWorkingSet(proc.Handle))
                {
                    trimmed++;
                }
            }
            catch
            {
                // Access denied or exited
            }
            finally
            {
                proc.Dispose();
            }
        }
        return trimmed;
    }

    private static bool TryEnablePrivilege(string privilegeName)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token))
            return false;

        try
        {
            if (!LookupPrivilegeValue(null, privilegeName, out LUID luid))
                return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };

            if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                return false;

            return Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    #region Native Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public IntPtr CommitTotal;
        public IntPtr CommitLimit;
        public IntPtr CommitPeak;
        public IntPtr PhysicalTotal;
        public IntPtr PhysicalAvailable;
        public IntPtr SystemCache;
        public IntPtr KernelTotal;
        public IntPtr KernelPaged;
        public IntPtr KernelNonpaged;
        public IntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_COMBINE_INFORMATION_EX
    {
        public IntPtr Handle;
        public UIntPtr PagesCombined;
        public uint Flags;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int SystemInformationClass, IntPtr SystemInformation, int SystemInformationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemFileCacheSize(IntPtr MinimumFileCacheSize, IntPtr MaximumFileCacheSize, uint Flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr TokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState,
        uint BufferLength,
        IntPtr PreviousState,
        IntPtr ReturnLength);

    #endregion
}

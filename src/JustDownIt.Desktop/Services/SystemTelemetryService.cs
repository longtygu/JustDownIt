using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace JustDownIt.Desktop.Services;

public sealed record SystemHardwareInfo(
    string CpuName,
    int LogicalCores,
    long TotalRamBytes,
    string GpuName,
    string OsName,
    int ProcessId,
    string RuntimeSummary)
{
    public string FormattedTotalRam => FormatGigabytes(TotalRamBytes);

    public string CompactSummary =>
        $"{CpuName} ({LogicalCores}T) · RAM {FormattedTotalRam} · {GpuName} · {OsName} · PID {ProcessId}";

    public static SystemHardwareInfo Collect()
    {
        var cpu = ReadRegistryString(
            Registry.LocalMachine,
            @"HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "ProcessorNameString",
            "Unknown CPU");
        var gpu = ReadGpuName();
        var os = ReadOsName();
        var totalRam = QueryTotalPhysicalMemory();
        var pid = Environment.ProcessId;
        var runtime = $".NET {Environment.Version.Major}.{Environment.Version.Minor} ({RuntimeInformation.ProcessArchitecture})";

        return new SystemHardwareInfo(
            CpuName: NormalizeSpaces(cpu),
            LogicalCores: Math.Max(1, Environment.ProcessorCount),
            TotalRamBytes: totalRam,
            GpuName: NormalizeSpaces(gpu),
            OsName: os,
            ProcessId: pid,
            RuntimeSummary: runtime);
    }

    private static string ReadGpuName()
    {
        const string videoClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        string? fallback = null;
        for (var i = 0; i < 4; i++)
        {
            var sub = $@"{videoClassKey}\{i:D4}";
            var desc = ReadRegistryString(Registry.LocalMachine, sub, "DriverDesc", string.Empty);
            if (string.IsNullOrWhiteSpace(desc))
            {
                continue;
            }

            if (!desc.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) &&
                !desc.Contains("Remote", StringComparison.OrdinalIgnoreCase))
            {
                return desc;
            }

            fallback ??= desc;
        }

        return fallback ?? "Standard Display Adapter";
    }

    private static string ReadOsName()
    {
        const string keyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var product = ReadRegistryString(Registry.LocalMachine, keyPath, "ProductName", "Windows");
        var displayVer = ReadRegistryString(Registry.LocalMachine, keyPath, "DisplayVersion", string.Empty);
        var buildStr = ReadRegistryString(Registry.LocalMachine, keyPath, "CurrentBuildNumber", string.Empty);

        if (int.TryParse(buildStr, out var build) && build >= 22000 &&
            product.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
        {
            product = product.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(displayVer))
        {
            return $"{product} {displayVer}";
        }

        return string.IsNullOrWhiteSpace(buildStr) ? product : $"{product} (Build {buildStr})";
    }

    private static string ReadRegistryString(RegistryKey hive, string subKeyPath, string valueName, string fallback)
    {
        try
        {
            using var key = hive.OpenSubKey(subKeyPath);
            var raw = key?.GetValue(valueName)?.ToString();
            return string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        }
        catch
        {
            return fallback;
        }
    }

    private static string NormalizeSpaces(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        return string.Join(' ', input.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }

    internal static long QueryTotalPhysicalMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref status))
        {
            return (long)status.ullTotalPhys;
        }

        return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    }

    private static string FormatGigabytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "—";
        }

        var gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return $"{gb:0.0} GB";
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORYSTATUSEX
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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}

public sealed record AppResourceSnapshot(
    double AppCpuPercent,
    double SystemCpuPercent,
    long MemoryWorkingSetBytes,
    long MemoryPrivateBytes,
    long TotalRamBytes,
    double SystemRamUsedPercent,
    double DiskReadBytesPerSec,
    double DiskWriteBytesPerSec,
    double NetworkBytesPerSec,
    int HandleCount,
    int ThreadCount,
    TimeSpan Uptime);

/// <summary>
/// Lightweight Win32 resource sampler for the Task Manager 2x2 live telemetry view.
/// Zero external NuGet dependencies and zero background overhead unless actively polled.
/// </summary>
public sealed class AppTelemetrySampler
{
    private readonly int _logicalCores = Math.Max(1, Environment.ProcessorCount);
    private readonly DateTime _processStartUtc;
    private readonly long _totalRamBytes;

    private bool _hasBaseline;
    private long _prevWallTicks;
    private TimeSpan _prevProcessCpu;
    private ulong _prevSysIdle;
    private ulong _prevSysKernel;
    private ulong _prevSysUser;
    private ulong _prevIoReadBytes;
    private ulong _prevIoWriteBytes;

    public AppTelemetrySampler()
    {
        _totalRamBytes = SystemHardwareInfo.QueryTotalPhysicalMemory();
        try
        {
            using var proc = Process.GetCurrentProcess();
            _processStartUtc = proc.StartTime.ToUniversalTime();
        }
        catch
        {
            _processStartUtc = DateTime.UtcNow;
        }
    }

    public AppResourceSnapshot Sample(double activeNetworkBytesPerSec = 0)
    {
        var nowWallTicks = Stopwatch.GetTimestamp();

        long workingSet = 0;
        long privateBytes = 0;
        var handleCount = 0;
        var threadCount = 0;
        var procCpu = TimeSpan.Zero;
        ulong ioRead = 0;
        ulong ioWrite = 0;

        try
        {
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            workingSet = proc.WorkingSet64;
            privateBytes = proc.PrivateMemorySize64;
            handleCount = proc.HandleCount;
            threadCount = proc.Threads.Count;
            procCpu = proc.TotalProcessorTime;

            if (GetProcessIoCounters(proc.Handle, out var counters))
            {
                ioRead = counters.ReadTransferCount;
                ioWrite = counters.WriteTransferCount;
            }
        }
        catch
        {
            // Process query fallback if handle access is restricted.
        }

        var hasSysTimes = GetSystemTimes(out var idleFt, out var kernelFt, out var userFt);
        var sysIdle = ToUInt64(idleFt);
        var sysKernel = ToUInt64(kernelFt);
        var sysUser = ToUInt64(userFt);

        double systemRamPct = 0;
        var memStatus = new SystemHardwareInfo.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<SystemHardwareInfo.MEMORYSTATUSEX>()
        };
        if (SystemHardwareInfo.GlobalMemoryStatusEx(ref memStatus))
        {
            systemRamPct = Math.Clamp(memStatus.dwMemoryLoad, 0, 100);
        }

        double appCpuPct = 0;
        double sysCpuPct = 0;
        double diskReadBps = 0;
        double diskWriteBps = 0;

        if (_hasBaseline)
        {
            var elapsedSec = (double)(nowWallTicks - _prevWallTicks) / Stopwatch.Frequency;
            if (elapsedSec > 0.05)
            {
                var cpuDeltaSec = Math.Max(0, (procCpu - _prevProcessCpu).TotalSeconds);
                appCpuPct = Math.Clamp((cpuDeltaSec / (elapsedSec * _logicalCores)) * 100.0, 0.0, 100.0);

                if (hasSysTimes)
                {
                    var idleDelta = sysIdle >= _prevSysIdle ? sysIdle - _prevSysIdle : 0;
                    var kernelDelta = sysKernel >= _prevSysKernel ? sysKernel - _prevSysKernel : 0;
                    var userDelta = sysUser >= _prevSysUser ? sysUser - _prevSysUser : 0;
                    var totalSys = kernelDelta + userDelta;
                    if (totalSys > 0)
                    {
                        var busy = totalSys >= idleDelta ? totalSys - idleDelta : 0;
                        sysCpuPct = Math.Clamp((double)busy / totalSys * 100.0, 0.0, 100.0);
                    }
                }

                var readDelta = ioRead >= _prevIoReadBytes ? ioRead - _prevIoReadBytes : 0;
                var writeDelta = ioWrite >= _prevIoWriteBytes ? ioWrite - _prevIoWriteBytes : 0;
                diskReadBps = readDelta / elapsedSec;
                diskWriteBps = writeDelta / elapsedSec;
            }
        }

        _hasBaseline = true;
        _prevWallTicks = nowWallTicks;
        _prevProcessCpu = procCpu;
        _prevSysIdle = sysIdle;
        _prevSysKernel = sysKernel;
        _prevSysUser = sysUser;
        _prevIoReadBytes = ioRead;
        _prevIoWriteBytes = ioWrite;

        var uptime = DateTime.UtcNow - _processStartUtc;
        if (uptime < TimeSpan.Zero)
        {
            uptime = TimeSpan.Zero;
        }

        return new AppResourceSnapshot(
            AppCpuPercent: Math.Round(appCpuPct, 1),
            SystemCpuPercent: Math.Round(sysCpuPct, 1),
            MemoryWorkingSetBytes: workingSet,
            MemoryPrivateBytes: privateBytes,
            TotalRamBytes: _totalRamBytes,
            SystemRamUsedPercent: systemRamPct,
            DiskReadBytesPerSec: diskReadBps,
            DiskWriteBytesPerSec: diskWriteBps,
            NetworkBytesPerSec: Math.Max(0, activeNetworkBytesPerSec),
            HandleCount: handleCount,
            ThreadCount: threadCount,
            Uptime: uptime);
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out FILETIME lpIdleTime,
        out FILETIME lpKernelTime,
        out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(
        IntPtr hProcess,
        out IO_COUNTERS lpIoCounters);
}

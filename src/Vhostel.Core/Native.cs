using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vhostel.Core;

/** <summary>Process-wide Windows settings inherited by every started component.</summary> */
public static partial class Native
{
    private const int BasicAndIoAccounting = 8;
    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;
    private const uint FailCriticalErrors = 0x0001;

    /** <summary>Makes a missing library end the child process with an exit code instead of a blocking dialog.</summary> */
    public static void SuppressErrorDialogs() => _ = SetErrorMode(FailCriticalErrors);

    /**
     * <summary>
     * Places the current process in a job that ends together with it. Children inherit the job,
     * so no component survives even when the supervisor is terminated abruptly.
     * </summary>
     */
    public static void BindChildrenToCurrentProcess()
    {
        // The handle stays open on purpose: closing it, also by process exit, ends the whole job.
        var job = CreateJobObjectW(0, null);
        var limits = new ExtendedLimits { Basic = { LimitFlags = KillOnJobClose } };
        if (job == 0
            || !SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>())
            || !AssignProcessToJobObject(job, Process.GetCurrentProcess().Handle))
        {
            throw new Win32Exception();
        }
    }

    /** <summary>Groups a process with its future children, so that their activity can be measured together.</summary> */
    public static SafeFileHandle TrackActivity(Process process)
    {
        var job = new SafeFileHandle(CreateJobObjectW(0, null), true);
        return !job.IsInvalid && AssignProcessToJobObject(job.DangerousGetHandle(), process.Handle) ? job : throw new Win32Exception();
    }

    /** <summary>Number of input and output operations so far; it stays constant while the group only waits.</summary> */
    public static ulong Activity(SafeFileHandle job) =>
        QueryInformationJobObject(job, BasicAndIoAccounting, out var info, Marshal.SizeOf<Accounting>(), 0)
            ? info.ReadOperations + info.WriteOperations + info.OtherOperations
            : throw new Win32Exception();

    /**
     * <summary>
     * Sends Ctrl+C to a process that owns a hidden console, which servers treat as an orderly shutdown.
     * The caller loses its own console, so this runs in a short-lived helper process.
     * </summary>
     */
    public static bool Interrupt(int processId)
    {
        _ = FreeConsole();
        return AttachConsole((uint)processId) && SetConsoleCtrlHandler(0, true) && GenerateConsoleCtrlEvent(0, 0);
    }

    /** <summary>Lets children receive Ctrl+C even when the current process was started with the signal disabled.</summary> */
    public static void InheritInterrupt() => _ = SetConsoleCtrlHandler(0, false);

    /** <summary>Checks the embedded Authenticode signature against the Windows trust store.</summary> */
    public static bool HasTrustedSignature(string path)
    {
        var name = Marshal.StringToHGlobalUni(path);
        var file = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = name }, file, false);
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), Interface = 2, Union = 1, File = file };
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            return WinVerifyTrust(-1, ref action, ref data) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(file);
            Marshal.FreeHGlobal(name);
        }
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint signal, uint processGroup);

    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint mode);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObjectW(nint attributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int infoClass, ref ExtendedLimits info, int length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(SafeFileHandle job, int infoClass, out Accounting info, int length, nint returned);

    /** <summary>JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION.</summary> */
    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public long UserTime;
        public long KernelTime;
        public long PeriodUserTime;
        public long PeriodKernelTime;
        public uint PageFaults;
        public uint Processes;
        public uint ActiveProcesses;
        public uint TerminatedProcesses;
        public ulong ReadOperations;
        public ulong WriteOperations;
        public ulong OtherOperations;
        public ulong ReadBytes;
        public ulong WrittenBytes;
        public ulong OtherBytes;
    }

    /** <summary>WINTRUST_FILE_INFO.</summary> */
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        public uint Size;
        public nint Path;
        public nint Handle;
        public nint Subject;
    }

    /** <summary>WINTRUST_DATA; Interface 2 disables dialogs and Union 1 selects a file.</summary> */
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint Policy;
        public nint Client;
        public uint Interface;
        public uint Revocation;
        public uint Union;
        public nint File;
        public uint StateAction;
        public nint State;
        public nint Url;
        public uint Flags;
        public uint Context;
        public nint SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }
}

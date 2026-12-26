using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace StepRecorder.App.Tests;

/// <summary>
/// テストから起動したアプリを、テストのプロセスがどう終わっても(落ちても)一緒に終わらせる。
/// 残ると、同じ exe をまとめて 1 つのアプリとみなす記録の対象に混ざり、次のテストが失敗する。
/// </summary>
static class ChildProcesses
{
    const uint KILL_ON_JOB_CLOSE = 0x2000, SILENT_BREAKAWAY_OK = 0x1000; // 起動したアプリがさらに起動したもの(ブラウザーなど)は巻き込まない
    const int ExtendedLimitInformation = 9;

    static readonly nint job = CreateJob(); // 閉じないでおくと、プロセスの終わりに Windows が閉じる

    public static void Add(Process process) => AddTo(job, process);

    internal static void AddTo(nint job, Process process)
    {
        if (!AssignProcessToJobObject(job, process.Handle) && !process.HasExited) throw new Win32Exception();
    }

    internal static nint CreateJob()
    {
        var handle = CreateJobObjectW(0, null);
        if (handle == 0) throw new Win32Exception();
        var limits = new ExtendedLimits { Basic = { LimitFlags = KILL_ON_JOB_CLOSE | SILENT_BREAKAWAY_OK } };
        if (!SetInformationJobObject(handle, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>())) throw new Win32Exception();
        return handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern nint CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(nint job, int kind, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(nint handle);
}

public class ChildProcessesTests
{
    [Fact]
    public void ジョブが閉じると_起動したアプリも終わる()
    {
        using var child = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var job = ChildProcesses.CreateJob();
            ChildProcesses.AddTo(job, child);
            Assert.False(child.WaitForExit(300));
            Assert.True(ChildProcesses.CloseHandle(job));
            Assert.True(child.WaitForExit(5000), "残っている");
        }
        finally { if (!child.HasExited) child.Kill(); }
    }
}

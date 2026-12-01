using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VideoDownloader
{
    internal static class Windows
    {
        internal static string Quote(string value)
        {
            var output = new StringBuilder("\"");
            int slashes = 0;
            foreach (char ch in value)
            {
                if (ch == '\\') { slashes++; continue; }
                output.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes);
                output.Append(ch);
                slashes = 0;
            }
            return output.Append('\\', slashes * 2).Append('"').ToString();
        }

        internal static string BrowserPath()
        {
            foreach (var program in new[] { "Microsoft\\Edge\\Application\\msedge.exe", "Google\\Chrome\\Application\\chrome.exe" })
            {
                foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
                {
                    string path = Path.Combine(Environment.GetFolderPath(folder), program);
                    if (File.Exists(path)) return path;
                }
            }
            throw new InvalidOperationException("Microsoft Edge veya Google Chrome bulunamadı.");
        }

        internal sealed class BrowserJob : IDisposable
        {
            private IntPtr job;

            internal BrowserJob(string executable, string arguments)
            {
                job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) throw Failure("Tarayıcı işi oluşturulamadı");
                var limits = new ExtendedLimit();
                limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                try
                {
                    if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimit))))
                        throw Failure("Tarayıcı işi yapılandırılamadı");
                    var startup = new Startup();
                    startup.Size = (uint)Marshal.SizeOf(typeof(Startup));
                    ProcessInfo info;
                    var command = new StringBuilder(Quote(executable) + " " + arguments);
                    if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, false, 4, IntPtr.Zero, null, ref startup, out info))
                        throw Failure("Tarayıcı başlatılamadı");
                    try
                    {
                        if (!AssignProcessToJobObject(job, info.Process))
                            throw Failure("Tarayıcı geçici oturuma bağlanamadı");
                        if (ResumeThread(info.Thread) == uint.MaxValue)
                            throw Failure("Tarayıcı çalıştırılamadı");
                    }
                    catch { TerminateProcess(info.Process, 1); throw; }
                    finally { CloseHandle(info.Thread); CloseHandle(info.Process); }
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                var handle = System.Threading.Interlocked.Exchange(ref job, IntPtr.Zero);
                if (handle != IntPtr.Zero) CloseHandle(handle);
            }
        }

        private static Exception Failure(string message)
        {
            return new InvalidOperationException(message + " (Windows " + Marshal.GetLastWin32Error() + ").");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimit
        {
            public long PerProcessTime, PerJobTime;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimit
        {
            public BasicLimit Basic;
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Startup
        {
            public uint Size;
            public string Reserved, Desktop, Title;
            public uint X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
            public ushort ShowWindow, ReservedSize;
            public IntPtr Reserved2, StandardInput, StandardOutput, StandardError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public uint ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int type, ref ExtendedLimit limits, uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory, ref Startup startup, out ProcessInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll")]
        private static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace StudyDesk
{
    internal sealed class CodeProcessResult
    {
        public readonly string StandardOutput;
        public readonly string StandardError;
        public readonly int ExitCode;
        public bool TimedOut { get; internal set; }
        public readonly bool OutputLimitExceeded;
        public readonly TimeSpan Elapsed;

        internal CodeProcessResult(string output, string error, int exitCode, bool timedOut, bool outputLimitExceeded, TimeSpan elapsed)
        {
            StandardOutput = output;
            StandardError = error;
            ExitCode = exitCode;
            TimedOut = timedOut;
            OutputLimitExceeded = outputLimitExceeded;
            Elapsed = elapsed;
        }
    }

    internal static class CodeProcessRunner
    {
        private const int MaximumOutputCharacters = 64 * 1024;
        private static readonly TimeSpan ExitGracePeriod = TimeSpan.FromMilliseconds(250);
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        internal static async Task<CodeProcessResult> RunAsync(string fileName, string arguments, string workingDirectory,
            string standardInput, TimeSpan timeLimit, CancellationToken cancellationToken)
        {
            if (timeLimit <= TimeSpan.Zero || timeLimit.TotalMilliseconds > Int32.MaxValue)
                throw new ArgumentOutOfRangeException("timeLimit");
            cancellationToken.ThrowIfCancellationRequested();

            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments ?? "",
                WorkingDirectory = workingDirectory ?? "",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };

            using (var job = JobHandle.TryCreate())
            using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
            using (var deadlineSource = new CancellationTokenSource())
            {
                var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.Exited += delegate { exited.TrySetResult(true); };
                using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var elapsed = Stopwatch.StartNew();
                    if (!process.Start()) throw new InvalidOperationException("Windows did not start the requested program.");
                    try
                    {
                        if (job != null) job.Assign(process);
                        TimeSpan remaining = timeLimit - elapsed.Elapsed;
                        Task expired = remaining > TimeSpan.Zero ? Task.Delay(remaining, deadlineSource.Token) : Task.FromResult(true);
                        var output = new ProcessOutput();
                        using (StreamReader stdout = process.StandardOutput)
                        using (StreamReader stderr = process.StandardError)
                        {
                            Task streams = Task.WhenAll(DrainAsync(stdout, output, false), DrainAsync(stderr, output, true),
                                FeedAsync(process.StandardInput.BaseStream, standardInput));

                            Task first = await Task.WhenAny(exited.Task, output.LimitReached, expired, cancelled.Task).ConfigureAwait(false);
                            if (job != null) job.Dispose();

                            if (first == exited.Task)
                                first = await Task.WhenAny(streams, output.LimitReached, expired, cancelled.Task).ConfigureAwait(false);

                            if (first != streams)
                            {
                                // Parent job rules may prevent nesting. Stop the directly launched process in either case.
                                TryKill(process);
                                Task settled = Task.WhenAll(exited.Task, streams);
                                await Task.WhenAny(settled, Task.Delay(ExitGracePeriod)).ConfigureAwait(false);
                            }

                            cancellationToken.ThrowIfCancellationRequested();
                            return output.Result(ReadExitCode(process), first == expired, elapsed.Elapsed);
                        }
                    }
                    finally
                    {
                        deadlineSource.Cancel();
                        if (job != null) job.Dispose();
                        TryKill(process);
                    }
                }
            }
        }

        private static async Task DrainAsync(StreamReader reader, ProcessOutput output, bool isError)
        {
            var buffer = new char[4096];
            try
            {
                int length;
                while ((length = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
                    if (!output.Append(buffer, length, isError)) return;
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        private static async Task FeedAsync(Stream stream, string input)
        {
            try
            {
                using (var writer = new StreamWriter(stream, Utf8))
                {
                    if (!String.IsNullOrEmpty(input)) await writer.WriteAsync(input).ConfigureAwait(false);
                    await writer.FlushAsync().ConfigureAwait(false);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        private static void TryKill(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }

        private static int ReadExitCode(Process process)
        {
            try { return process.HasExited ? process.ExitCode : -1; }
            catch (InvalidOperationException) { return -1; }
            catch (Win32Exception) { return -1; }
        }

        private sealed class ProcessOutput
        {
            private readonly StringBuilder stdout = new StringBuilder();
            private readonly StringBuilder stderr = new StringBuilder();
            private readonly TaskCompletionSource<bool> limit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly object gate = new object();

            public Task LimitReached { get { return limit.Task; } }

            public bool Append(char[] buffer, int length, bool isError)
            {
                lock (gate)
                {
                    int available = MaximumOutputCharacters - stdout.Length - stderr.Length;
                    (isError ? stderr : stdout).Append(buffer, 0, Math.Min(available, length));
                    if (length <= available) return true;
                    limit.TrySetResult(true);
                    return false;
                }
            }

            public CodeProcessResult Result(int exitCode, bool timedOut, TimeSpan elapsed)
            {
                lock (gate)
                    return new CodeProcessResult(stdout.ToString(), stderr.ToString(), exitCode, timedOut, limit.Task.IsCompleted, elapsed);
            }
        }

        private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            private const int ExtendedLimitInformation = 9;
            private const uint KillOnJobClose = 0x00002000;

            private JobHandle() : base(true) { }

            public static JobHandle TryCreate()
            {
                JobHandle job = CreateJobObject(IntPtr.Zero, null);
                var limits = new JobLimits();
                limits.Basic.LimitFlags = KillOnJobClose;
                if (!job.IsInvalid && SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(JobLimits))))
                    return job;
                job.Dispose();
                return null;
            }

            public void Assign(Process process)
            {
                try { AssignProcessToJobObject(this, process.Handle); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }

            protected override bool ReleaseHandle() { return CloseHandle(handle); }

            [StructLayout(LayoutKind.Sequential)]
            private struct BasicLimits
            {
                public long PerProcessUserTimeLimit;
                public long PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize;
                public UIntPtr MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass;
                public uint SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct IoCounters
            {
                public ulong ReadOperationCount;
                public ulong WriteOperationCount;
                public ulong OtherOperationCount;
                public ulong ReadTransferCount;
                public ulong WriteTransferCount;
                public ulong OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JobLimits
            {
                public BasicLimits Basic;
                public IoCounters Io;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern JobHandle CreateJobObject(IntPtr attributes, string name);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool SetInformationJobObject(JobHandle job, int informationClass, ref JobLimits information, int length);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool AssignProcessToJobObject(JobHandle job, IntPtr process);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CloseHandle(IntPtr handle);
        }
    }
}

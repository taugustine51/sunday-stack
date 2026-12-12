using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace StudyDesk
{
    internal sealed class CodingRuntime
    {
        private static readonly TimeSpan NativeProbeLimit = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan WslProbeLimit = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan CompileLimit = TimeSpan.FromSeconds(30);
        private static readonly UTF8Encoding SourceEncoding = new UTF8Encoding(false);
        private static readonly Regex PythonVersion = new Regex(@"(?m)^Python 3\.",
            RegexOptions.CultureInvariant);
        private static readonly Regex PythonLauncherPath = new Regex(
            @"(?:[a-z]:\\|\\\\)[^\r\n""]+?\.exe(?=""?\s*$)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private CodingToolchain pythonToolchain;
        private CodingToolchain cppToolchain;

        public async Task<PreparedCode> PrepareAsync(string language, string source, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            bool isPython = String.Equals(language, "Python", StringComparison.OrdinalIgnoreCase)
                || String.Equals(language, "Python 3", StringComparison.OrdinalIgnoreCase);
            bool isCpp = String.Equals(language, "C++", StringComparison.OrdinalIgnoreCase)
                || String.Equals(language, "CPP", StringComparison.OrdinalIgnoreCase);
            if (!isPython && !isCpp) return PreparedCode.Failure("Choose Python or C++.");
            if (String.IsNullOrWhiteSpace(source)) return PreparedCode.Failure("Enter some code first.");

            string directory = Path.Combine(Path.GetTempPath(), "SundayStack-Code-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            bool handedOff = false;
            try
            {
                CodingToolchain toolchain = await ResolveAsync(isPython, directory, token).ConfigureAwait(false);
                if (toolchain == null)
                    return PreparedCode.Failure(isPython
                        ? "Python 3 is unavailable. Sunday Stack looks for an installed Windows Python or python3 in your default WSL distribution."
                        : "GNU C++ is unavailable. Sunday Stack looks for g++ on Windows PATH or in your default WSL distribution.");

                token.ThrowIfCancellationRequested();
                string sourceName = isPython ? "solution.py" : "solution.cpp";
                File.WriteAllText(Path.Combine(directory, sourceName), source, SourceEncoding);
                if (isPython)
                {
                    var scriptArgs = new[] { "-X", "utf8", "-B", "-u", sourceName };
                    var prepared = new PreparedCode(directory, toolchain, toolchain.Program, scriptArgs, null, null);
                    handedOff = true;
                    return prepared;
                }

                string executable = toolchain.IsWsl ? "solution" : "solution.exe";
                var compileArgs = new[] { "-std=c++17", "-O2", sourceName, "-o", executable };
                CodeProcessResult result = await toolchain.RunAsync(toolchain.Program, compileArgs, directory,
                    null, CompileLimit, token).ConfigureAwait(false);
                string error = null;
                if (result.TimedOut) error = "C++ compilation took too long.";
                else if (result.OutputLimitExceeded) error = "C++ compiler output exceeded the limit.";
                else if (result.ExitCode != 0) error = "C++ compilation failed.";
                else if (!File.Exists(Path.Combine(directory, executable))) error = "The C++ compiler did not produce an executable.";
                string runProgram = toolchain.IsWsl ? "./" + executable : Path.Combine(directory, executable);
                var compiled = new PreparedCode(directory, toolchain, runProgram, new string[0], result, error);
                handedOff = true;
                return compiled;
            }
            finally
            {
                if (!handedOff) PreparedCode.DeleteWorkingDirectory(directory);
            }
        }

        private async Task<CodingToolchain> ResolveAsync(bool isPython, string directory, CancellationToken token)
        {
            CodingToolchain cached = isPython ? pythonToolchain : cppToolchain;
            if (cached != null && File.Exists(cached.IsWsl ? cached.WslPath : cached.Program)) return cached;

            CodingToolchain selected = isPython
                ? await FindNativePythonAsync(directory, token).ConfigureAwait(false)
                : await FindNativeCppAsync(directory, token).ConfigureAwait(false);
            if (selected == null)
            {
                string windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string systemFolder = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
                string wslPath = Path.Combine(windowsDirectory, systemFolder, "wsl.exe");
                if (File.Exists(wslPath))
                {
                    var wsl = new CodingToolchain(isPython ? "python3" : "g++", wslPath,
                        isPython ? "WSL Python 3" : "WSL GNU C++");
                    if (await CanRunAsync(wsl, directory, isPython, WslProbeLimit, token).ConfigureAwait(false))
                        selected = wsl;
                }
            }

            if (isPython) pythonToolchain = selected;
            else cppToolchain = selected;
            return selected;
        }

        private static async Task<CodingToolchain> FindNativePythonAsync(string directory, CancellationToken token)
        {
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidates = FindOnPath("python.exe", "python3.exe")
                .Concat(RegisteredPython(Registry.CurrentUser)).Concat(RegisteredPython(Registry.LocalMachine));
            foreach (string filename in candidates.Where(IsNativeExecutable).Where(tried.Add))
            {
                var runtime = new CodingToolchain(filename, null, "Windows Python 3");
                if (await CanRunAsync(runtime, directory, true, NativeProbeLimit, token).ConfigureAwait(false))
                    return runtime;
            }

            var systemLauncher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
            foreach (string launcher in FindOnPath("py.exe").Concat(new[] { systemLauncher }).Where(IsNativeExecutable)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var launcherResult = await TryProbeAsync(launcher, "-0p", directory, NativeProbeLimit, token).ConfigureAwait(false);
                if (!Succeeded(launcherResult)) continue;

                // Listing installations avoids having the launcher download a runtime.
                var listed = PythonLauncherPath.Matches(launcherResult.StandardOutput + "\n" + launcherResult.StandardError);
                foreach (Match entry in listed)
                {
                    string filename = entry.Value;
                    if (!IsNativeExecutable(filename) || !tried.Add(filename)) continue;
                    var runtime = new CodingToolchain(filename, null, "Windows Python 3");
                    if (await CanRunAsync(runtime, directory, true, NativeProbeLimit, token).ConfigureAwait(false))
                        return runtime;
                }
            }
            return null;
        }

        private static async Task<CodingToolchain> FindNativeCppAsync(string directory, CancellationToken token)
        {
            foreach (string filename in FindOnPath("g++.exe").Where(IsNativeExecutable).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var compiler = new CodingToolchain(filename, null, "Windows GNU C++");
                if (await CanRunAsync(compiler, directory, false, NativeProbeLimit, token).ConfigureAwait(false))
                    return compiler;
            }
            return null;
        }

        private static async Task<bool> CanRunAsync(CodingToolchain toolchain, string directory, bool isPython,
            TimeSpan limit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                CodeProcessResult result = await toolchain.RunAsync(toolchain.Program, new[] { "--version" },
                    directory, null, limit, token).ConfigureAwait(false);
                return Succeeded(result) && (!isPython
                    || PythonVersion.IsMatch(result.StandardOutput + "\n" + result.StandardError));
            }
            catch (Win32Exception) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static async Task<CodeProcessResult> TryProbeAsync(string filename, string arguments, string directory,
            TimeSpan limit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return await CodeProcessRunner.RunAsync(filename, arguments, directory, null, limit, token).ConfigureAwait(false);
            }
            catch (Win32Exception) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static bool Succeeded(CodeProcessResult result)
        {
            return result != null && result.ExitCode == 0 && !result.TimedOut && !result.OutputLimitExceeded;
        }

        private static IEnumerable<string> FindOnPath(params string[] filenames)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string entry in path.Split(Path.PathSeparator))
            {
                string directory = entry.Trim().Trim('"');
                if (!IsAbsoluteWindowsPath(directory) || directory.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                foreach (string name in filenames)
                    yield return Path.Combine(directory, name);
            }
        }

        private static IEnumerable<string> RegisteredPython(RegistryKey hive)
        {
            var paths = new List<string>();
            try
            {
                using (RegistryKey registry = hive.OpenSubKey(@"Software\Python\PythonCore"))
                {
                    if (registry == null) return paths;
                    foreach (string version in registry.GetSubKeyNames().OrderByDescending(value => value, StringComparer.Ordinal))
                    {
                        if (!version.StartsWith("3.", StringComparison.Ordinal)) continue;
                        using (RegistryKey install = registry.OpenSubKey(version + @"\InstallPath"))
                        {
                            if (install == null) continue;
                            string executable = install.GetValue("ExecutablePath") as string;
                            if (!String.IsNullOrWhiteSpace(executable)) paths.Add(executable.Trim().Trim('"'));
                            else
                            {
                                string folder = install.GetValue(null) as string;
                                if (!String.IsNullOrWhiteSpace(folder) && IsAbsoluteWindowsPath(folder)
                                    && folder.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                                    paths.Add(Path.Combine(folder, "python.exe"));
                            }
                        }
                    }
                }
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return paths;
        }

        private static bool IsNativeExecutable(string filename)
        {
            return IsAbsoluteWindowsPath(filename)
                && filename.Replace('/', '\\').IndexOf(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0
                && File.Exists(filename);
        }

        private static bool IsAbsoluteWindowsPath(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal)
                || path.Length >= 3 && Char.IsLetter(path[0]) && path[1] == ':'
                    && (path[2] == '\\' || path[2] == '/');
        }
    }

    internal sealed class PreparedCode : IDisposable
    {
        private static readonly TimeSpan ExecutionLimit = TimeSpan.FromSeconds(5);
        private readonly string directory;
        private readonly CodingToolchain toolchain;
        private readonly string program;
        private readonly string[] arguments;
        private bool disposed;

        internal PreparedCode(string directory, CodingToolchain toolchain, string program, string[] arguments,
            CodeProcessResult preparationResult, string error)
        {
            this.directory = directory;
            this.toolchain = toolchain;
            this.program = program;
            this.arguments = arguments;
            PreparationResult = preparationResult;
            Error = error;
        }

        public CodeProcessResult PreparationResult { get; private set; }
        public string Error { get; private set; }
        public string Toolchain { get { return toolchain == null ? null : toolchain.DisplayName; } }
        public bool Ready { get { return !disposed && Error == null && toolchain != null; } }

        public Task<CodeProcessResult> RunAsync(string input, CancellationToken token)
        {
            if (disposed) throw new ObjectDisposedException("PreparedCode");
            if (!Ready) throw new InvalidOperationException(Error ?? "The solution is not ready to run.");
            string standardInput = (input ?? "").Replace("\r\n", "\n");
            return toolchain.RunAsync(program, arguments, directory, standardInput, ExecutionLimit, token);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            DeleteWorkingDirectory(directory);
        }

        internal static PreparedCode Failure(string message)
        {
            return new PreparedCode(null, null, null, null, null, message);
        }

        internal static void DeleteWorkingDirectory(string directory)
        {
            if (directory == null) return;
            try
            {
                bool isLink = (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
                Directory.Delete(directory, !isLink);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class CodingToolchain
    {
        public CodingToolchain(string program, string wslPath, string displayName)
        {
            Program = program;
            WslPath = wslPath;
            DisplayName = displayName;
        }

        public string Program { get; private set; }
        public string WslPath { get; private set; }
        public string DisplayName { get; private set; }
        public bool IsWsl { get { return WslPath != null; } }

        public async Task<CodeProcessResult> RunAsync(string program, string[] arguments, string directory,
            string input, TimeSpan timeLimit, CancellationToken token)
        {
            if (!IsWsl)
                return await CodeProcessRunner.RunAsync(program, JoinArguments(arguments), directory,
                    input, timeLimit, token).ConfigureAwait(false);

            // Let Linux's timeout terminate its process group before the outer Windows deadline.
            var wslArguments = new[] { "--cd", directory, "--exec", "/usr/bin/env", "LC_ALL=C.UTF-8",
                "/usr/bin/timeout", "--verbose", "--kill-after=1s", timeLimit.TotalSeconds.ToString(CultureInfo.InvariantCulture) + "s",
                program }.Concat(arguments);
            CodeProcessResult result = await CodeProcessRunner.RunAsync(WslPath, JoinArguments(wslArguments), directory,
                input, timeLimit + TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
            if ((result.ExitCode == 124 || result.ExitCode == 137)
                && (result.StandardError ?? "").Contains("timeout: sending signal "))
                result.TimedOut = true;
            return result;
        }

        private static string JoinArguments(IEnumerable<string> arguments)
        {
            return String.Join(" ", arguments.Select(QuoteArgument));
        }

        private static string QuoteArgument(string argument)
        {
            if (argument.Length > 0 && !argument.Any(character => Char.IsWhiteSpace(character) || character == '"'))
                return argument;

            var quoted = new StringBuilder().Append('"');
            int slashes = 0;
            foreach (char character in argument)
            {
                if (character == '\\') { slashes++; continue; }
                quoted.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
                quoted.Append(character);
                slashes = 0;
            }
            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}

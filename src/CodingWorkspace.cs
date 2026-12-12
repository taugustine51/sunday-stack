using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace StudyDesk
{
    internal sealed class CodingWorkspace
    {
        private const string Python = "Python";
        private const string Cpp = "C++";
        private const int DisplayLimit = 6000;
        private const string PythonTemplate =
            "import sys\n\n# Read the case input and print your answer.\n"
            + "data = sys.stdin.read()\nprint(data, end=\"\")\n";
        private const string CppTemplate =
            "#include <iostream>\n#include <string>\n\nint main() {\n"
            + "    // Read the case input and print your answer.\n"
            + "    std::string line;\n"
            + "    while (std::getline(std::cin, line)) {\n        std::cout << line << '\\n';\n    }\n}\n";

        private readonly Window window;
        private readonly ComboBox language;
        private readonly TextBox code;
        private readonly ListBox cases;
        private readonly TextBox input;
        private readonly TextBox expected;
        private readonly CheckBox checkExpected;
        private readonly TextBox output;
        private readonly TextBlock status;
        private readonly Button add;
        private readonly Button remove;
        private readonly Button run;
        private readonly Button submit;
        private readonly Button cancel;
        private readonly CodingRuntime runtime = new CodingRuntime();
        private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(CodingDraft));
        private readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        private readonly string draftPath;
        private readonly CodingDraft draft;
        private CancellationTokenSource execution;
        private bool loading;
        private bool dirty;
        private bool closeOnCancel;

        internal CodingWorkspace(Window window, StudyProblem problem, string dataDirectory)
        {
            this.window = window;
            language = Find<ComboBox>("LanguageChoice");
            code = Find<TextBox>("CodeText");
            cases = Find<ListBox>("CaseList");
            input = Find<TextBox>("CaseInput");
            expected = Find<TextBox>("CaseExpected");
            checkExpected = Find<CheckBox>("CheckExpected");
            output = Find<TextBox>("OutputText");
            status = Find<TextBlock>("RunStatus");
            add = Find<Button>("AddCase");
            remove = Find<Button>("RemoveCase");
            run = Find<Button>("RunCode");
            submit = Find<Button>("SubmitCode");
            cancel = Find<Button>("CancelRun");

            Find<TextBlock>("ProblemTitle").Text = problem.Title;
            draftPath = Path.Combine(dataDirectory, "Coding", ProblemKey(problem) + ".json");
            draft = Load();
            loading = true;
            language.ItemsSource = new[] { Python, Cpp };
            language.SelectedItem = draft.Language;
            code.Text = draft.Language == Cpp ? draft.CppCode : draft.PythonCode;
            loading = false;
            DisplayCases(draft.SelectedCase);

            language.SelectionChanged += delegate
            {
                if (loading) return;
                draft.Language = (string)language.SelectedItem;
                loading = true;
                code.Text = draft.Language == Cpp ? draft.CppCode : draft.PythonCode;
                loading = false;
                Changed();
            };
            code.TextChanged += delegate
            {
                if (loading) return;
                if (draft.Language == Cpp) draft.CppCode = code.Text;
                else draft.PythonCode = code.Text;
                Changed();
            };
            cases.SelectionChanged += delegate
            {
                if (loading || cases.SelectedIndex < 0) return;
                draft.SelectedCase = cases.SelectedIndex;
                DisplaySelectedCase();
                Changed();
            };
            input.TextChanged += delegate { CaptureCase(); };
            expected.TextChanged += delegate { CaptureCase(); };
            checkExpected.Checked += delegate { CaptureCase(); };
            checkExpected.Unchecked += delegate { CaptureCase(); };
            add.Click += delegate
            {
                draft.Cases.Add(new CodingTestCase());
                DisplayCases(draft.Cases.Count - 1);
                Changed();
                input.Focus();
            };
            remove.Click += delegate
            {
                draft.Cases.RemoveAt(draft.SelectedCase);
                DisplayCases(draft.SelectedCase);
                Changed();
            };
            run.Click += async delegate { await ExecuteAsync(false); };
            submit.Click += async delegate { await ExecuteAsync(true); };
            cancel.Click += delegate { CancelExecution(); };
            saveTimer.Tick += delegate { SaveDraft(); };
            window.Closing += OnClosing;
            window.Closed += delegate { saveTimer.Stop(); };
            UpdateControls();
        }

        private T Find<T>(string name) where T : class
        {
            return (T)window.FindName(name);
        }

        private static string ProblemKey(StudyProblem problem)
        {
            Uri uri;
            string key = Uri.TryCreate(problem.Url, UriKind.Absolute, out uri)
                ? uri.Host.ToLowerInvariant() + uri.AbsolutePath.TrimEnd('/').ToLowerInvariant()
                : problem.Id ?? problem.Title ?? "";
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "");
        }

        private CodingDraft Load()
        {
            CodingDraft current = null;
            if (File.Exists(draftPath))
                using (var file = File.OpenRead(draftPath))
                    current = (CodingDraft)serializer.ReadObject(file);
            if (current == null) current = new CodingDraft();
            current.Language = current.Language == Cpp ? Cpp : Python;
            current.PythonCode = current.PythonCode ?? PythonTemplate;
            current.CppCode = current.CppCode ?? CppTemplate;
            if (current.Cases == null) current.Cases = new List<CodingTestCase>();
            current.Cases.RemoveAll(item => item == null);
            if (current.Cases.Count == 0) current.Cases.Add(new CodingTestCase());
            return current;
        }

        private void DisplayCases(int index)
        {
            loading = true;
            cases.ItemsSource = Enumerable.Range(1, draft.Cases.Count).Select(number => "Case " + number).ToList();
            draft.SelectedCase = Math.Max(0, Math.Min(draft.Cases.Count - 1, index));
            cases.SelectedIndex = draft.SelectedCase;
            loading = false;
            DisplaySelectedCase();
            UpdateControls();
        }

        private void DisplaySelectedCase()
        {
            loading = true;
            CodingTestCase test = draft.Cases[draft.SelectedCase];
            input.Text = test.Input ?? "";
            expected.Text = test.Expected ?? "";
            checkExpected.IsChecked = test.CheckExpected;
            loading = false;
            UpdateControls();
        }

        private void CaptureCase()
        {
            if (loading) return;
            CodingTestCase test = draft.Cases[draft.SelectedCase];
            test.Input = input.Text;
            test.Expected = expected.Text;
            test.CheckExpected = checkExpected.IsChecked == true;
            UpdateControls();
            Changed();
        }

        private void Changed()
        {
            dirty = true;
            saveTimer.Stop();
            saveTimer.Start();
        }

        private bool SaveDraft()
        {
            saveTimer.Stop();
            if (!dirty) return true;
            string temporary = draftPath + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(draftPath));
                using (var file = File.Create(temporary))
                    serializer.WriteObject(file, draft);
                if (File.Exists(draftPath)) File.Replace(temporary, draftPath, null);
                else File.Move(temporary, draftPath);
                dirty = false;
                return true;
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                status.Text = "The coding draft could not be saved. " + error.Message;
                return false;
            }
        }

        private void UpdateControls()
        {
            bool busy = execution != null;
            language.IsEnabled = code.IsEnabled = cases.IsEnabled = input.IsEnabled = checkExpected.IsEnabled = !busy;
            expected.IsEnabled = !busy && checkExpected.IsChecked == true;
            add.IsEnabled = run.IsEnabled = submit.IsEnabled = !busy;
            remove.IsEnabled = !busy && draft.Cases.Count > 1;
            cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            cancel.IsEnabled = busy && !execution.IsCancellationRequested;
        }

        private async Task ExecuteAsync(bool allCases)
        {
            if (execution != null) return;
            if (string.IsNullOrWhiteSpace(code.Text))
            {
                status.Text = "Enter a solution first.";
                code.Focus();
                return;
            }
            if (allCases)
            {
                int missing = draft.Cases.FindIndex(test => !test.CheckExpected);
                if (missing >= 0)
                {
                    cases.SelectedIndex = missing;
                    status.Text = "Enable Compare output and set the answer for Case " + (missing + 1)
                        + " before submitting.";
                    checkExpected.Focus();
                    return;
                }
            }

            bool saved = SaveDraft();
            string source = code.Text;
            string selectedLanguage = draft.Language;
            int[] indices = allCases ? Enumerable.Range(0, draft.Cases.Count).ToArray() : new[] { draft.SelectedCase };
            execution = new CancellationTokenSource();
            var token = execution.Token;
            UpdateControls();
            output.Clear();
            status.Text = selectedLanguage == Cpp ? "Preparing the C++ compiler…" : "Preparing Python…";
            var report = new StringBuilder();
            int passes = 0;
            try
            {
                using (PreparedCode prepared = await runtime.PrepareAsync(selectedLanguage, source, token))
                {
                    if (!prepared.Ready)
                    {
                        if (prepared.PreparationResult != null)
                            AppendStreams(report, prepared.PreparationResult);
                        output.Text = report.ToString();
                        status.Text = prepared.Error ?? "The program could not be prepared.";
                        return;
                    }

                    if (prepared.PreparationResult != null && !string.IsNullOrWhiteSpace(prepared.PreparationResult.StandardError))
                    {
                        report.AppendLine("Compiler messages");
                        AppendStreams(report, prepared.PreparationResult);
                    }

                    foreach (int index in indices)
                    {
                        token.ThrowIfCancellationRequested();
                        status.Text = "Running Case " + (index + 1) + " · " + prepared.Toolchain;
                        var test = draft.Cases[index];
                        var result = await prepared.RunAsync(test.Input ?? "", token);
                        string verdict = Verdict(result, test);
                        if (verdict == "Passed") passes++;
                        report.Append("Case ").Append(index + 1).Append(" · ").Append(verdict)
                            .Append(" (").Append(Math.Round(result.Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))
                            .AppendLine(" ms)");
                        if (verdict == "Wrong output")
                            report.AppendLine("Expected").AppendLine(ForDisplay(test.Expected));
                        AppendStreams(report, result);
                        output.Text = report.ToString();
                        if (!allCases) status.Text = verdict;
                    }
                    if (allCases) status.Text = passes + " of " + indices.Length + " test cases passed.";
                }
            }
            catch (OperationCanceledException)
            {
                status.Text = "Run cancelled.";
            }
            catch (Exception error)
            {
                status.Text = "Could not run the program. " + error.GetBaseException().Message;
            }
            finally
            {
                if (!saved) status.Text += " Your coding draft could not be saved.";
                execution.Dispose();
                execution = null;
                UpdateControls();
                if (closeOnCancel)
                {
                    closeOnCancel = false;
                    window.Close();
                }
            }
        }

        private static string Verdict(CodeProcessResult result, CodingTestCase test)
        {
            if (result.TimedOut) return "Time limit exceeded";
            if (result.OutputLimitExceeded) return "Output limit exceeded";
            if (result.ExitCode != 0) return "Runtime error (" + result.ExitCode + ")";
            if (!test.CheckExpected) return "Finished";
            return NormalizeOutput(result.StandardOutput) == NormalizeOutput(test.Expected) ? "Passed" : "Wrong output";
        }

        private static string NormalizeOutput(string text)
        {
            string lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            return string.Join("\n", lines.Split('\n').Select(line => line.TrimEnd(' ', '\t'))).TrimEnd('\n');
        }

        private static void AppendStreams(StringBuilder report, CodeProcessResult result)
        {
            report.AppendLine("Output").AppendLine(ForDisplay(result.StandardOutput));
            if (!string.IsNullOrEmpty(result.StandardError))
                report.AppendLine("Standard error").AppendLine(ForDisplay(result.StandardError));
            report.AppendLine();
        }

        private static string ForDisplay(string text)
        {
            if (string.IsNullOrEmpty(text)) return "(empty)";
            return text.Length <= DisplayLimit ? text : text.Substring(0, DisplayLimit) + "\n[Output preview shortened]";
        }

        private void CancelExecution()
        {
            if (execution == null) return;
            execution.Cancel();
            status.Text = "Cancelling…";
            UpdateControls();
        }

        private void OnClosing(object sender, CancelEventArgs args)
        {
            if (execution != null)
            {
                closeOnCancel = true;
                args.Cancel = true;
                CancelExecution();
            }
            else if (!SaveDraft())
            {
                args.Cancel = MessageBox.Show(window, "Close with unsaved coding changes?", "Sunday Stack",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes;
            }
        }

        [DataContract]
        private sealed class CodingDraft
        {
            [DataMember] public string Language;
            [DataMember] public string PythonCode;
            [DataMember] public string CppCode;
            [DataMember] public int SelectedCase;
            [DataMember] public List<CodingTestCase> Cases;
        }

        [DataContract]
        private sealed class CodingTestCase
        {
            [DataMember] public string Input;
            [DataMember] public string Expected;
            [DataMember] public bool CheckExpected;
        }
    }
}

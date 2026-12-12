using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace StudyDesk
{
    internal sealed partial class StudyWindow
    {
        private readonly Window window;
        private readonly StudyEngine engine;
        private readonly string dataDirectory;
        private readonly Stopwatch session = new Stopwatch();
        private readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly string[] pages = { "Today", "Notes", "Problems", "Progress", "Coach", "Week", "Sync" };
        private readonly string[] titles = { "Today’s practice", "Your notes", "Problem library", "Your progress", "Study with Dot", "Sunday reset", "Sync across PCs" };
        private readonly string[] subtitles = {
            "Recall, solve, and reflect in 30 minutes.",
            "Revisit what you wrote during your course.",
            "Keep your course assignments and review problems together.",
            "Use your attempts to decide what to practice again.",
            "Share a study brief and bring your Dot’s plan back here.",
            "Gather the latest course material for a fresh practice week.",
            "Pick up your study history on another Windows PC."
        };
        private const int SessionSeconds = 30 * 60;
        private DateTime today = DateTime.Today;
        private StudyWeek activeWeek;
        private StudyWeek practiceWeek;
        private StudyProblem practiceProblem;
        private StudyWeek notesWeek;
        private StudyWeek problemsWeek;
        private bool revealed;
        private bool fillingLibraries;
        private string currentPage;

        public StudyWindow(Window window, StudyEngine engine, string dataDirectory)
        {
            this.window = window;
            this.engine = engine;
            this.dataDirectory = dataDirectory;
            foreach (string page in pages)
            {
                string target = page;
                On("Nav" + target, delegate { Navigate(target); });
            }

            On("StartTimer", ToggleTimer);
            On("TodayOpenWeek", delegate { Navigate("Week"); });
            On("ResetTimer", ResetTimer);
            On("OpenProblem", delegate { OpenProblem(practiceProblem); });
            On("OpenCoding", OpenCoding);
            On("OpenPrivacyPolicy", delegate { Program.OpenLink("https://github.com/taugustine51/sunday-stack/blob/main/PRIVACY.md"); });
            On("ShowRelated", delegate { revealed = !revealed; RenderRelated(); });
            On("SaveAttempt", SaveAttempt);
            Find<ComboBox>("ResultChoice").ItemsSource =
                new[] { "Solved independently", "Solved with a hint", "Still stuck" };
            Find<ComboBox>("ResultChoice").SelectionChanged += delegate { UpdateAttemptButton(); };

            On("ImportNotes", delegate { ImportNotes(CanEdit(notesWeek) ? notesWeek : EditableWeek()); });
            On("AddNote", delegate { EditNote(null); });
            On("EditNote", delegate { EditNote(SelectedNote()); });
            On("DeleteNote", RemoveNote);
            Find<ListBox>("NotesList").SelectionChanged += delegate { if (!fillingLibraries) RenderNoteDetails(); };
            var notesWeeks = Find<ComboBox>("NotesWeekChoice");
            if (notesWeeks != null)
                notesWeeks.SelectionChanged += delegate { if (!fillingLibraries) BrowseWeek(notesWeeks, true); };

            On("ImportProblems", delegate { ImportProblems(CanEdit(problemsWeek) ? problemsWeek : EditableWeek()); });
            On("PasteProblems", delegate { PasteProblems(CanEdit(problemsWeek) ? problemsWeek : EditableWeek()); });
            On("AddProblem", delegate { EditProblem(null); });
            On("EditProblem", delegate { EditProblem(SelectedProblem()); });
            On("DeleteProblem", RemoveProblem);
            On("LaunchSelectedProblem", delegate { OpenProblem(SelectedProblem()); });
            On("StudySelectedProblem", PracticeSelectedProblem);
            Find<ListBox>("ProblemList").SelectionChanged += delegate { if (!fillingLibraries) RenderProblemDetails(); };
            var problemWeeks = Find<ComboBox>("ProblemsWeekChoice");
            if (problemWeeks != null)
                problemWeeks.SelectionChanged += delegate { if (!fillingLibraries) BrowseWeek(problemWeeks, false); };

            On("WeekImportNotes", delegate { ImportNotes(engine.Data.Pending); });
            On("WeekImportProblems", delegate { ImportProblems(engine.Data.Pending); });
            On("WeekPasteProblems", delegate { PasteProblems(engine.Data.Pending); });
            On("WeekActivate", OpenWeek);
            On("WeekStarter", LoadDemo);
            On("CopyCoach", CopyCoach);
            On("ExportCoach", ExportCoach);
            On("ImportCoach", ImportCoach);
            On("OpenDotGuide", delegate { Program.OpenLink("https://learn.chatgpt.com/docs/dots/computers-and-apps#connect-your-computers"); });
            On("OpenDotFolder", OpenDotFolder);
            InitializeSync();

            ReloadPractice();
            Navigate("Today");
            clock.Tick += delegate
            {
                if (today != DateTime.Today && !session.IsRunning)
                {
                    today = DateTime.Today;
                    ResetTimer();
                    ReloadPractice();
                    if (currentPage == "Today" || currentPage == "Week" || currentPage == "Coach")
                        Navigate(currentPage);
                    else
                        RenderHeader();
                }
                RenderTimer();
                CheckSync();
            };
            clock.Start();
            window.Closed += delegate { clock.Stop(); };
            window.Activated += delegate
            {
                if (actionDepth > 0) return;
                CheckSync();
                if (currentPage == "Coach") RenderCoach();
                if (currentPage == "Today") RenderTodayCoach();
            };
        }

        private T Find<T>(string name) where T : class
        {
            return window.FindName(name) as T;
        }

        private void On(string name, Action action)
        {
            var button = Find<Button>(name);
            if (button == null) return;
            button.Click += delegate
            {
                actionDepth++;
                try { action(); }
                catch (Exception error)
                {
                    MessageBox.Show(window, error.GetBaseException().Message, "Sunday Stack",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { actionDepth--; }
            };
        }

        private void Text(string name, string value)
        {
            var label = Find<TextBlock>(name);
            if (label != null) label.Text = value ?? "";
            var field = Find<TextBox>(name);
            if (field != null) field.Text = value ?? "";
        }

        private void Enable(string name, bool enabled)
        {
            var control = Find<Control>(name);
            if (control != null) control.IsEnabled = enabled;
        }

        private void Label(string name, string value)
        {
            var button = Find<Button>(name);
            if (button != null) button.Content = value;
        }

        private void Status(string message)
        {
            Text("StatusMessage", message);
        }

        private void Navigate(string page)
        {
            bool pageChanged = currentPage != page;
            currentPage = page;
            for (int i = 0; i < pages.Length; i++)
            {
                bool selected = pages[i] == page;
                Find<FrameworkElement>("View" + pages[i]).Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                Find<Button>("Nav" + pages[i]).Tag = selected ? "active" : null;
                if (!selected) continue;
                Text("PageTitle", titles[i]);
                Text("PageSubtitle", subtitles[i]);
            }
            RenderHeader();
            switch (page)
            {
                case "Today": RenderToday(); break;
                case "Notes": RenderLibrary(true); break;
                case "Problems": RenderLibrary(false); break;
                case "Progress": RenderProgress(); break;
                case "Coach": RenderCoach(); break;
                case "Week": RenderWeek(); break;
                case "Sync": RenderSync(); break;
            }
            if (pageChanged)
                Find<ScrollViewer>("PageScroll").ScrollToTop();
        }

        private void RenderHeader()
        {
            string sunday = Program.DateKey(StudyEngine.WeekStart(today));
            string badge = activeWeek == null || activeWeek.Key != sunday
                ? "Sunday check-in · " + Program.FriendlyDate(sunday)
                : (activeWeek.IsDemo ? "Demo week · " : "Week of ") + Program.FriendlyDate(activeWeek.Key);
            Text("WeekBadge", badge);
        }

        private void ReloadPractice()
        {
            activeWeek = engine.ActiveWeek(today);
            practiceWeek = activeWeek;
            practiceProblem = activeWeek == null ? null : engine.Recommend(activeWeek, today);
            revealed = false;
        }

        private void RenderToday()
        {
            Text("TodayTitle", today.ToString("dddd, MMMM d"));
            string recapTitle = "";
            var setup = Find<Button>("TodayOpenWeek");
            if (setup != null)
                setup.Visibility = activeWeek == null || activeWeek.IsDemo ||
                    activeWeek.Key != Program.DateKey(StudyEngine.WeekStart(today)) ? Visibility.Visible : Visibility.Collapsed;
            if (practiceWeek == null)
            {
                Text("TodayMeta", "Start in Sunday reset to add your notes and course problems.");
                Text("RecapText", "Your notes recap will appear here when you open a study week.");
            }
            else
            {
                string weekName = (practiceWeek.IsDemo ? "Demo material · " : "Material from week of ")
                    + Program.FriendlyDate(practiceWeek.Key);
                if (activeWeek != null && activeWeek.Key != Program.DateKey(StudyEngine.WeekStart(today)))
                    weekName += " · New week available in Sunday reset";
                Text("TodayMeta", weekName);
                Text("RecapText", engine.Recap(practiceWeek, out recapTitle));
            }
            Text("RecapTitle", recapTitle);

            Text("SuggestedTitle", practiceProblem == null ? "No problem queued" : practiceProblem.Title);
            Text("SuggestedDifficulty", practiceProblem == null ? "" : practiceProblem.Difficulty);
            Text("SuggestedMeta", practiceProblem == null
                ? "Add a LeetCode link in Problems or Sunday reset."
                : ProblemLabel(practiceProblem, includeDifficulty: false));
            Text("RecallPrompt", practiceWeek == null || practiceWeek.Notes.Count == 0 ? "" : RecallQuestion());
            Enable("OpenProblem", practiceProblem != null && IsLeetCodeUrl(practiceProblem.Url));
            Enable("OpenCoding", practiceProblem != null);
            Enable("ShowRelated", practiceProblem != null && practiceWeek != null && practiceWeek.Notes.Count > 0);
            UpdateAttemptButton();
            RenderRelated();
            RenderTimer();
            RenderTodayCoach();
        }

        private string RecallQuestion()
        {
            var questions = new[]
            {
                "From memory, explain when you’d use one of this week’s patterns.",
                "Name a useful invariant. How does each step preserve it?",
                "What’s the smallest input that could break your first approach?",
                "Compare the time and space cost of two approaches.",
                "Trace your approach on a small input before writing any code.",
                "Which input constraint tells you which approach to use?",
                "Teach one concept from your notes aloud with a tiny example."
            };
            return questions[(int)today.DayOfWeek];
        }

        private void RenderRelated()
        {
            Label("ShowRelated", revealed ? "Hide my notes" : "Reveal my notes");
            string message = "Try naming a pattern and its time complexity from memory. Reveal your excerpts when you’re ready.";
            if (practiceWeek == null || practiceWeek.Notes.Count == 0)
                message = "Add course notes to see related excerpts here.";
            else if (practiceProblem == null)
                message = "Choose a problem to see the parts of your notes that match it.";
            else if (revealed)
                message = engine.RelatedNotes(practiceWeek, practiceProblem);
            Text("RelatedText", message);
        }

        private void ToggleTimer()
        {
            if (session.Elapsed.TotalSeconds >= SessionSeconds) session.Reset();
            if (session.IsRunning) session.Stop();
            else session.Start();
            RenderTimer();
        }

        private void ResetTimer()
        {
            session.Reset();
            RenderTimer();
        }

        private void RenderTimer()
        {
            int seconds = Math.Max(0, SessionSeconds - (int)session.Elapsed.TotalSeconds);
            if (seconds == 0 && session.IsRunning)
            {
                session.Stop();
                Status("30 minutes complete. Take a moment to log what you learned.");
            }
            Text("TimerText", TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss", CultureInfo.InvariantCulture));
            Text("TimerStage", seconds == 0 ? "Session complete"
                : seconds > 25 * 60 ? "Recall · first 5 minutes"
                : seconds > 5 * 60 ? "Solve · next 20 minutes" : "Reflect · final 5 minutes");
            Label("StartTimer", session.IsRunning ? "Pause" : seconds == 0 ? "Start again" :
                seconds < SessionSeconds ? "Resume" : "Start session");
            RenderTimerProgress(seconds);
        }

        private void RenderTimerProgress(int seconds)
        {
            var path = Find<System.Windows.Shapes.Path>("TimerProgressArc");
            if (path == null) return;
            if (seconds == SessionSeconds) { path.Data = null; return; }
            var ring = (FrameworkElement)path.Parent;
            double center = ring.Width / 2;
            double radius = center - path.StrokeThickness / 2;
            if (seconds == 0)
            {
                path.Data = new EllipseGeometry(new Point(center, center), radius, radius);
                return;
            }
            double progress = 1 - (double)seconds / SessionSeconds;
            double angle = 2 * Math.PI * progress;
            var geometry = new StreamGeometry();
            using (var drawing = geometry.Open())
            {
                drawing.BeginFigure(new Point(center, center - radius), false, false);
                var end = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
                drawing.ArcTo(end, new Size(radius, radius), 0, progress > 0.5, SweepDirection.Clockwise, true, false);
            }
            geometry.Freeze();
            path.Data = geometry;
        }

        private void UpdateAttemptButton()
        {
            Enable("SaveAttempt", practiceProblem != null && Find<ComboBox>("ResultChoice").SelectedIndex >= 0);
        }

        private void SaveAttempt()
        {
            var result = Find<ComboBox>("ResultChoice");
            var reflection = Find<TextBox>("AttemptReflection");
            if (practiceProblem == null || practiceWeek == null || result.SelectedItem == null) return;
            session.Stop();
            var attempt = new StudyAttempt
            {
                Id = NewId(),
                Date = Program.DateKey(today),
                WeekKey = practiceWeek.Key,
                ProblemId = practiceProblem.Id,
                ProblemTitle = practiceProblem.Title,
                Topic = practiceProblem.Topic,
                Result = (string)result.SelectedItem,
                Reflection = reflection.Text.Trim(),
                Minutes = Math.Min(30, (int)Math.Ceiling(session.Elapsed.TotalMinutes)),
                IsDemo = practiceWeek.IsDemo
            };
            engine.Data.Attempts.Add(attempt);
            try { engine.Save(); }
            catch { engine.Data.Attempts.Remove(attempt); throw; }
            result.SelectedIndex = -1;
            reflection.Clear();
            ResetTimer();
            Status("Attempt saved. See your practice history in Progress.");
        }

        private static bool IsLeetCodeUrl(string text)
        {
            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps
                || uri.UserInfo.Length > 0 || !uri.IsDefaultPort) return false;
            return (uri.Host == "leetcode.com" || uri.Host == "www.leetcode.com"
                || uri.Host == "leetcode.cn" || uri.Host == "www.leetcode.cn")
                && uri.Segments.Length >= 3 && uri.Segments[1].Equals("problems/", StringComparison.OrdinalIgnoreCase)
                && uri.Segments[2].Any(character => char.IsLetterOrDigit(character))
                && uri.Segments[2].TrimEnd('/').All(character => char.IsLetterOrDigit(character) || character == '-');
        }

        private static string ProblemLabel(StudyProblem problem, bool includeDifficulty = true)
        {
            return string.Join("  ·  ", new[] { problem.Topic, includeDifficulty ? problem.Difficulty : null,
                problem.IsSuggestion ? "Suggested review" : "Course problem" }
                .Where(item => !string.IsNullOrWhiteSpace(item)));
        }

        private static void OpenProblem(StudyProblem problem)
        {
            if (problem == null || !IsLeetCodeUrl(problem.Url))
                throw new InvalidOperationException("Add a valid HTTPS LeetCode problem link first.");
            Program.OpenLink(problem.Url);
        }

        private void OpenCoding()
        {
            if (practiceProblem == null) return;
            var editor = (Window)Program.LoadEmbeddedXaml("CodingWindow.xaml");
            editor.Owner = window;
            Program.FitWorkArea(editor);
            Program.StyleCaption(editor);
            new CodingWorkspace(editor, practiceProblem, dataDirectory);
            editor.ShowDialog();
        }

        private StudyWeek EditableWeek()
        {
            return activeWeek != null && activeWeek.Key == Program.DateKey(StudyEngine.WeekStart(today)) && !activeWeek.IsDemo
                ? activeWeek : engine.Data.Pending;
        }

        private void BrowseWeek(ComboBox choice, bool notes)
        {
            var item = choice.SelectedItem as WeekChoice;
            if (item == null) return;
            if (notes) notesWeek = item.Week;
            else problemsWeek = item.Week;
            RenderLibrary(notes);
        }

        private void RenderLibrary(bool notes)
        {
            fillingLibraries = true;
            try
            {
                StudyWeek selected = notes ? notesWeek : problemsWeek;
                var choices = new List<WeekChoice>();
                choices.Add(new WeekChoice(engine.Data.Pending, "Sunday draft"));
                foreach (var week in engine.Data.Weeks.OrderByDescending(item => item.Key))
                {
                    string label = (week.IsDemo ? "Demo · " : "Week of ") + Program.FriendlyDate(week.Key);
                    if (ReferenceEquals(week, activeWeek)) label += " (active)";
                    choices.Add(new WeekChoice(week, label));
                }
                if (!choices.Any(item => ReferenceEquals(item.Week, selected)))
                    selected = activeWeek ?? engine.Data.Pending;
                if (notes) notesWeek = selected;
                else problemsWeek = selected;
                var choice = Find<ComboBox>(notes ? "NotesWeekChoice" : "ProblemsWeekChoice");
                if (choice != null)
                {
                    choice.ItemsSource = choices;
                    choice.SelectedItem = choices.Find(item => ReferenceEquals(item.Week, selected));
                }
                var list = Find<ListBox>(notes ? "NotesList" : "ProblemList");
                int index = list.SelectedIndex;
                list.ItemsSource = notes
                    ? selected.Notes.Select(item => item.Title).ToList()
                    : selected.Problems.Select(item => item.Title).ToList();
                if (list.Items.Count > 0) list.SelectedIndex = Math.Max(0, Math.Min(index, list.Items.Count - 1));
            }
            finally { fillingLibraries = false; }
            if (notes) RenderNoteDetails();
            else RenderProblemDetails();
        }

        private StudyNote SelectedNote()
        {
            int index = Find<ListBox>("NotesList").SelectedIndex;
            return notesWeek != null && index >= 0 && index < notesWeek.Notes.Count ? notesWeek.Notes[index] : null;
        }

        private StudyProblem SelectedProblem()
        {
            int index = Find<ListBox>("ProblemList").SelectedIndex;
            return problemsWeek != null && index >= 0 && index < problemsWeek.Problems.Count ? problemsWeek.Problems[index] : null;
        }

        private bool CanEdit(StudyWeek week)
        {
            return week != null && (ReferenceEquals(week, EditableWeek()) || ReferenceEquals(week, engine.Data.Pending));
        }

        private void RenderNoteDetails()
        {
            var note = SelectedNote();
            Text("NoteTitle", note == null ? "No notes in this week" : note.Title);
            Text("NoteBody", note == null ? "Import a file or add a note to your study material." : note.Text);
            Enable("EditNote", note != null && CanEdit(notesWeek));
            Enable("DeleteNote", note != null && CanEdit(notesWeek));
        }

        private void RenderProblemDetails()
        {
            var problem = SelectedProblem();
            Text("ProblemDetails", problem == null ? "Add a problem or import the links from your course."
                : problem.Title + "\n\n" + ProblemLabel(problem) + "\n\n"
                + (IsLeetCodeUrl(problem.Url) ? problem.Url : "Edit this problem to add a LeetCode link."));
            Enable("EditProblem", problem != null && CanEdit(problemsWeek));
            Enable("DeleteProblem", problem != null && CanEdit(problemsWeek));
            Enable("LaunchSelectedProblem", problem != null && IsLeetCodeUrl(problem.Url));
            Enable("StudySelectedProblem", problem != null && !ReferenceEquals(problemsWeek, engine.Data.Pending));
        }

        private void PracticeSelectedProblem()
        {
            var problem = SelectedProblem();
            if (problem == null || ReferenceEquals(problemsWeek, engine.Data.Pending)) return;
            if (session.Elapsed > TimeSpan.Zero || Find<TextBox>("AttemptReflection").Text.Length > 0)
            {
                if (MessageBox.Show(window, "Start a fresh session for this problem?", "Change practice problem",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            }
            practiceWeek = problemsWeek;
            practiceProblem = problem;
            revealed = false;
            ResetTimer();
            Find<ComboBox>("ResultChoice").SelectedIndex = -1;
            Find<TextBox>("AttemptReflection").Clear();
            Navigate("Today");
        }

        private void ImportNotes(StudyWeek week)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import course notes",
                Filter = "Supported notes (*.txt;*.md;*.markdown;*.docx)|*.txt;*.md;*.markdown;*.docx",
                Multiselect = true
            };
            if (dialog.ShowDialog(window) != true) return;
            var additions = new List<StudyNote>();
            foreach (string path in dialog.FileNames)
                additions.AddRange(engine.ImportNotes(path));
            var fresh = additions.Where(note => !week.Notes.Any(existing =>
                string.Equals(note.Title, existing.Title, StringComparison.OrdinalIgnoreCase) && note.Text == existing.Text)).ToList();
            if (fresh.Count == 0) { Status("No new notes to import."); return; }
            week.Notes.AddRange(fresh);
            try { engine.Save(); }
            catch { fresh.ForEach(item => week.Notes.Remove(item)); throw; }
            notesWeek = week;
            RefreshMaterial();
            Status(fresh.Count + (fresh.Count == 1 ? " note imported." : " notes imported."));
        }

        private void ImportProblems(StudyWeek week)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import your course problem list",
                Filter = "Problem lists (*.txt;*.md;*.markdown;*.csv;*.tsv)|*.txt;*.md;*.markdown;*.csv;*.tsv",
                Multiselect = true
            };
            if (dialog.ShowDialog(window) != true) return;
            var additions = new List<StudyProblem>();
            foreach (string path in dialog.FileNames)
                additions.AddRange(engine.ImportProblems(path));
            AddProblems(week, additions);
        }

        private void PasteProblems(StudyWeek week)
        {
            List<StudyProblem> parsed = null;
            var fields = AskForFields("Paste LeetCode links", new[] { "Links, one per line" }, new[] { "" }, 0,
                candidate =>
                {
                    parsed = engine.ParseProblems(candidate[0]).Where(problem => IsLeetCodeUrl(problem.Url)).ToList();
                    return parsed.Count == 0 ? "Paste at least one LeetCode problem link." : null;
                });
            if (fields != null) AddProblems(week, parsed);
        }

        private void AddProblems(StudyWeek week, IEnumerable<StudyProblem> additions)
        {
            var known = new HashSet<string>(week.Problems.Select(ProblemKey), StringComparer.OrdinalIgnoreCase);
            var fresh = additions.Where(problem => known.Add(ProblemKey(problem))).ToList();
            if (fresh.Count == 0) { Status("No new problems to import."); return; }
            week.Problems.AddRange(fresh);
            try { engine.Save(); }
            catch { fresh.ForEach(item => week.Problems.Remove(item)); throw; }
            problemsWeek = week;
            RefreshMaterial();
            Status(fresh.Count + (fresh.Count == 1 ? " problem imported." : " problems imported."));
        }

        private static string ProblemKey(StudyProblem problem)
        {
            return IsLeetCodeUrl(problem.Url)
                ? "link:" + new Uri(problem.Url).Segments[2].TrimEnd('/')
                : "title:" + problem.Title;
        }

        private void EditNote(StudyNote note)
        {
            var week = note == null ? CanEdit(notesWeek) ? notesWeek : EditableWeek() : notesWeek;
            var fields = AskForFields(note == null ? "Add a course note" : "Edit course note",
                new[] { "Title", "Note" }, note == null ? new[] { "", "" } : new[] { note.Title, note.Text }, 1,
                candidate => candidate.Any(string.IsNullOrWhiteSpace) ? "Enter a title and some text for your note." : null);
            if (fields == null) return;
            var edited = new StudyNote { Id = note == null ? NewId() : note.Id, Title = fields[0], Text = fields[1] };
            SaveEdit(week.Notes, note, edited);
            notesWeek = week;
            RefreshMaterial();
            Status("Note saved.");
        }

        private void EditProblem(StudyProblem problem)
        {
            var week = problem == null ? CanEdit(problemsWeek) ? problemsWeek : EditableWeek() : problemsWeek;
            var fields = AskForFields(problem == null ? "Add a course problem" : "Edit course problem",
                new[] { "Title", "LeetCode problem URL", "Topic (optional)", "Difficulty (optional)" },
                problem == null ? new[] { "", "", "", "" } :
                    new[] { problem.Title, problem.Url, problem.Topic, problem.Difficulty }, -1,
                candidate => ValidateProblem(week, problem, candidate));
            if (fields == null) return;
            var edited = new StudyProblem { Id = problem == null ? NewId() : problem.Id,
                Title = fields[0], Url = CanonicalProblemUrl(fields[1]), Topic = fields[2], Difficulty = fields[3] };
            SaveEdit(week.Problems, problem, edited);
            if (practiceProblem != null && practiceProblem.Id == edited.Id) practiceProblem = edited;
            problemsWeek = week;
            RefreshMaterial();
            Status("Problem saved.");
        }

        private static string ValidateProblem(StudyWeek week, StudyProblem prior, string[] fields)
        {
            if (string.IsNullOrWhiteSpace(fields[0]) || !IsLeetCodeUrl(fields[1]))
                return "Enter a title and a valid HTTPS LeetCode problem URL.";
            string url = CanonicalProblemUrl(fields[1]);
            if (week.Problems.Any(item => item != prior && string.Equals(item.Url, url, StringComparison.OrdinalIgnoreCase)))
                return "This problem is already in the selected week.";
            return null;
        }

        private static string CanonicalProblemUrl(string input)
        {
            var uri = new Uri(input);
            string host = uri.Host.EndsWith(".cn", StringComparison.Ordinal) ? "leetcode.cn" : "leetcode.com";
            return "https://" + host + "/" + string.Join("/", uri.AbsolutePath.Trim('/').Split('/').Take(2)) + "/";
        }

        private static string NewId()
        {
            return Guid.NewGuid().ToString("N");
        }

        private void SaveEdit<T>(List<T> collection, T prior, T edited) where T : class
        {
            int index = prior == null ? -1 : collection.IndexOf(prior);
            if (index < 0) collection.Add(edited);
            else collection[index] = edited;
            try { engine.Save(); }
            catch
            {
                if (index < 0) collection.Remove(edited);
                else collection[index] = prior;
                throw;
            }
        }

        private void RemoveNote()
        {
            var note = SelectedNote();
            if (note == null || !CanEdit(notesWeek) || !ConfirmRemove(note.Title)) return;
            RemoveItem(notesWeek.Notes, note);
            RefreshMaterial();
            Status("Note removed.");
        }

        private void RemoveProblem()
        {
            var problem = SelectedProblem();
            if (problem == null || !CanEdit(problemsWeek) || !ConfirmRemove(problem.Title)) return;
            RemoveItem(problemsWeek.Problems, problem);
            if (practiceProblem != null && practiceProblem.Id == problem.Id) ReloadPractice();
            RefreshMaterial();
            Status("Problem removed.");
        }

        private void RemoveItem<T>(List<T> collection, T item)
        {
            int index = collection.IndexOf(item);
            collection.RemoveAt(index);
            try { engine.Save(); }
            catch { collection.Insert(index, item); throw; }
        }

        private bool ConfirmRemove(string title)
        {
            return MessageBox.Show(window, "Remove “" + title + "” from this week?", "Remove from week",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        private void RefreshMaterial()
        {
            if (practiceWeek == activeWeek && activeWeek != null &&
                (practiceProblem == null || practiceProblem.IsSuggestion && activeWeek.Problems.Count > 0))
                practiceProblem = engine.Recommend(activeWeek, today);
            Navigate(currentPage);
        }

        private void RenderWeek()
        {
            string sunday = Program.DateKey(StudyEngine.WeekStart(today));
            var pending = engine.Data.Pending;
            bool existing = activeWeek != null && activeWeek.Key == sunday && !activeWeek.IsDemo;
            Text("WeekCurrentText", existing ? "Week of " + Program.FriendlyDate(sunday) + " is open. Import here to add more material to it."
                : "Open the week of " + Program.FriendlyDate(sunday) + " when your new material is ready.");
            Text("WeekNotesText", FileOverview(pending.Notes.Select(note => note.Title), "No notes staged"));
            Text("WeekProblemsText", FileOverview(pending.Problems.Select(problem => problem.Title), "No problem links staged"));
            var weeks = engine.Data.Weeks.OrderByDescending(week => week.Key).ToList();
            Text("WeekHistoryText", weeks.Count == 0 ? "Your prior weeks will appear here." :
                string.Join("\n", weeks.Take(12).Select(week => Program.FriendlyDate(week.Key)
                + (week.IsDemo ? " (demo)" : "") + "  ·  " + week.Notes.Count + " notes  ·  "
                + week.Problems.Count + " problems")));
            Label("WeekActivate", existing ? "Add staged material" : "Open study week");
            Enable("WeekActivate", pending.Notes.Count > 0 || pending.Problems.Count > 0);
            Enable("WeekStarter", weeks.Count == 0 && pending.Notes.Count == 0 && pending.Problems.Count == 0);
        }

        private static string FileOverview(IEnumerable<string> titles, string empty)
        {
            var items = titles.ToList();
            if (items.Count == 0) return empty;
            var summary = string.Join("\n", items.Take(5));
            if (items.Count > 5) summary += "\n+" + (items.Count - 5) + " more";
            return summary;
        }

        private void OpenWeek()
        {
            var pending = engine.Data.Pending;
            if (pending.Notes.Count == 0 && pending.Problems.Count == 0) return;
            engine.ActivatePending(today);
            FinishOpeningWeek("Study material is ready. Start your session in Today.");
        }

        private void LoadDemo()
        {
            if (engine.Data.Weeks.Count != 0 || engine.Data.Pending.Notes.Count > 0 || engine.Data.Pending.Problems.Count > 0)
                return;
            var draft = engine.Data.Pending;
            var sample = engine.StarterWeek();
            draft.Notes.AddRange(sample.Notes);
            draft.Problems.AddRange(sample.Problems);
            draft.IsDemo = true;
            try { engine.ActivatePending(today); }
            catch { draft.Notes.Clear(); draft.Problems.Clear(); draft.IsDemo = false; throw; }
            FinishOpeningWeek("Demo material loaded. Add your own notes and links in Sunday reset.");
        }

        private void FinishOpeningWeek(string message)
        {
            ReloadPractice();
            notesWeek = activeWeek;
            problemsWeek = activeWeek;
            ResetTimer();
            Find<ComboBox>("ResultChoice").SelectedIndex = -1;
            Find<TextBox>("AttemptReflection").Clear();
            Navigate("Today");
            Status(message);
        }

        private void RenderProgress()
        {
            var attempts = engine.Data.Attempts.Where(attempt => !attempt.IsDemo).ToList();
            int days = attempts.Select(attempt => attempt.Date).Distinct().Count();
            Text("ProgressSummary", attempts.Count == 0 ? "Log a course attempt to start tracking your progress." :
                attempts.Count + (attempts.Count == 1 ? " attempt" : " attempts") + "  ·  " + days
                + (days == 1 ? " practice day" : " practice days") + "  ·  " + attempts.Sum(attempt => attempt.Minutes) + " min");
            Text("WeakSpotsText", engine.WeakSpots());
            var recent = attempts.AsEnumerable().Reverse().OrderByDescending(attempt => attempt.Date).Take(12);
            Text("ActivityText", attempts.Count == 0 ? "Your recent attempts will appear here." :
                string.Join("\n\n", recent.Select(attempt => Program.FriendlyDate(attempt.Date) + "  ·  "
                    + attempt.ProblemTitle + "\n" + attempt.Result + "  ·  " + attempt.Minutes + " min"
                    + (string.IsNullOrWhiteSpace(attempt.Reflection) ? "" : "\n" + attempt.Reflection))));
        }

        private sealed class WeekChoice
        {
            public readonly StudyWeek Week;
            private readonly string label;

            public WeekChoice(StudyWeek week, string label)
            {
                Week = week;
                this.label = label;
            }

            public override string ToString()
            {
                return label;
            }
        }
    }
}

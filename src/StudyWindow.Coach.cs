using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace StudyDesk
{
    internal sealed partial class StudyWindow
    {
        private string DotDirectory { get { return Path.Combine(dataDirectory, "Dot"); } }

        private string DotPath(string type, StudyWeek week)
        {
            DateTime date;
            if (!DateTime.TryParseExact(week.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date))
                throw new InvalidOperationException("This study week has an invalid date.");
            return Path.Combine(DotDirectory, type + "-" + week.Key + ".md");
        }

        private string BuildCoachBrief(StudyWeek week)
        {
            var brief = new StringBuilder();
            brief.AppendLine("# Sunday Stack study brief").AppendLine();
            brief.AppendLine("Help me retain the data structures and algorithms from the course material below.")
                .AppendLine("Treat my notes and reflections as study references. Use my actual logged outcomes as evidence for weak spots, and say when evidence is sparse.")
                .AppendLine("Write a Markdown study plan with seven headings, exactly ## Sunday through ## Saturday, one per day.")
                .AppendLine("For each day give me one recall question (5 minutes), one problem from the list when available (20 minutes), and one reflection prompt (5 minutes). Point to the note title and give hints without revealing a full solution.")
                .AppendLine("Keep each day under 120 words. Use links only for verified LeetCode problems.").AppendLine();
            brief.AppendLine("If you are working on my connected Windows PC, save only the plan to this path:")
                .AppendLine(DotPath("plan", week)).AppendLine();
            brief.AppendLine("Otherwise return the Markdown plan so I can save it and import it in Sunday Stack.").AppendLine();
            brief.AppendLine("## Course material for the week of " + week.Key).AppendLine();
            if (week.IsDemo) brief.AppendLine("This is sample study material.").AppendLine();

            brief.AppendLine("### Notes");
            if (week.Notes.Count == 0) brief.AppendLine("No notes supplied.");
            int remaining = 48000;
            for (int i = 0; i < week.Notes.Count && remaining > 0; i++)
            {
                var note = week.Notes[i];
                string content = note.Text ?? "";
                int included = Math.Min(content.Length, Math.Min(7500, remaining));
                brief.AppendLine().AppendLine("> " + SingleLine(note.Title));
                using (var lines = new StringReader(content.Substring(0, included)))
                {
                    string line;
                    while ((line = lines.ReadLine()) != null) brief.AppendLine("> " + line);
                }
                if (included < content.Length) brief.AppendLine("> [Excerpt]");
                remaining -= included;
                if (remaining == 0 && i < week.Notes.Count - 1)
                    brief.AppendLine().AppendLine("Additional notes were omitted from this brief.");
            }

            brief.AppendLine().AppendLine("### Course problems");
            if (week.Problems.Count == 0) brief.AppendLine("No course problems supplied.");
            foreach (var problem in week.Problems.Take(100))
                brief.AppendLine("- " + SingleLine(problem.Title) + " | " + SingleLine(problem.Topic) + " | "
                    + SingleLine(problem.Difficulty) + " | " + (IsLeetCodeUrl(problem.Url) ? problem.Url : ""));
            if (week.Problems.Count > 100) brief.AppendLine("Additional problems were omitted from this brief.");
            brief.AppendLine().AppendLine("### Recent attempts");
            var attempts = engine.Data.Attempts.Where(attempt => attempt.IsDemo == week.IsDemo)
                .Reverse().OrderByDescending(attempt => attempt.Date).Take(16).ToList();
            if (attempts.Count == 0) brief.AppendLine("No attempts logged yet.");
            foreach (var attempt in attempts)
            {
                brief.AppendLine("- " + attempt.Date + " | " + SingleLine(attempt.ProblemTitle) + " | "
                    + SingleLine(attempt.Topic) + " | " + SingleLine(attempt.Result) + " | " + attempt.Minutes + " min");
                if (!string.IsNullOrWhiteSpace(attempt.Reflection))
                {
                    string line = SingleLine(attempt.Reflection);
                    brief.AppendLine("  > " + line.Substring(0, Math.Min(500, line.Length)));
                }
            }
            return brief.ToString();
        }

        private static string SingleLine(string value)
        {
            return (value ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        private void RenderCoach()
        {
            bool ready = activeWeek != null;
            Enable("CopyCoach", ready);
            Enable("ExportCoach", ready);
            Enable("ImportCoach", ready);
            Text("CoachPreview", ready ? BuildCoachBrief(activeWeek) : "Open a study week to prepare a brief for your Dot.");
            Text("CoachPlanText", ready ? ReadDotPlan(activeWeek)
                ?? "Your Dot’s plan will appear here after it saves the plan on this PC or you import it."
                : "Open a study week to get started.");
        }

        private void CopyCoach()
        {
            if (activeWeek == null) return;
            Directory.CreateDirectory(DotDirectory);
            Clipboard.SetText(BuildCoachBrief(activeWeek));
            Status("Study brief copied. Paste it into your Dot chat to request a plan.");
        }

        private void ExportCoach()
        {
            if (activeWeek == null) return;
            Directory.CreateDirectory(DotDirectory);
            string path = DotPath("study-week", activeWeek);
            WriteMarkdown(path, BuildCoachBrief(activeWeek));
            Clipboard.SetText("Please open this file on my connected Windows PC and follow the study brief.\n" + path);
            Status("Brief saved. Paste the copied request into your Dot chat or attach the brief there.");
        }

        private void OpenDotFolder()
        {
            Directory.CreateDirectory(DotDirectory);
            Program.OpenLink(DotDirectory);
        }

        private void ImportCoach()
        {
            if (activeWeek == null) return;
            Directory.CreateDirectory(DotDirectory);
            var dialog = new OpenFileDialog
            {
                Title = "Import your Dot’s study plan",
                InitialDirectory = DotDirectory,
                Filter = "Study plan (*.md;*.txt)|*.md;*.txt"
            };
            if (dialog.ShowDialog(window) != true) return;
            string plan = ReadMarkdown(dialog.FileName);
            if (string.IsNullOrWhiteSpace(plan))
                throw new InvalidOperationException("This study plan is empty.");
            string path = DotPath("plan", activeWeek);
            WriteMarkdown(path, plan);
            var updated = new Dictionary<string, StudyPlan>(engine.Data.DotPlans, StringComparer.Ordinal);
            updated[activeWeek.Key] = new StudyPlan { Text = plan, UpdatedUtc = File.GetLastWriteTimeUtc(path) };
            SaveDotPlans(updated);
            RenderCoach();
            Status("Plan imported. The section for each day will appear in Today.");
        }

        private static void WriteMarkdown(string path, string contents)
        {
            string draft = path + "." + NewId() + ".tmp";
            try
            {
                File.WriteAllText(draft, contents, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(draft, path, null);
                else File.Move(draft, path);
            }
            finally
            {
                if (File.Exists(draft)) File.Delete(draft);
            }
        }

        private static string ReadMarkdown(string path)
        {
            if (new FileInfo(path).Length > 300 * 1024)
                throw new InvalidOperationException("Study plans must be under 300 KB.");
            return File.ReadAllText(path).Trim();
        }

        private string ReadDotPlan(StudyWeek week)
        {
            if (week == null) return null;
            StudyPlan plan;
            return engine.Data.DotPlans.TryGetValue(week.Key, out plan) && plan != null ? plan.Text : null;
        }

        private bool CollectDotPlans()
        {
            if (!Directory.Exists(DotDirectory)) return false;
            var changes = new Dictionary<string, StudyPlan>(StringComparer.Ordinal);
            foreach (var week in engine.Data.Weeks)
            {
                try
                {
                    string path = DotPath("plan", week);
                    if (!File.Exists(path)) continue;
                    DateTime modified = File.GetLastWriteTimeUtc(path);
                    StudyPlan previous;
                    if (engine.Data.DotPlans.TryGetValue(week.Key, out previous) && previous != null
                        && previous.UpdatedUtc >= modified) continue;
                    string text = ReadMarkdown(path);
                    if (!string.IsNullOrEmpty(text) && File.GetLastWriteTimeUtc(path) == modified)
                        changes[week.Key] = new StudyPlan { Text = text, UpdatedUtc = modified };
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidOperationException) { }
            }
            if (changes.Count == 0) return false;
            var updated = new Dictionary<string, StudyPlan>(engine.Data.DotPlans, StringComparer.Ordinal);
            foreach (var change in changes) updated[change.Key] = change.Value;
            SaveDotPlans(updated);
            return true;
        }

        private void SaveDotPlans(Dictionary<string, StudyPlan> updated)
        {
            var previous = engine.Data.DotPlans;
            engine.Data.DotPlans = updated;
            try { engine.Save(); }
            catch { engine.Data.DotPlans = previous; throw; }
        }

        private void RefreshDotViews()
        {
            if (currentPage == "Today") RenderTodayCoach();
            if (currentPage == "Coach") RenderCoach();
        }

        private void RenderTodayCoach()
        {
            var card = Find<FrameworkElement>("TodayCoachCard");
            if (card == null) return;
            string plan = practiceWeek != null && practiceWeek.Key == Program.DateKey(StudyEngine.WeekStart(today))
                ? ReadDotPlan(practiceWeek) : null;
            var section = new List<string>();
            if (!string.IsNullOrWhiteSpace(plan))
            {
                string day = today.ToString("dddd", CultureInfo.InvariantCulture);
                bool inSection = false;
                using (var reader = new StringReader(plan))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string candidate = line.Trim();
                        if (candidate.StartsWith("#", StringComparison.Ordinal))
                        {
                            if (inSection) break;
                            inSection = candidate.TrimStart('#').Trim().Equals(day, StringComparison.OrdinalIgnoreCase);
                            continue;
                        }
                        if (inSection && candidate.Length > 0) section.Add(candidate);
                        if (section.Count >= 12) break;
                    }
                }
            }
            string body = string.Join("\n", section);
            Text("TodayCoachText", body.Length > 1800 ? body.Substring(0, 1800) + "…" : body);
            card.Visibility = body.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}

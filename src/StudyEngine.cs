using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StudyDesk
{
    public sealed class StudyData
    {
        public List<StudyWeek> Weeks { get; set; }
        public StudyWeek Pending { get; set; }
        public List<StudyAttempt> Attempts { get; set; }
        public Dictionary<string, StudyPlan> DotPlans { get; set; }
        public string SyncRevision { get; set; }

        public StudyData()
        {
            Weeks = new List<StudyWeek>();
            Pending = new StudyWeek();
            Attempts = new List<StudyAttempt>();
            DotPlans = new Dictionary<string, StudyPlan>(StringComparer.Ordinal);
        }
    }

    public sealed class StudyPlan
    {
        public string Text { get; set; }
        public DateTime UpdatedUtc { get; set; }
    }

    public sealed class StudyWeek
    {
        public string Key { get; set; }
        public List<StudyNote> Notes { get; set; }
        public List<StudyProblem> Problems { get; set; }
        public bool IsDemo { get; set; }

        public StudyWeek()
        {
            Notes = new List<StudyNote>();
            Problems = new List<StudyProblem>();
        }
    }

    public sealed class StudyNote
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }

        public StudyNote()
        {
            Id = Guid.NewGuid().ToString("N");
        }
    }

    public sealed class StudyProblem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Url { get; set; }
        public string Topic { get; set; }
        public string Difficulty { get; set; }
        public bool IsSuggestion { get; set; }

        public StudyProblem()
        {
            Id = Guid.NewGuid().ToString("N");
        }
    }

    public sealed class StudyAttempt
    {
        public string Id { get; set; }
        public string Date { get; set; }
        public string WeekKey { get; set; }
        public string ProblemId { get; set; }
        public string ProblemTitle { get; set; }
        public string Topic { get; set; }
        public string Result { get; set; }
        public string Reflection { get; set; }
        public int Minutes { get; set; }
        public bool IsDemo { get; set; }
    }

    public sealed class StudyEngine
    {
        private readonly string dataPath;
        private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(StudyData),
            new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = Int32.MaxValue });

        private static readonly Regex LeetCodeLink = new Regex(
            @"(?<![a-z0-9_.@/\-])(?:https?://)?(?:www\.)?leetcode\.(?:com|cn)/problems/(?<slug>[a-z0-9-]+)(?:/[^\s>)\]|,;]*)?(?:\?[^\s>)\]|,;]*)?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MarkdownHeading = new Regex(@"^(?:#{1,6}\s+)(.+?)(?:\s+#+)?$");
        private static readonly Regex ListPrefix = new Regex(@"^(?:[-*+]\s+|\d+[.)]\s+|\[[ xX]\]\s+)");

        private static readonly StudyProblem[] Catalog =
        {
            CatalogProblem("Two Sum", "two-sum", "Hash Maps, Arrays", "Easy"),
            CatalogProblem("Valid Parentheses", "valid-parentheses", "Stacks, Strings", "Easy"),
            CatalogProblem("Binary Search", "binary-search", "Binary Search, Arrays", "Easy"),
            CatalogProblem("Longest Substring Without Repeating Characters", "longest-substring-without-repeating-characters", "Sliding Window, Strings, Hash Maps", "Medium"),
            CatalogProblem("Valid Palindrome", "valid-palindrome", "Two Pointers, Strings", "Easy"),
            CatalogProblem("Product of Array Except Self", "product-of-array-except-self", "Prefix Sums, Arrays", "Medium"),
            CatalogProblem("Reverse Linked List", "reverse-linked-list", "Linked Lists", "Easy"),
            CatalogProblem("Daily Temperatures", "daily-temperatures", "Monotonic Stack, Stacks", "Medium"),
            CatalogProblem("Maximum Depth of Binary Tree", "maximum-depth-of-binary-tree", "Trees, Depth-First Search, Recursion", "Easy"),
            CatalogProblem("Number of Islands", "number-of-islands", "Graphs, Depth-First Search, Breadth-First Search, Union Find", "Medium"),
            CatalogProblem("Rotting Oranges", "rotting-oranges", "Breadth-First Search, Queues, Graphs", "Medium"),
            CatalogProblem("Course Schedule", "course-schedule", "Topological Sort, Graphs", "Medium"),
            CatalogProblem("Top K Frequent Elements", "top-k-frequent-elements", "Heaps, Hash Maps", "Medium"),
            CatalogProblem("Implement Trie (Prefix Tree)", "implement-trie-prefix-tree", "Tries", "Medium"),
            CatalogProblem("Subsets", "subsets", "Backtracking", "Medium"),
            CatalogProblem("Climbing Stairs", "climbing-stairs", "Dynamic Programming, Math", "Easy"),
            CatalogProblem("Jump Game", "jump-game", "Greedy, Arrays", "Medium"),
            CatalogProblem("Merge Intervals", "merge-intervals", "Intervals, Sorting", "Medium"),
            CatalogProblem("Number of 1 Bits", "number-of-1-bits", "Bit Manipulation, Divide and Conquer", "Easy")
        };

        public StudyData Data { get; private set; }
        internal long LocalRevision { get; private set; }
        internal event Action Saved;

        public StudyEngine(string dataDirectory)
        {
            dataPath = Path.Combine(Path.GetFullPath(dataDirectory), "study-data.json");
            Data = new StudyData();
            if (!File.Exists(dataPath)) return;

            using (var stream = File.OpenRead(dataPath))
            {
                var saved = (StudyData)serializer.ReadObject(stream);
                if (saved == null) throw new InvalidDataException("The study data file is empty.");
                Data = saved;
            }
            if (Data.Weeks == null) Data.Weeks = new List<StudyWeek>();
            if (Data.Pending == null) Data.Pending = new StudyWeek();
            if (Data.Attempts == null) Data.Attempts = new List<StudyAttempt>();
            if (Data.DotPlans == null) Data.DotPlans = new Dictionary<string, StudyPlan>(StringComparer.Ordinal);
            Data.Weeks.RemoveAll(week => week == null);
            Data.Attempts.RemoveAll(attempt => attempt == null);
            foreach (StudyWeek week in Data.Weeks.Concat(new[] { Data.Pending }))
            {
                if (week.Notes == null) week.Notes = new List<StudyNote>();
                if (week.Problems == null) week.Problems = new List<StudyProblem>();
                week.Notes.RemoveAll(note => note == null);
                week.Problems.RemoveAll(problem => problem == null);
            }
        }

        public void Save()
        {
            WriteLocalData(Data);
            LocalRevision++;
            if (Saved != null) Saved();
        }

        internal StudyData Snapshot()
        {
            using (var buffer = new MemoryStream())
            {
                serializer.WriteObject(buffer, Data);
                buffer.Position = 0;
                return (StudyData)serializer.ReadObject(buffer);
            }
        }

        internal void ApplySyncedData(StudyData data)
        {
            WriteLocalData(data);
            Data = data;
            LocalRevision++;
        }

        private void WriteLocalData(StudyData data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dataPath));
            string temporary = dataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    serializer.WriteObject(stream, data);
                    stream.Flush(true);
                }
                if (File.Exists(dataPath)) File.Replace(temporary, dataPath, null);
                else File.Move(temporary, dataPath);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        public static DateTime WeekStart(DateTime date)
        {
            return date.Date.AddDays(-(int)date.DayOfWeek);
        }

        public StudyWeek ActiveWeek(DateTime date)
        {
            string key = DateKey(WeekStart(date));
            return Data.Weeks.Where(week => !String.IsNullOrWhiteSpace(week.Key) && String.CompareOrdinal(week.Key, key) <= 0)
                .OrderByDescending(week => week.Key, StringComparer.Ordinal).FirstOrDefault();
        }

        public void ActivatePending(DateTime date)
        {
            StudyWeek pending = Data.Pending;
            if (!pending.Notes.Any(note => !String.IsNullOrWhiteSpace(note.Text)) &&
                !pending.Problems.Any(problem => !String.IsNullOrWhiteSpace(problem.Title)))
                throw new InvalidOperationException("Add a note or a problem before starting the week.");

            string key = DateKey(WeekStart(date));
            List<StudyWeek> originalWeeks = Data.Weeks;
            StudyWeek current = originalWeeks.Find(week => week.Key == key && !week.IsDemo);
            if (pending.IsDemo && current != null)
                throw new InvalidOperationException("This Sunday already has your course material. The sample is available before starting your own week.");
            var activated = new StudyWeek { Key = key, IsDemo = pending.IsDemo };
            if (current != null)
            {
                activated.Notes.AddRange(current.Notes);
                activated.Problems.AddRange(current.Problems);
            }

            foreach (StudyNote note in pending.Notes.Where(note => !String.IsNullOrWhiteSpace(note.Text)))
            {
                if (!activated.Notes.Any(existing => existing.Id == note.Id ||
                    (String.Equals(existing.Title, note.Title, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(existing.Text, note.Text, StringComparison.Ordinal))))
                    activated.Notes.Add(note);
            }
            foreach (StudyProblem problem in pending.Problems.Where(problem => !String.IsNullOrWhiteSpace(problem.Title)))
            {
                int index = activated.Problems.FindIndex(existing => SameProblem(existing, problem));
                if (index < 0) activated.Problems.Add(problem);
                else activated.Problems[index] = MergeProblem(activated.Problems[index], problem);
            }

            Data.Weeks = originalWeeks.Where(week => week.Key != key).Concat(new[] { activated }).ToList();
            Data.Pending = new StudyWeek();
            try
            {
                Save();
            }
            catch
            {
                Data.Weeks = originalWeeks;
                Data.Pending = pending;
                throw;
            }
        }

        public StudyProblem Recommend(StudyWeek week, DateTime date)
        {
            if (week == null) return null;
            string today = DateKey(date);
            var attempts = Data.Attempts.Where(attempt => attempt.IsDemo == week.IsDemo &&
                String.CompareOrdinal(attempt.Date, today) <= 0).OrderBy(attempt => attempt.Date).ToList();
            var excerpts = Excerpts(week);
            bool suggestions = week.Problems.Count == 0;
            var problems = suggestions ? Catalog.AsEnumerable() : week.Problems;
            var ranked = problems.Select(problem => new
            {
                Problem = problem,
                Match = excerpts.Select(excerpt => MatchScore(excerpt, problem)).DefaultIfEmpty().Max(),
                History = attempts.Where(attempt => ProblemMatchesAttempt(problem, attempt)).ToList()
            }).Where(entry => !suggestions || entry.Match > 0).ToList();
            if (ranked.Count == 0) return null;

            var practicedToday = attempts.LastOrDefault(attempt => attempt.Date == today && attempt.WeekKey == week.Key);
            if (practicedToday != null)
            {
                var practicedProblem = ranked.FirstOrDefault(entry => ProblemMatchesAttempt(entry.Problem, practicedToday));
                if (practicedProblem != null) return CopyProblem(practicedProblem.Problem);
            }

            int rotation = (int)date.DayOfWeek;
            var best = ranked.Select((entry, index) => new
            {
                Entry = entry,
                Priority = RecommendationPriority(entry.History.LastOrDefault(), date),
                Rotation = (index - rotation % ranked.Count + ranked.Count) % ranked.Count
            }).OrderByDescending(entry => entry.Priority)
                .ThenByDescending(entry => entry.Entry.Match)
                .ThenBy(entry => entry.Rotation).First();
            return CopyProblem(best.Entry.Problem);
        }

        public string RelatedNotes(StudyWeek week, StudyProblem problem)
        {
            if (week == null || week.Notes.Count == 0) return "Add your course notes in Sunday reset to see related excerpts here.";
            if (problem == null) return "Choose a problem to see excerpts from your notes.";

            var matched = Excerpts(week).Select(excerpt => new { Excerpt = excerpt, Score = MatchScore(excerpt, problem) })
                .Where(entry => entry.Score > 0).OrderByDescending(entry => entry.Score).Take(3).ToList();
            if (matched.Count == 0) return "No matching excerpt yet. Adding a topic to the problem can help find it in your notes.";
            return String.Join("\n\n", matched.Select(entry => FormatExcerpt(entry.Excerpt, 480)));
        }

        public string Recap(StudyWeek week)
        {
            string topicLine;
            string summary = Recap(week, out topicLine);
            return topicLine.Length == 0 ? summary : topicLine + "\n\n" + summary;
        }

        internal string Recap(StudyWeek week, out string topicLine)
        {
            topicLine = "";
            if (week == null || week.Notes.Count == 0) return "Add course notes in Sunday reset to make your weekly recap.";
            var excerpts = Excerpts(week);
            if (excerpts.Count == 0) return "Add a few lines of course notes to make your weekly recap.";

            var topics = excerpts.SelectMany(excerpt => excerpt.Topics).GroupBy(topic => topic)
                .OrderByDescending(group => group.Count()).Take(5).Select(group => group.Key).ToList();
            topicLine = String.Join(" · ", topics);
            var highlights = excerpts.GroupBy(excerpt => excerpt.Source).Select(group => group.First()).Take(3).ToList();
            highlights.AddRange(excerpts.Where(excerpt => !highlights.Contains(excerpt)).Take(3 - highlights.Count));
            return String.Join("\n\n", highlights.Select(excerpt => FormatExcerpt(excerpt, 270)));
        }

        public string WeakSpots()
        {
            var evidence = Data.Attempts.Where(attempt => !attempt.IsDemo && ResultWeight(attempt.Result) >= 0)
                .OrderBy(attempt => attempt.Date).ToList();
            if (evidence.Count == 0) return "Log a practice result to see which topics deserve another pass.";

            var topics = evidence.SelectMany(attempt => AttemptTopics(attempt).Select(topic => new { Attempt = attempt, Topic = topic }))
                .GroupBy(entry => entry.Topic, StringComparer.OrdinalIgnoreCase)
                .Select(group => new
                {
                    Topic = group.Key,
                    Reviews = group.Select(entry => entry.Attempt).GroupBy(AttemptKey, StringComparer.OrdinalIgnoreCase)
                        .Select(problem => problem.Last()).Where(attempt => ResultWeight(attempt.Result) > 0).ToList()
                }).Where(group => group.Reviews.Count > 0)
                .OrderByDescending(group => group.Reviews.Sum(attempt => ResultWeight(attempt.Result)))
                .ThenByDescending(group => group.Reviews.Max(attempt => attempt.Date)).Take(5).ToList();
            if (topics.Count == 0) return "Your logged problems are currently marked as solved independently.";

            return String.Join("\n\n", topics.Select(group =>
            {
                int stuck = group.Reviews.Count(attempt => ResultWeight(attempt.Result) == 2);
                int hints = group.Reviews.Count - stuck;
                string detail = String.Join(" · ", new[] { stuck > 0 ? stuck + " stuck" : null, hints > 0 ? hints + " needed a hint" : null }
                    .Where(part => part != null));
                var latest = group.Reviews.OrderBy(attempt => attempt.Date).Last();
                string line = group.Topic + " · " + detail + "\nRevisit " + (latest.ProblemTitle ?? "your last attempt");
                return String.IsNullOrWhiteSpace(latest.Reflection) ? line : line + "\n" + Shorten(latest.Reflection, 180);
            }));
        }

        public StudyWeek StarterWeek()
        {
            var week = new StudyWeek { Key = DateKey(WeekStart(DateTime.Today)), IsDemo = true };
            week.Notes.Add(new StudyNote
            {
                Title = "Sample notes · Maps and stacks",
                Text = "# Hash maps\nWhen I need to ask whether a value has already appeared, I can keep a hash map of what I have seen. " +
                    "State what the key and value represent before writing a loop.\n\n" +
                    "# Stacks\nA stack is last in, first out. For a matching-delimiter problem, the most recent unmatched opener is the one I have to check next. " +
                    "Try an empty stack and an unmatched opener as edge cases."
            });
            week.Notes.Add(new StudyNote
            {
                Title = "Sample notes · Search",
                Text = "# Binary search\nDecide whether the search bounds are inclusive before coding. Every branch must shrink the remaining search range.\n\n" +
                    "# Recall check\nTrace the range on paper for an empty input, a single item, and a target that is absent."
            });
            foreach (StudyProblem example in Catalog.Take(3))
            {
                StudyProblem problem = CopyProblem(example);
                problem.IsSuggestion = false;
                week.Problems.Add(problem);
            }
            return week;
        }

        public List<StudyNote> ImportNotes(string path)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            string content;
            switch (extension)
            {
                case ".docx":
                    content = ReadWordDocument(path);
                    break;
                case ".txt":
                case ".md":
                case ".markdown":
                    content = File.ReadAllText(path);
                    break;
                default:
                    throw new NotSupportedException("Import notes as .txt, .md, or .docx files.");
            }

            if (String.IsNullOrWhiteSpace(content)) return new List<StudyNote>();
            return new List<StudyNote> { new StudyNote { Title = Path.GetFileNameWithoutExtension(path), Text = content.Trim() } };
        }

        public List<StudyProblem> ImportProblems(string path)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            switch (extension)
            {
                case ".csv":
                    return ParseProblemRows(ReadDelimitedRows(File.ReadAllText(path), ','));
                case ".tsv":
                    return ParseProblemRows(ReadDelimitedRows(File.ReadAllText(path), '\t'));
                case ".txt":
                case ".md":
                case ".markdown":
                    return ParseProblems(File.ReadAllText(path));
                default:
                    throw new NotSupportedException("Import problems as .csv, .tsv, .txt, or .md files.");
            }
        }

        public List<StudyProblem> ParseProblems(string content)
        {
            var rows = new List<List<string>>();
            foreach (string line in (content ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal) || trimmed.StartsWith("```", StringComparison.Ordinal)) continue;
                if (Regex.IsMatch(trimmed, @"^[|:\-\s]+$")) continue;
                if (Regex.IsMatch(trimmed, @"^(?:[-*+]\s*)?\[[ xX]\]\s+")) trimmed = Regex.Replace(trimmed, @"^(?:[-*+]\s*)?\[[ xX]\]\s+", "");
                trimmed = ListPrefix.Replace(trimmed, "");
                if (trimmed.IndexOf('\t') >= 0) rows.Add(trimmed.Split('\t').ToList());
                else if (trimmed.IndexOf('|') >= 0) rows.Add(trimmed.Trim('|').Split('|').Select(field => field.Trim()).ToList());
                else rows.Add(new List<string> { trimmed });
            }
            return ParseProblemRows(rows);
        }

        private static string ReadWordDocument(string path)
        {
            XDocument document;
            using (var archive = ZipFile.OpenRead(path))
            {
                ZipArchiveEntry body = archive.GetEntry("word/document.xml");
                if (body == null) throw new InvalidDataException("This Word file has no readable document body.");
                using (Stream stream = body.Open()) document = XDocument.Load(stream);
            }

            XNamespace word = document.Root.Name.Namespace;
            var paragraphs = new List<string>();
            foreach (XElement paragraph in document.Descendants(word + "p"))
            {
                string text = String.Concat(paragraph.Descendants()
                    .Where(node => node.Name == word + "t" || node.Name == word + "tab" || node.Name == word + "br")
                    .Select(node => node.Name == word + "tab" ? "\t" : node.Name == word + "br" ? "\n" : node.Value)).Trim();
                if (text.Length == 0) continue;
                XElement style = paragraph.Descendants(word + "pStyle").FirstOrDefault();
                string styleName = style == null ? "" : ((string)style.Attribute(word + "val") ?? "");
                Match heading = Regex.Match(styleName, @"^Heading\s*([1-6])$", RegexOptions.IgnoreCase);
                if (heading.Success) text = new String('#', heading.Groups[1].Value[0] - '0') + " " + text;
                paragraphs.Add(text);
            }
            return String.Join("\n\n", paragraphs);
        }

        private static List<List<string>> ReadDelimitedRows(string content, char delimiter)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            content = content.Replace("\r\n", "\n").Replace('\r', '\n');
            for (int index = 0; index < content.Length; index++)
            {
                char character = content[index];
                if (character == '"' && (quoted || field.ToString().Trim().Length == 0))
                {
                    if (quoted && index + 1 < content.Length && content[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else quoted = !quoted;
                }
                else if (!quoted && (character == delimiter || character == '\n'))
                {
                    row.Add(field.ToString().Trim());
                    field.Clear();
                    if (character == '\n')
                    {
                        if (row.Any(cell => cell.Length > 0)) rows.Add(row);
                        row = new List<string>();
                    }
                }
                else field.Append(character);
            }
            if (quoted) throw new InvalidDataException("A quoted problem-list field is missing its closing quote.");
            row.Add(field.ToString().Trim());
            if (row.Any(cell => cell.Length > 0)) rows.Add(row);
            return rows;
        }

        private static List<StudyProblem> ParseProblemRows(List<List<string>> rows)
        {
            var parsed = new List<StudyProblem>();
            if (rows.Count == 0) return parsed;

            List<string> header = rows[0];
            int titleColumn = HeaderColumn(header, "title", "name", "problem", "problem title", "problem name");
            int linkColumn = HeaderColumn(header, "url", "link", "leetcode", "leetcode url", "leetcode link", "problem url", "problem link");
            int topicColumn = HeaderColumn(header, "topic", "topics", "tag", "tags", "pattern", "category");
            int difficultyColumn = HeaderColumn(header, "difficulty", "level");
            bool hasHeader = titleColumn >= 0 || linkColumn >= 0;
            foreach (List<string> row in rows.Skip(hasHeader ? 1 : 0))
            {
                var problem = hasHeader
                    ? BuildProblem(Cell(row, titleColumn), Cell(row, linkColumn), Cell(row, topicColumn), Cell(row, difficultyColumn))
                    : ParseProblemRow(row);
                if (problem == null) continue;
                int index = parsed.FindIndex(existing => SameProblem(existing, problem));
                if (index < 0) parsed.Add(problem);
                else parsed[index] = MergeProblem(parsed[index], problem);
            }
            return parsed;
        }

        private static StudyProblem ParseProblemRow(List<string> row)
        {
            if (row.Count == 0) return null;
            string title = row[0];
            string link = "";
            int firstDetail = 1;
            if (row.Count > 1 && (LeetCodeLink.IsMatch(row[1]) || HttpLink(row[1]) != null || row[1].Length == 0))
            {
                link = row[1];
                firstDetail = 2;
            }

            string difficulty = row.Skip(firstDetail).FirstOrDefault(IsDifficulty);
            string topic = String.Join(", ", row.Skip(firstDetail).Where(field => field.Length > 0 && !IsDifficulty(field)));
            return BuildProblem(title, link, topic, difficulty);
        }

        private static StudyProblem BuildProblem(string title, string rawUrl, string topic, string difficulty)
        {
            string lookup = String.IsNullOrWhiteSpace(rawUrl) ? title : rawUrl;
            Match match = LeetCodeLink.Match(lookup ?? "");
            Match titleLink = LeetCodeLink.Match(title ?? "");
            if (titleLink.Success && String.IsNullOrWhiteSpace(title.Replace(titleLink.Value, "").Trim(' ', '[', ']', '(', ')', ':', '-', '–', '—', '<', '>')))
                title = "";
            else if (titleLink.Success)
                title = title.Substring(0, titleLink.Index).Trim().Trim(' ', '[', ']', '(', ')', ':', '-', '–', '—', '<', '>');
            else if (HttpLink(title) != null)
                title = "";

            title = (title ?? "").Trim().Trim('*', '`');
            string slug = match.Success ? match.Groups["slug"].Value.ToLowerInvariant() : null;
            if (slug != null && title.Length == 0) title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(slug.Replace('-', ' '));
            var known = Catalog.FirstOrDefault(problem => (slug != null && problem.Id == "leetcode-" + slug) ||
                problem.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
            if (known != null)
            {
                title = known.Title;
                slug = known.Id.Substring("leetcode-".Length);
                if (String.IsNullOrWhiteSpace(difficulty)) difficulty = known.Difficulty;
                if (String.IsNullOrWhiteSpace(topic)) topic = known.Topic;
            }
            if (title.Length == 0) return null;

            var webUri = HttpLink(lookup);
            var problemResult = new StudyProblem
            {
                Title = title, Topic = String.Join(", ", TopicLabels(topic)), Difficulty = (difficulty ?? "").Trim(),
                Url = slug != null ? "https://leetcode.com/problems/" + slug + "/" : (webUri == null ? "" : webUri.AbsoluteUri)
            };
            if (slug != null) problemResult.Id = "leetcode-" + slug;
            return problemResult;
        }

        private static Uri HttpLink(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;
        }

        private static bool IsDifficulty(string value)
        {
            return new[] { "Easy", "Medium", "Hard" }.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);
        }

        private static int HeaderColumn(List<string> head, params string[] names)
        {
            return head.FindIndex(cell => names.Contains(cell.Trim(), StringComparer.OrdinalIgnoreCase));
        }

        private static string Cell(List<string> row, int index)
        {
            return index < 0 || index >= row.Count ? "" : row[index];
        }

        private static string DateKey(DateTime date)
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static StudyProblem CatalogProblem(string title, string slug, string topic, string difficulty)
        {
            return new StudyProblem
            {
                Id = "leetcode-" + slug, Title = title, Url = "https://leetcode.com/problems/" + slug + "/",
                Topic = topic, Difficulty = difficulty, IsSuggestion = true
            };
        }

        private static StudyProblem CopyProblem(StudyProblem problem)
        {
            return new StudyProblem
            {
                Id = problem.Id, Title = problem.Title, Topic = problem.Topic, Url = problem.Url,
                Difficulty = problem.Difficulty, IsSuggestion = problem.IsSuggestion
            };
        }

        private static bool SameProblem(StudyProblem first, StudyProblem second)
        {
            if (!String.IsNullOrWhiteSpace(first.Id) && first.Id == second.Id) return true;
            if (!String.IsNullOrWhiteSpace(first.Url) && !String.IsNullOrWhiteSpace(second.Url))
                return String.Equals(ProblemLinkKey(first.Url), ProblemLinkKey(second.Url), StringComparison.OrdinalIgnoreCase);
            return String.Equals(first.Title, second.Title, StringComparison.OrdinalIgnoreCase);
        }

        private static string ProblemLinkKey(string url)
        {
            Match link = LeetCodeLink.Match(url);
            return link.Success ? link.Groups["slug"].Value : url.TrimEnd('/');
        }

        private static StudyProblem MergeProblem(StudyProblem existing, StudyProblem newer)
        {
            return new StudyProblem
            {
                Id = existing.Id, Title = newer.Title,
                Url = String.IsNullOrWhiteSpace(newer.Url) ? existing.Url : newer.Url,
                Topic = String.IsNullOrWhiteSpace(newer.Topic) ? existing.Topic : newer.Topic,
                Difficulty = String.IsNullOrWhiteSpace(newer.Difficulty) ? existing.Difficulty : newer.Difficulty
            };
        }

        private static string AttemptKey(StudyAttempt attempt)
        {
            return String.IsNullOrWhiteSpace(attempt.ProblemTitle) ? (attempt.ProblemId ?? "") : attempt.ProblemTitle;
        }

        private static bool ProblemMatchesAttempt(StudyProblem problem, StudyAttempt attempt)
        {
            return (!String.IsNullOrWhiteSpace(problem.Id) && problem.Id == attempt.ProblemId) ||
                (!String.IsNullOrWhiteSpace(problem.Title) && String.Equals(problem.Title, attempt.ProblemTitle, StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<string> AttemptTopics(StudyAttempt attempt)
        {
            var specified = TopicLabels(attempt.Topic).ToList();
            if (specified.Count > 0) return specified;
            var inferred = StudyTopics.Infer(attempt.ProblemTitle);
            return inferred.Count > 0 ? inferred : new List<string> { "Untagged problems" };
        }

        private static IEnumerable<string> TopicLabels(string label)
        {
            return (label ?? "").Split(new[] { ',', ';', '|', '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(StudyTopics.Canonical).Where(topic => topic.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static int ResultWeight(string result)
        {
            string value = (result ?? "").ToLowerInvariant();
            if (value.Contains("stuck") || value.Contains("revisit") || value.Contains("unsolved") || value.Contains("could not") || value.Contains("couldn't")) return 2;
            if (value.Contains("hint") || value.Contains("help")) return 1;
            if (value.Contains("independent") || value.Contains("solved")) return 0;
            return -1;
        }

        private static int RecommendationPriority(StudyAttempt lastAttempt, DateTime date)
        {
            if (lastAttempt == null) return 5;
            DateTime recorded;
            if (!DateTime.TryParseExact(lastAttempt.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out recorded)) return 0;
            int age = (date.Date - recorded).Days;
            int result = ResultWeight(lastAttempt.Result);
            if (result == 2) return age >= 2 ? 6 : 4;
            if (result == 1) return age >= 3 ? 6 : 3;
            return age >= 7 ? 5 : 1;
        }

        private sealed class NoteExcerpt
        {
            public string Source { get; set; }
            public string Heading { get; set; }
            public string Text { get; set; }
            public List<string> Topics { get; set; }
            public HashSet<string> Terms { get; set; }
        }

        private static List<NoteExcerpt> Excerpts(StudyWeek week)
        {
            const int excerptLength = 450;
            var excerpts = new List<NoteExcerpt>();
            foreach (StudyNote note in week.Notes)
            {
                string title = String.IsNullOrWhiteSpace(note.Title) ? "Course notes" : note.Title;
                string heading = "";
                var paragraph = new StringBuilder();
                foreach (string line in (note.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    string trimmed = line.Trim();
                    Match match = MarkdownHeading.Match(trimmed);
                    if (trimmed.Length == 0 || match.Success || paragraph.Length + trimmed.Length > excerptLength)
                        AddExcerpt(excerpts, title, heading, paragraph);
                    if (match.Success) heading = match.Groups[1].Value;
                    else if (trimmed.Length > 0)
                    {
                        while (trimmed.Length > excerptLength)
                        {
                            int end = trimmed.LastIndexOfAny(new[] { ' ', '\t' }, excerptLength, 75);
                            if (end < 0) end = excerptLength;
                            paragraph.Append(trimmed.Substring(0, end));
                            AddExcerpt(excerpts, title, heading, paragraph);
                            trimmed = trimmed.Substring(end).TrimStart();
                        }
                        if (paragraph.Length > 0) paragraph.Append('\n');
                        paragraph.Append(trimmed);
                    }
                }
                AddExcerpt(excerpts, title, heading, paragraph);
            }
            return excerpts;
        }

        private static void AddExcerpt(List<NoteExcerpt> target, string title, string heading, StringBuilder paragraph)
        {
            if (paragraph.Length == 0) return;
            string text = paragraph.ToString();
            string searchable = heading + " " + text;
            var topics = StudyTopics.Infer(searchable);
            if (topics.Count == 0) topics = StudyTopics.Infer(title);
            target.Add(new NoteExcerpt
            {
                Source = title, Heading = heading, Text = text, Topics = topics,
                Terms = StudyTopics.Terms(title + " " + searchable)
            });
            paragraph.Clear();
        }

        private static int MatchScore(NoteExcerpt excerpt, StudyProblem problem)
        {
            var labels = TopicLabels(problem.Topic).ToList();
            var inferred = StudyTopics.Infer(problem.Title);
            int explicitMatches = labels.Count(topic => excerpt.Topics.Contains(topic, StringComparer.OrdinalIgnoreCase));
            int inferredMatches = inferred.Except(labels, StringComparer.OrdinalIgnoreCase)
                .Count(topic => excerpt.Topics.Contains(topic, StringComparer.OrdinalIgnoreCase));
            var titleTerms = StudyTopics.Terms(problem.Title);
            int titleMatches = titleTerms.Count(excerpt.Terms.Contains);
            int customMatches = labels.Count(topic => (excerpt.Heading + " " + excerpt.Text).IndexOf(topic, StringComparison.OrdinalIgnoreCase) >= 0);
            return explicitMatches * 8 + inferredMatches * 4 + customMatches * 2 + (titleMatches >= 2 ? titleMatches : 0);
        }

        private static string FormatExcerpt(NoteExcerpt excerpt, int limit)
        {
            string reference = excerpt.Source + (excerpt.Heading.Length == 0 ? "" : " / " + excerpt.Heading);
            return reference + "\n" + Shorten(excerpt.Text, limit);
        }

        private static string Shorten(string text, int limit)
        {
            if (text.Length <= limit) return text;
            int end = text.LastIndexOfAny(new[] { ' ', '\n', '\t' }, limit, 45);
            return text.Substring(0, end < 0 ? limit : end).TrimEnd() + "…";
        }
    }

    internal static class StudyTopics
    {
        private static readonly KeyValuePair<string, Regex>[] Patterns = new[]
        {
            Topic("Arrays", @"arrays?|matri(?:x|ces)|subarrays?"),
            Topic("Strings", @"strings?|substrings?|anagrams?|palindrom(?:e|es|ic)"),
            Topic("Hash Maps", @"hash\s*(?:maps?|tables?|sets?|ing)|dictionaries|dictionary|frequency (?:map|count)|two sum|contains duplicate"),
            Topic("Two Pointers", @"two[- ]pointers?|left and right pointers|fast and slow|tortoise and hare|3sum|three sum"),
            Topic("Sliding Window", @"sliding[- ]windows?|fixed[- ](?:length|size) window|variable[- ](?:length|size) window"),
            Topic("Prefix Sums", @"prefix[- ]sums?|running sums?|cumulative sums?|product of array except self"),
            Topic("Linked Lists", @"linked[- ]lists?|listnodes?|cycle detection"),
            Topic("Stacks", @"stacks?|lifo|valid parentheses|reverse polish notation"),
            Topic("Queues", @"queues?|deques?|fifo"),
            Topic("Monotonic Stack", @"monotonic[- ]stacks?|next greater element|daily temperatures"),
            Topic("Binary Search", @"binary[- ]search|lower[- ]bound|upper[- ]bound|rotated sorted array"),
            Topic("Sorting", @"sorting|sorts?|sorted order|quicksort|quick sort|mergesort|merge sort|counting sort"),
            Topic("Trees", @"trees?|binary search trees?|bsts?|inorder|preorder|postorder|ancestor"),
            Topic("Graphs", @"graphs?|adjacency|vertices|connected components?|islands|topological"),
            Topic("Breadth-First Search", @"bfs|breadth[- ]first|level[- ]order"),
            Topic("Depth-First Search", @"dfs|depth[- ]first"),
            Topic("Shortest Paths", @"shortest[- ]paths?|dijkstra|bellman[- ]ford"),
            Topic("Topological Sort", @"topological[- ](?:sort|order)|course schedule|kahn(?:'s)?"),
            Topic("Union Find", @"union[- ]find|disjoint[- ]sets?|path compression"),
            Topic("Heaps", @"heaps?|priority queues?|kth largest|top k"),
            Topic("Tries", @"trie|prefix trees?"),
            Topic("Recursion", @"recurs(?:e|ion|ive|ively)|base case|call stack"),
            Topic("Backtracking", @"backtrack(?:ing)?|permutations?|combinations?|n[- ]queens|subsets"),
            Topic("Dynamic Programming", @"dynamic[- ]programming|memoization|tabulation|dp|knapsack|climbing stairs|house robber|coin change"),
            Topic("Greedy", @"greedy|local optimum|jump game"),
            Topic("Intervals", @"intervals?|meeting rooms|overlap(?:ping)? intervals"),
            Topic("Bit Manipulation", @"bit[- ]manipulation|bitmasks?|bitwise|xor|hamming weight"),
            Topic("Math", @"math|modulo|modular arithmetic|prime numbers?|greatest common divisor"),
            Topic("Divide and Conquer", @"divide[- ]and[- ]conquer"),
            Topic("Complexity Analysis", @"big[- ]o|time complexity|space complexity|asymptotic|amortized")
        };

        private static readonly HashSet<string> IgnoredTerms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "about", "after", "also", "and", "are", "because", "before", "been", "can", "code", "could", "does",
            "each", "either", "every", "from", "given", "have", "here", "how", "into", "leetcode", "need", "note",
            "notes", "only", "other", "our", "over", "problem", "return", "should", "solution", "some", "than", "that",
            "the", "their", "them", "then", "there", "these", "they", "this", "those", "through", "use", "using", "was",
            "way", "week", "were", "what", "when", "where", "which", "while", "will", "with", "would", "you", "your"
        };

        public static List<string> Infer(string text)
        {
            return Patterns.Where(pair => pair.Value.IsMatch(text ?? String.Empty)).Select(pair => pair.Key).ToList();
        }

        public static string Canonical(string label)
        {
            string trimmed = (label ?? String.Empty).Trim();
            if (trimmed.Length == 0) return trimmed;
            var direct = Patterns.FirstOrDefault(pair => pair.Key.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (direct.Key != null) return direct.Key;

            var match = Patterns.Where(pair => pair.Value.IsMatch(trimmed))
                .OrderByDescending(pair => pair.Value.Match(trimmed).Length).FirstOrDefault();
            if (match.Key != null && match.Value.Match(trimmed).Length == trimmed.Length) return match.Key;
            return trimmed;
        }

        public static HashSet<string> Terms(string text)
        {
            return new HashSet<string>(Regex.Matches((text ?? String.Empty).ToLowerInvariant(), @"[\p{L}][\p{L}\p{N}]{2,}")
                .Cast<Match>().Select(match => NormalizeWord(match.Value)).Where(word => !IgnoredTerms.Contains(word)),
                StringComparer.OrdinalIgnoreCase);
        }

        private static KeyValuePair<string, Regex> Topic(string name, string aliases)
        {
            return new KeyValuePair<string, Regex>(name, new Regex(@"\b(?:" + aliases + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }

        private static string NormalizeWord(string word)
        {
            if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal)) return word.Substring(0, word.Length - 3) + "y";
            if (word.Length > 3 && !word.EndsWith("ss", StringComparison.Ordinal) && word.EndsWith("s", StringComparison.Ordinal)) return word.Substring(0, word.Length - 1);
            return word;
        }
    }
}

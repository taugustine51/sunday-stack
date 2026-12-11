using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace StudyDesk
{
    internal sealed class StudySyncStore
    {
        private const string PendingScope = "pending";
        private const string DemoPrefix = "demo:";
        private readonly string sharedDirectory;
        private readonly string journalDirectory;
        private readonly string statePath;

        public StudySyncStore(string localDataDirectory, string sharedDirectory)
        {
            this.sharedDirectory = Path.GetFullPath(sharedDirectory);
            journalDirectory = Path.Combine(this.sharedDirectory, "Sunday Stack journal");
            statePath = Path.Combine(localDataDirectory, "sync",
                Fingerprint(this.sharedDirectory.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant()).Substring(0, 32) + ".json");
        }

        public bool Synchronize(StudyData current, Action<StudyData> saveMerged)
        {
            SyncState state = File.Exists(statePath) ? ReadJson<SyncState>(statePath) : new SyncState();
            List<SyncRecord> local = Flatten(current);
            List<SyncRecord> baseline = Flatten(Materialize(state.Known));
            var known = Index(state.Known);
            var seen = new HashSet<string>(state.Seen, StringComparer.Ordinal);

            if (!Directory.Exists(sharedDirectory))
                throw new DirectoryNotFoundException("Open the shared study folder on this PC and try again.");
            Directory.CreateDirectory(journalDirectory);

            if (state.Pending != null)
            {
                PendingSync pending = state.Pending;
                Publish(pending.Outgoing);
                known = Index(pending.Known);
                seen = new HashSet<string>(pending.Seen, StringComparer.Ordinal);
                // If the cache was interrupted before the local write, preserve changes made since it began.
                baseline = current.SyncRevision == pending.Revision
                    ? Flatten(Materialize(pending.Known)) : pending.LocalBefore;
            }

            bool received = ReadJournals(seen, known);
            JournalBatch outgoing = PrepareChanges(baseline, local, known);
            if (outgoing != null)
            {
                MergeBatch(outgoing, known);
                seen.Add(outgoing.Id);
            }

            StudyData merged = Materialize(known.Values);
            bool changed = HasUnidentifiedItems(current) || !Equivalent(local, Flatten(merged));
            if (!received && outgoing == null && !changed && state.Pending == null)
                return false;

            var next = new PendingSync
            {
                Revision = Guid.NewGuid().ToString("N"),
                Outgoing = outgoing,
                Known = known.Values.ToList(),
                Seen = seen.ToList(),
                LocalBefore = local
            };
            state.Pending = next;
            WriteJson(statePath, state, true);
            Publish(outgoing);
            if (changed)
            {
                merged.SyncRevision = next.Revision;
                saveMerged(merged);
            }
            state.Known = next.Known;
            state.Seen = next.Seen;
            state.Pending = null;
            WriteJson(statePath, state, true);
            return changed;
        }

        private bool ReadJournals(HashSet<string> seen, Dictionary<string, SyncRecord> known)
        {
            bool received = false;
            foreach (string path in Directory.EnumerateFiles(journalDirectory, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(path);
                Guid parsedId;
                if (!Guid.TryParseExact(id, "N", out parsedId) || seen.Contains(id)) continue;
                JournalBatch batch = ReadJson<JournalBatch>(path);
                if (batch == null || batch.Format != 1 || batch.Id != id || batch.Records == null
                    || batch.Clock < 1 || batch.Clock == Int64.MaxValue)
                    throw new InvalidDataException("A journal file in the shared study folder could not be read.");
                MergeBatch(batch, known);
                seen.Add(id);
                received = true;
            }
            return received;
        }

        private void Publish(JournalBatch batch)
        {
            if (batch == null) return;
            string path = Path.Combine(journalDirectory, batch.Id + ".json");
            if (!File.Exists(path)) WriteJson(path, batch, false);
        }

        private static JournalBatch PrepareChanges(List<SyncRecord> baseline, List<SyncRecord> local,
            Dictionary<string, SyncRecord> known)
        {
            var previous = Index(baseline);
            var current = Index(local);
            var changes = new List<SyncRecord>();
            foreach (SyncRecord record in local)
            {
                SyncRecord prior;
                if (previous.TryGetValue(record.Key, out prior) && prior.Payload == record.Payload) continue;
                SyncRecord remote;
                if (known.TryGetValue(record.Key, out remote) && remote.Payload == record.Payload) continue;
                changes.Add(record);
            }
            foreach (SyncRecord record in baseline)
            {
                if (current.ContainsKey(record.Key)) continue;
                SyncRecord remote;
                if (known.TryGetValue(record.Key, out remote) && remote.Payload == null) continue;
                changes.Add(new SyncRecord { Kind = record.Kind, Scope = record.Scope, Item = record.Item });
            }
            if (changes.Count == 0) return null;

            long clock = known.Values.Select(record => record.Clock).DefaultIfEmpty(0).Max() + 1;
            return new JournalBatch { Format = 1, Id = Guid.NewGuid().ToString("N"), Clock = clock, Records = changes };
        }

        private static void MergeBatch(JournalBatch batch, Dictionary<string, SyncRecord> known)
        {
            for (int index = 0; index < batch.Records.Count; index++)
            {
                var record = batch.Records[index];
                if (record == null || !Valid(record))
                    throw new InvalidDataException("A journal file in the shared study folder contains an invalid item.");
                string key = record.Key;
                SyncRecord prior;
                if (known.TryGetValue(key, out prior) && (prior.Clock > batch.Clock ||
                    (prior.Clock == batch.Clock && StringComparer.Ordinal.Compare(prior.Batch, batch.Id) >= 0)))
                    continue;
                known[key] = new SyncRecord
                {
                    Kind = record.Kind, Scope = record.Scope, Item = record.Item, Payload = record.Payload,
                    Clock = batch.Clock, Batch = batch.Id, Position = index
                };
            }
        }

        private static bool Valid(SyncRecord record)
        {
            if (String.IsNullOrEmpty(record.Scope) || record.Item == null) return false;
            switch (record.Kind)
            {
                case "attempt": return record.Scope == "attempts" && record.Item.Length > 0;
                case "plan": return IsWeekKey(record.Scope) && record.Item.Length == 0;
                case "week": return IsWeekScope(record.Scope) && record.Item.Length == 0;
                case "note":
                case "problem":
                    return (record.Scope == PendingScope || IsWeekScope(record.Scope)) && record.Item.Length > 0;
                default: return false;
            }
        }

        private static bool IsWeekScope(string scope)
        {
            return IsWeekKey(scope.StartsWith(DemoPrefix, StringComparison.Ordinal) ? scope.Substring(DemoPrefix.Length) : scope);
        }

        private static bool IsWeekKey(string key)
        {
            DateTime value;
            return DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out value);
        }

        private static Dictionary<string, SyncRecord> Index(IEnumerable<SyncRecord> records)
        {
            var indexed = new Dictionary<string, SyncRecord>(StringComparer.Ordinal);
            foreach (SyncRecord record in records) indexed[record.Key] = record;
            return indexed;
        }

        private static List<SyncRecord> Flatten(StudyData data)
        {
            var records = new List<SyncRecord>();
            foreach (StudyWeek week in data.Weeks.Where(week => IsWeekKey(week.Key)).OrderBy(week => week.Key, StringComparer.Ordinal))
            {
                string scope = week.IsDemo ? DemoPrefix + week.Key : week.Key;
                records.Add(NewRecord("week", scope, "", "open"));
                AddMaterial(records, week, scope);
            }
            AddMaterial(records, data.Pending, PendingScope);

            var legacyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (StudyAttempt attempt in data.Attempts)
            {
                string id = attempt.Id;
                if (String.IsNullOrWhiteSpace(id))
                    id = LegacyId(Serialize(attempt), legacyCounts);
                var copy = new StudyAttempt
                {
                    Id = id, Date = attempt.Date, WeekKey = attempt.WeekKey, ProblemId = attempt.ProblemId,
                    ProblemTitle = attempt.ProblemTitle, Topic = attempt.Topic, Result = attempt.Result,
                    Reflection = attempt.Reflection, Minutes = attempt.Minutes, IsDemo = attempt.IsDemo
                };
                records.Add(NewRecord("attempt", "attempts", id, Serialize(copy)));
            }
            if (data.DotPlans != null)
            {
                foreach (var plan in data.DotPlans.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    if (IsWeekKey(plan.Key) && plan.Value != null && !String.IsNullOrWhiteSpace(plan.Value.Text))
                        records.Add(NewRecord("plan", plan.Key, "", Serialize(plan.Value)));
            }
            return records;
        }

        private static void AddMaterial(List<SyncRecord> records, StudyWeek week, string scope)
        {
            if (week == null) return;
            var legacyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (StudyNote note in week.Notes)
            {
                string payload = Serialize(note);
                string id = note.Id;
                if (String.IsNullOrWhiteSpace(id))
                {
                    id = LegacyId(payload, legacyCounts);
                    payload = Serialize(new StudyNote { Id = id, Title = note.Title, Text = note.Text });
                }
                records.Add(NewRecord("note", scope, id, payload));
            }
            legacyCounts.Clear();
            foreach (StudyProblem problem in week.Problems)
            {
                string payload = Serialize(problem);
                string id = problem.Id;
                if (String.IsNullOrWhiteSpace(id))
                {
                    id = LegacyId(payload, legacyCounts);
                    payload = Serialize(new StudyProblem
                    {
                        Id = id, Title = problem.Title, Url = problem.Url, Topic = problem.Topic,
                        Difficulty = problem.Difficulty, IsSuggestion = problem.IsSuggestion
                    });
                }
                records.Add(NewRecord("problem", scope, id, payload));
            }
        }

        private static SyncRecord NewRecord(string kind, string scope, string item, string payload)
        {
            return new SyncRecord { Kind = kind, Scope = scope, Item = item, Payload = payload };
        }

        private static string LegacyId(string payload, Dictionary<string, int> counts)
        {
            string hash = Fingerprint(payload);
            int prior;
            counts.TryGetValue(hash, out prior);
            counts[hash] = prior + 1;
            return "legacy-" + hash + "-" + prior.ToString(CultureInfo.InvariantCulture);
        }

        private static StudyData Materialize(IEnumerable<SyncRecord> source)
        {
            var data = new StudyData();
            var weeks = new Dictionary<string, StudyWeek>(StringComparer.Ordinal) { { PendingScope, data.Pending } };
            var records = source.Where(record => record.Payload != null)
                .OrderBy(record => record.Clock).ThenBy(record => record.Batch, StringComparer.Ordinal)
                .ThenBy(record => record.Position).ToList();
            var realWeeks = new HashSet<string>(records.Where(record =>
                record.Kind == "week" && !record.Scope.StartsWith(DemoPrefix, StringComparison.Ordinal))
                .Select(record => record.Scope), StringComparer.Ordinal);
            foreach (SyncRecord record in records.Where(record => record.Kind == "week"))
            {
                bool demo = record.Scope.StartsWith(DemoPrefix, StringComparison.Ordinal);
                string key = demo ? record.Scope.Substring(DemoPrefix.Length) : record.Scope;
                if (demo && realWeeks.Contains(key)) continue;
                var week = new StudyWeek { Key = key, IsDemo = demo };
                data.Weeks.Add(week);
                weeks.Add(record.Scope, week);
            }
            data.Weeks = data.Weeks.OrderBy(week => week.Key, StringComparer.Ordinal).ToList();

            foreach (SyncRecord record in records)
            {
                StudyWeek week;
                switch (record.Kind)
                {
                    case "note":
                        if (weeks.TryGetValue(record.Scope, out week))
                            week.Notes.Add(Deserialize<StudyNote>(record.Payload));
                        break;
                    case "problem":
                        if (weeks.TryGetValue(record.Scope, out week))
                            week.Problems.Add(Deserialize<StudyProblem>(record.Payload));
                        break;
                    case "attempt":
                        var attempt = Deserialize<StudyAttempt>(record.Payload);
                        attempt.Id = record.Item;
                        data.Attempts.Add(attempt);
                        break;
                    case "plan":
                        data.DotPlans[record.Scope] = Deserialize<StudyPlan>(record.Payload);
                        break;
                }
            }
            return data;
        }

        private static bool Equivalent(List<SyncRecord> first, List<SyncRecord> second)
        {
            return first.Count == second.Count && first.Zip(second,
                (left, right) => left.Key == right.Key && left.Payload == right.Payload).All(match => match);
        }

        private static bool HasUnidentifiedItems(StudyData data)
        {
            return data.Attempts.Any(attempt => String.IsNullOrWhiteSpace(attempt.Id))
                || data.Weeks.Concat(new[] { data.Pending }).Any(week =>
                   week.Notes.Any(note => String.IsNullOrWhiteSpace(note.Id))
                   || week.Problems.Any(problem => String.IsNullOrWhiteSpace(problem.Id)));
        }

        private static string Fingerprint(string value)
        {
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }

        private static DataContractJsonSerializer Json<T>()
        {
            return new DataContractJsonSerializer(typeof(T),
                new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = Int32.MaxValue });
        }

        private static string Serialize<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                Json<T>().WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static T Deserialize<T>(string contents)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(contents)))
                return (T)Json<T>().ReadObject(stream);
        }

        private static T ReadJson<T>(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return (T)Json<T>().ReadObject(stream);
        }

        private static void WriteJson<T>(string path, T value, bool replace)
        {
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    Json<T>().WriteObject(stream, value);
                    stream.Flush(true);
                }
                if (replace && File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        [DataContract]
        private sealed class SyncState
        {
            [DataMember] public List<SyncRecord> Known = new List<SyncRecord>();
            [DataMember] public List<string> Seen = new List<string>();
            [DataMember] public PendingSync Pending;
        }

        [DataContract]
        private sealed class PendingSync
        {
            [DataMember] public string Revision;
            [DataMember] public JournalBatch Outgoing;
            [DataMember] public List<SyncRecord> Known;
            [DataMember] public List<string> Seen;
            [DataMember] public List<SyncRecord> LocalBefore;
        }

        [DataContract]
        private sealed class JournalBatch
        {
            [DataMember] public int Format;
            [DataMember] public string Id;
            [DataMember] public long Clock;
            [DataMember] public List<SyncRecord> Records;
        }

        [DataContract]
        private sealed class SyncRecord
        {
            [DataMember] public string Kind;
            [DataMember] public string Scope;
            [DataMember] public string Item;
            [DataMember] public string Payload;
            [DataMember] public long Clock;
            [DataMember] public string Batch;
            [DataMember] public int Position;
            public string Key { get { return Kind + "|" + Scope + "|" + Item; } }
        }
    }
}

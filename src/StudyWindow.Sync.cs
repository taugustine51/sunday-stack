using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace StudyDesk
{
    internal sealed partial class StudyWindow
    {
        private string syncFolder;
        private string syncStatus;
        private DateTime nextSyncUtc;
        private DateTime nextDotCheckUtc;
        private int actionDepth;
        private bool syncing;
        private bool unsyncedEdits;
        private bool closingAfterSync;
        private bool allowClose;
        private DispatcherTimer closeDeadline;

        private string SyncSettingPath { get { return Path.Combine(dataDirectory, "sync-folder.txt"); } }

        private void InitializeSync()
        {
            syncFolder = File.Exists(SyncSettingPath) ? File.ReadAllText(SyncSettingPath).Trim() : "";
            syncStatus = IsSyncConnected ? "Waiting to check the shared folder." : "Sync is off on this PC.";
            On("SyncUseOneDrive", ConnectOneDrive);
            On("SyncChooseFolder", ChooseSyncFolder);
            On("SyncNow", RunSync);
            On("SyncDisconnect", DisconnectSync);
            On("SyncOpenFolder", delegate { Program.OpenLink(syncFolder); });
            engine.Saved += delegate
            {
                unsyncedEdits = IsSyncConnected;
                nextSyncUtc = DateTime.UtcNow;
            };
            window.Closing += WaitForSyncOnClose;
            CheckDotFiles();
        }

        private bool IsSyncConnected { get { return !string.IsNullOrWhiteSpace(syncFolder); } }

        private void RenderSync()
        {
            Text("SyncStatus", syncStatus);
            Text("SyncFolderText", IsSyncConnected ? syncFolder : "No shared folder selected");
            Enable("SyncUseOneDrive", !IsSyncConnected);
            Enable("SyncChooseFolder", !IsSyncConnected);
            Enable("SyncNow", IsSyncConnected && !syncing);
            Enable("SyncDisconnect", IsSyncConnected && !syncing);
            Enable("SyncOpenFolder", IsSyncConnected);
        }

        private void ConnectOneDrive()
        {
            string oneDrive = new[] { "OneDriveConsumer", "OneDrive", "OneDriveCommercial" }
                .Select(Environment.GetEnvironmentVariable).FirstOrDefault(Directory.Exists);
            if (oneDrive == null)
            {
                syncStatus = "OneDrive was not found. Sign in to OneDrive or choose a folder your PCs already share.";
                RenderSync();
                return;
            }
            ConnectSync(Path.Combine(oneDrive, "Sunday Stack"));
        }

        private void ChooseSyncFolder()
        {
            using (var dialog = new Forms.FolderBrowserDialog
            {
                Description = "Choose the same private synced folder on both PCs.",
                ShowNewFolderButton = true
            })
            {
                if (dialog.ShowDialog() == Forms.DialogResult.OK) ConnectSync(dialog.SelectedPath);
            }
        }

        private void ConnectSync(string folder)
        {
            string path = Path.GetFullPath(folder);
            Directory.CreateDirectory(path);
            Directory.CreateDirectory(dataDirectory);
            WriteMarkdown(SyncSettingPath, path);
            syncFolder = path;
            syncStatus = "Checking the shared folder…";
            unsyncedEdits = true;
            RenderSync();
            RunSync();
        }

        private void DisconnectSync()
        {
            if (File.Exists(SyncSettingPath)) File.Delete(SyncSettingPath);
            syncFolder = "";
            unsyncedEdits = false;
            syncStatus = "Sync is off. Your study memory is available on this PC.";
            RenderSync();
        }

        private void CheckSync()
        {
            if (actionDepth > 0) return;
            if (DateTime.UtcNow >= nextDotCheckUtc) CheckDotFiles();
            if (IsSyncConnected && !syncing && DateTime.UtcNow >= nextSyncUtc) RunSync();
        }

        private void CheckDotFiles()
        {
            nextDotCheckUtc = DateTime.UtcNow.AddSeconds(12);
            try
            {
                if (CollectDotPlans()) RefreshDotViews();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private async void RunSync()
        {
            if (!IsSyncConnected || syncing) return;
            syncing = true;
            syncStatus = "Checking the shared folder…";
            if (currentPage == "Sync") RenderSync();
            var folder = syncFolder;
            long startRevision = engine.LocalRevision;
            long appliedRevision = -1;
            bool refresh = false;
            try
            {
                var snapshot = engine.Snapshot();
                await Task.Run(() =>
                {
                    if (!Directory.Exists(folder))
                        throw new DirectoryNotFoundException("The shared folder is unavailable.");
                    new StudySyncStore(dataDirectory, folder).Synchronize(snapshot, merged =>
                    {
                        window.Dispatcher.Invoke((Action)delegate
                        {
                            if (engine.LocalRevision != startRevision || actionDepth > 0)
                                throw new SyncNeedsRetryException();
                            engine.ApplySyncedData(merged);
                            appliedRevision = engine.LocalRevision;
                            refresh = true;
                        });
                    });
                });
                if (engine.LocalRevision == (refresh ? appliedRevision : startRevision))
                {
                    unsyncedEdits = false;
                    nextSyncUtc = DateTime.UtcNow.AddSeconds(20);
                }
                else nextSyncUtc = DateTime.UtcNow;
                syncStatus = "Shared folder checked at " + DateTime.Now.ToString("t") + ".";
            }
            catch (SyncNeedsRetryException)
            {
                nextSyncUtc = DateTime.UtcNow.AddSeconds(1);
                syncStatus = "Waiting for the current edit before checking the shared folder.";
            }
            catch (Exception error)
            {
                nextSyncUtc = DateTime.UtcNow.AddSeconds(20);
                syncStatus = "Sync will retry. Your work is saved on this PC. " + error.GetBaseException().Message;
            }
            finally
            {
                syncing = false;
                if (refresh) RefreshAfterSync();
                if (currentPage == "Sync") RenderSync();
                if (closingAfterSync && !unsyncedEdits) FinishClosing();
            }
        }

        private void RefreshAfterSync()
        {
            bool wasDaily = ReferenceEquals(practiceWeek, activeWeek);
            var previousWeek = practiceWeek;
            var previousProblem = practiceProblem;
            bool hasSession = session.Elapsed > TimeSpan.Zero || Find<ComboBox>("ResultChoice").SelectedIndex >= 0
                || Find<TextBox>("AttemptReflection").Text.Length > 0;
            bool wasRevealed = revealed;
            activeWeek = engine.ActiveWeek(today);
            notesWeek = ResolveWeek(notesWeek);
            problemsWeek = ResolveWeek(problemsWeek);
            if (hasSession || !wasDaily && previousWeek != null)
            {
                practiceWeek = ResolveWeek(previousWeek) ?? previousWeek;
                practiceProblem = practiceWeek == null || previousProblem == null ? previousProblem
                    : practiceWeek.Problems.Find(problem => problem.Id == previousProblem.Id) ?? previousProblem;
            }
            else
            {
                ReloadPractice();
                revealed = wasRevealed && practiceProblem != null && previousProblem != null
                    && practiceProblem.Id == previousProblem.Id;
            }
            Navigate(currentPage);
        }

        private StudyWeek ResolveWeek(StudyWeek previous)
        {
            if (previous == null) return null;
            if (string.IsNullOrEmpty(previous.Key)) return engine.Data.Pending;
            return engine.Data.Weeks.Find(week => week.Key == previous.Key);
        }

        private void WaitForSyncOnClose(object sender, CancelEventArgs args)
        {
            if (allowClose || !IsSyncConnected || !unsyncedEdits) return;
            args.Cancel = true;
            if (closingAfterSync) return;
            closingAfterSync = true;
            closeDeadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            closeDeadline.Tick += delegate { FinishClosing(); };
            closeDeadline.Start();
            Status("Checking the shared folder before closing…");
            if (!syncing) RunSync();
        }

        private void FinishClosing()
        {
            closeDeadline.Stop();
            closingAfterSync = false;
            allowClose = true;
            window.Close();
        }

        private sealed class SyncNeedsRetryException : Exception
        {
        }
    }
}

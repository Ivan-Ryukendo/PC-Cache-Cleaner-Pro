using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace CleanPC.Pro.Ui
{
    /// <summary>Registry Hygiene (4 strict safe rules), curated Windows UX Tweaks, and Backup & Undo Center.</summary>
    public class RegistryViewModel : TabViewModel
    {
        ObservableCollection<RegIssue> _issues = new ObservableCollection<RegIssue>();
        public ObservableCollection<RegIssue> Issues
        {
            get { return _issues; }
            private set
            {
                if (Set(ref _issues, value))
                {
                    Raise("HasIssues");
                    Raise("IssuesTabHeader");
                    Raise("SelectedIssueCount");
                    Raise("CanCleanSelected");
                }
            }
        }

        ObservableCollection<UxTweak> _tweaks = new ObservableCollection<UxTweak>();
        public ObservableCollection<UxTweak> Tweaks
        {
            get { return _tweaks; }
            private set
            {
                if (Set(ref _tweaks, value))
                {
                    Raise("HasTweaks");
                    Raise("TweaksTabHeader");
                    Raise("CanRestoreAllTweaks");
                }
            }
        }

        ObservableCollection<BackupEntry> _backups = new ObservableCollection<BackupEntry>();
        public ObservableCollection<BackupEntry> Backups
        {
            get { return _backups; }
            private set
            {
                if (Set(ref _backups, value))
                {
                    Raise("HasBackups");
                    Raise("BackupsTabHeader");
                }
            }
        }

        BackupEntry _selectedBackup;
        public BackupEntry SelectedBackup
        {
            get { return _selectedBackup; }
            set { if (Set(ref _selectedBackup, value)) Raise("CanRestoreSelected"); }
        }

        string _issuesSummary = "Click Scan to check the 4 deterministic safe registry rules (all items start unchecked).";
        public string IssuesSummary { get { return _issuesSummary; } private set { Set(ref _issuesSummary, value); } }

        string _issuesEmptyHint = "No scan run yet. Click Scan to inspect orphaned uninstallers, broken startup entries, invalid App Paths, and dead user-app firewall rules.";
        public string IssuesEmptyHint { get { return _issuesEmptyHint; } private set { Set(ref _issuesEmptyHint, value); } }

        string _tweaksSummary = "Curated, reversible Windows 10/11 Explorer and Privacy tweaks. Every change creates an automatic .reg backup first.";
        public string TweaksSummary { get { return _tweaksSummary; } private set { Set(ref _tweaksSummary, value); } }

        string _backupsSummary = "Automatic UTF-16 LE .reg backups created before every Registry Hygiene cleanup or UX tweak.";
        public string BackupsSummary { get { return _backupsSummary; } private set { Set(ref _backupsSummary, value); } }

        public bool HasIssues { get { return Issues != null && Issues.Count > 0; } }
        public bool HasTweaks { get { return Tweaks != null && Tweaks.Count > 0; } }
        public bool HasBackups { get { return Backups != null && Backups.Count > 0; } }

        public int SelectedIssueCount { get { return Issues == null ? 0 : Issues.Count(i => i.IsChecked); } }
        public bool CanCleanSelected { get { return IsIdle && SelectedIssueCount > 0; } }
        public bool CanRestoreAllTweaks { get { return IsIdle && Tweaks != null && Tweaks.Any(t => t.IsApplied); } }
        public bool CanRestoreSelected { get { return IsIdle && SelectedBackup != null; } }

        public string IssuesTabHeader { get { return "Safe Registry Hygiene (" + (Issues != null ? Issues.Count : 0) + ")"; } }
        public string TweaksTabHeader { get { return "Windows UX Tweaks (" + (Tweaks != null ? Tweaks.Count : 0) + ")"; } }
        public string BackupsTabHeader { get { return "Backup & Undo Center (" + (Backups != null ? Backups.Count : 0) + ")"; } }

        public RelayCommand ScanIssuesCommand { get; private set; }
        public RelayCommand CleanSelectedCommand { get; private set; }
        public RelayCommand SelectAllIssuesCommand { get; private set; }
        public RelayCommand SelectNoneIssuesCommand { get; private set; }

        public RelayCommand RefreshTweaksCommand { get; private set; }
        public RelayCommand ToggleTweakCommand { get; private set; }
        public RelayCommand RestoreAllTweaksCommand { get; private set; }

        public RelayCommand RefreshBackupsCommand { get; private set; }
        public RelayCommand RestoreSelectedBackupCommand { get; private set; }
        public RelayCommand OpenBackupsFolderCommand { get; private set; }

        public RegistryViewModel(MainViewModel main) : base(main)
        {
            ScanIssuesCommand = new RelayCommand(() => { var t = ScanIssuesAsync(); }, () => IsIdle);
            CleanSelectedCommand = new RelayCommand(() => { var t = CleanSelectedAsync(); }, () => CanCleanSelected);
            SelectAllIssuesCommand = new RelayCommand(() => SetAllIssuesChecked(true), () => IsIdle && HasIssues);
            SelectNoneIssuesCommand = new RelayCommand(() => SetAllIssuesChecked(false), () => IsIdle && HasIssues);

            RefreshTweaksCommand = new RelayCommand(RefreshTweaks, () => IsIdle);
            ToggleTweakCommand = new RelayCommand(p => { var tw = p as UxTweak; if (tw != null) ToggleTweak(tw); }, p => IsIdle && p is UxTweak);
            RestoreAllTweaksCommand = new RelayCommand(RestoreAllTweaks, () => CanRestoreAllTweaks);

            RefreshBackupsCommand = new RelayCommand(ReloadBackups, () => IsIdle);
            RestoreSelectedBackupCommand = new RelayCommand(RestoreSelectedBackup, () => CanRestoreSelected);
            OpenBackupsFolderCommand = new RelayCommand(OpenBackupsFolder);

            LoadTweaks();
            ReloadBackups();
        }

        public Task ScanIssuesAsync()
        {
            return RunAsync("Scanning the 4 safe registry rules...", async (ct, prog) =>
            {
                var found = await Task.Run(() => SafeRegistryScanner.ScanAll(ct), ct);
                SetIssues(found);
                if (found.Count == 0)
                {
                    IssuesSummary = "Clean — 0 issues found across all 4 safe registry rules.";
                    IssuesEmptyHint = "No orphaned uninstallers, broken startup entries, invalid App Paths, or dead user-app firewall rules were detected.";
                }
                else
                {
                    IssuesSummary = string.Format(
                        "Found {0} reviewable item(s) across the 4 safe rules. Nothing is checked automatically — review carefully before cleaning.",
                        found.Count);
                    IssuesEmptyHint = "";
                }
                Status = IssuesSummary;
            });
        }

        public Task CleanSelectedAsync()
        {
            var selected = Issues.Where(i => i.IsChecked).ToList();
            if (selected.Count == 0) return Task.FromResult(0);

            string msg = string.Format(
                "Remove {0} selected registry item(s)?\n\n" +
                "An automatic UTF-16 LE .reg backup will be saved first to Backup & Undo Center. " +
                "If backup creation fails, nothing will be deleted.\n\n" +
                "Note: HKLM and Firewall entries require running as Administrator.",
                selected.Count);

            if (!Dialogs.Confirm("Clean Selected Registry Items", msg, "Backup & Clean", "Cancel"))
                return Task.FromResult(0);

            return RunAsync("Backing up and cleaning selected registry items...", async (ct, prog) =>
            {
                BackupEntry backup = null;
                int deleted = 0;
                List<string> errors = null;

                await Task.Run(() => SafeRegistryScanner.CleanSelected(selected, out backup, out deleted, out errors), ct);
                ReloadBackups();

                if (backup == null)
                {
                    string errText = (errors != null && errors.Count > 0) ? string.Join("\n", errors) : "Unknown backup error.";
                    IssuesSummary = "Cleanup aborted — backup failed; nothing was deleted.";
                    Status = IssuesSummary;
                    Dialogs.Info("Backup Failed", "Cleanup was aborted so no registry entries were changed.\n\n" + errText);
                    return;
                }

                // Rescan so the UI reflects the exact live registry state after deletion.
                var remaining = await Task.Run(() => SafeRegistryScanner.ScanAll(ct), ct);
                SetIssues(remaining);

                if (errors != null && errors.Count > 0)
                {
                    IssuesSummary = string.Format(
                        "Removed {0} item(s); {1} could not be removed. Backup saved: {2}",
                        deleted, errors.Count, Path.GetFileName(backup.RegPath));
                    Dialogs.Info("Completed with warnings", IssuesSummary + "\n\n" + string.Join("\n", errors.Take(12)));
                }
                else
                {
                    IssuesSummary = string.Format(
                        "Removed {0} item(s). Automatic backup saved: {1}",
                        deleted, Path.GetFileName(backup.RegPath));
                }

                if (remaining.Count == 0)
                    IssuesEmptyHint = "No remaining issues found across the 4 safe registry rules.";

                Status = IssuesSummary;
            });
        }

        void SetIssues(List<RegIssue> found)
        {
            if (_issues != null)
            {
                foreach (var old in _issues)
                    old.PropertyChanged -= OnIssuePropertyChanged;
            }

            var col = new ObservableCollection<RegIssue>(found ?? new List<RegIssue>());
            foreach (var item in col)
            {
                item.IsChecked = false;
                item.PropertyChanged += OnIssuePropertyChanged;
            }

            Issues = col;
            Raise("HasIssues");
            Raise("IssuesTabHeader");
            Raise("SelectedIssueCount");
            Raise("CanCleanSelected");
        }

        void OnIssuePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsChecked")
            {
                Raise("SelectedIssueCount");
                Raise("CanCleanSelected");
            }
        }

        void SetAllIssuesChecked(bool isChecked)
        {
            if (Issues == null) return;
            foreach (var item in Issues)
                item.IsChecked = isChecked;
            Raise("SelectedIssueCount");
            Raise("CanCleanSelected");
        }

        void LoadTweaks()
        {
            var list = UxTuner.LoadAll();
            Tweaks = new ObservableCollection<UxTweak>(list);
            UpdateTweaksSummary();
        }

        void RefreshTweaks()
        {
            UxTuner.RefreshAll(Tweaks);
            UpdateTweaksSummary();
            Status = TweaksSummary;
        }

        void ToggleTweak(UxTweak tweak)
        {
            if (tweak == null) return;
            bool enable = !tweak.IsApplied;
            string err;
            if (!UxTuner.Apply(tweak, enable, out err))
            {
                Dialogs.Info("Could not update tweak", tweak.Name + "\n\n" + (err ?? "Unknown error."));
                Status = "Failed to update " + tweak.Name + ": " + err;
                return;
            }

            ReloadBackups();
            UpdateTweaksSummary();
            string note = tweak.RequiresExplorerRestart ? " (Restart File Explorer or sign out if needed.)" : "";
            Status = (enable ? "Applied: " : "Restored default: ") + tweak.Name + note;
        }

        void RestoreAllTweaks()
        {
            int appliedCount = Tweaks.Count(t => t.IsApplied);
            if (appliedCount == 0) return;

            if (!Dialogs.Confirm(
                "Restore All Default UX Settings",
                string.Format("Restore {0} currently applied UX tweak(s) back to Windows defaults?\n\nA backup is saved automatically before each change.", appliedCount),
                "Restore Defaults",
                "Cancel"))
            {
                return;
            }

            int restored;
            List<string> errors;
            UxTuner.RestoreAllDefaults(Tweaks, out restored, out errors);
            ReloadBackups();
            UpdateTweaksSummary();

            if (errors.Count > 0)
            {
                Status = string.Format("Restored {0} tweak(s) with {1} error(s).", restored, errors.Count);
                Dialogs.Info("Completed with warnings", Status + "\n\n" + string.Join("\n", errors));
            }
            else
            {
                Status = string.Format("Restored {0} tweak(s) to Windows defaults.", restored);
            }
        }

        void UpdateTweaksSummary()
        {
            int applied = Tweaks == null ? 0 : Tweaks.Count(t => t.IsApplied);
            int total = Tweaks == null ? 0 : Tweaks.Count;
            TweaksSummary = string.Format(
                "{0} of {1} curated HKCU tweaks currently applied. Every toggle saves a .reg backup first; some changes need Explorer restart or sign-out.",
                applied, total);
            Raise("CanRestoreAllTweaks");
            Raise("TweaksTabHeader");
        }

        public void ReloadBackups()
        {
            var list = BackupCenter.LoadAll();
            Backups = new ObservableCollection<BackupEntry>(list);
            SelectedBackup = list.FirstOrDefault();
            int avail = list.Count(b => !b.Restored);
            BackupsSummary = list.Count == 0
                ? "No backups saved yet. Backups appear here automatically whenever you clean registry items or change a UX tweak."
                : string.Format("{0} backup(s) stored ({1} un-restored). Folder: {2}", list.Count, avail, BackupCenter.BackupsDir);
            Raise("HasBackups");
            Raise("BackupsTabHeader");
            Raise("CanRestoreSelected");
        }

        void RestoreSelectedBackup()
        {
            var entry = SelectedBackup;
            if (entry == null) return;

            string msg = string.Format(
                "Import this backup back into the Windows registry using reg.exe?\n\n" +
                "Category: {0}\n" +
                "Description: {1}\n" +
                "Keys: {2}\n" +
                "File: {3}",
                entry.Category,
                entry.Description,
                entry.KeySummary,
                Path.GetFileName(entry.RegPath ?? ""));

            if (!Dialogs.Confirm("Restore Registry Backup", msg, "Restore", "Cancel"))
                return;

            string err;
            if (!BackupCenter.Restore(entry, out err))
            {
                Dialogs.Info("Restore Failed", "Could not import backup:\n\n" + (err ?? "Unknown error.") + "\n\nHKLM or Firewall backups may require Administrator elevation.");
                Status = "Backup restore failed: " + err;
                return;
            }

            ReloadBackups();
            UxTuner.RefreshAll(Tweaks);
            UpdateTweaksSummary();
            Status = "Restored backup: " + entry.Description;
        }

        void OpenBackupsFolder()
        {
            Dialogs.Reveal(BackupCenter.BackupsDir);
        }
    }
}

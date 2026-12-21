using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TweakBench.Tools;

namespace TweakBench.App
{
    public sealed partial class StoragePage
    {
        string reviewKind;
        bool showReferences, showReport, olderGames, showLibrary, previewing;
        LensEntry[] library = Array.Empty<LensEntry>();
        readonly Dictionary<string, string> dependencyHits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static bool Ready(LensPlannedFile file) => string.IsNullOrEmpty(file.Reason);

        void Controls()
        {
            bool busy = job != null;
            bool preview = view == View.Cleanup && plan != null;
            inputs.IsEnabled = !busy && !Ctx.IsDemo && plan == null;
            UpdateStop();
            list.IsEnabled = !busy || view != View.Cleanup;
            options.Children.Clear();
            options.IsEnabled = !busy && !Ctx.IsDemo;
            directories.Visibility = Visible(view == View.Folders);
            old.Visibility = Visible(view == View.Folders || view == View.Largest);
            filter.IsEnabled = minimum.IsEnabled = !preview;
            minimum.Visibility = Visible(view != View.Issues);
            foreach (var tab in tabs) tab.IsEnabled = (plan == null && !Applying && !previewing) || tab == tabs[(int)View.Cleanup];
            switch (view)
            {
                case View.Folders:
                    hint.Text = "Expand with +. Bars show each item's share of its parent. Filters search expanded rows. Direct files load after scanning, up to the largest 5,000 per folder.";
                    break;
                case View.Largest:
                    hint.Text = "Largest 1,000 files per scan root by logical size, before filters. A modification date alone cannot tell you what is unused.";
                    break;
                case View.Types:
                    hint.Text = "File count and size by extension, across the scanned locations. Linked names can inflate fast estimates.";
                    break;
                case View.Review:
                    var kinds = new[] { "All findings" }.Concat(findings.Select(f => f.Kind).Distinct().OrderBy(k => k)).ToArray();
                    var pick = new ComboBox { ItemsSource = kinds, SelectedIndex = Math.Max(0, Array.IndexOf(kinds, reviewKind)), MinWidth = 190 };
                    pick.SelectionChanged += (s, e) => { reviewKind = pick.SelectedIndex > 0 ? (string)pick.SelectedItem : null; First(); };
                    options.Children.Add(Flow(pick, Ui.Button("Apps & games", () => tabs[(int)View.Apps].IsChecked = true, "Small"),
                        Ui.Button("Cleanup", () => tabs[(int)View.Cleanup].IsChecked = true, "Small")));
                    hint.Text = "Review groups rank by potential space on disk, or logical size in fast mode. Keep groups come last. Each file counts in one group. Sizes are upper bounds, not promised savings." +
                        (scanning ? "" : Limits());
                    break;
                case View.Apps:
                    var sort = new CheckBox { Content = "Oldest known Steam play first", IsChecked = olderGames };
                    sort.Click += (s, e) => { olderGames = sort.IsChecked == true; First(); };
                    options.Children.Add(Flow(Ui.Button(apps == null ? "Load apps" : "Refresh apps", ReadApps, "Small"),
                        Ui.Button("Installed apps", () => Shell("ms-settings:appsfeatures"), "Small"), sort));
                    hint.Text = "All drives. Reads Windows, Steam and Epic records and current processes. Sizes can overlap. Explorer activity is a clue, not proof of use. The Steam filter hides unknown dates.";
                    break;
                case View.Checks:
                    var hash = Ui.Button("Check duplicates", () => Check(false), "Small");
                    var refs = Ui.Button("Check references…", () => Check(true), "Small");
                    hash.IsEnabled = refs.IsEnabled = scans.Length > 0 && !scanning;
                    var checkRows = Flow(hash, refs);
                    if (!showLibrary) checkRows.Children.Add(Ui.Button("Models & captures", () => { showLibrary = true; ResetFilters(); }, "Link"));
                    if (duplicates != null && (showLibrary || showReferences))
                        checkRows.Children.Add(Ui.Button("Show duplicates", () => { showReferences = showLibrary = false; ResetFilters(); }, "Link"));
                    if (references != null && (showLibrary || !showReferences))
                        checkRows.Children.Add(Ui.Button("Show references", () => { showLibrary = false; showReferences = true; ResetFilters(); }, "Link"));
                    foreach (FrameworkElement control in checkRows.Children) control.Margin = new Thickness(0, 0, 10, 6);
                    options.Children.Add(checkRows);
                    var result = showLibrary ? null : showReferences ? references : duplicates;
                    hint.Text = "Compare equal-size models and other eligible files of 100 MB or more by full hash. Choose local databases or settings to look for model and capture names. Missing matches cannot rule out dependencies." + (scanning ? "" : Limits());
                    if (showLibrary && !scanning) hint.Text += "\n" + Files(library.Length) + " indexed for reference checks. All are review only.";
                    if (result != null)
                    {
                        string summary = showReferences ? result.Matches.Count + " potential references" :
                            result.Matches.Select(m => m.Evidence).Distinct().Count() + " identical sets, " + Files(result.Matches.Count);
                        if (!showReferences && result.Matches.Count > 0)
                        {
                            long extra = result.Matches.Sum(m => m.Allocated);
                            foreach (var group in result.Matches.GroupBy(m => m.Evidence)) extra -= group.Max(m => m.Allocated);
                            summary += "   ·   " + Size(extra) + " in extra copies if you keep the largest on disk in each set. Check all app paths first";
                        }
                        hint.Text += "\n" + summary + "   ·   " + Files(result.Checked) + " checked   ·   " + Size(result.ReadBytes) + " read   ·   " + result.Skipped + " skipped. See Issues.";
                    }
                    break;
                case View.Cleanup:
                    CleanupControls();
                    break;
                case View.Issues:
                    hint.Text = "Skipped items, access problems and incomplete evidence. Up to 1,000 scan details per root and 1,000 per content check." + (scanning ? "" : Limits());
                    break;
            }
        }

        string Limits()
        {
            string extra = "";
            if (review.Linked > 0) extra += " Linked names excluded from review: " + review.Linked.ToString("N0") + ".";
            if (review.OmittedGroups + review.OmittedActions + review.OmittedReferences + review.OmittedHashes > 0)
                extra += " Limits reached. Omitted " + review.OmittedGroups + " file classifications, " + review.OmittedActions +
                    " cleanup choices, " + review.OmittedReferences + " reference candidates and " + review.OmittedHashes + " hash candidates. Scan a smaller folder.";
            return extra;
        }

        void ReadApps()
        {
            LensApp[] results = null;
            var notes = new List<string>();
            Run("Reading app records", token => results = LensApps.Read(token, notes.Add), () =>
            {
                apps = results;
                warnings.AddRange(notes);
                progress.Text = apps.Length.ToString("N0") + " app records loaded." + (notes.Count > 0 ? " Coverage incomplete. See Issues." : "");
                First();
            });
        }

        void Check(bool refs)
        {
            if (Ctx.IsDemo || job != null) return;
            string[] files = null;
            if (refs)
            {
                var select = new OpenFileDialog
                {
                    Title = "Select local index files to search for capture and model names",
                    Filter = "Databases and settings|*.db;*.sqlite;*.sqlite3;*.db-wal;*.sqlite-wal;*.json;*.yaml;*.yml;*.csv;*.ini;*.xml;*.toml;*.txt|All files|*.*",
                    Multiselect = true, DereferenceLinks = false, AddExtension = false
                };
                if (select.ShowDialog(Ctx.Window) != true) return;
                files = select.FileNames;
            }
            var result = new LensEvidence();
            Run(refs ? "Checking references" : "Checking full SHA-256", token =>
            {
                if (refs) result.CheckReferences(review.ReferenceCandidates, files, token, s => activity = s);
                else result.FindDuplicates(review.HashCandidates, token, s => activity = s);
            }, () =>
            {
                showLibrary = false;
                showReferences = refs;
                if (refs)
                {
                    references = result;
                    dependencyHits.Clear();
                    foreach (var m in result.Matches) dependencyHits[m.File.Path] = m.Evidence;
                }
                else duplicates = result;
                warnings.AddRange(result.Problems);
                ResetFilters();
            });
        }

        void CleanupControls()
        {
            if (showReport && report != null)
            {
                options.Children.Add(Flow(Ui.Button("Copy report with paths", CopyReport, "Small"),
                    Ui.Button("Back to candidates", () => { showReport = false; ResetFilters(); }, "Small")));
                hint.Text = report.Summary();
                return;
            }
            if (plan != null)
            {
                var valid = plan.Files.Where(Ready).ToArray();
                var apply = Ui.Button("Remove permanently…", ConfirmRemoval, "Danger");
                apply.IsEnabled = valid.Length > 0;
                options.Children.Add(Flow(Ui.Button("Back to selection", () => { plan = null; Controls(); First(); }, "Small"), apply));
                hint.Text = "Preview   ·   " + valid.Length + " files to remove   ·   " + Size(valid.Sum(f => f.Bytes)) + " logical   ·   " +
                    Size(valid.Sum(f => f.Allocated)) + " allocated   ·   " + (plan.Files.Length - valid.Length) +
                    " skipped. Check every path below. Nothing goes to the Recycle Bin. No undo.";
                return;
            }
            var preview = Ui.Button("Preview selection", Preview, "Small");
            preview.IsEnabled = selected.Count > 0 && !partial && !scanning;
            var clear = Ui.Button("Clear selection", () => { selected.Clear(); First(); Controls(); }, "Small");
            var row = Flow(preview, clear, Ui.Text(selected.Count.ToString("N0") + " selected across all pages  ·  " + Size(selected.Sum(f => f.Bytes)), "Text", true, 12.5));
            if (report != null) row.Children.Add(Ui.Button("Last report", () => { showReport = true; ResetFilters(); }, "Link"));
            options.Children.Add(row);
            hint.Text = partial ? "Partial results. Rescan to completion before cleanup." :
                "Only per-user npm cache blobs and Windows crash dumps on local NTFS qualify. Preview reads selected files and checks identity, access, content and a 24-hour minimum age. Stop npm first. Keep diagnostics you still need." +
                (scanning ? "" : Limits());
        }

        bool WrongUser()
        {
            string message = Ctx.Engine?.WrongUserReason;
            if (string.IsNullOrEmpty(message))
            {
                if (LensCleanup.SameSessionUser()) return false;
                message = "Could not verify the signed-in account. Reopen Tweak Bench as the Windows desktop user before cleanup.";
            }
            Error(message);
            return true;
        }

        void Preview()
        {
            if (Ctx.IsDemo || job != null || partial || scanning || selected.Count == 0 || WrongUser()) return;
            var paths = selected.Select(f => f.Path).OrderBy(p => p).ToArray();
            LensPlan pending = null;
            previewing = true;
            Run("Verifying selected files", token => pending = LensCleanup.Preview(paths, token), () =>
            {
                plan = pending;
                ResetFilters();
            });
        }

        void ConfirmRemoval()
        {
            if (Ctx.IsDemo || job != null || plan == null || WrongUser()) return;
            var verified = plan.Files.Where(Ready).ToArray();
            if (verified.Length == 0 || !Ui.Confirm(Ctx.Window,
                "Permanently remove " + verified.Length.ToString("N0") + " verified files from this preview (" +
                Size(verified.Sum(f => f.Allocated)) + " allocated)?\n\nThis bypasses the Recycle Bin and cannot be undone. Crash diagnostics will be lost. npm may need to download packages again. Stop all npm tasks before continuing.\n\nChanged or unsafe files will be skipped.",
                "Storage Lens • Permanent removal")) return;
            if (WrongUser()) return;
            if (Ctx.UpdatePending) { Error("Wait for the app update to finish."); return; }
            var approved = plan;
            LensReport result = null;
            Applying = true;
            Run("Removing selected files", token => result = LensCleanup.Apply(approved, token), () =>
            {
                report = result;
                showReport = true;
                plan = null;
                selected.Clear();
                // Retire all stale results, including cached folder and duplicate lists.
                CancelListing(); expanded.Clear(); listings.Clear();
                library = Array.Empty<LensEntry>(); dependencyHits.Clear(); showLibrary = true;
                scans = Array.Empty<LensScan>(); findings = Array.Empty<LensFinding>(); candidates = Array.Empty<LensEntry>();
                review = new LensReview();
                references = duplicates = null;
                totals.Text = "Cleanup finished. Rescan to refresh folder totals and review more files.";
                RefreshDrives();
                First();
            });
        }

        void CopyReport()
        {
            Ui.CopyText(report.Summary() + "\n\n" + string.Join("\n", report.Files.Select(f =>
                f.Status + "   " + f.Path + "   " + Size(f.Bytes) + " logical   " + Size(f.Allocated) + " on disk   " + f.Reason)));
            Ctx.SetStatus("Storage report copied, including local file paths.");
        }
    }
}

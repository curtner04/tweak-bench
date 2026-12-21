using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TweakBench.Tools;

namespace TweakBench.App
{
    public sealed partial class StoragePage
    {
        sealed class Row
        {
            public string Title { get; set; }
            public string Subtitle { get; set; }
            public string PathText { get; set; }
            public string Reason { get; set; }
            public string Size { get; set; }
            public string Disk { get; set; }
            public string Arrow { get; set; }
            public string ActionLabel { get; set; }
            public double Fraction { get; set; }
            public Thickness Indent { get; set; }
            public bool Directory, Blocked;
            public LensEntry Folder, Choice;
            public long Bytes;
            public Action Action;
            public StoragePage Page;
            public Visibility PathVisible => Visible(!string.IsNullOrEmpty(PathText));
            public Visibility OpenVisible => Visible(!Blocked && PathVisible == Visibility.Visible);
            public Visibility ExpandVisible => Visible(Folder != null);
            public Visibility BarVisible => Visible(Fraction > 0);
            public Visibility CheckVisible => Visible(Choice != null);
            public Visibility ActionVisible => Visible(Action != null);
            public bool Chosen
            {
                get => Choice != null && Page.selected.Contains(Choice);
                set
                {
                    if (Choice == null || Page.job != null || Page.plan != null) return;
                    if (value) Page.selected.Add(Choice);
                    else Page.selected.Remove(Choice);
                    Page.Controls();
                }
            }
        }

        void RowClick(object sender, RoutedEventArgs args)
        {
            if (!(args.OriginalSource is Button button) || !(button.DataContext is Row row)) return;
            switch (button.Tag as string)
            {
                case "open": Open(row); break;
                case "copy": Ui.CopyText(row.PathText); Ctx.SetStatus("Path copied."); break;
                case "expand": Toggle(row.Folder); break;
                case "action": row.Action?.Invoke(); break;
            }
        }

        void Toggle(LensEntry folder)
        {
            if (folder == null) return;
            if (!expanded.Remove(folder))
            {
                expanded.Add(folder);
                if (!scanning) LoadFiles(folder);
            }
            else listings.Remove(folder);
            Render();
        }

        void LoadFiles(LensEntry folder)
        {
            if (folder.Skipped || listings.ContainsKey(folder) || !loading.Add(folder)) return;
            UpdateStop();
            var root = folder;
            while (root.Parent != null) root = root.Parent;
            var owner = scans.First(t => t.Root == root);
            var token = browse.Token;
            LensEntry[] rows = null;
            Ctx.RunInBackground("Listing storage files", () => rows = owner.ListFiles(folder, token), () =>
            {
                if (token.IsCancellationRequested) return;
                loading.Remove(folder);
                UpdateStop();
                if (expanded.Contains(folder)) listings[folder] = rows;
                if (view == View.Folders) Render();
            }, ex =>
            {
                if (token.IsCancellationRequested) return;
                loading.Remove(folder);
                UpdateStop();
                lock (warnings) warnings.Add(folder.Path + " — " + ex.Message);
                Error(ex.Message);
                UpdateTotals();
                Render();
            });
        }

        static Row Sized(string title, string subtitle, string path, long bytes, long allocated, string reason)
        {
            return new Row { Title = title, Subtitle = subtitle, PathText = path, Size = Size(bytes), Bytes = bytes,
                Disk = allocated < 0 ? "" : Size(allocated) + " on disk", Reason = reason };
        }

        Row Entry(LensEntry item, int depth = 0)
        {
            bool folder = item.IsDirectory;
            string sub = folder ? Files(item.Files) + (item.Issues == 0 ? "" : "   ·   " + item.Issues + " issues") : item.Path;
            if (item.Skipped) sub = item.Note;
            if (loading.Contains(item)) sub += "   ·   Reading files…";
            bool capped = listings.TryGetValue(item, out var files) && files.Length == LensScan.ListLimit;
            if (capped) sub += "   ·   Top 5,000 direct files only";
            string why = item.Note ?? (folder ? "Folder totals include subfolders. A folder is never a cleanup target." :
                "Last modified " + Date(item.ModifiedUtc) + ". This date does not establish when a person or app last used the file.");
            var row = Sized(item.Parent == null && folder ? item.Path : item.Name, sub, item.Path, item.Bytes, item.Allocated, why);
            if (!folder && dependencyHits.TryGetValue(item.Path, out string source))
            {
                row.Title = "Possible reference   ·   " + row.Title;
                row.Reason = "Keep until verified. Name found in " + source + ". " + row.Reason;
            }
            row.Directory = folder;
            row.Blocked = item.Skipped;
            if (item.Skipped) row.Size = "Skipped";
            if (folder && !item.Skipped)
            {
                row.Folder = item;
                row.Arrow = expanded.Contains(item) ? "−" : "+";
                row.ActionLabel = "Scan this folder";
                row.Action = () => { if (job == null) { SetPath(item.Path); Start(); } };
            }
            row.Indent = new Thickness(Math.Min(depth, 8) * 16, 0, 0, 0);
            row.Fraction = item.Parent == null ? 0 : Math.Min(1, (double)item.Bytes / Math.Max(1, item.Parent.Bytes));
            return row;
        }

        IEnumerable<Row> Tree()
        {
            // Iterative traversal keeps deep directories from exhausting the UI thread stack.
            var stack = new Stack<KeyValuePair<LensEntry, int>>();
            foreach (var t in scans.Reverse()) stack.Push(new KeyValuePair<LensEntry, int>(t.Root, 0));
            while (stack.Count > 0)
            {
                var pair = stack.Pop();
                var item = pair.Key;
                if (!item.IsDirectory && (directories.IsChecked == true || !Age(item))) continue;
                yield return Entry(item, pair.Value);
                if (!item.IsDirectory || !expanded.Contains(item)) continue;
                IEnumerable<LensEntry> children = item.Folders();
                if (directories.IsChecked != true && listings.TryGetValue(item, out var files)) children = children.Concat(files);
                foreach (var child in children.OrderBy(x => x.Bytes).ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase))
                    stack.Push(new KeyValuePair<LensEntry, int>(child, pair.Value + 1));
            }
        }

        bool Age(LensEntry f) => old.IsChecked != true ||
            (f.ModifiedUtc != DateTime.MinValue && f.ModifiedUtc < DateTime.UtcNow.AddDays(-90));

        Row Finding(LensFinding g)
        {
            string owner = string.IsNullOrEmpty(g.Owner) ? "" : apps == null ? " Load Apps & games to compare installed names." :
                " " + LensReview.Ownership(g, apps);
            var row = Sized((g.Protected ? "Keep   ·   " : "Review   ·   ") + g.Kind + "   ·   " + Files(g.Count),
                g.Path, g.Path, g.Bytes, g.UnknownAllocation ? -1 : g.Allocated, g.Reason + owner +
                "\nNewest modification " + Date(g.Newest) + "   ·   Example file   " + g.Example);
            row.Directory = true;
            if (g.Kind == "Cleanup candidates")
            {
                row.ActionLabel = "Select files";
                row.Action = () => tabs[(int)View.Cleanup].IsChecked = true;
            }
            else if (g.Kind.Contains("capture") || g.Kind.Contains("crops") || g.Kind.Contains("Captures") || g.Kind == "Model library")
            {
                row.ActionLabel = "Check dependencies";
                row.Action = () => tabs[(int)View.Checks].IsChecked = true;
            }
            else
            {
                row.ActionLabel = "Inspect contents";
                row.Action = () => FocusFolder(g.Path);
            }
            return row;
        }

        void FocusFolder(string path)
        {
            var node = scans.Select(s => s.Root).FirstOrDefault(root => Under(path, root.Path));
            if (node == null) return;
            expanded.Clear(); listings.Clear();
            while (node != null)
            {
                expanded.Add(node);
                if (node.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) break;
                node = node.Folders().FirstOrDefault(d => Under(path, d.Path));
            }
            if (node == null) { Error("Folder could not be found. Rescan this location."); return; }
            LoadFiles(node);
            tabs[(int)View.Folders].IsChecked = true;
            int i = Tree().TakeWhile(r => r.Folder != node).Count();
            page = i / PageSize;
            Render();
            var found = list.Items.OfType<Row>().FirstOrDefault(r => r.Folder == node);
            if (found != null) { list.SelectedItem = found; list.ScrollIntoView(found); }
        }

        static bool Under(string path, string folder) => path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        Row App(LensApp a)
        {
            var row = Sized(a.Name + (a.Running ? "   ·   Process in folder" : ""), a.Source + "   ·   " + a.Activity, a.Path, a.Bytes, -1,
                a.Manage + " " + a.Activity + ". " + a.SizeSource + ". " + (string.IsNullOrEmpty(a.Path) ? "Install path unavailable. " : "") +
                "Check saves and shared components before uninstalling.");
            row.Directory = true;
            row.Disk = a.Bytes < 0 ? "" : "reported";
            // A Steam details URI only opens the library entry. No uninstall command is ever used.
            bool steam = a.Source == "Steam" && a.SteamId.Length > 0 && a.SteamId.All(c => c >= '0' && c <= '9');
            row.ActionLabel = steam ? "Steam library" : "Installed apps";
            row.Action = () => Shell(steam ? "steam://nav/games/details/" + a.SteamId : "ms-settings:appsfeatures");
            return row;
        }

        IEnumerable<Row> Rows()
        {
            switch (view)
            {
                case View.Folders: return Tree();
                case View.Largest:
                    return scans.SelectMany(s => s.Largest()).Where(Age).OrderByDescending(f => f.Bytes).Select(f => Entry(f));
                case View.Types:
                    return scans.SelectMany(s => s.Types()).GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(g => Sized(g.Key, Files(g.Sum(t => t.Files)), null,
                            g.Sum(t => t.Bytes), g.Any(t => t.Allocated < 0) ? -1 : g.Sum(t => t.Allocated),
                            "Combined across scanned folders. An extension cannot establish whether files are still needed."))
                        .OrderByDescending(row => row.Bytes);
                case View.Apps:
                    var installed = apps ?? Array.Empty<LensApp>();
                    return (olderGames ? installed.Where(a => a.LastPlayedUtc.HasValue).OrderBy(a => a.LastPlayedUtc) : installed.AsEnumerable()).Select(App);
                case View.Review:
                    return findings.Where(g => reviewKind == null || g.Kind == reviewKind).Select(Finding);
                case View.Checks:
                    if (showLibrary)
                        return library.Select(f =>
                        {
                            var row = Entry(f);
                            row.Title = f.ReviewKind + "   ·   " + row.Title;
                            if (!dependencyHits.ContainsKey(f.Path))
                                row.Reason = (references == null ? "References unchecked. " : "No name match in the checked data. ") +
                                    "Dependencies remain unknown. " + row.Reason;
                            return row;
                        });
                    var evidence = showReferences ? references : duplicates;
                    if (evidence == null) break;
                    return evidence.Matches.OrderByDescending(m => m.File.Bytes).ThenBy(m => m.Evidence).Select(m =>
                        Sized((showReferences ? "Possible reference   ·   " : m.Copies + " equal files   ·   ") + m.File.Name, m.File.Path,
                            m.File.Path, m.File.Bytes, m.Allocated, showReferences ?
                                "Name found in " + m.Evidence + ". Keep until the owner verifies it. A stale entry or a different file with the same name can also match." :
                                "Full SHA-256   " + m.Evidence + "\nKeep both paths until all dependent applications are reconfigured and tested."));
                case View.Cleanup:
                    if (showReport && report != null)
                        return report.Files.Select(f => Sized(f.Status + "   ·   " + Path.GetFileName(f.Path), f.Path, f.Path, f.Bytes, f.Allocated, f.Reason));
                    if (plan != null)
                        return plan.Files.Select(f => Sized((Ready(f) ? "Remove permanently" : "Skip") + "   ·   " + Path.GetFileName(f.Path), f.Path, f.Path,
                            f.Bytes, f.Allocated, Ready(f) ? "Verified at preview. The file is checked again immediately before removal." : f.Reason));
                    return candidates.Select(f =>
                    {
                        var row = Entry(f);
                        row.Choice = f;
                        row.Page = this;
                        row.Title = (f.Name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) ? "Crash dump" : "npm cache") + "   ·   " + f.Name;
                        return row;
                    });
                case View.Issues:
                    lock (warnings) return warnings.Concat(scans.SelectMany(t => t.Problems())).ToArray()
                        .Select(issue => new Row { Title = issue, Reason = issue, Subtitle = "Details" });
            }
            return Enumerable.Empty<Row>();
        }

        void Render()
        {
            string term = filter.Text.Trim();
            long min = new[] { 0L, 10L << 20, 100L << 20, 1L << 30 }[Math.Max(0, minimum.SelectedIndex)];
            var before = list.SelectedItem as Row;
            var rows = Rows().Where(r => (min == 0 || r.Bytes >= min) && (term.Length == 0 ||
                (r.Title + " " + r.Subtitle + " " + r.PathText).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                .Skip(page * PageSize).Take(PageSize + 1).ToArray();
            if (rows.Length == 0 && page > 0) { page = 0; Render(); return; }
            previous.IsEnabled = page > 0;
            next.IsEnabled = rows.Length > PageSize;
            previous.Visibility = next.Visibility = Visible(page > 0 || next.IsEnabled);
            count.Text = rows.Length == 0 ? EmptyText() : (page * PageSize + 1).ToString("N0") + " – " +
                (page * PageSize + Math.Min(rows.Length, PageSize)).ToString("N0") + (next.IsEnabled ? "   ·   More results" : "   ·   Select a row for details");
            list.ItemsSource = rows.Take(PageSize).ToArray();
            list.Visibility = Visible(rows.Length > 0);
            if (before != null) list.SelectedItem = list.Items.OfType<Row>().FirstOrDefault(r => r.PathText == before.PathText && r.Title == before.Title);
        }

        string EmptyText()
        {
            if (view == View.Apps) return apps == null ? "Choose Load apps to check this PC." : "No app records match these filters.";
            if (view == View.Issues) return "No matching issues.";
            if (view == View.Cleanup && showReport) return "No report rows match these filters.";
            if (scans.Length == 0) return "Scan a location to get started.";
            if (scanning) return "Scan in progress…";
            if (view == View.Cleanup && candidates.Length == 0) return "No supported cleanup files. See Review for other options.";
            if (view == View.Checks) return "No matches shown. Other dependencies may still exist.";
            return "No matching rows. Try Reset or scan another folder.";
        }
    }
}

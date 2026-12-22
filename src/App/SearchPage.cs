using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TweakBench.Core;

namespace TweakBench.App
{
    /// <summary>Search results across every category, shown with the same cards as the category pages.</summary>
    public sealed class SearchPage : PageBase
    {
        const int MaxResults = 60;
        readonly TweakModel model;
        readonly List<TweakCard> cards = new List<TweakCard>();
        StackPanel list;
        string query = "";
        int found, hiddenAdvanced;
        bool offerNotifications, offerStorage, offerBoard;

        public SearchPage(UiContext ctx, TweakModel model) : base(ctx) { this.model = model; }

        public override string Id { get { return "search"; } }
        public override string Title { get { return "Search results"; } }
        public override string Glyph { get { return Icons.Search; } }
        public override string Subtitle
        {
            get
            {
                if (string.IsNullOrWhiteSpace(query)) return "Type in the search box to find a tweak by what it does.";
                if (found == 0 && offerStorage) return "Open Storage Lens to see what is taking up space.";
                if (found == 0 && offerBoard) return "Open Motherboard to see what is in each slot.";
                if (found == 0 && offerNotifications) return "Notification pop-ups can be moved on the System & desktop page.";
                if (found == 0) return "No tweak matches \"" + query.Trim() + "\".";
                return found + (found == 1 ? " tweak matches" : " tweaks match") + " \"" + query.Trim() + "\".";
            }
        }

        protected override FrameworkElement Build()
        {
            list = new StackPanel();
            model.Changed += Refresh;
            Search(query);
            return list;
        }

        /// <summary>Shows the tweaks that match every word of <paramref name="text"/> (title, summary, why, keywords, category).</summary>
        public void Search(string text)
        {
            query = text ?? "";
            if (list == null) return;
            string[] words = query.ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var matches = new List<Tweak>();
            hiddenAdvanced = 0;
            if (words.Length > 0)
            {
                int index = 0;
                var ranked = new List<KeyValuePair<int, Tweak>>();
                foreach (Tweak t in Catalog.All)
                {
                    index++;
                    Category c = Catalog.FindCategory(t.Category);
                    string title = (t.Title ?? "").ToLowerInvariant();
                    string haystack = title + " " + (t.Summary ?? "").ToLowerInvariant() + " " + (t.Why ?? "").ToLowerInvariant() + " " + (t.OffMeans ?? "").ToLowerInvariant() + " "
                        + string.Join(" ", t.Keywords ?? new string[0]).ToLowerInvariant() + " " + (c == null ? "" : c.Title.ToLowerInvariant()) + " " + t.Id.Replace('-', ' ').Replace('.', ' ');
                    if (!words.All(w => haystack.Contains(w))) continue;
                    if (t.Risk == Risk.Advanced && !Ctx.Settings.ShowAdvanced) { hiddenAdvanced++; continue; }
                    int rank = words.All(w => title.Contains(w)) ? 0 : 1;
                    ranked.Add(new KeyValuePair<int, Tweak>(rank * 100000 + index, t));
                }
                matches = ranked.OrderBy(r => r.Key).Select(r => r.Value).ToList();
            }
            found = matches.Count;
            // Moving notification pop-ups is a panel, not a tweak, so it is offered as its own result.
            offerNotifications = words.Length > 0 && words.All(w => NotificationPanel.SearchWords.Any(k => k.Contains(w)))
                && words.Any(w => w.Length >= 4 && new[] { "notification", "pop-up", "popup", "toast", "banner", "alert" }.Any(k => k.Contains(w) || k == w.TrimEnd('s')));

            const string storage = "storage lens disk drives space cleanup clean up temp files folders size largest games steam epic duplicates caches screenshots models uninstall";
            offerStorage = words.Any(w => w.Length >= 3) && words.All(storage.Contains);
            const string board = "motherboard map board slots sockets rear back usb ports speed free empty m.2 nvme ssd pcie lanes memory ram dimm add new drive upgrade";
            offerBoard = words.Any(w => w.Length >= 3) && words.All(board.Contains);
            list.Children.Clear();
            if (offerStorage)
            {
                var open = Ui.Button("Open Storage Lens", () => Ctx.Navigate("storage"), "Small");
                open.HorizontalAlignment = HorizontalAlignment.Left;
                list.Children.Add(Ui.Card(Ui.Stack(8, Ui.Text("Storage Lens", "Text", true, 14),
                    Ui.Para("Find large folders, check game activity and review cleanup options."), open)));
            }
            if (offerBoard)
            {
                var open = Ui.Button("Open Motherboard", () => Ctx.Navigate("motherboard"), "Small");
                open.HorizontalAlignment = HorizontalAlignment.Left;
                list.Children.Add(Ui.Card(Ui.Stack(8, Ui.Text("Motherboard", "Text", true, 14),
                    Ui.Para("See what is in each slot, and what a new drive would do."), open)));
            }
            cards.Clear();
            if (offerNotifications) list.Children.Add(NotificationResult());
            foreach (Tweak t in matches.Take(MaxResults))
            {
                var card = new TweakCard(Ctx, model, t, true);
                cards.Add(card);
                list.Children.Add(card.Root);
            }
            if (found > MaxResults)
                list.Children.Add(Ui.Para("Showing the first " + MaxResults + " matches. Add a word to narrow the search.", "Muted", 12.5));
            if (hiddenAdvanced > 0)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 0) };
                row.Children.Add(Ui.Text(hiddenAdvanced + (hiddenAdvanced == 1 ? " advanced match is hidden." : " advanced matches are hidden."), "Muted"));
                var show = Ui.Button("Show them", () => { Ctx.Settings.ShowAdvanced = true; Ctx.SaveSettings(); model.Notify(); }, "Link");
                show.Margin = new Thickness(6, 0, 0, 0);
                row.Children.Add(show);
                list.Children.Add(row);
            }
            if (!offerStorage && found == 0 && words.Length > 0 && hiddenAdvanced == 0 && !offerNotifications)
                list.Children.Add(Ui.Note("Try a shorter or different word, for example \"restart\", \"ads\", \"taskbar\" or \"dns\".", "Info"));
        }

        FrameworkElement NotificationResult()
        {
            var text = new StackPanel();
            text.Children.Add(Ui.Text("Notification pop-ups", "Text", true, 14));
            var blurb = Ui.Para("Move Windows notification pop-ups to any spot on any screen, instead of the bottom-right corner, so they stay out of your way.", "Muted", 12.5);
            blurb.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(blurb);
            var open = Ui.Button("Open System & desktop", () => Ctx.Navigate("system"), "Small");
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.Margin = new Thickness(0, 10, 0, 0);
            text.Children.Add(open);
            var card = Ui.Card(text);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        void Refresh()
        {
            if (list == null) return;
            if (hiddenAdvanced > 0 && Ctx.Settings.ShowAdvanced) { Search(query); return; }
            foreach (TweakCard c in cards) c.Update();
        }

        public override void Shown() { Refresh(); }
        public override void TweaksChanged() { Refresh(); }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ReadyLauncher
{
    /// <summary>
    /// Settings as one page: its sections are cards that scroll on the right, and beside them is a list of the sections
    /// (with the parts of the longer ones under them) that follows the scrolling and goes to the one clicked, under a
    /// search box that finds a setting by the words on it, in its description or in its choices. (Ready Radio's layout.)
    /// </summary>
    internal partial class SettingsWindow
    {
        /// <summary>The list beside the cards, and the room the cards need beside it: narrower, the list makes way.</summary>
        const double IndexWidth = 196, CardsRoom = 700;

        /// <summary>How far into the page a section's title has to be scrolled to count as the one showing.</summary>
        const double ShowingFrom = 24;

        /// <summary>The Tag of a part's title (see <see cref="AddPart"/>).</summary>
        internal const string PartTag = "part";

        // The cards, one for each section, in order, with their titles and pages
        readonly List<Border> cards = new List<Border>();
        readonly List<string> cardNames = new List<string>();
        readonly List<TextBlock> cardTitles = new List<TextBlock>();
        readonly List<UIElement> cardPages = new List<UIElement>();

        Grid body;
        ColumnDefinition indexColumn;
        DockPanel indexPanel;
        StackPanel cardStack;
        ScrollViewer scroller;
        TextBox searchBox;
        TextBlock searchHint, noResults;
        Button clearSearch;
        ListBox index;

        /// <summary>The sections and their parts, in order.</summary>
        readonly List<IndexEntry> sections = new List<IndexEntry>();

        /// <summary>
        /// The section last chosen in the list, and where that scrolled to: it stays chosen while the page is still there,
        /// even for a short section near the end that can't scroll up to the top.
        /// </summary>
        IndexEntry goal;
        double goalOffset;

        /// <summary>The list's selection is being set to follow the page, not chosen.</summary>
        bool syncing;

        /// <summary>Something to scroll to once the page is showing, and how far below the top to put it.</summary>
        FrameworkElement pendingShow;
        double pendingRoom;

        AdornerLayer flashLayer;
        Adorner flash;

        /// <summary>A line in the list: a section, a part of one, or a setting the search found.</summary>
        sealed class IndexEntry
        {
            public string Title, Hint, Tip;
            public bool IsPart;     // a part of a section, listed under it
            public bool IsResult;   // a setting the search found: going to it lights it up for a moment
            public FrameworkElement Target;   // what the page scrolls to
            public FrameworkElement[] Flash;  // what lights up
        }

        /// <summary>The page: the list and its search box on the left, the cards on the right.</summary>
        UIElement BuildBody()
        {
            cardStack = new StackPanel { Margin = new Thickness(0, 0, 6, 12), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
            // An adorner layer of its own, so a setting lit up scrolls with the page and stays inside it
            scroller = Scrolling(new AdornerDecorator { Child = cardStack });
            scroller.ScrollChanged += delegate { SyncIndex(); };

            // The search box: a magnifier, the hint while it's empty, and a button that clears it
            searchBox = new TextBox
            {
                Height = 32, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(28, 0, 28, 0),
                ToolTip = "Type a word or two to find a setting (Ctrl+F). Enter goes to the first one found, the arrow keys go through them, and Esc clears the search."
            };
            AutomationProperties.SetName(searchBox, "Find a setting");
            searchBox.TextChanged += delegate { SearchChanged(); };
            searchBox.PreviewKeyDown += SearchKey;
            var glass = new TextBlock { Text = "", FontFamily = TileView.IconFont, FontSize = 13, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            glass.SetResourceReference(TextBlock.ForegroundProperty, "T.TextMuted");
            searchHint = new TextBlock { Text = "Find a setting", Margin = new Thickness(31, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            searchHint.SetResourceReference(TextBlock.ForegroundProperty, "T.TextMuted");
            clearSearch = new Button
            {
                Content = new TextBlock { Text = "", FontFamily = TileView.IconFont, FontSize = 10 },
                Width = 26, Height = 26, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 3, 0),
                Visibility = Visibility.Collapsed, ToolTip = "Clear the search (Esc)", IsTabStop = false
            };
            clearSearch.SetResourceReference(StyleProperty, "SetIconButton");
            AutomationProperties.SetName(clearSearch, "Clear the search");
            clearSearch.Click += delegate { searchBox.Clear(); searchBox.Focus(); };
            var search = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            search.Children.Add(searchBox);
            search.Children.Add(glass);
            search.Children.Add(searchHint);
            search.Children.Add(clearSearch);

            noResults = new TextBlock
            {
                Text = "No setting has those words. Try fewer words, or others.", FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 2, 0, 0), Visibility = Visibility.Collapsed
            };
            noResults.SetResourceReference(TextBlock.ForegroundProperty, "T.TextMuted");

            index = new ListBox();
            index.SetResourceReference(StyleProperty, "SetNavList");
            AutomationProperties.SetName(index, "Settings sections");
            index.SelectionChanged += delegate
            {
                // The arrow keys go through the list, and the page follows; a click goes there when the button comes up
                if (syncing || Mouse.LeftButton == MouseButtonState.Pressed) return;
                var e = Chosen();
                if (e != null) GoTo(e);
            };
            index.PreviewKeyDown += IndexKey;

            indexPanel = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
            DockPanel.SetDock(search, Dock.Top);
            DockPanel.SetDock(noResults, Dock.Top);
            indexPanel.Children.Add(search);
            indexPanel.Children.Add(noResults);
            indexPanel.Children.Add(index);

            body = new Grid { Margin = new Thickness(12, 12, 12, 0) };
            indexColumn = new ColumnDefinition { Width = new GridLength(IndexWidth) };
            body.ColumnDefinitions.Add(indexColumn);
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(scroller, 1);
            body.Children.Add(indexPanel);
            body.Children.Add(scroller);
            body.SizeChanged += delegate { FitIndex(); };

            Loaded += delegate
            {
                BuildSections();
                ShowSections();
                FitIndex();
                if (pendingShow != null) Dispatcher.BeginInvoke(new Action(ShowPending), DispatcherPriority.Loaded);
            };
            PreviewKeyDown += (o, e) =>
            {
                // Ctrl+F: the search (but a key combination being typed into the shortcut box is the shortcut)
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && indexPanel.IsVisible && Keyboard.FocusedElement != hotkeyBox)
                {
                    searchBox.Focus();
                    searchBox.SelectAll();
                    e.Handled = true;
                }
            };
            return body;
        }

        /// <summary>A section of the page: its card, with its title over its page of settings.</summary>
        void AddCard(string title, UIElement page)
        {
            var g = page as Grid;
            if (g != null) g.MinHeight = 0;   // (a tab of its own was at least this tall)
            var heading = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(14, 12, 14, 0) };
            var inside = new StackPanel();
            inside.Children.Add(heading);
            inside.Children.Add(page);
            var card = new Border { Child = inside, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, cards.Count == 0 ? 0 : 12, 0, 0) };
            card.SetResourceReference(Border.BackgroundProperty, "T.Panel");
            card.SetResourceReference(Border.BorderBrushProperty, "T.Border");
            AutomationProperties.SetName(card, title);
            cards.Add(card);
            cardNames.Add(title);
            cardTitles.Add(heading);
            cardPages.Add(page);
            cardStack.Children.Add(card);
        }

        /// <summary>A part of a card, its title across the page: the list beside the cards names it under its section.</summary>
        internal static TextBlock AddPart(Grid g, string title)
        {
            int row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var t = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, row == 0 ? 6 : 24, 0, 0), Tag = PartTag };
            Grid.SetRow(t, row);
            Grid.SetColumnSpan(t, 2);
            g.Children.Add(t);
            return t;
        }

        static bool IsPart(object o)
        {
            var t = o as TextBlock;
            return t != null && PartTag.Equals(t.Tag);
        }

        // ------------------------------------------------------------------ going to a section or a setting

        /// <summary>Scrolls the page to a section (the tabs' numbers: <see cref="GeneralTab"/> and so on).</summary>
        public void ShowTab(int number)
        {
            if (number >= 0 && number < cards.Count) ShowSoon(cards[number], 12);
        }

        /// <summary>Scrolls the page to something on it, with <paramref name="room"/> above it: now if it's showing, or once it is.</summary>
        void ShowSoon(FrameworkElement target, double room)
        {
            if (target == null) return;
            pendingShow = target;
            pendingRoom = room;
            if (IsLoaded) Dispatcher.BeginInvoke(new Action(ShowPending), DispatcherPriority.Loaded);
        }

        void ShowPending()
        {
            var target = pendingShow;
            pendingShow = null;
            if (target == null || closed) return;
            scroller.UpdateLayout();
            double offset = Math.Max(0, TopOf(target) - pendingRoom);
            var entry = sections.FirstOrDefault(e => e.Target == target);
            goal = entry;
            goalOffset = Math.Min(offset, scroller.ScrollableHeight);
            scroller.ScrollToVerticalOffset(offset);
        }

        /// <summary>How far down the cards something is (far below them if it isn't on the page now).</summary>
        double TopOf(FrameworkElement element)
        {
            try { return element.IsVisible ? element.TranslatePoint(new Point(0, 0), cardStack).Y : double.MaxValue / 4; }
            catch (InvalidOperationException) { return double.MaxValue / 4; }
        }

        /// <summary>The sections, and the parts of a section under it, in order.</summary>
        void BuildSections()
        {
            sections.Clear();
            for (int i = 0; i < cards.Count; i++)
            {
                sections.Add(new IndexEntry { Title = cardNames[i], Target = cards[i], Tip = cardTitles[i].ToolTip as string });
                foreach (var part in Descendants(cardPages[i]).OfType<TextBlock>().Where(IsPart))
                    sections.Add(new IndexEntry { Title = part.Text, Target = part, IsPart = true, Tip = part.ToolTip as string });
            }
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var deeper in Descendants(child)) yield return deeper;
            }
        }

        /// <summary>The list shows these lines (sections, or settings found).</summary>
        void ShowLines(List<IndexEntry> lines)
        {
            syncing = true;
            index.Items.Clear();
            foreach (var e in lines) index.Items.Add(Line(e));
            index.SelectedItem = null;
            syncing = false;
        }

        ListBoxItem Line(IndexEntry e)
        {
            var text = new StackPanel();
            var title = new TextBlock { Text = e.Title, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 40 };
            if (e.IsPart)
            {
                title.FontSize = 13;
                title.SetResourceReference(TextBlock.ForegroundProperty, "T.TextMuted");
            }
            text.Children.Add(title);
            if (e.Hint != null)
            {
                var hint = new TextBlock { Text = e.Hint, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 33, Margin = new Thickness(0, 1, 0, 0) };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "T.TextMuted");
                text.Children.Add(hint);
            }
            var item = new ListBoxItem
            {
                Content = text, Tag = e, ToolTip = e.Tip,
                Padding = e.IsPart ? new Thickness(24, 5, 10, 5) : e.IsResult ? new Thickness(10, 6, 10, 6) : new Thickness(10, 7, 10, 7)
            };
            item.SetResourceReference(StyleProperty, "SetIndexItem");
            AutomationProperties.SetName(item, e.Title);
            item.PreviewMouseLeftButtonUp += delegate { GoTo(e); };
            return item;
        }

        IndexEntry Chosen()
        {
            var item = index.SelectedItem as ListBoxItem;
            return item == null ? null : item.Tag as IndexEntry;
        }

        void ShowSections()
        {
            ShowLines(sections);
            AutomationProperties.SetName(index, "Settings sections");
            noResults.Visibility = Visibility.Collapsed;
            SyncIndex();
        }

        bool Searching { get { return searchBox.Text.Trim().Length > 0; } }

        /// <summary>Chooses the section showing at the top of the page in the list (the last one, at the very end).</summary>
        void SyncIndex()
        {
            if (index == null || Searching || sections.Count == 0 || !IsLoaded) return;
            double offset = scroller.VerticalOffset;
            IndexEntry current;
            if (goal != null && Math.Abs(offset - goalOffset) < 1) current = goal;
            else
            {
                goal = null;
                if (scroller.ScrollableHeight > 0 && offset >= scroller.ScrollableHeight - 1) current = sections[sections.Count - 1];
                else
                {
                    current = sections[0];
                    foreach (var e in sections)
                    {
                        if (TopOf(e.Target) > offset + ShowingFrom) break;
                        current = e;
                    }
                }
            }
            var item = index.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag == current);
            if (item == null || index.SelectedItem == item) return;
            syncing = true;
            index.SelectedItem = item;
            index.ScrollIntoView(item);
            syncing = false;
        }

        /// <summary>Narrow, the cards need the room: the list and its search box make way until it's wider again.</summary>
        void FitIndex()
        {
            bool room = body.ActualWidth >= IndexWidth + CardsRoom;
            indexPanel.Visibility = room ? Visibility.Visible : Visibility.Collapsed;
            indexColumn.Width = new GridLength(room ? IndexWidth : 0);
        }

        /// <summary>Scrolls the page to a section, a part or a setting found; a setting found lights up for a moment.</summary>
        void GoTo(IndexEntry e)
        {
            if (!e.Target.IsVisible) return;
            e.Target.BringIntoView();   // (inside a list of its own, that list scrolls to it)
            scroller.UpdateLayout();
            bool heading = !e.IsResult || e.Target is Border || IsPart(e.Target);
            // A section or part goes to the top; a setting goes a little way down, with what's above it in view
            double offset = Math.Max(0, TopOf(e.Target) - (heading ? 12 : 96));
            goal = e.IsResult ? null : e;
            goalOffset = Math.Min(offset, scroller.ScrollableHeight);
            scroller.ScrollToVerticalOffset(offset);
            if (e.IsResult) Flash(e.Flash ?? new[] { e.Target });
        }

        void IndexKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Up && index.SelectedIndex <= 0 && Searching)
            {
                searchBox.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Searching)
            {
                searchBox.Clear();
                searchBox.Focus();
                e.Handled = true;
            }
            else if ((e.Key == Key.Enter || e.Key == Key.Space) && Chosen() != null)
            {
                GoTo(Chosen());
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------------ search

        void SearchKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    if (searchBox.Text.Length == 0) return;   // (Esc in an empty box: Cancel, as anywhere else)
                    searchBox.Clear();
                    e.Handled = true;
                    break;
                case Key.Enter:
                    // Never OK from here: Enter goes to what was found
                    if (Searching && index.Items.Count > 0) GoTo(((IndexEntry)((ListBoxItem)(index.SelectedItem ?? index.Items[0])).Tag));
                    e.Handled = true;
                    break;
                case Key.Down:
                    if (index.Items.Count == 0) return;
                    // Into the list: the first setting found, or the section showing
                    if (Searching || index.SelectedIndex < 0) index.SelectedIndex = 0;
                    var item = index.ItemContainerGenerator.ContainerFromIndex(index.SelectedIndex) as ListBoxItem;
                    if (item != null) item.Focus();
                    e.Handled = true;
                    break;
            }
        }

        void SearchChanged()
        {
            bool typed = searchBox.Text.Length > 0;
            searchHint.Visibility = typed ? Visibility.Collapsed : Visibility.Visible;
            clearSearch.Visibility = typed ? Visibility.Visible : Visibility.Collapsed;
            if (!Searching)
            {
                ShowSections();
                return;
            }
            var found = Find(searchBox.Text);
            ShowLines(found);
            AutomationProperties.SetName(index, "Settings found");
            noResults.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        const int TitleKind = 0, SettingKind = 1, TextKind = 2;

        /// <summary>
        /// Something on the page the search can find: a section or part title, a setting (a labeled row with its choices,
        /// a check box or a button), or a line of text (a description, or a status).
        /// </summary>
        sealed class Findable
        {
            public int Kind;
            public string Label, Path;
            public FrameworkElement Target;
            public FrameworkElement[] Flash;
            public readonly List<string> More = new List<string>();
            /// <summary>Text that isn't about a setting: its label only names its part of the page, like the path.</summary>
            public bool LabelIsPlace;
        }

        /// <summary>Where the walk through a card is: its section and part, its row, and the setting a description below would be about.</summary>
        sealed class FindWalk
        {
            public Border Card;
            public string Section = "", Part;
            public Findable Last, Row;
            public readonly List<Findable> Found = new List<Findable>();
            public string Path { get { return Part == null ? Section : Section + " › " + Part; } }
            /// <summary>The place of something in a row: the section and the row's title.</summary>
            public string RowPath { get { return Row == null ? Path : Section + " › " + Row.Label; } }
        }

        /// <summary>Everything on the page the search can find, in order. Read afresh each time, since choices and statuses change.</summary>
        List<Findable> Findables()
        {
            var all = new List<Findable>();
            for (int i = 0; i < cards.Count; i++)
            {
                if (cards[i].Visibility != Visibility.Visible) continue;
                var w = new FindWalk { Card = cards[i], Section = cardNames[i] };
                w.Found.Add(new Findable { Kind = TitleKind, Label = cardNames[i], Target = cards[i], Flash = new FrameworkElement[] { cardTitles[i] } });
                CollectNode(cardPages[i], w);
                all.AddRange(w.Found);
            }
            return all;
        }

        void CollectNode(object node, FindWalk w)
        {
            var fe = node as FrameworkElement;
            if (fe == null || fe.Visibility != Visibility.Visible) return;
            var grid = fe as Grid;
            if (grid != null && IsPage(grid)) { CollectPage(grid, w); return; }
            var text = fe as TextBlock;
            if (text != null) { CollectText(text, w); return; }
            var toggle = fe as ToggleButton;   // check boxes and option buttons
            if (toggle != null) { AddSetting(w, WordsIn(toggle.Content), toggle); return; }
            var button = fe as Button;
            if (button != null)
            {
                // A button that says what it does is a setting of its own; in a row, a one-word button (Auto, None, Save...)
                // or one with a picture says more about the row
                string words = WordsIn(button.Content);
                if (words != null && (w.Row == null || words.Trim().Contains(" "))) AddSetting(w, words, button);
                else if (w.Row != null)
                {
                    if (words != null) w.Row.More.Add(words);
                    AddWords(w.Row, button);
                }
                return;
            }
            var combo = fe as ComboBox;
            if (combo != null)
            {
                var into = w.Row ?? w.Last;
                if (into != null) { into.More.AddRange(ChoicesOf(combo)); AddWords(into, combo); }
                return;
            }
            if (fe is Slider || fe is TextBox) { if (w.Row != null) AddWords(w.Row, fe); return; }
            var tabs = fe as TabControl;   // e.g. the sensor lists: their names, and what's on the one showing
            if (tabs != null)
            {
                foreach (var tab in tabs.Items.OfType<TabItem>())
                {
                    string name = TextOf(tab.Header);
                    if (name != null) AddSetting(w, System.Text.RegularExpressions.Regex.Replace(name, @"\s*\(\d+\)$", ""), tabs, tab);
                }
                var showing = tabs.SelectedItem as TabItem;
                if (showing != null) CollectNode(showing.Content, w);
                return;
            }
            var panel = fe as Panel;
            if (panel != null) { foreach (var child in panel.Children) CollectNode(child, w); return; }
            var decorator = fe as Decorator;
            if (decorator != null) { CollectNode(decorator.Child, w); return; }
            var content = fe as ContentControl;   // a scrolling list, for one
            if (content != null && !(fe is ListBoxItem)) { CollectNode(content.Content, w); return; }
            var items = fe as ItemsControl;
            if (items != null) foreach (var item in items.Items) CollectNode(item, w);
        }

        /// <summary>
        /// A page of settings: rows of a title on the left and its setting on the right (the title stands for the whole row),
        /// rows without a title, and the titles of its parts across it.
        /// </summary>
        void CollectPage(Grid page, FindWalk w)
        {
            var rows = page.Children.OfType<UIElement>().GroupBy(Grid.GetRow).OrderBy(r => r.Key);
            foreach (var row in rows)
            {
                var part = row.OfType<TextBlock>().FirstOrDefault(IsPart);
                if (part != null)
                {
                    if (part.Visibility != Visibility.Visible) continue;
                    w.Part = part.Text;
                    w.Last = null;
                    var found = new Findable { Kind = TitleKind, Label = part.Text, Path = w.Section, Target = part };
                    AddWords(found, part);
                    w.Found.Add(found);
                    continue;
                }
                var label = row.OfType<TextBlock>().FirstOrDefault(t => Grid.GetColumn(t) == 0 && !string.IsNullOrWhiteSpace(t.Text));
                var settings = row.Where(e => Grid.GetColumn(e) == 1).ToList();
                if (label != null && label.Visibility == Visibility.Visible)
                {
                    var flash = new List<FrameworkElement> { label };
                    flash.AddRange(settings.OfType<FrameworkElement>().Where(e => e.Visibility == Visibility.Visible));
                    var line = new Findable { Kind = SettingKind, Label = label.Text, Path = w.Path, Target = label, Flash = flash.ToArray() };
                    AddWords(line, label);
                    w.Found.Add(line);
                    w.Last = line;
                    var outer = w.Row;
                    w.Row = line;
                    foreach (var s in settings) CollectNode(s, w);
                    w.Row = outer;
                }
                else foreach (var s in settings) CollectNode(s, w);
            }
        }

        static void AddSetting(FindWalk w, string label, FrameworkElement target, FrameworkElement words = null)
        {
            if (string.IsNullOrWhiteSpace(label)) return;
            var found = new Findable { Kind = SettingKind, Label = label.Trim(), Path = w.RowPath, Target = target, Flash = new[] { target } };
            AddWords(found, words ?? target);
            w.Found.Add(found);
            w.Last = found;
        }

        /// <summary>A line of text says more about its row's setting, or else the setting above it, or else its part of the page.</summary>
        static void CollectText(TextBlock t, FindWalk w)
        {
            var owner = w.Row ?? w.Last;
            foreach (var line in LinesOf(t))
            {
                if (line.Count(char.IsLetter) < 3) continue;   // a number or a unit beside a slider
                var found = new Findable
                {
                    Kind = TextKind, Label = owner != null ? owner.Label : w.Part ?? w.Section, Path = owner != null ? owner.Path : w.Path,
                    Target = owner != null ? owner.Target : t, Flash = owner != null ? owner.Flash : new FrameworkElement[] { t },
                    LabelIsPlace = owner == null
                };
                found.More.Add(line);
                w.Found.Add(found);
            }
        }

        /// <summary>The words on a check box or button (beside a color dot, say), or null if it has none.</summary>
        static string WordsIn(object content)
        {
            string text = TextOf(content);
            if (text != null) return text;
            var panel = content as Panel;
            if (panel == null) return null;
            var words = panel.Children.OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t) && t.Any(char.IsLetter)).ToList();
            return words.Count == 0 ? null : string.Join(" ", words);
        }

        /// <summary>Something's description and spoken name, which can say more than its label.</summary>
        static void AddWords(Findable found, FrameworkElement element)
        {
            var tip = element.ToolTip as string;
            if (!string.IsNullOrEmpty(tip)) found.More.Add(tip);
            var name = AutomationProperties.GetName(element);
            if (!string.IsNullOrEmpty(name) && name != found.Label) found.More.Add(name);
        }

        /// <summary>A list's choices as it shows them.</summary>
        static IEnumerable<string> ChoicesOf(ComboBox combo)
        {
            foreach (var item in combo.Items)
            {
                string text = item as string ?? TextOf(item is ContentControl ? ((ContentControl)item).Content : item);
                if (!string.IsNullOrEmpty(text)) yield return text;
            }
        }

        /// <summary>A text block's lines, with its runs put together.</summary>
        static IEnumerable<string> LinesOf(TextBlock t)
        {
            var text = new StringBuilder();
            if (t.Inlines.Count == 0) text.Append(t.Text);
            foreach (var inline in t.Inlines)
            {
                if (inline is LineBreak) text.Append('\n');
                else if (inline is Run) text.Append(((Run)inline).Text);
                else text.Append(new TextRange(inline.ContentStart, inline.ContentEnd).Text);
            }
            return text.ToString().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        }

        sealed class Ranked
        {
            public int Rank, Order;
            public IndexEntry Entry;
        }

        /// <summary>
        /// The settings that have every word typed, the best first: section and part titles, then settings named by the
        /// words as typed, then by the words in any order, then by the words and their section, then by their choices or
        /// descriptions, then by the text on the page. The section's name alone doesn't find a setting: the section is found.
        /// </summary>
        List<IndexEntry> Find(string query)
        {
            var words = query.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
            string phrase = string.Join(" ", words);
            var ranked = new List<Ranked>();
            int order = 0;
            foreach (var f in Findables())
            {
                order++;
                string label = f.LabelIsPlace ? "" : f.Label.ToLowerInvariant(), path = (f.Path ?? "").ToLowerInvariant();
                bool inLabel = words.All(label.Contains);
                int rank;
                string said = null;
                if (f.Kind == TitleKind) { if (!inLabel) continue; rank = 0; }
                else if (f.Kind == SettingKind && label.Contains(phrase)) rank = 1;
                else if (f.Kind == SettingKind && inLabel) rank = 2;
                else if (f.Kind == SettingKind && words.All(x => label.Contains(x) || path.Contains(x)) && words.Any(label.Contains)) rank = 3;
                else
                {
                    // Every word somewhere in it, one at least in its own words; the first that's not in its name or
                    // section is said
                    string more = string.Join(" ", f.More).ToLowerInvariant();
                    if (!words.All(x => label.Contains(x) || path.Contains(x) || more.Contains(x))) continue;
                    if (!words.Any(x => label.Contains(x) || more.Contains(x))) continue;
                    var word = words.FirstOrDefault(x => !label.Contains(x) && !path.Contains(x));
                    if (word != null) said = f.More.FirstOrDefault(m => m.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
                    rank = f.Kind == SettingKind ? 4 : 5;
                }
                var entry = new IndexEntry
                {
                    Title = f.Label, Target = f.Target, Flash = f.Flash, IsResult = true, Tip = f.Label,
                    Hint = f.Kind == TitleKind ? f.Path
                         : said == null ? f.Path
                         : f.Kind == SettingKind && said.Length <= 40 ? f.Path + " · " + said
                         : Snippet(said, words)
                };
                ranked.Add(new Ranked { Rank = rank, Order = order, Entry = entry });
            }
            // One line for each place on the page, the best reason it was found
            var places = new HashSet<FrameworkElement>();
            var results = new List<IndexEntry>();
            foreach (var r in ranked.OrderBy(x => x.Rank).ThenBy(x => x.Order))
                if (places.Add(r.Entry.Target) && results.Count < 60) results.Add(r.Entry);
            return results;
        }

        /// <summary>A few words of a long text around the first word looked for.</summary>
        static string Snippet(string text, string[] words)
        {
            int at = words.Select(x => text.IndexOf(x, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
            int start = at <= 30 ? 0 : text.LastIndexOf(' ', at - 24) + 1;
            string part = text.Substring(start);
            if (part.Length > 110)
            {
                int cut = part.LastIndexOf(' ', 110);
                part = part.Substring(0, cut > 40 ? cut : 110) + "…";
            }
            return (start > 0 ? "…" : "") + part;
        }

        // ------------------------------------------------------------------ lighting up what the search went to

        void Flash(FrameworkElement[] elements)
        {
            if (flash != null && flashLayer != null) flashLayer.Remove(flash);
            flash = null;
            var layer = AdornerLayer.GetAdornerLayer(cardStack);
            if (layer == null) return;
            Rect box = Rect.Empty;
            foreach (var e in elements)
            {
                if (e == null || !e.IsVisible) continue;
                try { box.Union(e.TransformToAncestor(cardStack).TransformBounds(new Rect(e.RenderSize))); }
                catch (InvalidOperationException) { }
            }
            if (box.IsEmpty) return;
            var accent = TryFindResource("T.Accent") as SolidColorBrush;
            var adorner = new FlashAdorner(cardStack, box, accent != null ? accent.Color : Colors.DodgerBlue) { Opacity = 0 };
            layer.Add(adorner);
            flash = adorner;
            flashLayer = layer;
            var fade = new DoubleAnimationUsingKeyFrames();
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.15))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.3))));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.2)), new QuadraticEase()));
            fade.Completed += delegate
            {
                layer.Remove(adorner);
                if (flash == adorner) flash = null;
            };
            adorner.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>A rounded outline in the accent color, faintly filled, around a setting.</summary>
        sealed class FlashAdorner : Adorner
        {
            readonly Pen pen;
            readonly Brush fill;
            readonly Rect box;

            public FlashAdorner(UIElement page, Rect box, Color accent) : base(page)
            {
                IsHitTestVisible = false;
                box.Inflate(6, 3);
                this.box = box;
                var line = new SolidColorBrush(accent);
                line.Freeze();
                pen = new Pen(line, 2);
                pen.Freeze();
                fill = new SolidColorBrush(Color.FromArgb(36, accent.R, accent.G, accent.B));
                fill.Freeze();
            }

            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawRoundedRectangle(fill, pen, box, 6, 6);
            }
        }

        // ------------------------------------------------------------------ test copies

        /// <summary>Test copies only: what the list shows now, and what a search for <paramref name="words"/> finds.</summary>
        internal string TestFind(string words)
        {
            var sb = new StringBuilder();
            var chosen = Chosen();
            sb.AppendLine("window " + (int)ActualWidth + " x " + (int)ActualHeight + ", list " + (indexPanel.IsVisible ? "shown" : "hidden")
                + ", chosen: " + (chosen == null ? "nothing" : chosen.Title) + ", page at " + (int)scroller.VerticalOffset + " of " + (int)scroller.ScrollableHeight);
            sb.AppendLine("sections:");
            foreach (var e in sections) sb.AppendLine((e.IsPart ? "    " : "  ") + e.Title + (e.Tip == null ? "  (no description)" : ""));
            foreach (var q in (words ?? "").Split(';').Where(x => x.Trim().Length > 0))
            {
                var found = Find(q);
                sb.AppendLine("find \"" + q + "\": " + found.Count);
                foreach (var e in found.Take(8)) sb.AppendLine("  " + e.Title + (e.Hint != null ? "  [" + e.Hint + "]" : ""));
            }
            return sb.ToString();
        }

        /// <summary>Test copies only: types a search, and (with <paramref name="go"/>) goes to the first one found.</summary>
        internal void TestSearch(string words, bool go)
        {
            searchBox.Text = words;
            if (go && index.Items.Count > 0) GoTo((IndexEntry)((ListBoxItem)index.Items[0]).Tag);
        }

        /// <summary>Test copies only: goes to a line of the list by its title (as a click would).</summary>
        internal string TestGoToLine(string title)
        {
            var item = index.Items.OfType<ListBoxItem>().FirstOrDefault(i => ((IndexEntry)i.Tag).Title == title);
            if (item == null) return "no line " + title;
            GoTo((IndexEntry)item.Tag);
            UpdateLayout();
            var chosen = Chosen();
            return "went to " + title + ": offset " + (int)scroller.VerticalOffset + ", list shows " + (chosen == null ? "nothing" : chosen.Title);
        }
    }
}

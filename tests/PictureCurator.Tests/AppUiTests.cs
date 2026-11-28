using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Media;
using Xunit;

namespace PictureCurator.Tests
{
    /// <summary>
    /// End-to-end: launches the built app on a temp folder of real JPEGs and culls through the redesigned interface.
    /// Each test gets its own folder and its own settings folder.
    /// </summary>
    [Collection("App UI")]
    public sealed class AppUiTests : IDisposable
    {
        readonly string _dir;

        public AppUiTests()
        {
            _ = TestSupport.IsolatedDataDir;
            _dir = Path.Combine(TestSupport.NewTempDir("ui"), "2026-10 Lisbon");
            Directory.CreateDirectory(_dir);
            var colors = new[] { Colors.SteelBlue, Colors.DarkOliveGreen, Colors.IndianRed, Colors.SlateGray, Colors.Peru };
            for (int i = 0; i < 5; i++)
                TestSupport.WriteJpeg(_dir, $"A_{i + 1:000}.jpg", i == 2 ? 400 : 600, i == 2 ? 600 : 400, colors[i]);
            TestSupport.Touch(_dir, "A_001.xmp", "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>");
        }

        public void Dispose() => TestSupport.TryDelete(Path.GetDirectoryName(_dir));

        string Sel(string name) => Path.Combine(_dir, "Selection", name);
        string Rej(string name) => Path.Combine(_dir, "Rejected", name);

        [Fact]
        public void Opens_the_folder_with_breadcrumbs_position_and_tally()
        {
            using var app = new AppSession(_dir);

            app.WaitText("FileNameText", "A_001.jpg");
            Assert.Equal("1 of 5", app.Text("PositionText"));
            Assert.Equal("0", app.Text("SelCountText"));
            Assert.Equal("0", app.Text("RejCountText"));
            Assert.Equal("5", app.Text("RemainingCountText"));
            Assert.Contains("2026-10 Lisbon", app.Text("FolderText"));
            Assert.False(app.IsShown("EmptyHint"), "first-launch card should be hidden once a folder is open");
            Assert.True(app.Find("SelectButton").Current.IsEnabled);
        }

        [Fact]
        public void Decision_buttons_move_files_and_undo_restores()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");

            app.Click("SelectButton");
            AppSession.WaitUntil(() => File.Exists(Sel("A_001.jpg")), "A_001.jpg in Selection");
            Assert.True(File.Exists(Sel("A_001.xmp")), "sidecar moves with its photo");
            app.WaitText("SelCountText", "1");
            app.WaitText("FileNameText", "A_002.jpg");
            Assert.Equal("1 of 4", app.Text("PositionText"));

            app.Click("RejectButton");
            AppSession.WaitUntil(() => File.Exists(Rej("A_002.jpg")), "A_002.jpg in Rejected");
            app.WaitText("RejCountText", "1");
            app.WaitText("RemainingCountText", "3");

            app.Click("SkipButton");
            app.WaitText("FileNameText", "A_004.jpg");
            Assert.Equal("2 of 3", app.Text("PositionText"));
            Assert.True(File.Exists(Path.Combine(_dir, "A_003.jpg")), "skip leaves the file in place");

            app.Click("UndoButton");
            AppSession.WaitUntil(() => File.Exists(Path.Combine(_dir, "A_002.jpg")), "A_002.jpg back in the folder");
            app.WaitText("FileNameText", "A_002.jpg");
            app.WaitText("RejCountText", "0");
            app.WaitText("RemainingCountText", "4");

            app.Click("UndoButton");
            AppSession.WaitUntil(() => File.Exists(Path.Combine(_dir, "A_001.jpg")) && File.Exists(Path.Combine(_dir, "A_001.xmp")), "A_001 group back");
            app.WaitText("SelCountText", "0");
        }

        [Fact]
        public void Keyboard_shortcuts_cull_and_a_held_key_never_moves_files()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");

            app.PressKey(AppSession.VK_P);
            AppSession.WaitUntil(() => File.Exists(Sel("A_001.jpg")), "P selects");
            app.WaitText("FileNameText", "A_002.jpg");

            app.HoldKey(AppSession.VK_X, repeats: 3); // X held down: rejects once, the auto-repeats do nothing
            AppSession.WaitUntil(() => File.Exists(Rej("A_002.jpg")), "X rejects");
            System.Threading.Thread.Sleep(400);
            Assert.False(File.Exists(Rej("A_003.jpg")), "auto-repeat of a held X must not reject the next photo");
            app.WaitText("FileNameText", "A_003.jpg");

            app.PressKey(AppSession.VK_RIGHT);
            app.WaitText("PositionText", "2 of 3");
            app.PressKey(AppSession.VK_LEFT);
            app.WaitText("PositionText", "1 of 3");
        }

        [Fact]
        public void Info_panel_lists_the_files_that_move_along()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");

            var moves = app.Find("MovesList");
            app.FindByName("A_001.xmp", moves);
            var file = app.Find("FileList");
            app.FindByName("Dimensions", file);
            AppSession.WaitUntil(() => file.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                                           .Any(e => e.Current.Name.StartsWith("600 × 400 · ", StringComparison.Ordinal)), "dimensions row");

            app.Click("InfoToggle"); // I / toolbar toggle hides the panel
            AppSession.WaitUntil(() => app.TryFind("MovesList") == null, "info panel hidden");
        }

        [Fact]
        public void Fullscreen_shows_the_overlay_bar_and_Esc_returns()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");

            app.Click("FullscreenButton");
            AppSession.WaitUntil(() => app.TryFind("FileNameText") == null, "title bar hidden in fullscreen");
            app.WaitText("HudFileText", "A_001.jpg");
            Assert.StartsWith("1 of 5", app.Text("HudSubText"));
            Assert.Null(app.TryFind("SelectButton")); // decision bar hidden, HUD buttons instead
            Assert.NotNull(app.Find("HudSelect"));

            app.PressKey(AppSession.VK_RIGHT);
            app.WaitText("HudFileText", "A_002.jpg");

            app.PressKey(AppSession.VK_ESCAPE);
            app.WaitText("FileNameText", "A_002.jpg");
            AppSession.WaitUntil(() => app.TryFind("HudFileText") == null, "overlay bar gone after Esc");
        }

        [Fact]
        public void Custom_title_bar_buttons_maximize_and_restore()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");
            Assert.Equal(WindowVisualState.Normal, app.WindowState);

            app.Click("MaxButton");
            AppSession.WaitUntil(() => app.WindowState == WindowVisualState.Maximized, "maximized");
            Assert.Equal("Restore down", app.Find("MaxButton").Current.HelpText);

            app.Click("MaxButton");
            AppSession.WaitUntil(() => app.WindowState == WindowVisualState.Normal, "restored");
        }

        [Fact]
        public void First_launch_shows_the_drop_card_and_disables_decisions()
        {
            using var app = new AppSession(null);

            Assert.Contains("Nothing is ever deleted", app.Text("EmptyHint"));
            Assert.False(app.Find("SelectButton").Current.IsEnabled);
            Assert.False(app.Find("RejectButton").Current.IsEnabled);
            Assert.False(app.Find("SkipButton").Current.IsEnabled);
            Assert.Null(app.TryFind("Filmstrip")); // no empty filmstrip before a folder is open
        }

        [Fact]
        public void Settings_opens_on_tabs_and_shows_shortcuts_as_keys()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");

            app.Click("SettingsButton");
            var settings = app.FindOwnedWindow("Settings");
            Assert.NotNull(app.TryFind("SelName", settings));            // Destinations tab first
            Assert.Null(app.TryFind("KeyList", settings));

            var nav = app.Find("NavList", settings);
            var tabs = nav.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            Assert.Equal(4, tabs.Count);
            ((SelectionItemPattern)tabs[3].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();

            var keys = app.Find("KeyList", settings);
            app.FindByName("Undo last move", keys);
            Assert.Null(app.TryFind("SelName", settings));

            AppSession.Click(app.FindByName("Cancel", settings));
            AppSession.WaitUntil(() => AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, app.Process.Id),
                new PropertyCondition(AutomationElement.NameProperty, "Settings"))) == null, "settings closed");
        }

        [Fact]
        public void Reviewing_the_selection_folder_tags_the_title_bar()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "Selection"));
            File.Move(Path.Combine(_dir, "A_005.jpg"), Sel("A_005.jpg"));

            using var app = new AppSession(Path.Combine(_dir, "Selection"));
            app.WaitText("FileNameText", "A_005.jpg");
            Assert.StartsWith("Reviewing Selection", app.Text("ReviewText"));
            Assert.Equal("1", app.Text("SelCountText"));
        }

        static AutomationElement TreeItem(AppSession app, string name) =>
            AppSession.WaitFor(() => app.Find("FolderTree").FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem),
                    new PropertyCondition(AutomationElement.NameProperty, name))),
                TimeSpan.FromSeconds(8), $"sidebar item \"{name}\"");

        static void Pick(AutomationElement treeItem) =>
            ((SelectionItemPattern)treeItem.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();

        [Fact]
        public void Sidebar_lists_the_open_folder_with_its_Selection_and_Rejected_folders()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");

            TreeItem(app, "2026-10 Lisbon");
            TreeItem(app, "Rejected");
            var selection = TreeItem(app, "Selection"); // listed before the first move creates it

            Pick(selection);
            AppSession.WaitUntil(() => app.IsShown("PhotoGrid"), "Selection opens as a grid");
            app.WaitText("GridEmptyText", "No photos in Selection yet.");
            Assert.False(Directory.Exists(Path.Combine(_dir, "Selection")), "looking at Selection must not create it");

            Pick(TreeItem(app, "2026-10 Lisbon"));
            app.WaitText("FileNameText", "A_001.jpg");
            Assert.True(app.IsShown("PhotoGrid"), "the open folder opens as a grid too");
            Assert.Equal("1 of 5", app.Text("PositionText"));
        }

        [Fact]
        public void Select_inside_Rejected_moves_to_the_open_folders_Selection()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "Rejected"));
            File.Move(Path.Combine(_dir, "A_005.jpg"), Rej("A_005.jpg"));

            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");

            Pick(TreeItem(app, "Rejected"));
            app.WaitText("FileNameText", "A_005.jpg");
            Assert.StartsWith("Reviewing Rejected", app.Text("ReviewText"));

            app.Click("SelectButton");
            AppSession.WaitUntil(() => File.Exists(Sel("A_005.jpg")), "A_005.jpg in 2026-10 Lisbon\\Selection");
            Assert.False(Directory.Exists(Path.Combine(_dir, "Rejected", "Selection")), "no Selection folder inside Rejected");
            app.WaitText("SelCountText", "1");
            app.WaitText("RejCountText", "0");
        }

        [Fact]
        public void G_shows_a_grid_where_decisions_still_work_and_Enter_opens_the_photo()
        {
            using var app = new AppSession(_dir);
            app.WaitText("FileNameText", "A_001.jpg");
            Assert.False(app.IsShown("PhotoGrid"));

            app.PressKey(AppSession.VK_G);
            AppSession.WaitUntil(() => app.IsShown("PhotoGrid"), "grid shown");
            Assert.Null(app.TryFind("Filmstrip")); // the grid replaces the filmstrip

            app.PressKey(AppSession.VK_RIGHT);
            app.WaitText("PositionText", "2 of 5");
            app.PressKey(AppSession.VK_P);
            AppSession.WaitUntil(() => File.Exists(Sel("A_002.jpg")), "P selects the highlighted photo");
            app.WaitText("FileNameText", "A_003.jpg");

            app.PressKey(AppSession.VK_RETURN);
            AppSession.WaitUntil(() => !app.IsShown("PhotoGrid"), "Enter opens the single photo");
            app.WaitText("FileNameText", "A_003.jpg");

            app.PressKey(AppSession.VK_ESCAPE);
            AppSession.WaitUntil(() => app.IsShown("PhotoGrid"), "Esc goes back to the grid");
        }

        static AutomationElement DialogListItem(AutomationElement dialog, string name) =>
            AppSession.WaitFor(() => dialog.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.NameProperty, name))),
                TimeSpan.FromSeconds(10), $"\"{name}\" in the dialog list");

        /// <summary>The dialog's own Open button, clicked like a user (its left part, not the drop-down arrow).</summary>
        static void ClickDialogOpen(AutomationElement dialog) =>
            AppSession.MouseClick(AppSession.WaitFor(() => dialog.FindFirst(TreeScope.Children,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "1")), TimeSpan.FromSeconds(10), "dialog Open button"), 0.3);

        /// <summary>Selects an item in the dialog list with a real click, as a user does.</summary>
        static void Select(AutomationElement item)
        {
            AppSession.MouseClick(item);
            Thread.Sleep(300);
        }

        static string SelectedNames(AutomationElement dialog) => string.Join(", ",
            dialog.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                .Cast<AutomationElement>()
                .Where(i => i.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var p) && ((SelectionItemPattern)p).Current.IsSelected)
                .Select(i => i.Current.Name)
                .Where(n => !n.StartsWith("Photos (", StringComparison.Ordinal) && !n.StartsWith("All files", StringComparison.Ordinal))); // file-type list

        /// <summary>Real mouse only, like a user: click a folder + Open, or double-click it, then Open with nothing clicked.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Real_clicks_go_into_a_folder_then_Open_opens_the_folder_shown(bool doubleClick)
        {
            string sub = Path.Combine(_dir, "Day 2");
            Directory.CreateDirectory(sub);
            TestSupport.WriteJpeg(sub, "B_001.jpg", 600, 400, Colors.Teal);
            string parent = Path.GetDirectoryName(_dir);

            using var app = new AppSession(parent);
            AppSession.WaitUntil(() => app.Text("FolderText").Contains(Path.GetFileName(parent)), "parent folder open");

            app.Click("OpenButton");
            var dialog = app.FindOwnedWindow(PictureCurator.MainWindow.OpenDialogTitle);
            string selectedInside = null;
            try
            {
                var lisbon = DialogListItem(dialog, "2026-10 Lisbon");
                if (doubleClick) AppSession.MouseDoubleClick(lisbon);
                else { AppSession.MouseClick(lisbon); Thread.Sleep(300); ClickDialogOpen(dialog); }
                DialogListItem(dialog, "Day 2");
                DialogListItem(dialog, "A_001.jpg");
                Thread.Sleep(800);
                selectedInside = SelectedNames(dialog);
                ClickDialogOpen(dialog);
                AppSession.WaitUntil(() => app.Text("FileNameText") == "A_001.jpg",
                    $"Lisbon opened; inside Lisbon the dialog had selected: [{selectedInside}]");
            }
            catch
            {
                try { ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close(); } catch { }
                throw;
            }
            Assert.Contains("2026-10 Lisbon", app.Text("FolderText"));
        }

        [Fact]
        public void Open_dialog_goes_into_a_selected_folder_then_Open_with_nothing_selected_opens_it()
        {
            // the folder to open has its own subfolder, so it is not the innermost one
            string sub = Path.Combine(_dir, "Day 2");
            Directory.CreateDirectory(sub);
            TestSupport.WriteJpeg(sub, "B_001.jpg", 600, 400, Colors.Teal);
            string parent = Path.GetDirectoryName(_dir);

            using var app = new AppSession(parent);
            AppSession.WaitUntil(() => app.Text("FolderText").Contains(Path.GetFileName(parent)), "parent folder open");

            app.Click("OpenButton");
            var dialog = app.FindOwnedWindow(PictureCurator.MainWindow.OpenDialogTitle);
            try
            {
                Select(DialogListItem(dialog, "2026-10 Lisbon"));
                ClickDialogOpen(dialog);                 // selected folder → go inside
                DialogListItem(dialog, "Day 2");         // now showing Lisbon, its subfolder and photos
                DialogListItem(dialog, "A_001.jpg");
                Assert.DoesNotContain("Lisbon", app.Text("FolderText")); // going inside did not open it yet
                ClickDialogOpen(dialog);                 // nothing selected → open the folder shown
            }
            catch
            {
                try { ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close(); } catch { }
                throw;
            }

            app.WaitText("FileNameText", "A_001.jpg");
            Assert.Equal("1 of 5", app.Text("PositionText"));
            Assert.Contains("2026-10 Lisbon", app.Text("FolderText"));
        }

        /// <summary>
        /// Going up from a subfolder makes Windows highlight the folder you came from. That is not the user's choice:
        /// nothing should be selected, and Open opens the folder shown instead of going back into the subfolder.
        /// </summary>
        [Theory]
        [InlineData("up-button")]
        [InlineData("alt-up")]
        [InlineData("backspace")]
        [InlineData("address-bar")]
        [InlineData("back-button")]
        public void Open_after_going_up_opens_the_folder_shown_not_the_one_Windows_highlights(string how)
        {
            string sub = Path.Combine(_dir, "Day 2");
            Directory.CreateDirectory(sub);
            TestSupport.WriteJpeg(sub, "B_001.jpg", 600, 400, Colors.Teal);

            using var app = new AppSession(sub);
            app.WaitText("FileNameText", "B_001.jpg");

            app.Click("OpenButton");
            var dialog = app.FindOwnedWindow(PictureCurator.MainWindow.OpenDialogTitle);
            string selected = null;
            try
            {
                DialogListItem(dialog, "B_001.jpg");
                // focus the file list without selecting anything: click its empty bottom-right corner
                var list = AppSession.WaitFor(() => TreeWalker.ControlViewWalker.GetParent(DialogListItem(dialog, "B_001.jpg")),
                    TimeSpan.FromSeconds(5), "dialog file list");
                AppSession.MouseClick(list, 0.95, 0.92);
                Assert.Equal("", SelectedNames(dialog));
                var hwnd = new IntPtr(dialog.Current.NativeWindowHandle);
                switch (how)
                {
                    case "up-button":
                        AppSession.MouseClick(AppSession.WaitFor(() => dialog.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                            .Cast<AutomationElement>().FirstOrDefault(b => b.Current.Name.StartsWith("Up to", StringComparison.Ordinal)), TimeSpan.FromSeconds(10), "Up button"));
                        break;
                    case "alt-up": AppSession.SendChord(hwnd, AppSession.VK_MENU, AppSession.VK_UP); break;
                    case "backspace": AppSession.SendChord(hwnd, AppSession.VK_BACK); break;
                    case "back-button":
                        // go up, into Day 2 again, then Back
                        AppSession.SendChord(hwnd, AppSession.VK_MENU, AppSession.VK_UP);
                        AppSession.MouseDoubleClick(DialogListItem(dialog, "Day 2"));
                        DialogListItem(dialog, "B_001.jpg");
                        Thread.Sleep(500);
                        AppSession.MouseClick(AppSession.WaitFor(() => dialog.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                            .Cast<AutomationElement>().FirstOrDefault(b => b.Current.Name.StartsWith("Back to", StringComparison.Ordinal)), TimeSpan.FromSeconds(10), "Back button"));
                        break;
                    case "folder-tree":
                        AppSession.MouseClick(AppSession.WaitFor(() => dialog.FindAll(TreeScope.Descendants, new AndCondition(
                                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem),
                                new PropertyCondition(AutomationElement.NameProperty, "2026-10 Lisbon"))).Cast<AutomationElement>().FirstOrDefault(),
                            TimeSpan.FromSeconds(10), "Lisbon in the folder tree"), 0.6);
                        break;
                    case "address-bar":
                        AppSession.MouseClick(AppSession.WaitFor(() => dialog.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "2026-10 Lisbon"))
                            .Cast<AutomationElement>().FirstOrDefault(e => e.Current.ControlType != ControlType.ListItem && e.Current.ControlType != ControlType.TreeItem && e.Current.ControlType != ControlType.Edit),
                            TimeSpan.FromSeconds(10), "Lisbon in the address bar"), 0.4);
                        break;
                }
                DialogListItem(dialog, "Day 2");
                DialogListItem(dialog, "A_001.jpg");
                Thread.Sleep(1000); // let Windows highlight the folder it came from (and the app clear it)
                selected = SelectedNames(dialog);
                ClickDialogOpen(dialog);
                AppSession.WaitUntil(() => app.Text("FileNameText") == "A_001.jpg",
                    $"Lisbon opened after going up by {how}; the dialog had selected: [{selected}]");
            }
            catch
            {
                try { ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close(); } catch { }
                throw;
            }

            app.WaitText("FileNameText", "A_001.jpg");
            Assert.Equal("1 of 5", app.Text("PositionText"));
        }

        /// <summary>A photo clicked in one folder must not be what Open picks after moving to another folder.</summary>
        [Fact]
        public void Open_after_clicking_a_photo_then_going_up_opens_the_folder_shown()
        {
            string sub = Path.Combine(_dir, "Day 2");
            Directory.CreateDirectory(sub);
            TestSupport.WriteJpeg(sub, "B_001.jpg", 600, 400, Colors.Teal);

            using var app = new AppSession(sub);
            app.WaitText("FileNameText", "B_001.jpg");
            app.Click("OpenButton");
            var dialog = app.FindOwnedWindow(PictureCurator.MainWindow.OpenDialogTitle);
            try
            {
                Select(DialogListItem(dialog, "B_001.jpg"));
                AppSession.SendChord(new IntPtr(dialog.Current.NativeWindowHandle), AppSession.VK_MENU, AppSession.VK_UP);
                DialogListItem(dialog, "Day 2");
                DialogListItem(dialog, "A_001.jpg");
                Thread.Sleep(800);
                ClickDialogOpen(dialog);
                AppSession.WaitUntil(() => app.Text("FileNameText") == "A_001.jpg", "Lisbon opened, not the photo clicked in Day 2");
            }
            catch
            {
                try { ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close(); } catch { }
                throw;
            }
            Assert.Equal("1 of 5", app.Text("PositionText"));
        }

        [Fact]
        public void Open_dialog_opens_a_selected_photo()
        {
            string parent = Path.GetDirectoryName(_dir);
            using var app = new AppSession(parent);
            AppSession.WaitUntil(() => app.Text("FolderText").Contains(Path.GetFileName(parent)), "parent folder open");

            app.Click("OpenButton");
            var dialog = app.FindOwnedWindow(PictureCurator.MainWindow.OpenDialogTitle);
            try
            {
                Select(DialogListItem(dialog, "2026-10 Lisbon"));
                ClickDialogOpen(dialog);
                Select(DialogListItem(dialog, "A_003.jpg"));
                ClickDialogOpen(dialog);
            }
            catch
            {
                try { ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close(); } catch { }
                throw;
            }

            app.WaitText("FileNameText", "A_003.jpg");
            Assert.Equal("3 of 5", app.Text("PositionText"));
        }

        [Fact]
        public void The_app_writes_only_to_its_isolated_settings_folder()
        {
            string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PictureCurator", "settings.json");
            DateTime? before = File.Exists(real) ? File.GetLastWriteTimeUtc(real) : null;

            string dataDir;
            using (var app = new AppSession(_dir))
            {
                app.KeepDataDir = true;
                app.WaitText("FileNameText", "A_001.jpg");
                dataDir = app.DataDir;
            }

            try
            {
                DateTime? after = File.Exists(real) ? File.GetLastWriteTimeUtc(real) : null;
                Assert.Equal(before, after);
                Assert.Contains("2026-10 Lisbon", File.ReadAllText(Path.Combine(dataDir, "settings.json")));
            }
            finally { TestSupport.TryDelete(dataDir); }
        }
    }
}

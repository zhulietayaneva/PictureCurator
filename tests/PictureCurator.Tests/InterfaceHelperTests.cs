using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PictureCurator.Controls;
using PictureCurator.Core;
using Xunit;

namespace PictureCurator.Tests
{
    /// <summary>Helpers behind the redesigned interface: key caps, filmstrip widths, shortcut display.</summary>
    public sealed class InterfaceHelperTests
    {
        [Theory]
        [InlineData("P", new[] { "P" })]
        [InlineData("Ctrl+Z", new[] { "Ctrl", "Z" })]
        [InlineData("Ctrl+Shift+E", new[] { "Ctrl", "Shift", "E" })]
        [InlineData("+", new[] { "+" })]
        [InlineData("Ctrl++", new[] { "Ctrl", "+" })]
        [InlineData("Num +", new[] { "Num +" })]
        [InlineData("Ctrl+Num +", new[] { "Ctrl", "Num +" })]
        [InlineData("Ctrl+Shift+Alt+Win+F2", new[] { "Ctrl", "Shift", "Alt", "Win", "F2" })]
        [InlineData("", new[] { "—" })]
        [InlineData(null, new[] { "—" })]
        public void KeyCaps_split_shortcuts_into_keys(string display, string[] expected)
        {
            Assert.Equal(expected, KeyCaps.Split(display));
        }

        [Fact]
        public void KeyCaps_match_every_default_binding()
        {
            foreach (var e in CommandCatalog.All)
            {
                var caps = KeyCaps.Split(Gesture.Parse(e.Default).Display);
                Assert.NotEmpty(caps);
                Assert.All(caps, c => Assert.False(string.IsNullOrWhiteSpace(c), e.Name));
            }
        }

        static BitmapSource Blank(int w, int h) => BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, new byte[w * h], w);

        [Fact]
        public void Filmstrip_cells_follow_the_photo_aspect_ratio()
        {
            Assert.Equal(96, ThumbWidthConverter.WidthFor(Blank(300, 200), 64));   // 3:2 landscape
            Assert.Equal(43, ThumbWidthConverter.WidthFor(Blank(200, 300), 64));   // 2:3 portrait
            Assert.Equal(64, ThumbWidthConverter.WidthFor(Blank(100, 100), 64));   // square
        }

        [Fact]
        public void Filmstrip_cells_have_sane_limits_and_a_placeholder_width()
        {
            Assert.Equal(96, ThumbWidthConverter.WidthFor(null, 64));                 // not loaded yet: 3:2
            Assert.Equal(ThumbWidthConverter.MinWidth, ThumbWidthConverter.WidthFor(Blank(10, 400), 64));
            Assert.Equal(System.Math.Round(64 * ThumbWidthConverter.MaxWidthFactor), ThumbWidthConverter.WidthFor(Blank(1000, 100), 64));
        }

        [Fact]
        public void Converter_reads_the_cell_height_parameter()
        {
            var c = new ThumbWidthConverter();
            Assert.Equal(108.0, c.Convert(Blank(300, 200), typeof(double), "72", System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Gesture_round_trips_and_shows_friendly_names()
        {
            var g = Gesture.Parse("Ctrl+OemPlus");
            Assert.Equal(Key.OemPlus, g.Key);
            Assert.Equal(ModifierKeys.Control, g.Modifiers);
            Assert.Equal("Ctrl+OemPlus", g.ToString());
            Assert.Equal("Ctrl+=", g.Display);
            Assert.Equal("→", Gesture.Parse("Right").Display);
            Assert.Equal("—", default(Gesture).Display);
        }

        [Theory]
        [InlineData(@"D:\Shoot\Rejected", @"D:\Shoot", @"D:\Shoot")]            // browsing Rejected keeps the open folder
        [InlineData(@"D:\Shoot\Selection", @"D:\Shoot", @"D:\Shoot")]
        [InlineData(@"D:\Shoot\rejected\", @"D:\Shoot", @"D:\Shoot")]           // case and trailing slash
        [InlineData(@"D:\Shoot", @"D:\Shoot", @"D:\Shoot")]
        [InlineData(@"D:\Shoot\Rejected", null, @"D:\Shoot")]                   // opened directly: its parent owns it
        [InlineData(@"D:\Other", @"D:\Shoot", @"D:\Other")]                     // a different folder becomes the root
        [InlineData(@"D:\Shoot\Day 2", @"D:\Shoot", @"D:\Shoot\Day 2")]
        public void Destinations_always_belong_to_the_open_folder(string path, string currentRoot, string expected)
        {
            Assert.Equal(expected, PictureCurator.MainWindow.ResolveRoot(path, currentRoot, "Selection", "Rejected"));
        }

        [Fact]
        public void Open_with_nothing_selected_opens_the_folder_shown_otherwise_the_dialog_handles_it()
        {
            string dir = TestSupport.NewTempDir("pick");
            try
            {
                string parent = System.IO.Path.Combine(dir, "Trip");
                string child = System.IO.Path.Combine(parent, "Day 1");
                System.IO.Directory.CreateDirectory(child);
                string photo = System.IO.Path.Combine(parent, "IMG_1.jpg");
                System.IO.File.WriteAllText(photo, "x");

                // nothing selected → the folder shown, even one that has subfolders
                Assert.Equal(parent, PictureCurator.Core.PhotoFolderPicker.FolderForOpen("", null, parent));
                Assert.Equal(parent, PictureCurator.Core.PhotoFolderPicker.FolderForOpen(null, parent + "\\", parent));
                // a selected folder is gone into, a selected or typed photo is opened, by the dialog itself
                Assert.Null(PictureCurator.Core.PhotoFolderPicker.FolderForOpen("", child, parent));
                Assert.Null(PictureCurator.Core.PhotoFolderPicker.FolderForOpen("IMG_1.jpg", photo, parent));
                Assert.Null(PictureCurator.Core.PhotoFolderPicker.FolderForOpen("IMG_1.jpg", null, parent));
                // a virtual location such as This PC has no folder to open
                Assert.Null(PictureCurator.Core.PhotoFolderPicker.FolderForOpen("", null, null));
            }
            finally { TestSupport.TryDelete(dir); }
        }

        [Fact]
        public void Open_dialog_filter_lists_photo_types_then_all_files()
        {
            var f = PictureCurator.MainWindow.PhotoFilters();
            Assert.Equal("Photos", f[0].Name);
            Assert.Contains("*.cr3", f[0].Spec);
            Assert.Contains("*.jpg", f[0].Spec);
            Assert.Equal(("All files", "*.*"), f[^1]);
        }

        [Fact]
        public void Grid_toggle_has_a_default_key_that_clashes_with_nothing()
        {
            var defaults = CommandCatalog.All.Select(e => e.Default).ToList();
            Assert.Equal("G", CommandCatalog.All.Single(e => e.Id == CommandId.ToggleGrid).Default);
            Assert.Equal(defaults.Count, defaults.Distinct().Count());
        }
    }
}

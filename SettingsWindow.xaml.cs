using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using PictureCurator.Controls;
using PictureCurator.Core;

namespace PictureCurator
{
    public partial class SettingsWindow : Window
    {
        public sealed class KeyRow : INotifyPropertyChanged
        {
            public CommandId Id { get; set; }
            public string Name { get; set; }
            Gesture _g;
            public Gesture Gesture
            {
                get => _g;
                set
                {
                    _g = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Caps)));
                }
            }
            public string Display => _g.Display;
            public string[] Caps => KeyCaps.Split(_g.Display);
            public event PropertyChangedEventHandler PropertyChanged;
        }

        readonly AppSettings _s;
        readonly List<KeyRow> _rows;

        public SettingsWindow(AppSettings s)
        {
            _s = s;
            InitializeComponent();
            SelName.Text = s.SelectionFolderName;
            RejName.Text = s.RejectedFolderName;
            PairCheck.IsChecked = s.PairRawWithJpeg;
            SidecarCheck.IsChecked = s.MoveSidecars;
            SidecarExts.Text = s.SidecarExtensions;
            SortName.IsChecked = s.Sort == SortMode.FileName;
            SortDate.IsChecked = s.Sort == SortMode.DateModified;
            PlaceholderCheck.IsChecked = s.ShowPlaceholderWhileDecoding;
            KeepZoomCheck.IsChecked = s.KeepZoomWhenNavigating;
            ReopenCheck.IsChecked = s.ReopenLastFolder;
            AheadBox.Text = s.PreloadAhead.ToString();
            BehindBox.Text = s.PreloadBehind.ToString();

            _rows = CommandCatalog.All.Select(e => new KeyRow
            {
                Id = e.Id,
                Name = e.Name,
                Gesture = Gesture.Parse(CommandCatalog.GetBinding(s, e.Id)),
            }).ToList();
            KeyList.ItemsSource = _rows;

            SourceInitialized += (o, e) =>
            {
                try
                {
                    var hwnd = new WindowInteropHelper(this).Handle;
                    int on = 1; DwmSetWindowAttribute(hwnd, 20, ref on, 4);
                    int cap = 0x001B1919; DwmSetWindowAttribute(hwnd, 35, ref cap, 4);
                }
                catch { }
            };
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void KeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var box = (TextBox)sender;
            var row = (KeyRow)box.Tag;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            e.Handled = true;
            if (key == Key.Tab) { box.MoveFocus(new TraversalRequest(Keyboard.Modifiers == ModifierKeys.Shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next)); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
            if (key == Key.Back || key == Key.Delete) { row.Gesture = default; StopListening(box); return; }
            if (key == Key.Escape || key == Key.F11) return; // reserved for fullscreen
            var g = new Gesture(key, Keyboard.Modifiers);
            foreach (var other in _rows.Where(r => r != row && r.Gesture.Equals(g))) other.Gesture = default; // a key does one thing
            row.Gesture = g;
            StopListening(box);
        }

        /// <summary>Leaves the "Press keys…" state so the row shows the key caps it just got.</summary>
        static void StopListening(TextBox box)
        {
            var scope = FocusManager.GetFocusScope(box);
            FocusManager.SetFocusedElement(scope, null);
            Keyboard.ClearFocus();
        }

        void ShowDestinationsError(string message)
        {
            NavList.SelectedIndex = 0;
            MessageBox.Show(this, message, "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            SelName.Focus();
        }

        void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PageDestinations == null) return; // fires during InitializeComponent
            int i = NavList.SelectedIndex;
            PageDestinations.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
            PageFiles.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
            PageViewing.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
            PageKeys.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
        }

        void ResetKeys_Click(object sender, RoutedEventArgs e)
        {
            foreach (var r in _rows) r.Gesture = Gesture.Parse(CommandCatalog.All.First(c => c.Id == r.Id).Default);
        }

        void Save_Click(object sender, RoutedEventArgs e)
        {
            string sel = AppSettings.CleanFolderName(SelName.Text, "");
            string rej = AppSettings.CleanFolderName(RejName.Text, "");
            if (sel.Length == 0 || rej.Length == 0)
            {
                ShowDestinationsError("Folder names cannot be empty or contain \\ / : * ? \" < > |");
                return;
            }
            if (string.Equals(sel, rej, StringComparison.OrdinalIgnoreCase))
            {
                ShowDestinationsError("The two destination folders need different names.");
                return;
            }
            _s.SelectionFolderName = sel;
            _s.RejectedFolderName = rej;
            _s.PairRawWithJpeg = PairCheck.IsChecked == true;
            _s.MoveSidecars = SidecarCheck.IsChecked == true;
            _s.SidecarExtensions = SidecarExts.Text.Trim();
            _s.Sort = SortDate.IsChecked == true ? SortMode.DateModified : SortMode.FileName;
            _s.ShowPlaceholderWhileDecoding = PlaceholderCheck.IsChecked == true;
            _s.KeepZoomWhenNavigating = KeepZoomCheck.IsChecked == true;
            _s.ReopenLastFolder = ReopenCheck.IsChecked == true;
            if (int.TryParse(AheadBox.Text, out int a)) _s.PreloadAhead = a;
            if (int.TryParse(BehindBox.Text, out int b)) _s.PreloadBehind = b;
            foreach (var r in _rows) _s.KeyBindings[r.Id.ToString()] = r.Gesture.ToString();
            _s.Normalize();
            DialogResult = true;
        }
    }
}

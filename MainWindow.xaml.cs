using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PictureCurator.Core;

namespace PictureCurator
{
    public partial class MainWindow : Window
    {
        const double FilmCellWidth = 104; // 100 + 2*2 margin

        readonly AppSettings S;
        readonly Preloader _pre;
        readonly ThumbnailService _thumbs;
        readonly string _startPath;
        readonly List<MoveRecord> _undo = new List<MoveRecord>();
        readonly Dictionary<PhotoItem, List<KeyValuePair<string, string>>> _infoCache = new Dictionary<PhotoItem, List<KeyValuePair<string, string>>>();
        readonly DispatcherTimer _fitTimer;
        readonly DispatcherTimer _saveTimer;

        ObservableCollection<PhotoItem> _items = new ObservableCollection<PhotoItem>();
        Dictionary<Gesture, CommandId> _keys;
        string _folder;          // folder being shown
        string _root;            // folder that owns Selection/Rejected (parent when reviewing one of them)
        int _index = -1;
        int _selCount, _rejCount;
        int _openGeneration, _infoRequest;
        bool _syncingFilmstrip;
        bool _fullscreen;
        WindowState _preFullscreenState;
        PhotoItem _watchedThumbItem;
        FolderNode _recentHeader;
        ScrollViewer _filmScroll;

        // Opt-in timing trace (set PICTURECURATOR_TRACE=1) used for performance testing.
        static readonly bool Trace = Environment.GetEnvironmentVariable("PICTURECURATOR_TRACE") == "1";
        readonly Stopwatch _navClock = new Stopwatch();
        void TraceLine(string msg)
        {
            if (!Trace) return;
            try { File.AppendAllText(Path.Combine(AppSettings.LocalDataDir, "trace.log"), $"{DateTime.Now:HH:mm:ss.fff}  {msg}{Environment.NewLine}"); } catch { }
        }

        PhotoItem Current => _index >= 0 && _index < _items.Count ? _items[_index] : null;
        string SelectionDir => _root == null ? null : Path.Combine(_root, S.SelectionFolderName);
        string RejectedDir => _root == null ? null : Path.Combine(_root, S.RejectedFolderName);

        public MainWindow(AppSettings settings, string startPath)
        {
            S = settings;
            _startPath = startPath;
            InitializeComponent();

            FolderNode.SettingsProvider = () => S;
            _keys = CommandCatalog.BuildMap(S);
            _thumbs = new ThumbnailService(Dispatcher);
            _pre = new Preloader(2); // 2 parallel RAW decodes stay ahead of fast culling; more only costs memory
            _pre.Completed += (item, img, err) => Dispatcher.BeginInvoke(new Action(() => OnDecoded(item, img, err)));

            Filmstrip.ItemsSource = _items;
            Viewer.ViewChanged += UpdateZoomText;
            Viewer.FitBoxChanged += () =>
            {
                _pre.FitTarget = Viewer.CurrentFitBox;
                _fitTimer.Stop(); _fitTimer.Start();
            };
            _fitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _fitTimer.Tick += (s, e) => { _fitTimer.Stop(); EnsureFitBitmap(); };
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); S.Save(); };

            RestorePlacement();
            ApplyPanels();
            UpdateKeyHints();
            BuildFolderTree();

            SourceInitialized += (s, e) => ApplyDarkTitleBar();
            Loaded += OnLoaded;
            Closing += OnClosing;
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewMouseDown += OnPreviewMouseDown;
            Drop += OnDrop;
            DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
        }

        // ================================================================== startup / shutdown

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            _filmScroll = FindChild<ScrollViewer>(Filmstrip);
            _pre.FitTarget = Viewer.CurrentFitBox;
            string p = _startPath;
            if (!string.IsNullOrEmpty(p))
            {
                p = p.Trim('"');
                if (Directory.Exists(p)) { OpenFolder(p); return; }
                if (File.Exists(p)) { OpenFolder(Path.GetDirectoryName(Path.GetFullPath(p)), Path.GetFullPath(p)); return; }
            }
            if (S.ReopenLastFolder && !string.IsNullOrEmpty(S.LastFolder) && Directory.Exists(S.LastFolder))
                OpenFolder(S.LastFolder);
            else
                UpdateTexts();
        }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_fullscreen) ToggleFullscreen();
            var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            S.Window.Left = b.Left; S.Window.Top = b.Top; S.Window.Width = b.Width; S.Window.Height = b.Height;
            S.Window.Maximized = WindowState == WindowState.Maximized;
            S.Save();
            _pre.Dispose();
        }

        void RestorePlacement()
        {
            var w = S.Window;
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (!double.IsNaN(w.Left) && !double.IsNaN(w.Top) && w.Width > 300 && w.Height > 200 &&
                vs.IntersectsWith(new Rect(w.Left + 40, w.Top + 10, Math.Max(1, w.Width - 80), 40)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = w.Left; Top = w.Top; Width = w.Width; Height = w.Height;
            }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (w.Maximized) WindowState = WindowState.Maximized;
        }

        void SaveSoon() { _saveTimer.Stop(); _saveTimer.Start(); }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void ApplyDarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int on = 1;
                DwmSetWindowAttribute(hwnd, 20, ref on, 4);              // immersive dark mode
                int caption = 0x001E1E1E;                                // COLORREF 0x00BBGGRR
                DwmSetWindowAttribute(hwnd, 35, ref caption, 4);         // caption colour (Win11)
                int text = 0x00DADADA;
                DwmSetWindowAttribute(hwnd, 36, ref text, 4);
            }
            catch { }
        }

        // ================================================================== folders

        async void OpenFolder(string path, string selectFile = null)
        {
            try { path = Path.GetFullPath(path); } catch { }
            if (path.Length > 3) path = path.TrimEnd('\\');
            if (!Directory.Exists(path)) { ShowError("Folder not found: " + path); return; }

            int gen = ++_openGeneration;
            string name = Path.GetFileName(path);
            string parent = Path.GetDirectoryName(path);
            bool review = parent != null &&
                          (Eq(name, S.SelectionFolderName) || Eq(name, S.RejectedFolderName));
            string root = review ? parent : path;

            List<PhotoItem> list;
            int sel, rej;
            try
            {
                var settings = S;
                (list, sel, rej) = await Task.Run(() => (
                    FolderScanner.Scan(path, settings),
                    FolderScanner.CountPhotos(Path.Combine(root, settings.SelectionFolderName), settings),
                    FolderScanner.CountPhotos(Path.Combine(root, settings.RejectedFolderName), settings)));
            }
            catch (Exception ex) { ShowError("Could not read folder: " + ex.Message); return; }
            if (gen != _openGeneration) return; // a newer request won

            _folder = path;
            _root = root;
            _selCount = sel; _rejCount = rej;
            _thumbs.Reset();
            _pre.Clear();
            _infoCache.Clear();
            if (_watchedThumbItem != null) { _watchedThumbItem.PropertyChanged -= OnWatchedThumbChanged; _watchedThumbItem = null; }

            _syncingFilmstrip = true;
            _items = new ObservableCollection<PhotoItem>(list);
            Filmstrip.ItemsSource = _items;
            _syncingFilmstrip = false;
            _index = -1;

            S.LastFolder = path;
            S.AddRecent(path);
            RefreshRecent();
            SaveSoon();

            FolderText.Text = path;
            FolderText.ToolTip = path;
            ReviewTag.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            if (review)
            {
                bool inSel = Eq(name, S.SelectionFolderName);
                ReviewText.Text = inSel
                    ? $"Reviewing {S.SelectionFolderName} · Reject moves to {S.RejectedFolderName}"
                    : $"Reviewing {S.RejectedFolderName} · Select moves to {S.SelectionFolderName}";
            }
            EmptyState.Visibility = Visibility.Collapsed;

            int start = 0;
            if (selectFile != null)
            {
                int i = list.FindIndex(p => Eq(p.Path, selectFile) || p.Companions.Any(c => Eq(c, selectFile)));
                if (i >= 0) start = i;
            }
            Navigate(start);
        }

        void BuildFolderTree()
        {
            var roots = new ObservableCollection<FolderNode>();

            var quick = FolderNode.Header("Quick access");
            void AddQuick(string p, string label, string glyph)
            {
                if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) quick.Children.Add(FolderNode.Folder(p, label, glyph));
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            AddQuick(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Pictures", "");
            AddQuick(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Desktop", "");
            AddQuick(Path.Combine(home, "Downloads"), "Downloads", "");
            string od = Environment.GetEnvironmentVariable("OneDrive");
            if (!string.IsNullOrEmpty(od)) AddQuick(Path.Combine(od, "Pictures"), "OneDrive Pictures", "");
            roots.Add(quick);

            _recentHeader = FolderNode.Header("Recent");
            roots.Add(_recentHeader);
            RefreshRecent();

            var pc = FolderNode.Header("This PC");
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (d.DriveType == DriveType.Removable ? "Removable" : "Local Disk") : d.VolumeLabel;
                        string glyph = d.DriveType == DriveType.Removable ? "" : d.DriveType == DriveType.Network ? "" : "";
                        pc.Children.Add(FolderNode.Folder(d.RootDirectory.FullName, $"{label} ({d.Name.TrimEnd('\\')})", glyph));
                    }
                    catch { }
                }
            }
            catch { }
            roots.Add(pc);
            FolderTree.ItemsSource = roots;
        }

        void RefreshRecent()
        {
            if (_recentHeader == null) return;
            _recentHeader.Children.Clear();
            foreach (var r in S.RecentFolders.Where(Directory.Exists).Take(6))
                _recentHeader.Children.Add(FolderNode.Folder(r, null, ""));
        }

        void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is FolderNode n && n.Path != null && !Eq(n.Path.TrimEnd('\\'), _folder?.TrimEnd('\\')))
                OpenFolder(n.Path);
        }

        void PickFolder()
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder of photos" };
            if (_folder != null && Directory.Exists(_folder)) dlg.InitialDirectory = _folder;
            if (dlg.ShowDialog(this) == true) OpenFolder(dlg.FolderName);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                string p = paths[0];
                if (Directory.Exists(p)) OpenFolder(p);
                else if (File.Exists(p)) OpenFolder(Path.GetDirectoryName(p), p);
            }
        }

        // ================================================================== navigation & display

        void Navigate(int index, PhotoItem previous = null)
        {
            previous ??= Current;
            if (_items.Count == 0)
            {
                _index = -1;
                _pre.SetWanted(Array.Empty<PhotoItem>(), previous);
                ShowFolderDone();
                UpdateTexts();
                return;
            }
            index = Math.Clamp(index, 0, _items.Count - 1);
            _index = index;
            var item = _items[index];

            _syncingFilmstrip = true;
            Filmstrip.SelectedIndex = index;
            _syncingFilmstrip = false;
            CenterFilmstrip(index);

            var wanted = new List<PhotoItem> { item };
            for (int k = 1; k <= S.PreloadAhead && index + k < _items.Count; k++) wanted.Add(_items[index + k]);
            for (int k = 1; k <= S.PreloadBehind && index - k >= 0; k++) wanted.Add(_items[index - k]);
            _pre.SetWanted(wanted, previous);

            if (_watchedThumbItem != null) _watchedThumbItem.PropertyChanged -= OnWatchedThumbChanged;
            _watchedThumbItem = null;

            _navClock.Restart();
            if (_pre.TryGet(item, out var img, out var err))
            {
                TraceLine($"nav {item.FileName}: ready (preloaded)");
                ShowDecoded(img);
            }
            else if (err != null)
            {
                Viewer.SetMessage($"{item.FileName}\n\n{err}");
                RenderingBadge.Visibility = Visibility.Collapsed;
            }
            else
            {
                var thumb = S.ShowPlaceholderWhileDecoding ? item.Thumbnail : null;
                Viewer.SetPlaceholder(thumb);
                if (S.ShowPlaceholderWhileDecoding && thumb == null)
                {
                    _watchedThumbItem = item;
                    item.PropertyChanged += OnWatchedThumbChanged;
                }
                RenderingBadge.Visibility = Visibility.Visible;
            }

            if (S.ShowInfoPanel) LoadInfo(item);
            if (_fullscreen) ShowToast("", Brushes.Transparent, item.FileName, $"{index + 1} / {_items.Count}", 0.7);
            UpdateTexts();
        }

        void OnWatchedThumbChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (sender is PhotoItem it && it == Current && !Viewer.HasImage && RenderingBadge.Visibility == Visibility.Visible)
                Viewer.SetPlaceholder(it.ThumbnailIfLoaded);
        }

        void OnDecoded(PhotoItem item, DecodedImage img, string error)
        {
            if (item != Current) return;
            if (img != null) TraceLine($"nav {item.FileName}: shown after {_navClock.ElapsedMilliseconds} ms (decode {img.DecodeMs} ms), private {Process.GetCurrentProcess().PrivateMemorySize64 >> 20} MB");
            if (img != null) ShowDecoded(img);
            else
            {
                Viewer.SetMessage($"{item.FileName}\n\n{error}");
                RenderingBadge.Visibility = Visibility.Collapsed;
            }
        }

        void ShowDecoded(DecodedImage img)
        {
            Viewer.SetImage(img, S.KeepZoomWhenNavigating);
            RenderingBadge.Visibility = Visibility.Collapsed;
            EnsureFitBitmap();
        }

        /// <summary>Makes sure the shown image has a high-quality downscaled copy for the current viewport.</summary>
        void EnsureFitBitmap()
        {
            var img = Viewer.Image;
            var box = Viewer.CurrentFitBox;
            if (img == null || box == null) return;
            double s = box.ScaleFor(img.Width, img.Height);
            if (s >= 1.0) return;
            var fit = img.Fit;
            double ew = img.Width * s, eh = img.Height * s;
            if (fit != null && Math.Abs(fit.PixelWidth - ew) <= 1.5 && Math.Abs(fit.PixelHeight - eh) <= 1.5) return;
            Task.Run(() => ImageDecoder.Downscale(img.Full, s)).ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion) return;
                img.Fit = t.Result;
                if (Viewer.Image == img) Viewer.RefreshFit();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void ShowFolderDone()
        {
            RenderingBadge.Visibility = Visibility.Collapsed;
            if (_folder == null) { Viewer.Clear(); return; }
            bool sortedSome = _selCount + _rejCount > 0 && _root == _folder;
            Viewer.SetMessage(sortedSome
                ? $"All photos in this folder are sorted.\n\n{_selCount} selected   ·   {_rejCount} rejected"
                : "No photos in this folder.");
        }

        void CenterFilmstrip(int index)
        {
            if (_filmScroll == null) _filmScroll = FindChild<ScrollViewer>(Filmstrip);
            if (_filmScroll == null || FilmstripHost.Visibility != Visibility.Visible) return;
            double target = index * FilmCellWidth - (_filmScroll.ViewportWidth - FilmCellWidth) / 2;
            _filmScroll.ScrollToHorizontalOffset(Math.Max(0, target));
        }

        void UpdateTexts()
        {
            var c = Current;
            FileNameText.Text = c?.FileName ?? "";
            FileNameText.ToolTip = c?.Path;
            PositionText.Text = c != null ? $"{_index + 1} / {_items.Count}" : "";
            SelCountText.Text = _selCount.ToString("N0");
            RejCountText.Text = _rejCount.ToString("N0");
            RemainingCountText.Text = _items.Count.ToString("N0");
            Title = c != null ? $"{c.FileName} — Picture Curator" : "Picture Curator";
            bool has = c != null;
            SelectButton.IsEnabled = RejectButton.IsEnabled = SkipButton.IsEnabled = has;
            UndoButton.IsEnabled = _undo.Count > 0;
            EmptyState.Visibility = _folder == null ? Visibility.Visible : Visibility.Collapsed;
            UpdateZoomText();
        }

        void UpdateZoomText()
        {
            ZoomText.Text = Viewer.HasImage ? (Viewer.IsFit ? $"Fit  {Viewer.Zoom * 100:0}%" : $"{Viewer.Zoom * 100:0}%") : "";
        }

        async void LoadInfo(PhotoItem item)
        {
            int req = ++_infoRequest;
            if (!_infoCache.TryGetValue(item, out var info))
            {
                try { info = await InfoReader.ReadAsync(item); }
                catch { info = new List<KeyValuePair<string, string>>(); }
                if (_infoCache.Count > 200) _infoCache.Clear();
                _infoCache[item] = info;
            }
            if (req == _infoRequest && item == Current) InfoList.ItemsSource = info;
        }

        // ================================================================== culling actions

        void Move(MoveKind kind)
        {
            var item = Current;
            if (item == null || _root == null) return;
            string destName = kind == MoveKind.Select ? S.SelectionFolderName : S.RejectedFolderName;
            string destDir = Path.Combine(_root, destName);
            if (Eq(destDir, _folder))
            {
                ShowToast("", Brushes.Gray, $"Already in {destName}", item.FileName);
                return;
            }

            MoveRecord rec;
            try { rec = FileMover.Move(item, destDir, kind, S.MoveSidecars); }
            catch (Exception ex)
            {
                ShowError($"Could not move {item.FileName}: {ex.Message}");
                return;
            }
            rec.Index = _index;
            _undo.Add(rec);
            if (_undo.Count > 2000) _undo.RemoveAt(0);
            AdjustCounts(rec.SourceDir, rec.DestDir);

            int idx = _index;
            _syncingFilmstrip = true;
            _items.RemoveAt(idx);
            _syncingFilmstrip = false;
            _index = -1;
            Navigate(Math.Min(idx, _items.Count - 1), item);

            int extra = rec.Moves.Count - 1;
            string sub = item.FileName + (extra > 0 ? $"  +{extra} file{(extra > 1 ? "s" : "")}" : "");
            if (kind == MoveKind.Select) ShowToast("", (Brush)FindResource("SelectBrush"), "Selected", sub);
            else ShowToast("", (Brush)FindResource("RejectBrush"), "Rejected", sub);
        }

        void Undo()
        {
            if (_undo.Count == 0) { ShowToast("", Brushes.Gray, "Nothing to undo", ""); return; }
            var rec = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            try { FileMover.Undo(rec); }
            catch (Exception ex)
            {
                ShowError("Undo failed: " + ex.Message);
                UpdateTexts();
                return;
            }
            AdjustCounts(rec.DestDir, rec.SourceDir);

            if (Eq(rec.SourceDir, _folder))
            {
                var cmp = FolderScanner.GetComparer(S.Sort);
                int pos = 0;
                while (pos < _items.Count && cmp.Compare(_items[pos], rec.Item) < 0) pos++;
                _syncingFilmstrip = true;
                _items.Insert(pos, rec.Item);
                _syncingFilmstrip = false;
                Navigate(pos);
            }
            else if (Eq(rec.DestDir, _folder))
            {
                string movedPrimary = rec.Moves[0].To;
                int i = _items.ToList().FindIndex(p => Eq(p.Path, movedPrimary));
                if (i >= 0)
                {
                    var cur = Current;
                    _syncingFilmstrip = true;
                    _items.RemoveAt(i);
                    _syncingFilmstrip = false;
                    int ni = cur != null ? _items.IndexOf(cur) : -1;
                    Navigate(ni >= 0 ? ni : Math.Min(i, _items.Count - 1), cur);
                }
                else UpdateTexts();
            }
            else UpdateTexts();

            ShowToast("", (Brush)FindResource("AccentBrush"), "Restored", $"{rec.Item.FileName} → {Path.GetFileName(rec.SourceDir)}");
        }

        void AdjustCounts(string fromDir, string toDir)
        {
            if (Eq(fromDir, SelectionDir)) _selCount--;
            if (Eq(fromDir, RejectedDir)) _rejCount--;
            if (Eq(toDir, SelectionDir)) _selCount++;
            if (Eq(toDir, RejectedDir)) _rejCount++;
            _selCount = Math.Max(0, _selCount);
            _rejCount = Math.Max(0, _rejCount);
        }

        // ================================================================== commands & keys

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is TextBoxBase) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape && _fullscreen) { ToggleFullscreen(); e.Handled = true; return; }
            if (key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None) { if (!e.IsRepeat) ToggleFullscreen(); e.Handled = true; return; }

            if (_keys.TryGetValue(new Gesture(key, Keyboard.Modifiers), out var cmd))
            {
                e.Handled = true;
                bool repeatable = cmd == CommandId.Next || cmd == CommandId.Previous || cmd == CommandId.Skip ||
                                  cmd == CommandId.ZoomIn || cmd == CommandId.ZoomOut;
                if (e.IsRepeat && !repeatable) return; // never move/undo files because a key is held down
                Execute(cmd);
            }
        }

        void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.XButton1) { Execute(CommandId.Previous); e.Handled = true; }
            else if (e.ChangedButton == MouseButton.XButton2) { Execute(CommandId.Next); e.Handled = true; }
        }

        void Execute(CommandId cmd)
        {
            switch (cmd)
            {
                case CommandId.Select: Move(MoveKind.Select); break;
                case CommandId.Reject: Move(MoveKind.Reject); break;
                case CommandId.Skip:
                case CommandId.Next: if (_index < _items.Count - 1) Navigate(_index + 1); break;
                case CommandId.Previous: if (_index > 0) Navigate(_index - 1); break;
                case CommandId.First: if (_items.Count > 0) Navigate(0); break;
                case CommandId.Last: if (_items.Count > 0) Navigate(_items.Count - 1); break;
                case CommandId.Undo: Undo(); break;
                case CommandId.ToggleZoom: Viewer.ToggleZoom(); break;
                case CommandId.ZoomIn: Viewer.ZoomStep(1.25); break;
                case CommandId.ZoomOut: Viewer.ZoomStep(0.8); break;
                case CommandId.Fullscreen: ToggleFullscreen(); break;
                case CommandId.ToggleFilmstrip: S.ShowFilmstrip = !S.ShowFilmstrip; ApplyPanels(); SaveSoon(); break;
                case CommandId.ToggleSidebar: S.ShowSidebar = !S.ShowSidebar; ApplyPanels(); SaveSoon(); break;
                case CommandId.ToggleInfo: S.ShowInfoPanel = !S.ShowInfoPanel; ApplyPanels(); SaveSoon(); break;
                case CommandId.OpenFolder: PickFolder(); break;
                case CommandId.Refresh: if (_folder != null) OpenFolder(_folder, Current?.Path); break;
                case CommandId.ShowInExplorer:
                    if (Current != null) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Current.Path}\"") { UseShellExecute = true });
                    break;
                case CommandId.Settings: OpenSettings(); break;
            }
        }

        void ApplyPanels()
        {
            bool fs = _fullscreen;
            TopBar.Visibility = fs ? Visibility.Collapsed : Visibility.Visible;
            ActionBar.Visibility = fs ? Visibility.Collapsed : Visibility.Visible;
            FilmstripHost.Visibility = !fs && S.ShowFilmstrip ? Visibility.Visible : Visibility.Collapsed;
            bool side = !fs && S.ShowSidebar;
            Sidebar.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
            SidebarSplitter.Visibility = Sidebar.Visibility;
            SidebarColumn.Width = side ? new GridLength(S.SidebarWidth) : new GridLength(0);
            SidebarColumn.MinWidth = side ? 160 : 0;
            InfoPanel.Visibility = !fs && S.ShowInfoPanel ? Visibility.Visible : Visibility.Collapsed;
            Viewer.Margin = fs ? new Thickness(0) : new Thickness(6);
            ViewerHost.Background = fs ? Brushes.Black : (Brush)FindResource("ViewerBrush");

            SidebarToggle.IsChecked = S.ShowSidebar;
            FilmstripToggle.IsChecked = S.ShowFilmstrip;
            InfoToggle.IsChecked = S.ShowInfoPanel;
            if (S.ShowInfoPanel && Current != null) LoadInfo(Current);
            if (FilmstripHost.Visibility == Visibility.Visible && _index >= 0)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => CenterFilmstrip(_index)));
        }

        void ToggleFullscreen()
        {
            if (!_fullscreen)
            {
                _fullscreen = true;
                _preFullscreenState = WindowState;
                ApplyPanels();
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                _fullscreen = false;
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                WindowState = _preFullscreenState == WindowState.Minimized ? WindowState.Normal : _preFullscreenState;
                ApplyPanels();
                ApplyDarkTitleBar();
            }
        }

        void OpenSettings()
        {
            string oldSel = S.SelectionFolderName, oldRej = S.RejectedFolderName, oldSide = S.SidecarExtensions;
            bool oldPair = S.PairRawWithJpeg; var oldSort = S.Sort;
            var w = new SettingsWindow(S) { Owner = this };
            if (w.ShowDialog() != true) return;
            S.Normalize();
            S.Save();
            _keys = CommandCatalog.BuildMap(S);
            UpdateKeyHints();
            ApplyPanels();
            bool rescan = oldSel != S.SelectionFolderName || oldRej != S.RejectedFolderName || oldSide != S.SidecarExtensions
                          || oldPair != S.PairRawWithJpeg || oldSort != S.Sort;
            if (rescan && _folder != null) OpenFolder(_folder, Current?.Path);
            else if (Current != null) Navigate(_index);
        }

        void UpdateKeyHints()
        {
            string H(CommandId id) => Gesture.Parse(CommandCatalog.GetBinding(S, id)).Display;
            SelectHint.Text = H(CommandId.Select);
            RejectHint.Text = H(CommandId.Reject);
            SkipHint.Text = H(CommandId.Skip);
            UndoHint.Text = H(CommandId.Undo);
            SelectButton.ToolTip = $"Move to the {S.SelectionFolderName} folder ({SelectHint.Text})";
            RejectButton.ToolTip = $"Move to the {S.RejectedFolderName} folder ({RejectHint.Text})";
            SkipButton.ToolTip = $"Leave this photo where it is and go to the next one ({SkipHint.Text})";
        }

        // ================================================================== toast

        public void ShowError(string message) => ShowToast("", (Brush)FindResource("RejectBrush"), message, "", 4.0);

        void ShowToast(string glyph, Brush glyphBrush, string text, string sub, double seconds = 1.3)
        {
            ToastIcon.Text = glyph;
            ToastIcon.Foreground = glyphBrush;
            ToastIcon.Visibility = string.IsNullOrEmpty(glyph) ? Visibility.Collapsed : Visibility.Visible;
            ToastText.Text = text;
            ToastSub.Text = sub ?? "";
            ToastSub.Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible;
            var anim = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(350)) { BeginTime = TimeSpan.FromSeconds(seconds) };
            Toast.BeginAnimation(OpacityProperty, null);
            Toast.Opacity = 1;
            Toast.BeginAnimation(OpacityProperty, anim);
        }

        // ================================================================== UI event handlers

        void OpenFolder_Click(object sender, RoutedEventArgs e) => PickFolder();
        void Select_Click(object sender, RoutedEventArgs e) => Execute(CommandId.Select);
        void Reject_Click(object sender, RoutedEventArgs e) => Execute(CommandId.Reject);
        void Skip_Click(object sender, RoutedEventArgs e) => Execute(CommandId.Skip);
        void Undo_Click(object sender, RoutedEventArgs e) => Execute(CommandId.Undo);
        void Fit_Click(object sender, RoutedEventArgs e) => Viewer.ZoomToFit();
        void Zoom100_Click(object sender, RoutedEventArgs e) => Viewer.ZoomTo(1.0);
        void ZoomIn_Click(object sender, RoutedEventArgs e) => Viewer.ZoomStep(1.25);
        void ZoomOut_Click(object sender, RoutedEventArgs e) => Viewer.ZoomStep(0.8);
        void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();
        void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
        void SidebarToggle_Click(object sender, RoutedEventArgs e) => Execute(CommandId.ToggleSidebar);
        void FilmstripToggle_Click(object sender, RoutedEventArgs e) => Execute(CommandId.ToggleFilmstrip);
        void InfoToggle_Click(object sender, RoutedEventArgs e) => Execute(CommandId.ToggleInfo);

        void SidebarSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            S.SidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, 160, 600);
            SaveSoon();
        }

        void Filmstrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingFilmstrip) return;
            int i = Filmstrip.SelectedIndex;
            if (i >= 0 && i != _index) Navigate(i);
        }

        void Filmstrip_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_filmScroll == null) _filmScroll = FindChild<ScrollViewer>(Filmstrip);
            if (_filmScroll == null) return;
            _filmScroll.ScrollToHorizontalOffset(_filmScroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        }

        // ================================================================== helpers

        static bool Eq(string a, string b) =>
            a != null && b != null && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T t) return t;
                var r = FindChild<T>(child);
                if (r != null) return r;
            }
            return null;
        }
    }
}

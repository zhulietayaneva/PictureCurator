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
using System.Windows.Shell;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PictureCurator.Controls;
using PictureCurator.Core;

namespace PictureCurator
{
    public partial class MainWindow : Window
    {
        readonly AppSettings S;
        readonly Preloader _pre;
        readonly ThumbnailService _thumbs;
        readonly string _startPath;
        readonly List<MoveRecord> _undo = new List<MoveRecord>();
        readonly Dictionary<PhotoItem, List<KeyValuePair<string, string>>> _infoCache = new Dictionary<PhotoItem, List<KeyValuePair<string, string>>>();
        readonly DispatcherTimer _fitTimer;
        readonly DispatcherTimer _saveTimer;
        readonly DispatcherTimer _hudTimer;

        ObservableCollection<PhotoItem> _items = new ObservableCollection<PhotoItem>();
        Dictionary<Gesture, CommandId> _keys;
        string _folder;          // folder being shown
        string _root;            // folder that owns Selection/Rejected (parent when reviewing one of them)
        int _index = -1;
        int _selCount, _rejCount, _rootCount;
        int _openGeneration, _infoRequest;
        bool _syncingFilmstrip;
        bool _fullscreen;
        WindowState _preFullscreenState;
        PhotoItem _watchedThumbItem;
        FolderNode _recentHeader, _openHeader;
        ObservableCollection<FolderNode> _treeRoots;
        string _sessionKey;      // root|selection|rejected the "Open folder" sidebar section was built for
        bool _gridMode;
        int _gridCols = 1;
        double _gridCellWidth;
        readonly ObservableCollection<GridRow> _gridRows = new ObservableCollection<GridRow>();
        PhotoItem _marked;       // photo whose IsCurrent is set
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
            FolderNode.CountProvider = p => Eq(p, SelectionDir) ? _selCount : Eq(p, RejectedDir) ? _rejCount : Eq(p, _root) ? _rootCount : (int?)null;
            _keys = CommandCatalog.BuildMap(S);
            _thumbs = new ThumbnailService(Dispatcher);
            _pre = new Preloader(2); // 2 parallel RAW decodes stay ahead of fast culling; more only costs memory
            _pre.Completed += (item, img, err) => Dispatcher.BeginInvoke(new Action(() => OnDecoded(item, img, err)));

            Filmstrip.ItemsSource = _items;
            PhotoGrid.ItemsSource = _gridRows;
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
            _hudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
            _hudTimer.Tick += (s, e) => { if (!Hud.IsMouseOver) HideHud(); };

            RestorePlacement();
            ApplyPanels();
            UpdateKeyHints();
            BuildFolderTree();

            SourceInitialized += (s, e) => { ApplyDarkTitleBar(); HookCaption(); };
            StateChanged += (s, e) => UpdateWindowFrame();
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
                int caption = 0x001B1919;                                // COLORREF 0x00BBGGRR
                DwmSetWindowAttribute(hwnd, 35, ref caption, 4);         // caption colour (Win11)
                int text = 0x00DADADA;
                DwmSetWindowAttribute(hwnd, 36, ref text, 4);
                int round = _fullscreen ? 1 : 2;                         // DWMWCP_DONOTROUND / DWMWCP_ROUND (Win11)
                DwmSetWindowAttribute(hwnd, 33, ref round, 4);
                int border = _fullscreen ? unchecked((int)0xFFFFFFFE) : unchecked((int)0xFFFFFFFF); // DWMWA_COLOR_NONE / DEFAULT
                DwmSetWindowAttribute(hwnd, 34, ref border, 4);
            }
            catch { }
        }

        // ================================================================== folders

        /// <summary>
        /// The folder that owns the Selection / Rejected destinations for <paramref name="path"/>. The current
        /// root's own Selection and Rejected keep that root, so a photo selected while looking at Rejected goes
        /// to root\Selection, never to Rejected\Selection.
        /// </summary>
        public static string ResolveRoot(string path, string currentRoot, string selectionName, string rejectedName)
        {
            if (currentRoot != null &&
                (Eq(path, currentRoot) || Eq(path, Path.Combine(currentRoot, selectionName)) || Eq(path, Path.Combine(currentRoot, rejectedName))))
                return currentRoot;
            string trimmed = path.TrimEnd('\\');
            string name = Path.GetFileName(trimmed);
            string parent = Path.GetDirectoryName(trimmed);
            return parent != null && (Eq(name, selectionName) || Eq(name, rejectedName)) ? parent : path;
        }

        /// <param name="grid">true: show the folder as a grid; false: single photo; null: keep the current view.</param>
        async void OpenFolder(string path, string selectFile = null, bool? grid = null)
        {
            try { path = Path.GetFullPath(path); } catch { }
            if (path.Length > 3) path = path.TrimEnd('\\');
            string root = ResolveRoot(path, _root, S.SelectionFolderName, S.RejectedFolderName);
            bool review = !Eq(root, path);
            // root\Selection and root\Rejected can be browsed before the first move creates them
            if (!Directory.Exists(path) && !(review && Directory.Exists(root))) { ShowError("Folder not found: " + path); return; }

            int gen = ++_openGeneration;

            List<PhotoItem> list;
            int sel, rej, rootCount;
            try
            {
                var settings = S;
                (list, sel, rej, rootCount) = await Task.Run(() =>
                {
                    var l = FolderScanner.Scan(path, settings);
                    return (l,
                        FolderScanner.CountPhotos(Path.Combine(root, settings.SelectionFolderName), settings),
                        FolderScanner.CountPhotos(Path.Combine(root, settings.RejectedFolderName), settings),
                        review ? FolderScanner.CountPhotos(root, settings) : l.Count);
                });
            }
            catch (Exception ex) { ShowError("Could not read folder: " + ex.Message); return; }
            if (gen != _openGeneration) return; // a newer request won

            _folder = path;
            if (grid.HasValue) _gridMode = grid.Value;
            _root = root;
            _selCount = sel; _rejCount = rej; _rootCount = rootCount;
            _thumbs.Reset();
            _pre.Clear();
            _infoCache.Clear();
            if (_watchedThumbItem != null) { _watchedThumbItem.PropertyChanged -= OnWatchedThumbChanged; _watchedThumbItem = null; }

            if (_marked != null) { _marked.IsCurrent = false; _marked = null; }
            _syncingFilmstrip = true;
            _items.CollectionChanged -= Items_CollectionChanged;
            _items = new ObservableCollection<PhotoItem>(list);
            _items.CollectionChanged += Items_CollectionChanged;
            Filmstrip.ItemsSource = _items;
            _syncingFilmstrip = false;
            _index = -1;

            S.LastFolder = root;
            S.AddRecent(root);
            RefreshRecent();
            RefreshOpenFolderSection();
            SaveSoon();

            SetBreadcrumbs(path);
            ApplyPanels();
            RebuildGrid(force: true);
            ReviewTag.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            if (review)
            {
                bool inSel = Eq(path, SelectionDir);
                ReviewText.Text = inSel
                    ? $"Reviewing {S.SelectionFolderName} · Reject moves to {S.RejectedFolderName}"
                    : $"Reviewing {S.RejectedFolderName} · Select moves to {S.SelectionFolderName}";
            }
            EmptyState.Visibility = Visibility.Collapsed;
            FolderNode.RefreshCounts();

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
            var roots = _treeRoots = new ObservableCollection<FolderNode>();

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

        /// <summary>Top sidebar section: the open folder, expanded, with its Selection and Rejected folders.</summary>
        void RefreshOpenFolderSection()
        {
            if (_treeRoots == null || _root == null) return;
            string key = $"{_root}|{SelectionDir}|{RejectedDir}".ToLowerInvariant();
            if (key == _sessionKey) return;
            _sessionKey = key;
            if (_openHeader == null)
            {
                _openHeader = FolderNode.Header("Open folder");
                _treeRoots.Insert(0, _openHeader);
            }
            _openHeader.Children.Clear();
            _openHeader.Children.Add(FolderNode.SessionRoot(_root, SelectionDir, RejectedDir));
            FolderNode.RefreshCounts();
        }

        /// <summary>A folder picked in the sidebar opens as a grid so its contents can be looked over.</summary>
        void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is not FolderNode n || n.Path == null) return;
            if (Eq(n.Path, _folder)) SetGridMode(true);
            else OpenFolder(n.Path, grid: true);
        }

        /// <summary>Placeholder file name in the Open dialog; pressing Open with it opens the folder being shown.</summary>
        public const string OpenThisFolder = "Open this folder";

        /// <summary>
        /// The Windows folder picker hides files, so this uses the file dialog: the photos are visible while
        /// browsing. Picking a photo opens its folder at that photo; pressing Open on the placeholder name
        /// opens the folder the dialog is showing.
        /// </summary>
        void PickFolder()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open a folder of photos: pick a photo, or press Open to use this folder",
                Filter = PhotoFilter(),
                FileName = OpenThisFolder,
                CheckFileExists = false,
                CheckPathExists = true,
                ValidateNames = false,
                DereferenceLinks = true,
            };
            string start = _root ?? _folder;
            if (start != null && Directory.Exists(start)) dlg.InitialDirectory = start;
            if (dlg.ShowDialog(this) != true) return;
            var (folder, file) = ResolvePicked(dlg.FileName);
            if (folder != null) OpenFolder(folder, file);
        }

        /// <summary>Open-dialog filter: every photo type the app reads, then all files.</summary>
        public static string PhotoFilter() =>
            "Photos|" + string.Join(";", Formats.ImageExtensions.OrderBy(e => e, StringComparer.OrdinalIgnoreCase).Select(e => "*" + e)) +
            "|All files|*.*";

        /// <summary>What the Open dialog returned → (folder to open, photo to start on or null).</summary>
        public static (string Folder, string File) ResolvePicked(string picked)
        {
            if (string.IsNullOrWhiteSpace(picked)) return (null, null);
            if (File.Exists(picked)) return (Path.GetDirectoryName(picked), picked);
            if (Directory.Exists(picked)) return (picked, null);
            string dir = Path.GetDirectoryName(picked); // the placeholder name, or anything typed that isn't there
            return dir != null && Directory.Exists(dir) ? (dir, null) : (null, null);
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
                if (_marked != null) { _marked.IsCurrent = false; _marked = null; }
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
            if (_marked != item) { if (_marked != null) _marked.IsCurrent = false; item.IsCurrent = true; _marked = item; }
            ScrollGridToCurrent();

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

            _hudExposure = ""; // until this photo's info arrives
            if (S.ShowInfoPanel || _fullscreen) LoadInfo(item);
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

        /// <summary>Scrolls the filmstrip so the given photo sits in the middle (cells have different widths).</summary>
        void CenterFilmstrip(int index)
        {
            if (_filmScroll == null) _filmScroll = FindChild<ScrollViewer>(Filmstrip);
            if (_filmScroll == null || FilmstripHost.Visibility != Visibility.Visible || index < 0 || index >= _items.Count) return;
            if (!CenterRealized(index))
            {
                Filmstrip.ScrollIntoView(_items[index]);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (index == _index) CenterRealized(index); }));
            }
        }

        bool CenterRealized(int index)
        {
            if (_filmScroll == null || index < 0 || index >= _items.Count) return false;
            Filmstrip.UpdateLayout(); // positions must reflect a just-removed item and newly loaded thumbnail widths
            if (Filmstrip.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement c || !c.IsLoaded) return false;
            try
            {
                var p = c.TransformToAncestor(_filmScroll).Transform(new Point(0, 0));
                double delta = p.X + c.ActualWidth / 2 - _filmScroll.ViewportWidth / 2;
                _filmScroll.ScrollToHorizontalOffset(Math.Max(0, _filmScroll.HorizontalOffset + delta));
                return true;
            }
            catch (InvalidOperationException) { return false; } // not connected to the scroll viewer yet
        }

        void UpdateTexts()
        {
            var c = Current;
            FileNameText.Text = c?.FileName ?? "";
            FileNameText.ToolTip = c?.Path;
            PositionText.Text = c != null ? $"{_index + 1:N0} of {_items.Count:N0}" : "";
            SelCountText.Text = _selCount.ToString("N0");
            RejCountText.Text = _rejCount.ToString("N0");
            RemainingCountText.Text = _items.Count.ToString("N0");
            UpdateHudText();
            Title = c != null ? $"{c.FileName} — Picture Curator" : "Picture Curator";
            bool has = c != null;
            SelectButton.IsEnabled = RejectButton.IsEnabled = SkipButton.IsEnabled = has;
            UndoButton.IsEnabled = _undo.Count > 0;
            EmptyState.Visibility = _folder == null ? Visibility.Visible : Visibility.Collapsed;
            ZoomPill.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            UpdateZoomText();
        }

        void UpdateZoomText()
        {
            bool has = Viewer.HasImage;
            ZoomText.Text = has ? $"{Viewer.Zoom * 100:0}%" : "";
            FitToggle.IsChecked = has && Viewer.IsFit;
            ActualToggle.IsChecked = has && !Viewer.IsFit && Math.Abs(Viewer.Zoom - 1.0) < 0.001;
        }

        /// <summary>Folder path as "D:  ›  Photos  ›  2026-10 Lisbon"; long paths keep the drive and the last two folders.</summary>
        void SetBreadcrumbs(string path)
        {
            FolderText.Inlines.Clear();
            FolderText.ToolTip = path;
            if (string.IsNullOrEmpty(path)) return;
            var parts = path.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (path.StartsWith(@"\\", StringComparison.Ordinal) && parts.Count > 0) parts[0] = @"\\" + parts[0];
            if (parts.Count > 4) parts = new List<string> { parts[0], "…", parts[^2], parts[^1] };
            var sep = (Brush)FindResource("FaintTextBrush");
            var icons = (FontFamily)FindResource("IconFont");
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                    FolderText.Inlines.Add(new System.Windows.Documents.Run("  \uE76C  ")
                    {
                        FontFamily = icons, FontSize = 8, Foreground = sep, BaselineAlignment = BaselineAlignment.Center,
                    });
                var run = new System.Windows.Documents.Run(parts[i]);
                if (i == parts.Count - 1) { run.FontWeight = FontWeights.SemiBold; run.Foreground = (Brush)FindResource("TextBrush"); }
                FolderText.Inlines.Add(run);
            }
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
            if (req == _infoRequest && item == Current) ShowInfo(info);
        }

        static readonly string[] CaptureKeys = { "Captured", "Mode", "Exposure comp.", "Metering", "Flash", "White balance" };
        static readonly string[] SummaryKeys = { "Focal length", "Aperture", "Shutter", "ISO", "Camera", "Lens", "Paired with", "Sidecars" };
        string _hudExposure = "";

        /// <summary>Fills the info panel: exposure strip, camera, then Capture / File groups and the files that move along.</summary>
        void ShowInfo(List<KeyValuePair<string, string>> info)
        {
            string Get(string k) => info.FirstOrDefault(p => p.Key == k).Value;
            string focal = Get("Focal length"), ap = Get("Aperture"), sh = Get("Shutter"), iso = Get("ISO");
            if (sh != null && sh.StartsWith("1/", StringComparison.Ordinal) && sh.EndsWith(" s", StringComparison.Ordinal)) sh = sh[..^2];
            TileFocal.Text = focal ?? "—";
            TileAperture.Text = ap ?? "—";
            TileShutter.Text = sh ?? "—";
            TileIso.Text = iso ?? "—";
            InfoTiles.Visibility = focal != null || ap != null || sh != null || iso != null ? Visibility.Visible : Visibility.Collapsed;

            string cam = Get("Camera"), lens = Get("Lens");
            CameraText.Text = cam ?? "";
            CameraText.Visibility = cam != null ? Visibility.Visible : Visibility.Collapsed;
            LensText.Text = lens ?? "";
            LensText.Visibility = lens != null ? Visibility.Visible : Visibility.Collapsed;
            CameraBlock.Visibility = cam != null || lens != null ? Visibility.Visible : Visibility.Collapsed;

            var capture = CaptureKeys.SelectMany(k => info.Where(p => p.Key == k)).ToList(); // date first
            var file = info.Where(p => !CaptureKeys.Contains(p.Key) && !SummaryKeys.Contains(p.Key)).ToList();
            CaptureList.ItemsSource = capture;
            CaptureGroup.Visibility = capture.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FileList.ItemsSource = file;
            FileGroup.Visibility = file.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var moves = new[] { Get("Paired with"), Get("Sidecars") }
                .Where(v => !string.IsNullOrEmpty(v))
                .SelectMany(v => v.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)).ToList();
            MovesList.ItemsSource = moves;
            MovesGroup.Visibility = moves.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            _hudExposure = string.Join(" · ", new[] { ap, sh, iso != null ? "ISO " + iso : null }.Where(x => x != null));
            UpdateHudText();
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
                ShowToast("\uE946", Brushes.Gray, $"Already in {destName}", item.FileName);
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
            string sub = $"{item.FileName}{(extra > 0 ? $" +{extra} file{(extra > 1 ? "s" : "")}" : "")} moved to {destName}";
            if (kind == MoveKind.Select) ShowToast("\uE73E", (Brush)FindResource("SelectBrush"), "Selected", sub, 1.6, showUndo: true);
            else ShowToast("\uE711", (Brush)FindResource("RejectBrush"), "Rejected", sub, 1.6, showUndo: true);
        }

        void Undo()
        {
            if (_undo.Count == 0) { ShowToast("\uE7A7", Brushes.Gray, "Nothing to undo", ""); return; }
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

            ShowToast("\uE7A7", (Brush)FindResource("AccentBrush"), "Restored", $"{rec.Item.FileName} moved back to {Path.GetFileName(rec.SourceDir)}");
        }

        void AdjustCounts(string fromDir, string toDir)
        {
            if (Eq(fromDir, SelectionDir)) _selCount--;
            if (Eq(fromDir, RejectedDir)) _rejCount--;
            if (Eq(fromDir, _root)) _rootCount--;
            if (Eq(toDir, SelectionDir)) _selCount++;
            if (Eq(toDir, RejectedDir)) _rejCount++;
            if (Eq(toDir, _root)) _rootCount++;
            _selCount = Math.Max(0, _selCount);
            _rejCount = Math.Max(0, _rejCount);
            _rootCount = Math.Max(0, _rootCount);
            FolderNode.RefreshCounts();
        }

        // ================================================================== commands & keys

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is TextBoxBase) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape && _fullscreen) { ToggleFullscreen(); e.Handled = true; return; }
            if (key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None) { if (!e.IsRepeat) ToggleFullscreen(); e.Handled = true; return; }
            if (!_fullscreen && _folder != null && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (_gridMode && (key == Key.Up || key == Key.Down))
                {
                    int to = _index + (key == Key.Up ? -_gridCols : _gridCols);
                    if (to >= 0 && to < _items.Count) Navigate(to);
                    e.Handled = true; return;
                }
                if (_gridMode && key == Key.Return && Current != null) { if (!e.IsRepeat) SetGridMode(false); e.Handled = true; return; }
                if (!_gridMode && key == Key.Escape) { SetGridMode(true); e.Handled = true; return; }
            }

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
                case CommandId.Select: if (Current != null) Flash(SelectButton); Move(MoveKind.Select); break;
                case CommandId.Reject: if (Current != null) Flash(RejectButton); Move(MoveKind.Reject); break;
                case CommandId.Skip: if (Current != null) Flash(SkipButton); if (_index < _items.Count - 1) Navigate(_index + 1); break;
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
                case CommandId.ToggleGrid: if (_folder != null) SetGridMode(!_gridMode); else ApplyPanels(); break;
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
            bool grid = !fs && _gridMode && _folder != null;
            GridHost.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
            FilmstripHost.Visibility = !fs && !grid && S.ShowFilmstrip && _folder != null ? Visibility.Visible : Visibility.Collapsed;
            bool side = !fs && S.ShowSidebar;
            Sidebar.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
            SidebarSplitter.Visibility = Sidebar.Visibility;
            SidebarColumn.Width = side ? new GridLength(S.SidebarWidth) : new GridLength(0);
            SidebarColumn.MinWidth = side ? 160 : 0;
            InfoPanel.Visibility = !fs && S.ShowInfoPanel ? Visibility.Visible : Visibility.Collapsed;
            Viewer.Margin = fs ? new Thickness(0) : new Thickness(8);
            ViewerHost.Background = fs ? Brushes.Black : (Brush)FindResource("ViewerBrush");
            ZoomPill.Opacity = fs ? 0 : 1;
            ZoomPill.IsHitTestVisible = !fs;
            Hud.Visibility = fs ? Visibility.Visible : Visibility.Collapsed;

            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome != null) chrome.CaptionHeight = fs ? 0 : 44;
            UpdateWindowFrame();

            SidebarToggle.IsChecked = S.ShowSidebar;
            FilmstripToggle.IsChecked = S.ShowFilmstrip;
            InfoToggle.IsChecked = S.ShowInfoPanel;
            GridToggle.IsChecked = grid;
            if ((S.ShowInfoPanel || fs) && Current != null) LoadInfo(Current);
            if (FilmstripHost.Visibility == Visibility.Visible && _index >= 0)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => CenterFilmstrip(_index)));
        }

        void ToggleFullscreen()
        {
            // With a custom title bar (WindowChrome) a maximized window stops at the taskbar, so fullscreen
            // sizes a normal borderless window to the whole monitor instead.
            if (!_fullscreen)
            {
                _gridMode = false; // fullscreen is for looking at one photo
                _fullscreen = true;
                _preFullscreenState = WindowState;
                _preFullscreenBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                ApplyPanels();
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Normal;
                CoverMonitor();
                ApplyDarkTitleBar(); // square corners, no border line
                ShowHud();
            }
            else
            {
                _fullscreen = false;
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                var b = _preFullscreenBounds;
                if (!b.IsEmpty) { Left = b.Left; Top = b.Top; Width = b.Width; Height = b.Height; }
                WindowState = _preFullscreenState == WindowState.Minimized ? WindowState.Normal : _preFullscreenState;
                HideHud(immediate: true);
                ApplyPanels();
                ApplyDarkTitleBar();
            }
        }

        Rect _preFullscreenBounds = Rect.Empty;

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;

        /// <summary>
        /// Sizes the window to the whole monitor it is on. Done in physical pixels: WPF's Left/Top do not map
        /// cleanly across monitors with different scaling.
        /// </summary>
        void CoverMonitor()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi))
            {
                var r = mi.rcMonitor;
                SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }
            else
            {
                Left = 0; Top = 0; Width = SystemParameters.PrimaryScreenWidth; Height = SystemParameters.PrimaryScreenHeight;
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
            FolderNode.RefreshCounts(); // destination folder names may have changed
            ApplyPanels();
            bool rescan = oldSel != S.SelectionFolderName || oldRej != S.RejectedFolderName || oldSide != S.SidecarExtensions
                          || oldPair != S.PairRawWithJpeg || oldSort != S.Sort;
            if (rescan && _folder != null) OpenFolder(_folder, Current?.Path);
            else if (Current != null) Navigate(_index);
        }

        void UpdateKeyHints()
        {
            string H(CommandId id) => Gesture.Parse(CommandCatalog.GetBinding(S, id)).Display;
            string sel = H(CommandId.Select), rej = H(CommandId.Reject), skip = H(CommandId.Skip), undo = H(CommandId.Undo);
            SelectCaps.ItemsSource = HudSelectCaps.ItemsSource = EmptySelectCaps.ItemsSource = KeyCaps.Split(sel);
            RejectCaps.ItemsSource = HudRejectCaps.ItemsSource = EmptyRejectCaps.ItemsSource = KeyCaps.Split(rej);
            SkipCaps.ItemsSource = HudSkipCaps.ItemsSource = EmptySkipCaps.ItemsSource = KeyCaps.Split(skip);
            UndoCaps.ItemsSource = ToastUndoCaps.ItemsSource = EmptyUndoCaps.ItemsSource = KeyCaps.Split(undo);
            EmptyOpenCaps.ItemsSource = KeyCaps.Split(H(CommandId.OpenFolder));
            HudEscCaps.ItemsSource = new[] { "Esc" };
            SelectButton.ToolTip = $"Move to the {S.SelectionFolderName} folder ({sel})";
            RejectButton.ToolTip = $"Move to the {S.RejectedFolderName} folder ({rej})";
            SkipButton.ToolTip = $"Leave this photo where it is and go to the next one ({skip})";
            UndoButton.ToolTip = $"Undo last move ({undo})";
            EmptyHint.Text = $"Photos you keep go to a {S.SelectionFolderName} folder inside it, the others to {S.RejectedFolderName}. Nothing is ever deleted.";
        }

        // ================================================================== toast

        public void ShowError(string message) => ShowToast("\uE783", (Brush)FindResource("RejectBrush"), message, "", 4.0);

        void ShowToast(string glyph, Brush glyphBrush, string text, string sub, double seconds = 1.3, bool showUndo = false)
        {
            ToastIcon.Text = glyph;
            ToastIcon.Foreground = glyphBrush;
            var tint = glyphBrush is SolidColorBrush sb ? sb.Color : Colors.Gray;
            ToastIconTile.Background = new SolidColorBrush(Color.FromArgb(0x26, tint.R, tint.G, tint.B));
            ToastIconTile.Visibility = string.IsNullOrEmpty(glyph) ? Visibility.Collapsed : Visibility.Visible;
            ToastUndo.Visibility = showUndo ? Visibility.Visible : Visibility.Collapsed;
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
        void Fit_Click(object sender, RoutedEventArgs e) { Viewer.ZoomToFit(); UpdateZoomText(); }
        void Zoom100_Click(object sender, RoutedEventArgs e) { Viewer.ZoomTo(1.0); UpdateZoomText(); }
        void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
        void Close_Click(object sender, RoutedEventArgs e) => Close();
        void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void ViewerHost_MouseMove(object sender, MouseEventArgs e) { if (_fullscreen) ShowHud(); }
        void ZoomIn_Click(object sender, RoutedEventArgs e) => Viewer.ZoomStep(1.25);
        void ZoomOut_Click(object sender, RoutedEventArgs e) => Viewer.ZoomStep(0.8);
        void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();
        void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
        /// <summary>
        /// Panel toggles follow IsChecked (not Click) so keyboard, screen readers and UI Automation can use them too.
        /// ApplyPanels writes IsChecked back from the settings; the equality check stops that from looping.
        /// </summary>
        void PanelToggle_Changed(object sender, RoutedEventArgs e)
        {
            bool on = ((ToggleButton)sender).IsChecked == true;
            if (sender == SidebarToggle && on != S.ShowSidebar) Execute(CommandId.ToggleSidebar);
            else if (sender == FilmstripToggle && on != S.ShowFilmstrip) Execute(CommandId.ToggleFilmstrip);
            else if (sender == InfoToggle && on != S.ShowInfoPanel) Execute(CommandId.ToggleInfo);
            else if (sender == GridToggle && on != (_gridMode && _folder != null)) Execute(CommandId.ToggleGrid);
        }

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

        // ================================================================== grid view

        /// <summary>One row of the grid. Rows (not cells) are the list items so the grid stays virtualized.</summary>
        public sealed class GridRow
        {
            public GridRow(List<PhotoItem> items, double w, double h) { Items = items; CellWidth = w; CellHeight = h; }
            public List<PhotoItem> Items { get; }
            public double CellWidth { get; }
            public double CellHeight { get; }
        }

        const double GridTargetCell = 190;

        void SetGridMode(bool on)
        {
            if (_fullscreen && on) ToggleFullscreen();
            _gridMode = on;
            ApplyPanels();
            if (on)
            {
                RebuildGrid(force: true);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ScrollGridToCurrent));
            }
            else if (Current != null) Navigate(_index);
            UpdateTexts();
        }

        void Items_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RebuildGrid();

        void PhotoGrid_SizeChanged(object sender, SizeChangedEventArgs e) { if (e.WidthChanged) RebuildGrid(); }

        /// <summary>
        /// Lays the photos out in rows that fill the width. Rows that did not change are kept, so moving a
        /// photo out does not reset the scroll position.
        /// </summary>
        void RebuildGrid(bool force = false)
        {
            if (!_gridMode || _fullscreen) return;
            double avail = PhotoGrid.ActualWidth - PhotoGrid.Padding.Left - PhotoGrid.Padding.Right - SystemParameters.VerticalScrollBarWidth - 2;
            if (avail <= 0) avail = Math.Max(400, ViewerHost.ActualWidth - 40);
            int cols = Math.Max(1, (int)(avail / GridTargetCell));
            double w = Math.Floor(avail / cols);
            double h = Math.Round(w * 0.78 + 24);
            bool sizeChanged = cols != _gridCols || Math.Abs(w - _gridCellWidth) > 0.5;
            _gridCols = cols;
            _gridCellWidth = w;

            var rows = new List<GridRow>();
            for (int i = 0; i < _items.Count; i += cols)
                rows.Add(new GridRow(_items.Skip(i).Take(cols).ToList(), w, h));
            if (force || sizeChanged) _gridRows.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                if (i >= _gridRows.Count) _gridRows.Add(rows[i]);
                else if (!_gridRows[i].Items.SequenceEqual(rows[i].Items)) _gridRows[i] = rows[i];
            }
            while (_gridRows.Count > rows.Count) _gridRows.RemoveAt(_gridRows.Count - 1);

            if (_items.Count == 0 && _folder != null)
            {
                string name = Path.GetFileName(_folder);
                GridEmptyText.Text = !Eq(_root, _folder) ? $"No photos in {name} yet."
                    : _selCount + _rejCount > 0 ? $"All photos in this folder are sorted.\n\n{_selCount} selected   ·   {_rejCount} rejected"
                    : "No photos in this folder.";
                GridEmptyText.Visibility = Visibility.Visible;
            }
            else GridEmptyText.Visibility = Visibility.Collapsed;
        }

        void ScrollGridToCurrent()
        {
            if (!_gridMode || _index < 0 || _gridCols <= 0) return;
            int r = _index / _gridCols;
            if (r < _gridRows.Count) PhotoGrid.ScrollIntoView(_gridRows[r]);
        }

        /// <summary>Click picks a photo; double-click opens it as a single photo.</summary>
        void GridCell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not PhotoItem item) return;
            int i = _items.IndexOf(item);
            if (i < 0) return;
            if (i != _index) Navigate(i);
            if (e.ClickCount >= 2) SetGridMode(false);
            e.Handled = true;
        }

        // ================================================================== feedback helpers

        /// <summary>Briefly lights the ring around a decision button so a key press visibly lands on it.</summary>
        static void Flash(Button b)
        {
            if (b.Template?.FindName("Ring", b) is not Border ring) return;
            var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(380)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            ring.BeginAnimation(OpacityProperty, a);
        }

        void UpdateHudText()
        {
            var c = Current;
            HudFileText.Text = c?.FileName ?? "";
            string pos = c != null ? $"{_index + 1:N0} of {_items.Count:N0}" : "";
            HudSubText.Text = string.IsNullOrEmpty(_hudExposure) || c == null ? pos : $"{pos} · {_hudExposure}";
        }

        /// <summary>Fullscreen: fade in the bottom bar and the progress line; they fade out after the mouse rests.</summary>
        void ShowHud()
        {
            if (!_fullscreen) return;
            if (Hud.Opacity < 1 && Hud.Tag as string != "in")
            {
                Hud.Tag = "in";
                Hud.IsHitTestVisible = true;
                var a = new DoubleAnimation(1, TimeSpan.FromMilliseconds(150));
                Hud.BeginAnimation(OpacityProperty, a);
            }
            _hudTimer.Stop();
            _hudTimer.Start();
        }

        void HideHud(bool immediate = false)
        {
            _hudTimer.Stop();
            Hud.Tag = null;
            Hud.IsHitTestVisible = false; // a faded-out bar must not catch clicks (its buttons move files)
            if (immediate)
            {
                Hud.BeginAnimation(OpacityProperty, null);
                Hud.Opacity = 0;
                return;
            }
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(400));
            Hud.BeginAnimation(OpacityProperty, a);
        }

        // ================================================================== custom title bar

        [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
        const int SM_CXSIZEFRAME = 32, SM_CYSIZEFRAME = 33, SM_CXPADDEDBORDER = 92;
        const int WM_NCHITTEST = 0x0084, WM_NCMOUSEMOVE = 0x00A0, WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2,
                  WM_NCMOUSELEAVE = 0x02A2, HTMAXBUTTON = 9;
        static readonly Brush CaptionHover = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>
        /// A maximized window overhangs the screen by its resize frame; pad the content so nothing is cut off.
        /// Also swaps the maximize / restore glyph.
        /// </summary>
        void UpdateWindowFrame()
        {
            bool max = WindowState == WindowState.Maximized && !_fullscreen;
            if (max)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                // PerMonitorV2: plain GetSystemMetrics reports the primary monitor's DPI, not this window's.
                uint d = (uint)Math.Round(96 * dpi.DpiScaleX);
                double fx = (GetSystemMetricsForDpi(SM_CXSIZEFRAME, d) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, d)) / dpi.DpiScaleX;
                double fy = (GetSystemMetricsForDpi(SM_CYSIZEFRAME, d) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, d)) / dpi.DpiScaleY;
                Root.Margin = new Thickness(fx, fy, fx, fy);
            }
            else Root.Margin = new Thickness(0);
            MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
            MaxButton.ToolTip = WindowState == WindowState.Maximized ? "Restore down" : "Maximize";
        }

        /// <summary>
        /// Reports the custom maximize button to Windows as HTMAXBUTTON so Windows 11 shows Snap layouts on hover.
        /// Windows then owns the clicks on it, so hover and click are handled here.
        /// </summary>
        void HookCaption()
        {
            var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            src?.AddHook(CaptionHook);
        }

        IntPtr CaptionHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case WM_NCHITTEST:
                    if (!_fullscreen && OverMaxButton(lParam)) { handled = true; return new IntPtr(HTMAXBUTTON); }
                    break;
                case WM_NCMOUSEMOVE:
                    MaxButton.Background = wParam.ToInt32() == HTMAXBUTTON ? CaptionHover : Brushes.Transparent;
                    break;
                case WM_NCMOUSELEAVE:
                    MaxButton.Background = Brushes.Transparent;
                    break;
                case WM_NCLBUTTONDOWN:
                    if (wParam.ToInt32() == HTMAXBUTTON) handled = true;
                    break;
                case WM_NCLBUTTONUP:
                    if (wParam.ToInt32() == HTMAXBUTTON) { handled = true; MaxButton.Background = Brushes.Transparent; ToggleMaximize(); }
                    break;
            }
            return IntPtr.Zero;
        }

        bool OverMaxButton(IntPtr lParam)
        {
            if (!MaxButton.IsVisible) return false;
            long lp = lParam.ToInt64();
            var screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            try
            {
                var p = MaxButton.PointFromScreen(screen);
                return p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
            }
            catch (InvalidOperationException) { return false; }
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

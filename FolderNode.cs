using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using PictureCurator.Core;

namespace PictureCurator
{
    /// <summary>Lazy-loading node of the folder sidebar.</summary>
    public sealed class FolderNode : INotifyPropertyChanged
    {
        static readonly FolderNode Dummy = new FolderNode("…", null, false);
        static readonly Brush FolderBrush = Frozen(Color.FromRgb(0xC9, 0xA8, 0x5C));
        static readonly Brush DriveBrush = Frozen(Color.FromRgb(0x9C, 0x9C, 0x9C));
        static readonly Brush SelectBrush = Frozen(Color.FromRgb(0x4C, 0xBE, 0x6E));
        static readonly Brush RejectBrush = Frozen(Color.FromRgb(0xE5, 0x58, 0x4F));
        static readonly Brush HeaderBrush = Frozen(Color.FromRgb(0x6E, 0x6E, 0x6E));
        static readonly Brush NormalBrush = Frozen(Color.FromRgb(0xE4, 0xE4, 0xE4));
        static readonly Brush NeutralCountBrush = Frozen(Color.FromRgb(0xB4, 0xB6, 0xBB));
        static readonly Brush NeutralCountBgBrush = Frozen(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static Func<AppSettings> SettingsProvider;
        /// <summary>Photo count for a folder path (the open folder and its Selection / Rejected), or null when unknown.</summary>
        public static Func<string, int?> CountProvider;

        static readonly Brush SelectBgBrush = Frozen(Color.FromArgb(0x1F, 0x4C, 0xBE, 0x6E));
        static readonly Brush RejectBgBrush = Frozen(Color.FromArgb(0x1F, 0xE5, 0x58, 0x4F));
        // Every folder node, held weakly: destination names can be renamed in Settings, so any node may become one.
        static readonly List<WeakReference<FolderNode>> DestinationNodes = new List<WeakReference<FolderNode>>();
        static int _refreshes;
        bool _countShown;

        /// <summary>Re-reads the counts shown next to Selection / Rejected folders.</summary>
        public static void RefreshCounts()
        {
            if (++_refreshes % 64 == 0) DestinationNodes.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var w in DestinationNodes)
                if (w.TryGetTarget(out var n) && (n._countShown || n.Count != null))
                {
                    n._countShown = n.Count != null;
                    n.RaiseCountChanged();
                }
        }

        void RaiseCountChanged()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountBackground)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountBrush)));
        }

        bool _expanded, _loaded;

        FolderNode(string name, string path, bool header)
        {
            Name = name; Path = path; IsHeader = header;
        }

        public static FolderNode Header(string title) =>
            new FolderNode(title.ToUpperInvariant(), null, true) { _loaded = true, _expanded = true };

        public static FolderNode Folder(string path, string displayName = null, string glyph = null)
        {
            var n = new FolderNode(displayName ?? System.IO.Path.GetFileName(path.TrimEnd('\\')), path, false);
            if (string.IsNullOrEmpty(n.Name)) n.Name = path;
            n._glyph = glyph;
            DestinationNodes.Add(new WeakReference<FolderNode>(n));
            if (HasSubfolders(path)) n.Children.Add(Dummy);
            else n._loaded = true;
            return n;
        }

        /// <summary>
        /// The open folder, already expanded, with its Selection and Rejected folders listed first (even before
        /// they exist on disk) and its other subfolders after them.
        /// </summary>
        public static FolderNode SessionRoot(string root, string selectionDir, string rejectedDir)
        {
            var n = Folder(root, null, "");
            n._loaded = true;
            n._expanded = true;
            n.Children.Clear();
            n.Children.Add(Folder(selectionDir, null, ""));
            n.Children.Add(Folder(rejectedDir, null, ""));
            foreach (var d in Subfolders(root))
                if (!PathEquals(d, selectionDir) && !PathEquals(d, rejectedDir)) n.Children.Add(Folder(d));
            return n;
        }

        static bool PathEquals(string a, string b) =>
            string.Equals(a?.TrimEnd('\\'), b?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        static IEnumerable<string> Subfolders(string path)
        {
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                return Directory.EnumerateDirectories(path, "*", opts).OrderBy(x => x, FolderScanner.NaturalComparer).ToList();
            }
            catch { return Array.Empty<string>(); }
        }

        public string Name { get; private set; }
        public string Path { get; }
        public bool IsHeader { get; }
        public ObservableCollection<FolderNode> Children { get; } = new ObservableCollection<FolderNode>();

        string _glyph;
        public string Glyph => _glyph ?? "";
        public Visibility GlyphVisibility => IsHeader ? Visibility.Collapsed : Visibility.Visible;
        public double FontSize => IsHeader ? 11 : 12.5;
        public FontWeight Weight => IsHeader ? FontWeights.SemiBold : FontWeights.Normal;
        public Brush TextBrush => IsHeader ? HeaderBrush : NormalBrush;

        public Brush GlyphBrush
        {
            get
            {
                var s = SettingsProvider?.Invoke();
                if (s != null && Path != null)
                {
                    if (string.Equals(Name, s.SelectionFolderName, StringComparison.OrdinalIgnoreCase)) return SelectBrush;
                    if (string.Equals(Name, s.RejectedFolderName, StringComparison.OrdinalIgnoreCase)) return RejectBrush;
                }
                return _glyph != null ? DriveBrush : FolderBrush;
            }
        }

        bool IsSelectionFolder
        {
            get { var s = SettingsProvider?.Invoke(); return s != null && Path != null && string.Equals(Name, s.SelectionFolderName, StringComparison.OrdinalIgnoreCase); }
        }

        bool IsRejectedFolder
        {
            get { var s = SettingsProvider?.Invoke(); return s != null && Path != null && string.Equals(Name, s.RejectedFolderName, StringComparison.OrdinalIgnoreCase); }
        }

        int? Count => Path != null ? CountProvider?.Invoke(Path) : null;
        public string CountText => Count?.ToString("N0") ?? "";
        public Visibility CountVisibility => Count != null ? Visibility.Visible : Visibility.Collapsed;
        public Brush CountBackground => IsSelectionFolder ? SelectBgBrush : IsRejectedFolder ? RejectBgBrush : NeutralCountBgBrush;
        public Brush CountBrush => IsSelectionFolder ? SelectBrush : IsRejectedFolder ? RejectBrush : NeutralCountBrush;

        public bool IsExpanded
        {
            get => _expanded;
            set
            {
                if (_expanded == value) return;
                _expanded = value;
                if (value && !_loaded) LoadChildren();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }

        void LoadChildren()
        {
            _loaded = true;
            Children.Clear();
            foreach (var d in Subfolders(Path)) Children.Add(Folder(d));
        }

        static bool HasSubfolders(string path)
        {
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                return Directory.EnumerateDirectories(path, "*", opts).Any();
            }
            catch { return false; }
        }

        /// <summary>Screen readers and UI Automation name tree items by this.</summary>
        public override string ToString() => Name;

        public event PropertyChangedEventHandler PropertyChanged;
    }
}

using System;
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

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static Func<AppSettings> SettingsProvider;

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
            if (HasSubfolders(path)) n.Children.Add(Dummy);
            else n._loaded = true;
            return n;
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
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                foreach (var d in Directory.EnumerateDirectories(Path, "*", opts).OrderBy(x => x, FolderScanner.NaturalComparer))
                    Children.Add(Folder(d));
            }
            catch { }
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

        public event PropertyChangedEventHandler PropertyChanged;
    }
}

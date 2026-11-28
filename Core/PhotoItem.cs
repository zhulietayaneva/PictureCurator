using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace PictureCurator.Core
{
    /// <summary>One photo in the culling queue: a primary image plus files that travel with it.</summary>
    public sealed class PhotoItem : INotifyPropertyChanged
    {
        public PhotoItem(string path, long size, DateTime modified)
        {
            Path = path;
            Size = size;
            Modified = modified;
            IsRaw = Formats.IsRaw(path);
        }

        public string Path { get; }
        public string FileName => System.IO.Path.GetFileName(Path);
        public string BaseName => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
        public long Size { get; }
        public DateTime Modified { get; }
        public bool IsRaw { get; }

        /// <summary>Same-name camera JPEG/HEIF of a RAW+JPEG pair (moved with the RAW).</summary>
        public List<string> Companions { get; } = new List<string>();
        /// <summary>Sidecar files such as XMP (moved with the photo if enabled).</summary>
        public List<string> Sidecars { get; } = new List<string>();

        public IEnumerable<string> AllFiles(bool includeSidecars)
        {
            yield return Path;
            foreach (var c in Companions) yield return c;
            if (includeSidecars) foreach (var s in Sidecars) yield return s;
        }

        bool _isCurrent;
        /// <summary>The photo shown in the viewer / highlighted in the grid.</summary>
        public bool IsCurrent
        {
            get => _isCurrent;
            set { if (_isCurrent == value) return; _isCurrent = value; OnPropertyChanged(); }
        }

        // ---- thumbnail (lazy; requested when the filmstrip realises the item) ----
        ImageSource _thumb;
        bool _thumbRequested;
        internal int ThumbGeneration;

        public ImageSource Thumbnail
        {
            get
            {
                if (_thumb == null && !_thumbRequested)
                {
                    _thumbRequested = true;
                    ThumbnailService.Instance?.Request(this);
                }
                return _thumb;
            }
        }

        /// <summary>Thumbnail without triggering a load.</summary>
        public ImageSource ThumbnailIfLoaded => _thumb;

        internal void SetThumbnail(ImageSource src)
        {
            _thumb = src;
            OnPropertyChanged(nameof(Thumbnail));
        }

        internal void ReleaseThumbnail()
        {
            _thumb = null;
            _thumbRequested = false;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void OnPropertyChanged([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public override string ToString() => FileName;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PictureCurator.Core
{
    /// <summary>
    /// Lists the photos directly inside a folder (never recursive, so the Selection / Rejected
    /// subfolders are automatically excluded from the queue) and groups RAW+JPEG pairs and sidecars.
    /// </summary>
    public static class FolderScanner
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int StrCmpLogicalW(string a, string b);

        /// <summary>Explorer-style "natural" ordering (IMG_2 before IMG_10).</summary>
        public static readonly IComparer<string> NaturalComparer =
            Comparer<string>.Create((a, b) => StrCmpLogicalW(a ?? "", b ?? ""));

        public static IComparer<PhotoItem> GetComparer(SortMode mode) => mode == SortMode.DateModified
            ? Comparer<PhotoItem>.Create((a, b) =>
            {
                int c = a.Modified.CompareTo(b.Modified);
                return c != 0 ? c : StrCmpLogicalW(a.FileName, b.FileName);
            })
            : Comparer<PhotoItem>.Create((a, b) => StrCmpLogicalW(a.FileName, b.FileName));

        public static List<PhotoItem> Scan(string folder, AppSettings settings)
        {
            var result = new List<PhotoItem>();
            if (!Directory.Exists(folder)) return result;
            var sidecarExts = settings.SidecarExtensionSet();

            var groups = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = false }); }
            catch { return result; }

            foreach (var f in files)
            {
                string ext = f.Extension;
                bool isImage = Formats.ImageExtensions.Contains(ext);
                bool isSidecar = !isImage && sidecarExts.Contains(ext);
                if (!isImage && !isSidecar) continue;
                string key = GroupKey(f.Name, isSidecar);
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<FileInfo>();
                list.Add(f);
            }

            foreach (var g in groups.Values)
            {
                var images = g.Where(f => Formats.ImageExtensions.Contains(f.Extension)).OrderBy(f => f.Name, NaturalComparer).ToList();
                var sidecars = g.Where(f => !Formats.ImageExtensions.Contains(f.Extension)).ToList();
                if (images.Count == 0) continue; // orphan sidecar: leave it alone

                var raws = images.Where(f => Formats.RawExtensions.Contains(f.Extension)).ToList();
                var items = new List<PhotoItem>();
                if (settings.PairRawWithJpeg && raws.Count > 0)
                {
                    foreach (var r in raws) items.Add(new PhotoItem(r.FullName, r.Length, r.LastWriteTime));
                    foreach (var other in images.Where(f => !raws.Contains(f)))
                    {
                        if (Formats.CompanionExtensions.Contains(other.Extension))
                            items[0].Companions.Add(other.FullName);
                        else
                            items.Add(new PhotoItem(other.FullName, other.Length, other.LastWriteTime));
                    }
                }
                else
                {
                    // RAW first so sidecars attach to it
                    foreach (var f in raws.Concat(images.Where(i => !raws.Contains(i))))
                        items.Add(new PhotoItem(f.FullName, f.Length, f.LastWriteTime));
                }
                foreach (var s in sidecars) items[0].Sidecars.Add(s.FullName);
                result.AddRange(items);
            }

            result.Sort(GetComparer(settings.Sort));
            return result;
        }

        /// <summary>Number of photos (grouped the same way as the queue) in a folder.</summary>
        public static int CountPhotos(string folder, AppSettings settings)
        {
            try { return Directory.Exists(folder) ? Scan(folder, settings).Count : 0; }
            catch { return 0; }
        }

        /// <summary>"IMG_1.CR3" → "IMG_1"; sidecars "IMG_1.xmp" and "IMG_1.CR3.xmp" → "IMG_1".</summary>
        static string GroupKey(string fileName, bool isSidecar)
        {
            string k = Path.GetFileNameWithoutExtension(fileName);
            if (isSidecar && Formats.ImageExtensions.Contains(Path.GetExtension(k)))
                k = Path.GetFileNameWithoutExtension(k);
            return k;
        }
    }
}

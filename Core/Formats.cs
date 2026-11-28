using System;
using System.Collections.Generic;
using System.IO;
using Windows.Graphics.Imaging;

namespace PictureCurator.Core
{
    /// <summary>
    /// File types the app shows. The list is built from the WIC codecs that are installed on the
    /// machine (the same codecs Microsoft Photos uses), plus a fallback list.
    /// </summary>
    public static class Formats
    {
        public static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static readonly HashSet<string> RawExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Non-RAW formats a camera writes next to a RAW (RAW+JPEG / RAW+HEIF shooting).</summary>
        public static readonly HashSet<string> CompanionExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jpe", ".heic", ".heif", ".hif" };

        static readonly Guid MicrosoftRawDecoderId = new Guid("41945702-8302-44a6-9445-ac98e8afa086");
        static readonly Guid DngDecoderId = new Guid("981d9411-909e-42a7-8f5d-a747ff052edb");

        static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".ico", ".icon", ".cur", ".dds", ".rle", ".exif" };

        public static string RawCodecName { get; private set; }

        static Formats()
        {
            foreach (var e in new[] { ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".dib", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif", ".hif", ".avif", ".jxr", ".wdp", ".jxl" })
                ImageExtensions.Add(e);
            foreach (var e in new[] { ".cr3", ".cr2", ".crw", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".raf", ".orf", ".rw2", ".pef", ".dng", ".srw", ".3fr", ".iiq", ".x3f", ".erf", ".kdc", ".dcr", ".mrw", ".mos", ".rwl" })
                RawExtensions.Add(e);
            try
            {
                foreach (var d in BitmapDecoder.GetDecoderInformationEnumerator())
                {
                    bool isRaw = d.CodecId == MicrosoftRawDecoderId || d.CodecId == DngDecoderId
                                 || (d.FriendlyName ?? "").IndexOf("raw", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (d.CodecId == MicrosoftRawDecoderId) RawCodecName = d.FriendlyName;
                    foreach (var ext in d.FileExtensions)
                    {
                        if (Excluded.Contains(ext)) continue;
                        if (isRaw) RawExtensions.Add(ext.ToLowerInvariant());
                        else ImageExtensions.Add(ext.ToLowerInvariant());
                    }
                }
            }
            catch { /* fallback lists above */ }
            foreach (var r in RawExtensions) ImageExtensions.Add(r);
        }

        public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path));
        public static bool IsRaw(string path) => RawExtensions.Contains(Path.GetExtension(path));
    }
}

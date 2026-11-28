using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PictureCurator.Core
{
    public enum SortMode { FileName, DateModified }

    public sealed class WindowPlacement
    {
        public double Left { get; set; } = double.NaN;
        public double Top { get; set; } = double.NaN;
        public double Width { get; set; } = 1400;
        public double Height { get; set; } = 900;
        public bool Maximized { get; set; } = true;
    }

    /// <summary>User settings, persisted as JSON in %APPDATA%\PictureCurator\settings.json.</summary>
    public sealed class AppSettings
    {
        public string SelectionFolderName { get; set; } = "Selection";
        public string RejectedFolderName { get; set; } = "Rejected";

        /// <summary>When a RAW and a JPEG/HEIF share a base name, show only the RAW and move the JPEG with it.</summary>
        public bool PairRawWithJpeg { get; set; } = true;
        /// <summary>Move sidecar files (XMP etc.) together with their photo.</summary>
        public bool MoveSidecars { get; set; } = true;
        public string SidecarExtensions { get; set; } = ".xmp; .dop; .pp3; .on1; .cos";

        public SortMode Sort { get; set; } = SortMode.FileName;
        public int PreloadAhead { get; set; } = 2;
        public int PreloadBehind { get; set; } = 1;
        public bool ShowPlaceholderWhileDecoding { get; set; } = true;
        public bool ReopenLastFolder { get; set; } = true;
        public bool KeepZoomWhenNavigating { get; set; } = true;

        public bool ShowSidebar { get; set; } = true;
        public bool ShowFilmstrip { get; set; } = true;
        public bool ShowInfoPanel { get; set; } = false;
        public double SidebarWidth { get; set; } = 250;

        public string LastFolder { get; set; }
        public List<string> RecentFolders { get; set; } = new List<string>();
        public Dictionary<string, string> KeyBindings { get; set; } = new Dictionary<string, string>();
        public WindowPlacement Window { get; set; } = new WindowPlacement();

        // ---------------------------------------------------------------------------------

        /// <summary>Optional override (PICTURECURATOR_DATA_DIR) so automated tests never touch the user's real settings.</summary>
        static string DataDirOverride => Environment.GetEnvironmentVariable("PICTURECURATOR_DATA_DIR");

        public static string AppDataDir =>
            !string.IsNullOrEmpty(DataDirOverride) ? DataDirOverride :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PictureCurator");

        public static string LocalDataDir =>
            !string.IsNullOrEmpty(DataDirOverride) ? DataDirOverride :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PictureCurator");

        static string FilePath => Path.Combine(AppDataDir, "settings.json");

        static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOpts);
                    if (s != null) { s.Normalize(); return s; }
                }
            }
            catch { /* corrupt settings: fall back to defaults */ }
            var d = new AppSettings();
            d.Normalize();
            return d;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
                File.Move(tmp, FilePath, true); // settings file only - never a photo
            }
            catch { /* settings are best effort */ }
        }

        public void Normalize()
        {
            SelectionFolderName = CleanFolderName(SelectionFolderName, "Selection");
            RejectedFolderName = CleanFolderName(RejectedFolderName, "Rejected");
            if (string.Equals(SelectionFolderName, RejectedFolderName, StringComparison.OrdinalIgnoreCase))
                RejectedFolderName = SelectionFolderName + " Rejected";
            PreloadAhead = Math.Clamp(PreloadAhead, 0, 6);
            PreloadBehind = Math.Clamp(PreloadBehind, 0, 3);
            SidebarWidth = double.IsNaN(SidebarWidth) ? 250 : Math.Clamp(SidebarWidth, 160, 600);
            RecentFolders ??= new List<string>();
            KeyBindings ??= new Dictionary<string, string>();
            Window ??= new WindowPlacement();
            SidecarExtensions ??= "";
        }

        public static string CleanFolderName(string name, string fallback)
        {
            name = (name ?? "").Trim().TrimEnd('.', ' ');
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name == "..")
                return fallback;
            return name;
        }

        public HashSet<string> SidecarExtensionSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in (SidecarExtensions ?? "").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var e = part.Trim();
                if (e.Length == 0) continue;
                if (!e.StartsWith(".")) e = "." + e;
                set.Add(e.ToLowerInvariant());
            }
            return set;
        }

        public void AddRecent(string folder)
        {
            RecentFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
            RecentFolders.Insert(0, folder);
            if (RecentFolders.Count > 8) RecentFolders = RecentFolders.Take(8).ToList();
        }
    }
}

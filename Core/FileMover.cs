using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PictureCurator.Core
{
    public enum MoveKind { Select, Reject }

    /// <summary>Everything needed to reverse one Select/Reject action.</summary>
    public sealed class MoveRecord
    {
        public PhotoItem Item;
        public MoveKind Kind;
        public string SourceDir;
        public string DestDir;
        public int Index;
        public DateTime When;
        public List<(string From, string To)> Moves = new List<(string, string)>();
    }

    /// <summary>
    /// Moves files with a plain rename (File.Move without overwrite), so the original bytes, timestamps
    /// and metadata are untouched. Existing files are never overwritten and nothing is ever deleted.
    /// </summary>
    public static class FileMover
    {
        static readonly object LogLock = new object();
        static string LogPath => Path.Combine(AppSettings.LocalDataDir, "moves.log");

        public static MoveRecord Move(PhotoItem item, string destDir, MoveKind kind, bool includeSidecars)
        {
            if (!File.Exists(item.Path))
                throw new FileNotFoundException("The photo is no longer in this folder.", item.Path);

            var files = item.AllFiles(includeSidecars).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Directory.CreateDirectory(destDir);

            // Pick one name suffix for the whole group so RAW / JPEG / XMP names stay matched.
            int n = 0;
            while (files.Any(f => PathTaken(TargetPath(destDir, f, item.BaseName, n))))
                n = n == 0 ? 2 : n + 1;

            var rec = new MoveRecord
            {
                Item = item, Kind = kind, DestDir = destDir, When = DateTime.Now,
                SourceDir = Path.GetDirectoryName(item.Path),
            };
            try
            {
                foreach (var f in files)
                {
                    string to = TargetPath(destDir, f, item.BaseName, n);
                    MoveNoOverwrite(f, to);
                    rec.Moves.Add((f, to));
                }
            }
            catch
            {
                Rollback(rec.Moves);
                throw;
            }
            Log(kind == MoveKind.Select ? "SELECT" : "REJECT", rec.Moves);
            return rec;
        }

        /// <summary>Moves the files of a record back to where they came from.</summary>
        public static void Undo(MoveRecord rec)
        {
            foreach (var (from, to) in rec.Moves)
            {
                if (!File.Exists(to))
                    throw new IOException($"\"{Path.GetFileName(to)}\" is no longer in {Path.GetFileName(rec.DestDir)} (moved or renamed outside the app).");
                if (PathTaken(from))
                    throw new IOException($"A file named \"{Path.GetFileName(from)}\" already exists in the original folder; nothing was changed.");
            }
            var done = new List<(string, string)>();
            try
            {
                foreach (var (from, to) in rec.Moves.AsEnumerable().Reverse())
                {
                    MoveNoOverwrite(to, from);
                    done.Add((to, from));
                }
            }
            catch
            {
                Rollback(done);
                throw;
            }
            Log("UNDO", rec.Moves.Select(m => (m.To, m.From)).ToList());
        }

        static void Rollback(List<(string From, string To)> moved)
        {
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                try { if (!PathTaken(moved[i].From)) MoveNoOverwrite(moved[i].To, moved[i].From); }
                catch { /* best effort; the file is still safely in the other folder */ }
            }
        }

        static bool PathTaken(string p) => File.Exists(p) || Directory.Exists(p);

        static string TargetPath(string destDir, string file, string baseName, int n)
        {
            string name = Path.GetFileName(file);
            if (n > 0)
            {
                if (name.StartsWith(baseName, StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, baseName.Length) + $" ({n})" + name.Substring(baseName.Length);
                else
                    name = Path.GetFileNameWithoutExtension(name) + $" ({n})" + Path.GetExtension(name);
            }
            return Path.Combine(destDir, name);
        }

        /// <summary>
        /// Rename without overwriting. Retries briefly when another process (indexer, antivirus,
        /// thumbnailer) holds the file open.
        /// </summary>
        static void MoveNoOverwrite(string from, string to)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(from, to, overwrite: false);
                    return;
                }
                catch (IOException ex) when (attempt < 12 && IsSharingViolation(ex) && !PathTaken(to))
                {
                    Thread.Sleep(60);
                }
            }
        }

        static bool IsSharingViolation(IOException ex)
        {
            int code = ex.HResult & 0xFFFF;
            return code == 32 || code == 33; // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
        }

        static void Log(string action, IEnumerable<(string From, string To)> moves)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(AppSettings.LocalDataDir);
                    var lines = moves.Select(m => $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{action}\t{m.From}\t{m.To}");
                    File.AppendAllLines(LogPath, lines);
                }
            }
            catch { /* logging must never block culling */ }
        }
    }
}

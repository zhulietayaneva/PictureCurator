using System;
using System.IO;
using System.Linq;
using PictureCurator.Core;
using Xunit;

namespace PictureCurator.Tests
{
    /// <summary>
    /// Scanning, moving and undoing against real files on disk: the guarantees in the README's "File safety" section.
    /// </summary>
    public sealed class FileSafetyTests : IDisposable
    {
        readonly string _dir;
        readonly AppSettings _s = new AppSettings();

        public FileSafetyTests()
        {
            _ = TestSupport.IsolatedDataDir;
            _dir = TestSupport.NewTempDir("files");
            _s.Normalize();
        }

        public void Dispose() => TestSupport.TryDelete(_dir);

        string Sel => Path.Combine(_dir, _s.SelectionFolderName);
        string Rej => Path.Combine(_dir, _s.RejectedFolderName);

        [Fact]
        public void Scan_groups_raw_with_its_jpeg_and_both_sidecar_styles()
        {
            TestSupport.Touch(_dir, "IMG_0001.CR3");
            TestSupport.Touch(_dir, "IMG_0001.JPG");
            TestSupport.Touch(_dir, "IMG_0001.xmp");
            TestSupport.Touch(_dir, "IMG_0001.CR3.xmp");
            TestSupport.Touch(_dir, "IMG_0002.JPG");
            TestSupport.Touch(_dir, "notes.txt");
            TestSupport.Touch(_dir, "orphan.xmp");

            var items = FolderScanner.Scan(_dir, _s);

            Assert.Equal(new[] { "IMG_0001.CR3", "IMG_0002.JPG" }, items.Select(i => i.FileName));
            var raw = items[0];
            Assert.Equal(new[] { "IMG_0001.JPG" }, raw.Companions.Select(Path.GetFileName));
            Assert.Equal(new[] { "IMG_0001.CR3.xmp", "IMG_0001.xmp" }, raw.Sidecars.Select(Path.GetFileName).OrderBy(x => x));
        }

        [Fact]
        public void Scan_without_pairing_shows_raw_and_jpeg_separately()
        {
            _s.PairRawWithJpeg = false;
            TestSupport.Touch(_dir, "IMG_0001.CR3");
            TestSupport.Touch(_dir, "IMG_0001.JPG");

            var items = FolderScanner.Scan(_dir, _s);

            Assert.Equal(2, items.Count);
            Assert.All(items, i => Assert.Empty(i.Companions));
        }

        [Fact]
        public void Scan_ignores_destination_subfolders_and_uses_natural_order()
        {
            TestSupport.Touch(_dir, "IMG_10.JPG");
            TestSupport.Touch(_dir, "IMG_9.JPG");
            TestSupport.Touch(Sel, "IMG_1.JPG");
            TestSupport.Touch(Rej, "IMG_2.JPG");

            var items = FolderScanner.Scan(_dir, _s);

            Assert.Equal(new[] { "IMG_9.JPG", "IMG_10.JPG" }, items.Select(i => i.FileName));
            Assert.Equal(1, FolderScanner.CountPhotos(Sel, _s));
            Assert.Equal(1, FolderScanner.CountPhotos(Rej, _s));
            Assert.Equal(0, FolderScanner.CountPhotos(Path.Combine(_dir, "missing"), _s));
        }

        [Fact]
        public void Move_takes_the_whole_group_and_keeps_bytes_and_timestamps()
        {
            string raw = TestSupport.Touch(_dir, "IMG_0001.CR3", "raw-bytes");
            TestSupport.Touch(_dir, "IMG_0001.JPG", "jpg-bytes");
            TestSupport.Touch(_dir, "IMG_0001.xmp", "xmp-bytes");
            var stamp = new DateTime(2026, 10, 14, 18, 42, 7);
            File.SetLastWriteTime(raw, stamp);
            var item = FolderScanner.Scan(_dir, _s).Single();

            var rec = FileMover.Move(item, Sel, MoveKind.Select, includeSidecars: true);

            Assert.Equal(3, rec.Moves.Count);
            Assert.Empty(Directory.GetFiles(_dir));
            Assert.Equal("raw-bytes", File.ReadAllText(Path.Combine(Sel, "IMG_0001.CR3")));
            Assert.Equal("jpg-bytes", File.ReadAllText(Path.Combine(Sel, "IMG_0001.JPG")));
            Assert.Equal("xmp-bytes", File.ReadAllText(Path.Combine(Sel, "IMG_0001.xmp")));
            Assert.Equal(stamp, File.GetLastWriteTime(Path.Combine(Sel, "IMG_0001.CR3")));
        }

        [Fact]
        public void Move_leaves_sidecars_behind_when_turned_off()
        {
            TestSupport.Touch(_dir, "IMG_0001.JPG");
            TestSupport.Touch(_dir, "IMG_0001.xmp");
            var item = FolderScanner.Scan(_dir, _s).Single();

            FileMover.Move(item, Rej, MoveKind.Reject, includeSidecars: false);

            Assert.True(File.Exists(Path.Combine(Rej, "IMG_0001.JPG")));
            Assert.True(File.Exists(Path.Combine(_dir, "IMG_0001.xmp")));
        }

        [Fact]
        public void Move_never_overwrites_and_suffixes_the_whole_group_alike()
        {
            TestSupport.Touch(Sel, "IMG_0001.CR3", "already-there");
            TestSupport.Touch(_dir, "IMG_0001.CR3", "new-raw");
            TestSupport.Touch(_dir, "IMG_0001.JPG", "new-jpg");
            TestSupport.Touch(_dir, "IMG_0001.CR3.xmp", "new-xmp");
            var item = FolderScanner.Scan(_dir, _s).Single();

            FileMover.Move(item, Sel, MoveKind.Select, includeSidecars: true);

            Assert.Equal("already-there", File.ReadAllText(Path.Combine(Sel, "IMG_0001.CR3")));
            Assert.Equal("new-raw", File.ReadAllText(Path.Combine(Sel, "IMG_0001 (2).CR3")));
            Assert.Equal("new-jpg", File.ReadAllText(Path.Combine(Sel, "IMG_0001 (2).JPG")));
            Assert.Equal("new-xmp", File.ReadAllText(Path.Combine(Sel, "IMG_0001 (2).CR3.xmp")));
        }

        [Fact]
        public void Undo_puts_every_file_back()
        {
            TestSupport.Touch(_dir, "IMG_0001.CR3", "raw");
            TestSupport.Touch(_dir, "IMG_0001.JPG", "jpg");
            var item = FolderScanner.Scan(_dir, _s).Single();
            var rec = FileMover.Move(item, Rej, MoveKind.Reject, includeSidecars: true);

            FileMover.Undo(rec);

            Assert.Equal("raw", File.ReadAllText(Path.Combine(_dir, "IMG_0001.CR3")));
            Assert.Equal("jpg", File.ReadAllText(Path.Combine(_dir, "IMG_0001.JPG")));
            Assert.Empty(Directory.GetFiles(Rej));
        }

        [Fact]
        public void Undo_refuses_when_a_file_with_the_original_name_appeared()
        {
            TestSupport.Touch(_dir, "IMG_0001.JPG", "original");
            var item = FolderScanner.Scan(_dir, _s).Single();
            var rec = FileMover.Move(item, Sel, MoveKind.Select, includeSidecars: true);
            TestSupport.Touch(_dir, "IMG_0001.JPG", "newcomer");

            Assert.Throws<IOException>(() => FileMover.Undo(rec));

            Assert.Equal("newcomer", File.ReadAllText(Path.Combine(_dir, "IMG_0001.JPG")));
            Assert.Equal("original", File.ReadAllText(Path.Combine(Sel, "IMG_0001.JPG")));
        }

        [Fact]
        public void Move_of_a_vanished_photo_fails_without_side_effects()
        {
            string p = TestSupport.Touch(_dir, "IMG_0001.JPG");
            var item = FolderScanner.Scan(_dir, _s).Single();
            File.Delete(p);

            Assert.Throws<FileNotFoundException>(() => FileMover.Move(item, Sel, MoveKind.Select, true));
            Assert.False(Directory.Exists(Sel) && Directory.GetFiles(Sel).Length > 0);
        }

        [Fact]
        public void Moves_are_logged_in_the_isolated_data_folder()
        {
            TestSupport.Touch(_dir, "IMG_0042.JPG");
            var item = FolderScanner.Scan(_dir, _s).Single();

            FileMover.Move(item, Sel, MoveKind.Select, true);

            string log = Path.Combine(TestSupport.IsolatedDataDir, "moves.log");
            Assert.Contains("IMG_0042.JPG", File.ReadAllText(log));
        }
    }
}

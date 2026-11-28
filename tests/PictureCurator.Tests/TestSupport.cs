using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PictureCurator.Tests
{
    /// <summary>Temp folders, isolated app data, and small real JPEGs for the tests.</summary>
    public static class TestSupport
    {
        static readonly object Gate = new object();
        static string _dataDir;

        /// <summary>
        /// Points the app's settings / logs at a throwaway folder (PICTURECURATOR_DATA_DIR) for this test process
        /// and for any app process it launches, so the user's real settings are never touched.
        /// </summary>
        public static string IsolatedDataDir
        {
            get
            {
                lock (Gate)
                {
                    if (_dataDir == null)
                    {
                        _dataDir = NewTempDir("data");
                        Environment.SetEnvironmentVariable("PICTURECURATOR_DATA_DIR", _dataDir);
                    }
                    return _dataDir;
                }
            }
        }

        public static string NewTempDir(string label)
        {
            string d = Path.Combine(Path.GetTempPath(), "PictureCuratorTests", $"{label}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(d);
            return d;
        }

        public static void TryDelete(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* temp files only */ }
        }

        /// <summary>Writes placeholder bytes (enough for scanning and moving; not decodable).</summary>
        public static string Touch(string dir, string name, string content = null)
        {
            string p = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, content ?? ("bytes of " + name));
            return p;
        }

        /// <summary>Writes a small real JPEG of the given size and colour.</summary>
        public static string WriteJpeg(string dir, string name, int width, int height, Color color)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(color), null, new System.Windows.Rect(0, 0, width, height));
                dc.DrawEllipse(Brushes.White, null, new System.Windows.Point(width * 0.3, height * 0.3), width * 0.08, width * 0.08);
            }
            var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new JpegBitmapEncoder { QualityLevel = 85 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            string p = Path.Combine(dir, name);
            using (var fs = File.Create(p)) enc.Save(fs);
            return p;
        }
    }
}

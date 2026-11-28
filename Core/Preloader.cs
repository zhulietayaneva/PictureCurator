using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PictureCurator.Core
{
    /// <summary>
    /// Background decoder pool. The UI hands it an ordered "wanted" list
    /// (current photo first, then neighbours); idle workers always pick the first wanted
    /// photo that is not decoded yet. Decoded photos outside the list are released.
    /// </summary>
    public sealed class Preloader : IDisposable
    {
        readonly object _gate = new object();
        readonly List<PhotoItem> _wanted = new List<PhotoItem>();
        readonly Dictionary<PhotoItem, DecodedImage> _done = new Dictionary<PhotoItem, DecodedImage>();
        readonly Dictionary<PhotoItem, string> _failed = new Dictionary<PhotoItem, string>();
        readonly HashSet<PhotoItem> _inProgress = new HashSet<PhotoItem>();
        readonly List<Thread> _threads = new List<Thread>();
        readonly AutoResetEvent _signal = new AutoResetEvent(false);
        PhotoItem _keepExtra;
        volatile bool _stop;

        /// <summary>Raised on a worker thread when a photo has been decoded (or failed: image == null).</summary>
        public event Action<PhotoItem, DecodedImage, string> Completed;

        /// <summary>Fit box in device pixels; workers prepare a downscaled copy for it.</summary>
        public volatile FitBox FitTarget;

        public Preloader(int workers)
        {
            for (int i = 0; i < workers; i++)
            {
                var t = new Thread(Work) { IsBackground = true, Name = "Decoder " + i, Priority = ThreadPriority.BelowNormal };
                t.SetApartmentState(ApartmentState.MTA);
                t.Start();
                _threads.Add(t);
            }
        }

        public void SetWanted(IEnumerable<PhotoItem> wanted, PhotoItem keepExtra = null)
        {
            bool released = false;
            lock (_gate)
            {
                _wanted.Clear();
                _wanted.AddRange(wanted.Where(w => w != null).Distinct());
                _keepExtra = keepExtra;
                foreach (var k in _done.Keys.Where(k => !_wanted.Contains(k) && k != _keepExtra).ToList())
                {
                    _done.Remove(k);
                    released = true;
                }
                foreach (var k in _failed.Keys.Where(k => !_wanted.Contains(k)).ToList())
                    _failed.Remove(k);
            }
            if (released) MemoryRelief.Request();
            for (int i = 0; i < _threads.Count; i++) _signal.Set();
        }

        public bool TryGet(PhotoItem item, out DecodedImage img, out string error)
        {
            lock (_gate)
            {
                _failed.TryGetValue(item, out error);
                return _done.TryGetValue(item, out img);
            }
        }

        public void Clear()
        {
            lock (_gate) { _wanted.Clear(); _done.Clear(); _failed.Clear(); _keepExtra = null; }
            MemoryRelief.Request();
        }

        void Work()
        {
            while (!_stop)
            {
                PhotoItem job = null;
                lock (_gate)
                {
                    job = _wanted.FirstOrDefault(w => !_done.ContainsKey(w) && !_failed.ContainsKey(w) && !_inProgress.Contains(w));
                    if (job != null) _inProgress.Add(job);
                }
                if (job == null) { _signal.WaitOne(500); continue; }

                DecodedImage img = null;
                string error = null;
                try
                {
                    img = ImageDecoder.Decode(job.Path);
                    var box = FitTarget;
                    if (box != null && box.Width > 0 && box.Height > 0)
                    {
                        double s = box.ScaleFor(img.Width, img.Height);
                        if (s < 1.0) img.Fit = ImageDecoder.Downscale(img.Full, s);
                    }
                }
                catch (Exception ex)
                {
                    error = DescribeError(ex);
                }

                bool stillWanted;
                lock (_gate)
                {
                    _inProgress.Remove(job);
                    stillWanted = _wanted.Contains(job) || job == _keepExtra;
                    if (stillWanted)
                    {
                        if (img != null) _done[job] = img; else _failed[job] = error;
                    }
                }
                if (stillWanted) Completed?.Invoke(job, img, error);
                else if (img != null) MemoryRelief.Request(); // user skipped past it
            }
        }

        static string DescribeError(Exception ex)
        {
            uint hr = (uint)ex.HResult;
            if (hr == 0x88982F50 || hr == 0x88982F8B) return "No installed Windows codec can open this file.";
            if (hr == 0x88982F60 || hr == 0x88982F61) return "The file is damaged or incomplete.";
            if (ex is System.IO.FileNotFoundException || ex is System.IO.DirectoryNotFoundException) return "The file was moved or deleted.";
            if (ex is OutOfMemoryException) return "Not enough memory to open this image.";
            return ex.Message;
        }

        public void Dispose()
        {
            _stop = true;
            for (int i = 0; i < _threads.Count; i++) _signal.Set();
        }
    }

    /// <summary>
    /// Decoded photos live in native memory owned by WPF bitmap objects, which is only returned
    /// when the garbage collector finalises them. The managed heap stays tiny, so the GC would
    /// otherwise not run for a long time. After big images are dropped we ask for a cheap,
    /// non-blocking collection (debounced).
    /// </summary>
    public static class MemoryRelief
    {
        static readonly Timer _timer = new Timer(_ => Collect(), null, Timeout.Infinite, Timeout.Infinite);

        static void Collect()
        {
            // The managed heap is small (pixels are native), so a full collection takes a few ms.
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        }
        public static void Request() => _timer.Change(250, Timeout.Infinite);
    }

    public sealed class FitBox
    {
        public FitBox(double w, double h) { Width = w; Height = h; }
        public double Width { get; }
        public double Height { get; }

        /// <summary>Scale that fits an image into the box without enlarging it.</summary>
        public double ScaleFor(int w, int h) =>
            Width <= 0 || Height <= 0 ? 1.0 : Math.Min(1.0, Math.Min(Width / w, Height / h));
    }
}

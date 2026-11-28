using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PictureCurator.Core
{
    /// <summary>
    /// Filmstrip thumbnails from the Windows shell (IShellItemImageFactory). This reuses the system
    /// thumbnail cache that Explorer maintains, so thumbnails are cached across sessions for free.
    /// Requests are served newest-first so the visible part of the filmstrip loads first.
    /// </summary>
    public sealed class ThumbnailService
    {
        public static ThumbnailService Instance { get; private set; }

        const int RequestSize = 256;
        const int MaxLoaded = 600;

        readonly Dispatcher _ui;
        readonly object _gate = new object();
        readonly LinkedList<PhotoItem> _queue = new LinkedList<PhotoItem>();
        readonly LinkedList<PhotoItem> _loaded = new LinkedList<PhotoItem>();
        readonly AutoResetEvent _signal = new AutoResetEvent(false);
        int _generation;

        public ThumbnailService(Dispatcher ui, int workers = 2)
        {
            _ui = ui;
            Instance = this;
            for (int i = 0; i < workers; i++)
            {
                var t = new Thread(Work) { IsBackground = true, Name = "Thumbnails " + i, Priority = ThreadPriority.BelowNormal };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        }

        /// <summary>Forget pending requests (called when another folder is opened).</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _generation++;
                _queue.Clear();
                foreach (var it in _loaded) it.ReleaseThumbnail();
                _loaded.Clear();
            }
        }

        public void Request(PhotoItem item)
        {
            lock (_gate)
            {
                item.ThumbGeneration = _generation;
                _queue.AddFirst(item);
            }
            _signal.Set();
        }

        void Work()
        {
            while (true)
            {
                PhotoItem item = null;
                lock (_gate)
                {
                    while (_queue.Count > 0)
                    {
                        var first = _queue.First.Value;
                        _queue.RemoveFirst();
                        if (first.ThumbGeneration == _generation) { item = first; break; }
                    }
                }
                if (item == null) { _signal.WaitOne(); continue; }

                BitmapSource bmp = null;
                try { bmp = GetShellThumbnail(item.Path, RequestSize); } catch { }
                if (bmp == null) continue;

                int gen = item.ThumbGeneration;
                _ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    lock (_gate)
                    {
                        if (gen != _generation) return;
                        _loaded.AddLast(item);
                        while (_loaded.Count > MaxLoaded)
                        {
                            var old = _loaded.First.Value;
                            _loaded.RemoveFirst();
                            old.ReleaseThumbnail();
                        }
                    }
                    item.SetThumbnail(bmp);
                }));
            }
        }

        // ------------------------------------------------------------------ shell interop

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;

        public static BitmapSource GetShellThumbnail(string path, int size)
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
            try
            {
                int hr = factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY, out IntPtr hbm);
                if (hr < 0 || hbm == IntPtr.Zero) return null;
                try { return FromHBitmap(hbm); }
                finally { DeleteObject(hbm); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }

        /// <summary>
        /// GDI does the row-order handling (GetObject reports a positive height even for the
        /// top-down DIBs the shell returns, so it cannot be used to decide orientation).
        /// </summary>
        static BitmapSource FromHBitmap(IntPtr hbm)
        {
            BitmapSource b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (b.Format.BitsPerPixel == 32)
            {
                // Photos come back fully opaque; if the alpha channel is empty treat the image as opaque.
                int stride = b.PixelWidth * 4;
                var px = new byte[stride * b.PixelHeight];
                b.CopyPixels(px, stride, 0);
                bool allZero = true, allOpaque = true;
                for (int i = 3; i < px.Length; i += 4)
                {
                    if (px[i] != 0) allZero = false;
                    if (px[i] != 255) allOpaque = false;
                    if (!allZero && !allOpaque) break;
                }
                if (allZero || allOpaque)
                    b = BitmapSource.Create(b.PixelWidth, b.PixelHeight, 96, 96, PixelFormats.Bgr32, null, px, stride);
            }
            b.Freeze();
            return b;
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using WinRT;
using BitmapDecoder = Windows.Graphics.Imaging.BitmapDecoder;
using BitmapTransform = Windows.Graphics.Imaging.BitmapTransform;

namespace PictureCurator.Core
{
    public sealed class DecodedImage
    {
        public BitmapSource Full;
        public int Width, Height;
        public long DecodeMs;
        public string Codec;

        /// <summary>High-quality downscaled copy for fit-to-screen display (may be null).</summary>
        public volatile BitmapSource Fit;
    }

    /// <summary>
    /// Decodes images through the Windows Imaging Component, exactly like Microsoft Photos:
    /// CR3 and other RAW files go through Microsoft's "Raw Image Extension" codec (LibRaw-based),
    /// at full resolution, with EXIF orientation applied the same way Photos applies it.
    /// </summary>
    public static class ImageDecoder
    {
        [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        unsafe interface IMemoryBufferByteAccess
        {
            void GetBuffer(out byte* buffer, out uint capacity);
        }

        /// <summary>Opens a file so that it can still be renamed/moved while we read it.</summary>
        public static FileStream OpenShared(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);

        public static unsafe DecodedImage Decode(string path)
        {
            var sw = Stopwatch.StartNew();
            using var fs = OpenShared(path);
            using var ras = fs.AsRandomAccessStream();
            var decoder = BitmapDecoder.CreateAsync(ras).AsTask().GetAwaiter().GetResult();

            using var sb = decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb).AsTask().GetAwaiter().GetResult();

            int w = sb.PixelWidth, h = sb.PixelHeight;
            bool opaque = decoder.BitmapAlphaMode == BitmapAlphaMode.Ignore;
            BitmapSource bmp;
            using (var buffer = sb.LockBuffer(BitmapBufferAccessMode.Read))
            using (var reference = buffer.CreateReference())
            {
                var plane = buffer.GetPlaneDescription(0);
                reference.As<IMemoryBufferByteAccess>().GetBuffer(out byte* data, out uint capacity);
                long needed = (long)plane.Stride * h;
                if (needed > capacity - plane.StartIndex) throw new InvalidOperationException("Unexpected bitmap layout.");
                bmp = BitmapSource.Create(w, h, 96, 96, opaque ? PixelFormats.Bgr32 : PixelFormats.Pbgra32, null,
                    (IntPtr)(data + plane.StartIndex), (int)needed, plane.Stride);
            }
            bmp.Freeze();
            return new DecodedImage
            {
                Full = bmp, Width = w, Height = h,
                DecodeMs = sw.ElapsedMilliseconds,
                Codec = decoder.DecoderInformation?.FriendlyName,
            };
        }

        /// <summary>High-quality (WIC Fant) downscale used for the fit-to-screen view.</summary>
        public static BitmapSource Downscale(BitmapSource src, double scale)
        {
            var tb = new TransformedBitmap(src, new ScaleTransform(scale, scale));
            var wb = new WriteableBitmap(tb);
            wb.Freeze();
            return wb;
        }
    }
}

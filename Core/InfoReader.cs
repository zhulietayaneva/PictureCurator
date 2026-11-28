using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace PictureCurator.Core
{
    /// <summary>Reads the EXIF summary shown in the info panel (via the same WIC codec).</summary>
    public static class InfoReader
    {
        static readonly string[] Keys =
        {
            "System.Photo.CameraManufacturer", "System.Photo.CameraModel", "System.Photo.LensModel",
            "System.Photo.FocalLength", "System.Photo.FNumber", "System.Photo.ExposureTime",
            "System.Photo.ISOSpeed", "System.Photo.ExposureBias", "System.Photo.Flash",
            "System.Photo.WhiteBalance", "System.Photo.MeteringMode", "System.Photo.ExposureProgram",
            "System.Photo.DateTaken",
        };

        const string DateFormat = "d MMM yyyy, HH:mm:ss";

        public static Task<List<KeyValuePair<string, string>>> ReadAsync(PhotoItem item) => Task.Run(() => Read(item));

        static List<KeyValuePair<string, string>> Read(PhotoItem item)
        {
            var props = new Dictionary<string, object>();
            uint w = 0, h = 0;
            try
            {
                using var fs = ImageDecoder.OpenShared(item.Path);
                using var ras = fs.AsRandomAccessStream();
                var dec = BitmapDecoder.CreateAsync(ras).AsTask().GetAwaiter().GetResult();
                w = dec.OrientedPixelWidth; h = dec.OrientedPixelHeight;
                try
                {
                    var r = dec.BitmapProperties.GetPropertiesAsync(Keys).AsTask().GetAwaiter().GetResult();
                    foreach (var kv in r) props[kv.Key] = kv.Value.Value;
                }
                catch
                {
                    foreach (var k in Keys)
                    {
                        try
                        {
                            var r = dec.BitmapProperties.GetPropertiesAsync(new[] { k }).AsTask().GetAwaiter().GetResult();
                            foreach (var kv in r) props[kv.Key] = kv.Value.Value;
                        }
                        catch { }
                    }
                }
            }
            catch { }

            var list = new List<KeyValuePair<string, string>>();
            void Add(string label, string value) { if (!string.IsNullOrWhiteSpace(value)) list.Add(new KeyValuePair<string, string>(label, value.Trim())); }
            string S(string k) => props.TryGetValue(k, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
            double? D(string k) { try { return props.TryGetValue(k, out var v) && v != null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : (double?)null; } catch { return null; } }

            string make = S("System.Photo.CameraManufacturer"), model = S("System.Photo.CameraModel");
            if (make != null && model != null && model.StartsWith(make.Split(' ')[0], StringComparison.OrdinalIgnoreCase)) make = null;
            Add("Camera", string.Join(" ", new[] { make, model }.Where(x => !string.IsNullOrWhiteSpace(x))));
            Add("Lens", S("System.Photo.LensModel"));

            var fl = D("System.Photo.FocalLength");
            if (fl > 0) Add("Focal length", $"{fl:0.#} mm");
            var fn = D("System.Photo.FNumber");
            if (fn > 0) Add("Aperture", $"f/{fn:0.0#}");
            var et = D("System.Photo.ExposureTime");
            if (et > 0) Add("Shutter", FormatExposure(et.Value));
            var iso = D("System.Photo.ISOSpeed");
            if (iso > 0) Add("ISO", $"{iso:0}");
            var eb = D("System.Photo.ExposureBias");
            if (eb != null) Add("Exposure comp.", Math.Abs(eb.Value) < 0.01 ? "0 EV" : $"{eb:+0.0#;-0.0#} EV");
            var prog = D("System.Photo.ExposureProgram");
            if (prog != null) Add("Mode", ExposureProgram((int)prog.Value));
            var meter = D("System.Photo.MeteringMode");
            if (meter != null) Add("Metering", Metering((int)meter.Value));
            var flash = D("System.Photo.Flash");
            if (flash != null) Add("Flash", ((int)flash.Value & 1) == 1 ? "Fired" : "Did not fire");
            var wb = D("System.Photo.WhiteBalance");
            if (wb != null) Add("White balance", (int)wb.Value == 0 ? "Auto" : "Manual");

            if (props.TryGetValue("System.Photo.DateTaken", out var dt) && dt != null)
            {
                if (dt is DateTimeOffset dto) Add("Captured", dto.ToLocalTime().ToString(DateFormat, CultureInfo.CurrentCulture));
                else if (dt is DateTime d) Add("Captured", d.ToString(DateFormat, CultureInfo.CurrentCulture));
            }

            if (w > 0) Add("Dimensions", $"{w} × {h} · {w * (double)h / 1e6:0.#} MP");
            Add("File type", item.Extension + (item.IsRaw ? " (RAW)" : ""));
            Add("File size", FormatSize(item.Size));
            Add("Modified", item.Modified.ToString(DateFormat, CultureInfo.CurrentCulture));
            if (item.Companions.Count > 0) Add("Paired with", string.Join(", ", item.Companions.Select(Path.GetFileName)));
            if (item.Sidecars.Count > 0) Add("Sidecars", string.Join(", ", item.Sidecars.Select(Path.GetFileName)));
            return list;
        }

        public static string FormatExposure(double s)
        {
            if (s >= 0.3) return $"{s:0.#} s";
            double inv = 1.0 / s;
            return $"1/{Math.Round(inv):0} s";
        }

        public static string FormatSize(long bytes) =>
            bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.0} MB" : $"{bytes / 1024.0:0} KB";

        static string ExposureProgram(int p) => p switch
        {
            1 => "Manual", 2 => "Program", 3 => "Aperture priority", 4 => "Shutter priority",
            5 => "Creative", 6 => "Action", 7 => "Portrait", 8 => "Landscape", _ => null,
        };

        static string Metering(int m) => m switch
        {
            1 => "Average", 2 => "Center-weighted", 3 => "Spot", 4 => "Multi-spot", 5 => "Evaluative", 6 => "Partial", _ => null,
        };
    }
}

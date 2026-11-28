using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace PictureCurator.Core
{
    public enum CommandId
    {
        Select, Reject, Skip, Next, Previous, Undo, First, Last,
        ToggleZoom, ZoomIn, ZoomOut, Fullscreen, ToggleFilmstrip, ToggleSidebar, ToggleInfo,
        OpenFolder, Refresh, ShowInExplorer, Settings, ToggleGrid,
    }

    public readonly struct Gesture : IEquatable<Gesture>
    {
        public Gesture(Key key, ModifierKeys mods) { Key = key; Modifiers = mods; }
        public Key Key { get; }
        public ModifierKeys Modifiers { get; }
        public bool IsEmpty => Key == Key.None;

        public static Gesture Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return default;
            var mods = ModifierKeys.None;
            Key key = Key.None;
            foreach (var part in s.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= ModifierKeys.Control; break;
                    case "shift": mods |= ModifierKeys.Shift; break;
                    case "alt": mods |= ModifierKeys.Alt; break;
                    case "win": mods |= ModifierKeys.Windows; break;
                    default: if (!Enum.TryParse(part, true, out key)) return default; break;
                }
            }
            return new Gesture(key, mods);
        }

        /// <summary>Storage form, e.g. "Ctrl+Z".</summary>
        public override string ToString()
        {
            if (IsEmpty) return "";
            var parts = new List<string>();
            if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(Key.ToString());
            return string.Join("+", parts);
        }

        /// <summary>Friendly form for the UI, e.g. "Ctrl+Z", "→".</summary>
        public string Display
        {
            get
            {
                if (IsEmpty) return "—";
                var parts = new List<string>();
                if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
                if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
                if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
                if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
                parts.Add(KeyName(Key));
                return string.Join("+", parts);
            }
        }

        public static string KeyName(Key k) => k switch
        {
            Key.Right => "→", Key.Left => "←", Key.Up => "↑", Key.Down => "↓",
            Key.OemPlus => "=", Key.OemMinus => "-", Key.OemComma => ",", Key.OemPeriod => ".",
            Key.Add => "Num +", Key.Subtract => "Num -", Key.Escape => "Esc", Key.Return => "Enter",
            Key.Back => "Backspace", Key.Next => "PgDn", Key.Prior => "PgUp", Key.Delete => "Del",
            Key.OemQuestion => "/", Key.Oem1 => ";", Key.Oem7 => "'", Key.OemOpenBrackets => "[", Key.Oem6 => "]",
            >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
            _ => k.ToString(),
        };

        public bool Equals(Gesture o) => Key == o.Key && Modifiers == o.Modifiers;
        public override bool Equals(object obj) => obj is Gesture g && Equals(g);
        public override int GetHashCode() => ((int)Key * 16) ^ (int)Modifiers;
    }

    public static class CommandCatalog
    {
        public sealed class Entry
        {
            public CommandId Id;
            public string Name;
            public string Default;
        }

        public static readonly Entry[] All =
        {
            new Entry { Id = CommandId.Select,          Name = "Select (move to Selection)", Default = "P" },
            new Entry { Id = CommandId.Reject,          Name = "Reject (move to Rejected)",  Default = "X" },
            new Entry { Id = CommandId.Skip,            Name = "Skip (leave in place)",      Default = "Space" },
            new Entry { Id = CommandId.Next,            Name = "Next photo",                 Default = "Right" },
            new Entry { Id = CommandId.Previous,        Name = "Previous photo",             Default = "Left" },
            new Entry { Id = CommandId.Undo,            Name = "Undo last move",             Default = "Ctrl+Z" },
            new Entry { Id = CommandId.First,           Name = "First photo",                Default = "Home" },
            new Entry { Id = CommandId.Last,            Name = "Last photo",                 Default = "End" },
            new Entry { Id = CommandId.ToggleZoom,      Name = "Toggle fit / 100%",          Default = "Z" },
            new Entry { Id = CommandId.ZoomIn,          Name = "Zoom in",                    Default = "Ctrl+OemPlus" },
            new Entry { Id = CommandId.ZoomOut,         Name = "Zoom out",                   Default = "Ctrl+OemMinus" },
            new Entry { Id = CommandId.Fullscreen,      Name = "Fullscreen",                 Default = "F" },
            new Entry { Id = CommandId.ToggleFilmstrip, Name = "Show / hide filmstrip",      Default = "F6" },
            new Entry { Id = CommandId.ToggleSidebar,   Name = "Show / hide folders",        Default = "F7" },
            new Entry { Id = CommandId.ToggleInfo,      Name = "Show / hide info (EXIF)",    Default = "I" },
            new Entry { Id = CommandId.ToggleGrid,      Name = "Grid view / single photo",   Default = "G" },
            new Entry { Id = CommandId.OpenFolder,      Name = "Open folder",                Default = "Ctrl+O" },
            new Entry { Id = CommandId.Refresh,         Name = "Refresh folder",             Default = "F5" },
            new Entry { Id = CommandId.ShowInExplorer,  Name = "Show file in Explorer",      Default = "Ctrl+E" },
            new Entry { Id = CommandId.Settings,        Name = "Settings",                   Default = "Ctrl+OemComma" },
        };

        /// <summary>Gesture → command map from settings (falls back to defaults).</summary>
        public static Dictionary<Gesture, CommandId> BuildMap(AppSettings s)
        {
            var map = new Dictionary<Gesture, CommandId>();
            foreach (var e in All)
            {
                string str = s.KeyBindings.TryGetValue(e.Id.ToString(), out var v) ? v : e.Default;
                var g = Gesture.Parse(str);
                if (!g.IsEmpty && !map.ContainsKey(g)) map[g] = e.Id;
            }
            return map;
        }

        public static string GetBinding(AppSettings s, CommandId id) =>
            s.KeyBindings.TryGetValue(id.ToString(), out var v) ? v : All.First(e => e.Id == id).Default;
    }
}

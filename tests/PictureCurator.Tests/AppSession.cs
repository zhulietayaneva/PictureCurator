using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace PictureCurator.Tests
{
    /// <summary>
    /// Launches the real PictureCurator.exe with its own settings folder and drives it through UI Automation.
    /// Controls are found by their x:Name (WPF exposes it as the AutomationId).
    /// </summary>
    public sealed class AppSession : IDisposable
    {
        public Process Process { get; }
        public AutomationElement Window { get; private set; }
        public string DataDir { get; }
        /// <summary>Keep the settings folder after Dispose (for tests that read what the app saved on exit).</summary>
        public bool KeepDataDir { get; set; }

        public AppSession(string folder, string settingsJson = null)
        {
            DataDir = TestSupport.NewTempDir("appdata");
            File.WriteAllText(Path.Combine(DataDir, "settings.json"),
                settingsJson ?? "{ \"ReopenLastFolder\": false, \"ShowInfoPanel\": true, \"Window\": { \"Left\": 60, \"Top\": 40, \"Width\": 1300, \"Height\": 820, \"Maximized\": false } }");

            var psi = new ProcessStartInfo(FindExe()) { UseShellExecute = false };
            if (folder != null) psi.ArgumentList.Add(folder);
            psi.Environment["PICTURECURATOR_DATA_DIR"] = DataDir;
            Process = Process.Start(psi);

            Window = WaitFor(() =>
            {
                Process.Refresh();
                if (Process.MainWindowHandle == IntPtr.Zero) return null;
                return AutomationElement.FromHandle(Process.MainWindowHandle);
            }, TimeSpan.FromSeconds(20), "main window");
        }

        static string FindExe()
        {
            string dir = AppContext.BaseDirectory;
            string config = dir.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
            var d = new DirectoryInfo(dir);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PictureCurator.csproj"))) d = d.Parent;
            if (d == null) throw new FileNotFoundException("Could not find the PictureCurator project folder above " + dir);
            var exe = Directory.GetFiles(Path.Combine(d.FullName, "bin", config), "PictureCurator.exe", SearchOption.AllDirectories)
                               .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            return exe ?? throw new FileNotFoundException($"Build the app first: no bin\\{config}\\**\\PictureCurator.exe");
        }

        // ------------------------------------------------------------------ finding

        public static T WaitFor<T>(Func<T> probe, TimeSpan timeout, string what) where T : class
        {
            var sw = Stopwatch.StartNew();
            Exception last = null;
            while (sw.Elapsed < timeout)
            {
                try { var r = probe(); if (r != null) return r; }
                catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException || ex is COMException) { last = ex; }
                Thread.Sleep(100);
            }
            throw new TimeoutException($"Timed out waiting for {what}." + (last != null ? " Last error: " + last.Message : ""));
        }

        public static void WaitUntil(Func<bool> condition, string what, int ms = 8000)
        {
            WaitFor(() => condition() ? "ok" : null, TimeSpan.FromMilliseconds(ms), what);
        }

        public AutomationElement TryFind(string automationId, AutomationElement root = null) =>
            (root ?? Window).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));

        public AutomationElement Find(string automationId, AutomationElement root = null) =>
            WaitFor(() => TryFind(automationId, root), TimeSpan.FromSeconds(8), automationId);

        public AutomationElement FindByName(string name, AutomationElement root = null) =>
            WaitFor(() => (root ?? Window).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name)),
                    TimeSpan.FromSeconds(8), $"\"{name}\"");

        /// <summary>Text of a TextBlock (its automation Name).</summary>
        public string Text(string automationId) => Find(automationId).Current.Name;

        public void WaitText(string automationId, string expected) =>
            WaitUntil(() => TryFind(automationId)?.Current.Name == expected, $"{automationId} == \"{expected}\" (now \"{TryFind(automationId)?.Current.Name}\")");

        /// <summary>True when the element exists in the tree and is on screen (collapsed elements are not in the tree).</summary>
        public bool IsShown(string automationId)
        {
            var e = TryFind(automationId);
            return e != null && !e.Current.IsOffscreen;
        }

        // ------------------------------------------------------------------ acting

        public void Click(string automationId) => Click(Find(automationId));

        public static void Click(AutomationElement e)
        {
            if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var inv)) ((InvokePattern)inv).Invoke();
            else if (e.TryGetCurrentPattern(TogglePattern.Pattern, out var tog)) ((TogglePattern)tog).Toggle();
            else throw new InvalidOperationException($"{e.Current.AutomationId} cannot be clicked");
        }

        /// <summary>A real left click at a point inside the element (fraction of its width), moving focus like a user's click.</summary>
        public static void MouseClick(AutomationElement e, double xFraction = 0.5, double yFraction = 0.5)
        {
            var r = e.Current.BoundingRectangle;
            SetCursorPos((int)(r.X + r.Width * xFraction), (int)(r.Y + r.Height * yFraction));
            Thread.Sleep(150);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, IntPtr.Zero);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
        }

        /// <summary>Real keyboard input to a window: presses the keys in order, then releases them in reverse.</summary>
        public static void SendChord(IntPtr hwnd, params ushort[] vks)
        {
            WaitUntil(() => { SetForegroundWindow(hwnd); return GetForegroundWindow() == hwnd; }, "window in the foreground for key input", 4000);
            INPUT Key(ushort vk, bool up) => new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } };
            foreach (var vk in vks) { SendInput(1, new[] { Key(vk, false) }, Marshal.SizeOf<INPUT>()); Thread.Sleep(40); }
            for (int i = vks.Length - 1; i >= 0; i--) { SendInput(1, new[] { Key(vks[i], true) }, Marshal.SizeOf<INPUT>()); Thread.Sleep(40); }
            Thread.Sleep(150);
        }

        public const ushort VK_MENU = 0x12, VK_UP = 0x26, VK_BACK = 0x08;

        /// <summary>A real double click in the middle of the element.</summary>
        public static void MouseDoubleClick(AutomationElement e)
        {
            var r = e.Current.BoundingRectangle;
            SetCursorPos((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
            Thread.Sleep(150);
            for (int i = 0; i < 2; i++)
            {
                mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, IntPtr.Zero);
                mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
                Thread.Sleep(60);
            }
        }

        const uint MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4;
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, IntPtr extra);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

        /// <summary>Posts a single key press (no modifiers) to the main window. For a held key use <see cref="HoldKey"/>.</summary>
        public void PressKey(ushort vk)
        {
            SetForegroundWindow(Process.MainWindowHandle);
            uint scan = MapVirtualKey(vk, 0) << 16;
            long down = 1 | scan;
            long up = 1 | scan | 0xC0000000L;
            PostMessage(Process.MainWindowHandle, 0x0100 /* WM_KEYDOWN */, (IntPtr)vk, (IntPtr)down);
            PostMessage(Process.MainWindowHandle, 0x0101 /* WM_KEYUP */, (IntPtr)vk, (IntPtr)up);
            Thread.Sleep(150);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public KEYBDINPUT ki; public long pad; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        /// <summary>
        /// Holds a key down through real keyboard input (SendInput): one press plus <paramref name="repeats"/>
        /// auto-repeat key-downs, then the release. Needs the app in the foreground.
        /// </summary>
        public void HoldKey(ushort vk, int repeats)
        {
            var hwnd = Process.MainWindowHandle;
            WaitUntil(() => { SetForegroundWindow(hwnd); return GetForegroundWindow() == hwnd; }, "app in the foreground for real key input", 4000);
            INPUT Key(bool up) => new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } };
            for (int i = 0; i <= repeats; i++) { SendInput(1, new[] { Key(false) }, Marshal.SizeOf<INPUT>()); Thread.Sleep(60); }
            SendInput(1, new[] { Key(true) }, Marshal.SizeOf<INPUT>());
            Thread.Sleep(200);
        }

        public const ushort VK_SPACE = 0x20, VK_ESCAPE = 0x1B, VK_RIGHT = 0x27, VK_LEFT = 0x25, VK_P = 0x50, VK_X = 0x58, VK_F = 0x46, VK_I = 0x49,
                            VK_G = 0x47, VK_RETURN = 0x0D;

        public WindowVisualState WindowState =>
            ((WindowPattern)Window.GetCurrentPattern(WindowPattern.Pattern)).Current.WindowVisualState;

        public AutomationElement FindOwnedWindow(string title) =>
            WaitFor(() => AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                        new PropertyCondition(AutomationElement.ProcessIdProperty, Process.Id),
                        new PropertyCondition(AutomationElement.NameProperty, title)))
                    ?? Window.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.NameProperty, title)),
                TimeSpan.FromSeconds(8), $"window \"{title}\"");

        public void Dispose()
        {
            try
            {
                if (!Process.HasExited)
                {
                    try { ((WindowPattern)Window.GetCurrentPattern(WindowPattern.Pattern)).Close(); } catch { }
                    if (!Process.WaitForExit(5000)) Process.Kill();
                }
            }
            catch { }
            Process.Dispose();
            if (!KeepDataDir) TestSupport.TryDelete(DataDir);
        }
    }
}

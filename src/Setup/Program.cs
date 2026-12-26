using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BaseDeck.SetupFile
{
    /// <summary>
    /// Unpacks the program to a folder of its own under the user's temporary folder, starts its installer there, waits for
    /// it and cleans up. The installer itself is in the program (src/BaseDeck/Install), so there is only one.
    /// Exit code: the installer's (0 done, 1 failed, 2 cancelled).
    /// </summary>
    internal static class Program
    {
        private const string Title = "BaseDeck", FolderPrefix = "BaseDeck-setup-";
#if FOR_ARM64
        private const bool ForArm = true;
#else
        private const bool ForArm = false;
#endif

        [STAThread]
        private static int Main(string[] args)
        {
            // Libraries only from Windows' own folder: beside this file is the download folder, where anything can lie.
            SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
            bool quiet = args.Contains("--quiet");
            string folder = Path.Combine(Path.GetTempPath(), FolderPrefix + Guid.NewGuid().ToString("N"));
            try
            {
                Application.EnableVisualStyles();
                if (args.FirstOrDefault(a => a != "--quiet" && a != "--demo") is string unknown)
                    throw new Failure("Unknown option: " + unknown + "\n\n--quiet installs without questions.");
                if (Rules.WhyNot(WindowsBuild(), Machine(), ForArm) is string reason) throw new Failure(reason);
                DeleteLeftovers();
                return Run(folder, args, quiet);
            }
            catch (OperationCanceledException) { return 2; }
            catch (Failure e) { return Failed(e.Message, e, quiet); }
            catch (InvalidDataException e) { return Failed(Rules.Damaged, e, quiet); }
            catch (Exception e) // whatever it is, the user gets a sentence and not a crash
            {
                int code = e is Win32Exception w ? w.NativeErrorCode : e is IOException || e is UnauthorizedAccessException ? e.HResult & 0xFFFF : 0;
                return Failed(Rules.Explain(code) ?? Title + " couldn't be installed: " + e.Message, e, quiet);
            }
            finally { Delete(folder, patient: true); }
        }

        /// <summary>A problem with a message that is meant for the user.</summary>
        private sealed class Failure : Exception { public Failure(string message) : base(message) { } }

        private static Stream Resource(string name) =>
            typeof(Program).Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException(name + " is missing.");

        /// <summary>Unpacks and installs on a thread of its own, while this one shows how far it is.</summary>
        private static int Run(string folder, string[] args, bool quiet)
        {
            Exception problem = null;
            int code = 1;
            var progress = new Progress();
            var work = new Thread(() =>
            {
                try
                {
                    Unpack(folder, progress);
                    code = RunInstaller(folder, args, progress);
                }
                catch (Exception e) { problem = e; }
            });
            work.Start();
            if (!quiet) using (var window = new WaitWindow(progress, () => !work.IsAlive)) Application.Run(window.Context);
            work.Join();
            if (problem != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(problem).Throw();
            return code;
        }

        private static void Unpack(string folder, Progress progress)
        {
            string sha256;
            using (var r = new StreamReader(Resource("payload.sha256"))) sha256 = r.ReadToEnd();
            using (var payload = Resource("payload"))
                Payload.Unpack(payload, sha256, folder, size =>
                {
                    string root = Path.GetPathRoot(folder);
                    if (root.StartsWith(@"\\", StringComparison.Ordinal)) return; // on the network: Windows doesn't say how much room there is
                    var drive = new DriveInfo(root);
                    if (drive.AvailableFreeSpace < size * 2) throw new Failure(Rules.NoRoom(size, drive.Name));
                }, done => { progress.Done = done; return !progress.Stop; });
        }

        private static int RunInstaller(string folder, string[] args, Progress progress)
        {
            if (progress.Stop) throw new OperationCanceledException();
            var start = new ProcessStartInfo(Path.Combine(folder, "BaseDeck.exe"), string.Join(" ", new[] { "--install" }.Concat(args)))
            {
                UseShellExecute = false, WorkingDirectory = Path.GetTempPath(),
            };
            using (var installer = Process.Start(start))
            {
                while (!installer.WaitForExit(100))
                {
                    bool visible = HasWindow(installer);
                    if (visible) progress.HandOver(); // it asks before it does anything, and from then on it decides
                    progress.InstallerIsVisible = visible;
                    if (!progress.Stop) continue;
                    try { installer.Kill(); }
                    catch (Exception e) when (e is InvalidOperationException || e is Win32Exception) { } // it has just ended
                    installer.WaitForExit();
                    throw new OperationCanceledException();
                }
                // The installer explains its own failures; anything else means that it didn't get that far.
                if (installer.ExitCode < 0 || installer.ExitCode > 2) throw new Failure($"The installation stopped unexpectedly (code {installer.ExitCode:X8}). Restart the PC and open this file again.");
                return installer.ExitCode;
            }
        }

        private static bool HasWindow(Process p)
        {
            try { p.Refresh(); return p.MainWindowHandle != IntPtr.Zero; }
            catch (InvalidOperationException) { return false; } // it has just ended
        }

        private static int Failed(string message, Exception e, bool quiet)
        {
            string log = Path.Combine(Path.GetTempPath(), "BaseDeck-setup.log");
            try { File.WriteAllText(log, $"{DateTime.Now:s} {message}\r\n\r\n{e}\r\n"); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { } // the drive may be full; the message is shown below
            if (!quiet) MessageBox.Show(message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }

        /// <summary>Folders of a setup that was interrupted, for example by switching the PC off.</summary>
        private static void DeleteLeftovers()
        {
            try
            {
                foreach (var d in new DirectoryInfo(Path.GetTempPath()).GetDirectories(FolderPrefix + "*"))
                    if (Guid.TryParseExact(d.Name.Substring(FolderPrefix.Length), "N", out _) && d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)) Delete(d.FullName, patient: false);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } // it only wastes space
        }

        private static void Delete(string folder, bool patient)
        {
            // A virus scanner may still be looking at the files. What can't be deleted now goes with the next setup.
            for (int tries = patient ? 20 : 1; tries > 0 && Directory.Exists(folder); tries--)
            {
                try { Directory.Delete(folder, true); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { if (tries > 1) Thread.Sleep(150); }
            }
        }

        // ---- Windows -----------------------------------------------------------------------------

        private static int WindowsBuild()
        {
            var v = new OSVERSIONINFO { Size = Marshal.SizeOf(typeof(OSVERSIONINFO)) };
            return RtlGetVersion(ref v) == 0 && v.Major >= 10 ? v.Build : 0;
        }

        private static ushort Machine()
        {
            try { if (IsWow64Process2(GetCurrentProcess(), out _, out ushort native)) return native; }
            catch (EntryPointNotFoundException) { } // before Windows 10 version 1511
            return Environment.Is64BitOperatingSystem ? Rules.X64 : Rules.X86;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OSVERSIONINFO
        {
            public int Size, Major, Minor, Build, Platform;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
        }
        private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;
        [DllImport("kernel32.dll")] private static extern bool SetDefaultDllDirectories(uint flags);
        [DllImport("ntdll.dll")] private static extern int RtlGetVersion(ref OSVERSIONINFO info);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsWow64Process2(IntPtr process, out ushort asMachine, out ushort native);
    }

    /// <summary>What the working thread and the window tell each other.</summary>
    internal sealed class Progress
    {
        private double _done;
        private volatile bool _installerIsVisible;
        private int _state; // 1: the user stopped it, 2: too late for that

        /// <summary>From 0 to 1.</summary>
        public double Done { get { return Volatile.Read(ref _done); } set { Volatile.Write(ref _done, value); } }
        public bool InstallerIsVisible { get { return _installerIsVisible; } set { _installerIsVisible = value; } }
        public bool Stop => Volatile.Read(ref _state) == 1;
        public void TryStop() { Interlocked.CompareExchange(ref _state, 1, 0); }
        public void HandOver() { Interlocked.CompareExchange(ref _state, 2, 0); }
    }

    /// <summary>
    /// "Getting ready", in Windows' own colours, whenever nothing else has been on the screen for half a second: a window that
    /// only flashes by is worse than none. Closing it stops the setup, until the installer has asked its question.
    /// </summary>
    internal sealed class WaitWindow : Form
    {
        /// <summary>Runs until the work is done. The window comes and goes meanwhile.</summary>
        public readonly ApplicationContext Context = new ApplicationContext();
        private readonly Progress _progress;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 60 };

        public WaitWindow(Progress progress, Func<bool> finished)
        {
            _progress = progress;
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96); // the sizes below are for 100 %
            Font = SystemFonts.MessageBoxFont;
            Text = "BaseDeck";
            // Not taken from the program file: that fails when it is opened from a network folder.
            using (var icon = typeof(WaitWindow).Assembly.GetManifestResourceStream("icon")) Icon = new Icon(icon);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(360, 88);
            bool dark = !SystemInformation.HighContrast;
            if (dark)
            {
                BackColor = Color.FromArgb(0x18, 0x1B, 0x21);
                ForeColor = Color.FromArgb(0xE8, 0xEA, 0xED);
            }
            var text = new Label { Text = "Getting ready…", AutoSize = true, Location = new Point(17, 16) };
            ProgressBar nativeBar = null;
            DarkProgressBar darkBar = null;
            if (dark)
            {
                darkBar = new DarkProgressBar { Bounds = new Rectangle(20, 48, 320, 10), AccessibleName = "Progress" };
                Controls.Add(darkBar);
            }
            else
            {
                nativeBar = new ProgressBar { Bounds = new Rectangle(20, 48, 320, 16), Maximum = 1000, AccessibleName = "Progress" };
                Controls.Add(nativeBar);
            }
            Controls.Add(text);
            ResumeLayout(false);
            PerformLayout();

            bool asked = false;
            var nothingToSee = Stopwatch.StartNew();
            _timer.Tick += (s, e) =>
            {
                if (finished() || progress.Stop) { _timer.Stop(); Hide(); Context.ExitThread(); return; }
                if (progress.InstallerIsVisible) { asked = true; nothingToSee.Restart(); }
                if (darkBar != null)
                {
                    if (asked) darkBar.StepMarquee();
                    else darkBar.Fraction = Math.Max(0, Math.Min(1, progress.Done));
                }
                else if (nativeBar != null)
                {
                    nativeBar.Value = Math.Min(1000, (int)(progress.Done * 1000));
                    if (asked && nativeBar.Style != ProgressBarStyle.Marquee) nativeBar.Style = ProgressBarStyle.Marquee;
                }
                if (asked && text.Text != "Installing…") text.Text = "Installing…";
                bool show = nothingToSee.ElapsedMilliseconds >= 500;
                if (show != Visible) Visible = show;
            };
            _timer.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!SystemInformation.HighContrast)
            {
                int dark = 1;
                if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
            }
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private sealed class DarkProgressBar : Control
        {
            private double _fraction;
            private bool _marquee;
            private float _phase;
            public double Fraction { set { _marquee = false; if (Math.Abs(_fraction - value) > 0.002) { _fraction = value; Invalidate(); } } }
            public void StepMarquee() { _marquee = true; _phase = (_phase + 0.04f) % 1.3f; Invalidate(); }
            public DarkProgressBar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }
            protected override void OnPaint(PaintEventArgs e)
            {
                using (var track = new SolidBrush(Color.FromArgb(0x2A, 0x2F, 0x38)))
                    e.Graphics.FillRectangle(track, ClientRectangle);
                using (var fill = new SolidBrush(Color.FromArgb(0x4F, 0x8C, 0xFF)))
                {
                    if (_marquee)
                    {
                        int w = Math.Max(24, Width / 3);
                        int x = (int)((_phase - 0.3f) * Width);
                        e.Graphics.FillRectangle(fill, x, 0, w, Height);
                    }
                    else
                    {
                        int w = (int)Math.Round(Width * _fraction);
                        if (w > 0) e.Graphics.FillRectangle(fill, 0, 0, w, Height);
                    }
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _progress.TryStop();
            if (e.CloseReason != CloseReason.WindowsShutDown) e.Cancel = true; // the timer ends it; installing takes only some seconds
            base.OnFormClosing(e);
        }

        /// <summary>Closed by Windows, which is shutting down.</summary>
        protected override void OnFormClosed(FormClosedEventArgs e) { Context.ExitThread(); base.OnFormClosed(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _timer.Dispose(); Context.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui
{
    /// <summary>
    /// Floating crosshair inspector ("Hunter Mode"): drag onto any window or drop an .exe/.lnk
    /// to inspect its process, publisher signature, SHA-256 hash, and jump to Uninstaller or Startup.
    /// Strictly read-only — never deletes binaries.
    /// </summary>
    public partial class HunterWindow : Window
    {
        readonly Action<string> _showInUninstaller;
        readonly Action<string> _showInStartup;
        readonly Action<string, string> _forcedUninstall;
        bool _hunting;

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string lpVerb;
            public string lpFile;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        const uint GA_ROOT = 2;
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

        public HunterWindow(Action<string> showInUninstaller = null, Action<string> showInStartup = null, Action<string, string> forcedUninstall = null)
        {
            _showInUninstaller = showInUninstaller;
            _showInStartup = showInStartup;
            _forcedUninstall = forcedUninstall;
            InitializeComponent();
            UiIcon.Apply(this);
        }

        void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_hunting)
                {
                    _hunting = false;
                    TargetRoot.ReleaseMouseCapture();
                    TargetRoot.Cursor = Cursors.Hand;
                }
                else
                {
                    Close();
                }
                e.Handled = true;
            }
        }

        void Close_Click(object sender, RoutedEventArgs e) { Close(); }

        void CloseBadge_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Close();
        }

        void Center_Click(object sender, RoutedEventArgs e)
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - Width) / 2;
            Top = wa.Top + (wa.Height - Height) / 2;
        }

        void Target_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _hunting = true;
            TargetRoot.CaptureMouse();
            TargetRoot.Cursor = Cursors.Cross;
            CrosshairIcon.Opacity = 0.6;
            e.Handled = true;
        }

        void Target_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_hunting) return;
            TargetRoot.Cursor = Cursors.Cross;
        }

        void Target_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_hunting) return;
            _hunting = false;
            TargetRoot.ReleaseMouseCapture();
            TargetRoot.Cursor = Cursors.Hand;
            CrosshairIcon.Opacity = 1.0;
            e.Handled = true;

            POINT pt;
            if (!GetCursorPos(out pt)) return;

            IntPtr hwnd = WindowFromPoint(pt);
            if (hwnd == IntPtr.Zero) return;
            IntPtr root = GetAncestor(hwnd, GA_ROOT);
            if (root != IntPtr.Zero) hwnd = root;

            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0 || pid == (uint)Process.GetCurrentProcess().Id) return;

            string exePath = QueryProcessPath(pid);
            string procName = "";
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                    procName = p.ProcessName;
            }
            catch { }

            if (string.IsNullOrEmpty(procName) && !string.IsNullOrEmpty(exePath))
                procName = Path.GetFileNameWithoutExtension(exePath);

            ShowInspector(string.IsNullOrEmpty(procName) ? ("PID " + pid) : procName, (int)pid, exePath);
        }

        static string QueryProcessPath(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int cap = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref cap) && cap > 0)
                    return sb.ToString();
            }
            catch { }
            finally { CloseHandle(h); }
            return "";
        }

        void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effects = DragDropEffects.Link;
            else
                e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        void Window_Drop(object sender, DragEventArgs e)
        {
            try
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length == 0) return;

                string dropped = files[0];
                if (string.IsNullOrWhiteSpace(dropped)) return;

                string target = dropped;
                if (dropped.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string resolved = ResolveShortcutTarget(dropped);
                    if (!string.IsNullOrEmpty(resolved)) target = resolved;
                }

                string name = Path.GetFileNameWithoutExtension(target);
                ShowInspector(string.IsNullOrEmpty(name) ? Path.GetFileName(target) : name, 0, target);
            }
            catch (Exception ex)
            {
                Log.Error("HunterWindow drop", ex);
                Dialogs.Info("Hunter Mode", "Could not inspect dropped item: " + ex.Message);
            }
        }

        static string ResolveShortcutTarget(string lnkPath)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return null;
                object shell = Activator.CreateInstance(t);
                try
                {
                    object shortcut = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                    if (shortcut == null) return null;
                    try
                    {
                        object tp = shortcut.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, shortcut, null);
                        string s = tp as string;
                        return string.IsNullOrWhiteSpace(s) ? null : s;
                    }
                    finally
                    {
                        if (Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
                }
            }
            catch (Exception e)
            {
                Log.Error("ResolveShortcutTarget", e);
                return null;
            }
        }

        static void ShowFileProperties(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var info = new SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO)),
                    fMask = SEE_MASK_INVOKEIDLIST,
                    lpVerb = "properties",
                    lpFile = path,
                    nShow = 5
                };
                ShellExecuteEx(ref info);
            }
            catch (Exception e)
            {
                Log.Error("ShowFileProperties", e);
            }
        }

        void ShowInspector(string name, int pid, string path)
        {
            string searchTerm = name;
            var w = new Window
            {
                Title = "Hunter Inspector — " + name,
                Width = 560,
                SizeToContent = SizeToContent.Height,
                MinWidth = 420,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true
            };
            UiIcon.Apply(w);
            w.SetResourceReference(Control.BackgroundProperty, "BgBrush");
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");

            var root = new StackPanel { Margin = new Thickness(18) };

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var icon = new System.Windows.Shapes.Path
            {
                Width = 22,
                Height = 22,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            icon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "IconHunter");
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            DockPanel.SetDock(icon, Dock.Left);
            header.Children.Add(icon);

            var titleStack = new StackPanel();
            titleStack.Children.Add(new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var subTb = new TextBlock { Text = pid > 0 ? ("Running process  •  PID " + pid) : "Dropped file / shortcut target", FontSize = 12 };
            subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            titleStack.Children.Add(subTb);
            header.Children.Add(titleStack);
            root.Children.Add(header);

            var card = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12) };
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrushX");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sigValue = new TextBlock { Text = string.IsNullOrEmpty(path) ? "Path inaccessible (protected/elevated process)" : "Checking signature...", TextWrapping = TextWrapping.Wrap };
            var hashValue = new TextBlock { Text = string.IsNullOrEmpty(path) ? "N/A" : "Computing SHA-256...", FontFamily = new FontFamily("Consolas"), FontSize = 11, TextWrapping = TextWrapping.Wrap };

            AddDetailRow(grid, 0, "File Path", new TextBox
            {
                Text = string.IsNullOrEmpty(path) ? "(unavailable)" : path,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(0)
            });
            AddDetailRow(grid, 1, "PID", new TextBlock { Text = pid > 0 ? pid.ToString() : "N/A" });
            AddDetailRow(grid, 2, "Signature", sigValue);
            AddDetailRow(grid, 3, "SHA-256", hashValue);

            card.Child = grid;
            root.Children.Add(card);

            var note = new TextBlock
            {
                Text = "Read-only inspector by default. Closing a process requires explicit confirmation (and a second confirmation for force-end). Forced Uninstall opens a leftover scan without deleting anything automatically.",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            root.Children.Add(note);

            string computedHash = null;
            var btnRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            var openBtn = new Button { Content = "Open Folder", IsEnabled = !string.IsNullOrEmpty(path), Margin = new Thickness(0, 0, 6, 6) };
            openBtn.Click += (s, e) => Dialogs.Reveal(path);

            var propBtn = new Button { Content = "Properties", IsEnabled = !string.IsNullOrEmpty(path) && File.Exists(path), Margin = new Thickness(0, 0, 6, 6) };
            propBtn.Click += (s, e) => ShowFileProperties(path);

            var uninstBtn = new Button { Content = "Show in Uninstaller", IsEnabled = _showInUninstaller != null, Margin = new Thickness(0, 0, 6, 6) };
            uninstBtn.Click += (s, e) => { w.Close(); if (_showInUninstaller != null) _showInUninstaller(searchTerm); };

            var forcedBtn = new Button { Content = "Forced Uninstall Scan...", IsEnabled = _forcedUninstall != null && !string.IsNullOrEmpty(path), Margin = new Thickness(0, 0, 6, 6), ToolTip = "Open Forced Uninstall pre-filled with this program's name and folder" };
            forcedBtn.Click += (s, e) =>
            {
                string folder = "";
                try { folder = Path.GetDirectoryName(path) ?? ""; } catch { }
                w.Close();
                if (_forcedUninstall != null) _forcedUninstall(name, folder);
            };

            var startupBtn = new Button { Content = "Show in Startup", IsEnabled = _showInStartup != null, Margin = new Thickness(0, 0, 6, 6) };
            startupBtn.Click += (s, e) => { w.Close(); if (_showInStartup != null) _showInStartup(searchTerm); };

            string protReason = pid > 0 ? ProcessGuard.ProtectedReason(pid, name, path, 0, null) : "not a running process";
            var closeProcBtn = new Button
            {
                Content = "Close Process...",
                IsEnabled = pid > 0 && protReason == null,
                Margin = new Thickness(0, 0, 6, 6),
                ToolTip = protReason == null ? "Ask this program politely to close (confirmed; forced end needs a second confirmation)" : ("Protected: " + protReason)
            };
            closeProcBtn.Click += (s, e) =>
            {
                if (!Dialogs.Confirm("Close Process", "Ask '" + name + "' (PID " + pid + ") to close?\n\nUnsaved work inside that program may be lost.", "Close Process", "Cancel"))
                    return;
                long ft = 0;
                try { using (var p = Process.GetProcessById(pid)) ft = p.StartTime.ToFileTime(); } catch { }
                var h = new LockHolder { Pid = pid, StartFileTime = ft, Name = name, ExePath = path };
                var res = ProcessCloser.Graceful(h, 5000);
                if (res.Outcome == CloseOutcome.StillRunning || res.Outcome == CloseOutcome.NoWindow)
                {
                    if (Dialogs.Confirm("Force End Process?", res.Message + "\n\nForce-end '" + name + "' (PID " + pid + ") now? Unsaved data will be lost.", "Force End", "Cancel"))
                        res = ProcessCloser.Force(h, 5000);
                }
                Dialogs.Info("Close Process Result", name + " (PID " + pid + ")\n\n" + res.Message);
                if (res.Outcome == CloseOutcome.Closed || res.Outcome == CloseOutcome.Gone)
                    closeProcBtn.IsEnabled = false;
            };

            var vtBtn = new Button { Content = "Check on VirusTotal", IsEnabled = false, Margin = new Thickness(0, 0, 6, 6), ToolTip = "Opens the VirusTotal report URL using the SHA-256 hash only (does not upload the file)." };
            vtBtn.Click += (s, e) => { if (!string.IsNullOrEmpty(computedHash)) Dialogs.OpenUrl("https://www.virustotal.com/gui/file/" + computedHash); };

            var closeBtn = new Button { Content = "Close", IsCancel = true, IsDefault = true, Margin = new Thickness(0, 0, 0, 6) };
            closeBtn.Click += (s, e) => w.Close();

            btnRow.Children.Add(openBtn);
            btnRow.Children.Add(propBtn);
            btnRow.Children.Add(uninstBtn);
            btnRow.Children.Add(forcedBtn);
            btnRow.Children.Add(startupBtn);
            btnRow.Children.Add(closeProcBtn);
            btnRow.Children.Add(vtBtn);
            btnRow.Children.Add(closeBtn);
            root.Children.Add(btnRow);

            w.Content = root;

            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                var cts = new CancellationTokenSource();
                var token = cts.Token;
                bool closed = false;
                w.Closed += (s, e) => { closed = true; try { cts.Cancel(); cts.Dispose(); } catch { } };
                Task.Run(() =>
                {
                    var sig = SigInfo.Get(path);
                    string hash = SigInfo.Sha256(path, token);
                    if (token.IsCancellationRequested) return;
                    w.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (closed || token.IsCancellationRequested) return;
                        string signerText = string.IsNullOrEmpty(sig.Signer) ? sig.Status : (sig.Status + " — " + sig.Signer);
                        sigValue.Text = signerText;
                        if (!string.IsNullOrEmpty(hash))
                        {
                            computedHash = hash;
                            hashValue.Text = hash;
                            vtBtn.IsEnabled = true;
                        }
                        else
                        {
                            hashValue.Text = "(could not hash file)";
                        }
                    }));
                });
            }
            else if (!string.IsNullOrEmpty(path))
            {
                sigValue.Text = "File not found on disk";
                hashValue.Text = "N/A";
            }

            w.Show();
        }

        static void AddDetailRow(Grid grid, int row, string label, UIElement valueElement)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var lbl = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 6), VerticalAlignment = VerticalAlignment.Top };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            Grid.SetRow(lbl, row);
            Grid.SetColumn(lbl, 0);
            grid.Children.Add(lbl);

            var host = valueElement as FrameworkElement;
            if (host != null) host.Margin = new Thickness(0, 0, 0, 6);
            Grid.SetRow(valueElement, row);
            Grid.SetColumn(valueElement, 1);
            grid.Children.Add(valueElement);
        }
    }
}

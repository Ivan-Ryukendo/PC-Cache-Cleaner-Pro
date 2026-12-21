using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanPC.Pro.Ui
{
    /// <summary>
    /// Attached property ui:AppIcon.Item="{Binding}" displaying real installed app, UWP/MSIX logo, executable,
    /// or shell file-type icons on any Image control. Instant on cache hit; race-free async load on cache miss.
    /// </summary>
    public static class AppIcon
    {
        public static readonly DependencyProperty ItemProperty =
            DependencyProperty.RegisterAttached("Item", typeof(object), typeof(AppIcon),
                new PropertyMetadata(null, OnItemChanged));

        public static object GetItem(DependencyObject obj) { return obj.GetValue(ItemProperty); }
        public static void SetItem(DependencyObject obj, object value) { obj.SetValue(ItemProperty, value); }

        sealed class TokenBox { public int Gen; }
        static readonly ConditionalWeakTable<Image, TokenBox> Tokens = new ConditionalWeakTable<Image, TokenBox>();

        static void OnItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var img = d as Image;
            if (img == null) return;

            var box = Tokens.GetOrCreateValue(img);
            int myGen = ++box.Gen;

            var req = BuildRequest(e.NewValue);
            if (req == null)
            {
                img.Source = null;
                return;
            }

            BitmapSource cached;
            if (AppIconCache.TryGetCached(req.Key, out cached))
            {
                img.Source = cached;
                return;
            }

            // Show instant frozen fallback, then resolve real icon on background worker
            img.Source = AppIconCache.GetFallback(req.Fallback);
            var disp = img.Dispatcher;
            AppIconCache.QueueResolve(req, bmp =>
            {
                if (bmp == null || disp == null) return;
                disp.BeginInvoke(new Action(() =>
                {
                    if (box.Gen == myGen) img.Source = bmp;
                }));
            });
        }

        static AppIconRequest BuildRequest(object item)
        {
            if (item == null) return null;

            var app = item as InstalledApp;
            if (app != null)
                return new AppIconRequest
                {
                    Key = "app:" + (app.DisplayIcon ?? "") + "|" + (app.InstallLocation ?? "") + "|" + (app.Name ?? ""),
                    ExplicitIcon = app.DisplayIcon,
                    Command = !string.IsNullOrEmpty(app.UninstallString) ? app.UninstallString : app.QuietUninstallString,
                    FolderPath = app.InstallLocation,
                    AppNameHint = app.Name,
                    Fallback = AppIconFallback.App
                };

            var appx = item as AppxPackageItem;
            if (appx != null)
                return new AppIconRequest
                {
                    Key = "appx:" + (appx.PackageFamilyName ?? appx.Name ?? ""),
                    AppxLocation = appx.InstallLocation,
                    AppNameHint = appx.Name,
                    Fallback = AppIconFallback.App
                };

            var port = item as PortableAppItem;
            if (port != null)
                return new AppIconRequest
                {
                    Key = "port:" + (port.MainExePath ?? port.FolderPath ?? port.Name ?? ""),
                    ExePath = port.MainExePath,
                    FolderPath = port.IsStandaloneExe ? "" : port.FolderPath,
                    AppNameHint = port.Name,
                    Fallback = AppIconFallback.App
                };

            var left = item as LeftoverItem;
            if (left != null)
            {
                bool isDir = string.Equals(left.Kind, "Folder", StringComparison.OrdinalIgnoreCase);
                return new AppIconRequest
                {
                    Key = "left:" + (left.Kind ?? "") + "|" + (left.Name ?? "") + "|" + (left.Path ?? ""),
                    AppNameHint = left.Name,
                    FolderPath = isDir ? left.Path : "",
                    ExePath = !isDir && File.Exists(left.Path ?? "") ? left.Path : "",
                    IsDir = isDir,
                    Fallback = isDir ? AppIconFallback.Folder : AppIconFallback.App
                };
            }

            var upd = item as UpdatablePackage;
            if (upd != null)
                return new AppIconRequest
                {
                    Key = "upd:" + (upd.Id ?? upd.Name ?? ""),
                    AppNameHint = upd.Name,
                    Fallback = AppIconFallback.App
                };

            var target = item as Target;
            if (target != null)
            {
                string hint = target.Kind == TargetKind.RecycleBin ? "recycle bin" : target.Name;
                string firstPath = (target.Paths != null && target.Paths.Count > 0) ? target.Paths[0] : "";
                return new AppIconRequest
                {
                    Key = "tgt:" + (target.Kind == TargetKind.RecycleBin ? "recyclebin" : (target.Name ?? "")),
                    AppNameHint = hint,
                    FolderPath = (target.Kind == TargetKind.Contents || target.Kind == TargetKind.RemoveDirs) ? firstPath : "",
                    Extension = target.Kind == TargetKind.Files ? SafeExt(firstPath) : "",
                    IsDir = target.Kind == TargetKind.Contents || target.Kind == TargetKind.RemoveDirs,
                    Fallback = target.Kind == TargetKind.RecycleBin ? AppIconFallback.App
                        : (target.Kind == TargetKind.Files ? AppIconFallback.File : AppIconFallback.Folder)
                };
            }

            var holder = item as LockHolder;
            if (holder != null)
                return new AppIconRequest
                {
                    Key = "proc:" + (holder.ExePath ?? holder.Name ?? ""),
                    ExePath = holder.ExePath,
                    AppNameHint = holder.Name,
                    Fallback = AppIconFallback.App
                };

            var owner = item as OwnerRow;
            if (owner != null)
                return new AppIconRequest
                {
                    Key = "own:" + (owner.ExePath ?? owner.Name ?? ""),
                    ExePath = owner.ExePath,
                    FolderPath = owner.InstallDir,
                    AppNameHint = owner.Name,
                    Fallback = AppIconFallback.App
                };

            var st = item as StartupEntry;
            if (st != null)
                return new AppIconRequest
                {
                    Key = "start:" + (st.Exe ?? st.Command ?? st.Name ?? ""),
                    ExePath = st.Exe,
                    Command = st.Command,
                    AppNameHint = st.Name,
                    Fallback = AppIconFallback.App
                };

            var gf = item as GrowingFolderRow;
            if (gf != null)
                return new AppIconRequest
                {
                    Key = "gf:" + (gf.OwnerGuess ?? "") + "|" + (gf.Name ?? ""),
                    AppNameHint = !string.IsNullOrEmpty(gf.OwnerGuess) ? gf.OwnerGuess : gf.Name,
                    IsDir = true,
                    Fallback = AppIconFallback.Folder
                };

            var ra = item as RecentAppRow;
            if (ra != null)
                return new AppIconRequest
                {
                    Key = "ra:" + (ra.DisplayIcon ?? "") + "|" + (ra.InstallLocation ?? "") + "|" + (ra.Name ?? ""),
                    ExplicitIcon = ra.DisplayIcon,
                    FolderPath = ra.InstallLocation,
                    AppNameHint = ra.Name,
                    Fallback = AppIconFallback.App
                };

            var oldDl = item as OldDownloadItem;
            if (oldDl != null)
            {
                string ext = string.IsNullOrEmpty(oldDl.Extension) ? SafeExt(oldDl.FullPath) : oldDl.Extension;
                bool perFile = IsPerFileExt(ext);
                return new AppIconRequest
                {
                    Key = perFile ? ("file:" + oldDl.FullPath) : ("ext:" + ext),
                    ExePath = perFile ? oldDl.FullPath : "",
                    Extension = ext,
                    Fallback = AppIconFallback.File
                };
            }

            var fr = item as FileRow;
            if (fr != null)
            {
                string ext = SafeExt(fr.Path);
                bool perFile = IsPerFileExt(ext);
                return new AppIconRequest
                {
                    Key = perFile ? ("file:" + fr.Path) : ("ext:" + ext),
                    ExePath = perFile ? fr.Path : "",
                    Extension = ext,
                    Fallback = AppIconFallback.File
                };
            }

            var dn = item as DiskNode;
            if (dn != null)
            {
                if (dn.IsDir)
                    return new AppIconRequest { Key = "dir:generic", IsDir = true, Fallback = AppIconFallback.Folder };
                string ext = string.IsNullOrEmpty(dn.Extension) ? SafeExt(dn.Name) : dn.Extension;
                bool perFile = IsPerFileExt(ext);
                return new AppIconRequest
                {
                    Key = perFile ? ("file:" + dn.FullPath) : ("ext:" + ext),
                    ExePath = perFile ? dn.FullPath : "",
                    Extension = ext,
                    Fallback = AppIconFallback.File
                };
            }

            var tc = item as ToolchainItem;
            if (tc != null)
                return new AppIconRequest
                {
                    Key = "tc:" + (tc.Id ?? tc.Name ?? ""),
                    AppNameHint = !string.IsNullOrEmpty(tc.Id) ? tc.Id : tc.Name,
                    Fallback = AppIconFallback.App
                };

            var sp = item as StaleProject;
            if (sp != null)
            {
                string hint = sp.Kind ?? "";
                if (hint.IndexOf("node", StringComparison.OrdinalIgnoreCase) >= 0) hint = "node";
                else if (hint.IndexOf("python", StringComparison.OrdinalIgnoreCase) >= 0 || hint.IndexOf("pycache", StringComparison.OrdinalIgnoreCase) >= 0) hint = "python";
                else if (hint.IndexOf("rust", StringComparison.OrdinalIgnoreCase) >= 0) hint = "cargo";
                else if (hint.IndexOf("gradle", StringComparison.OrdinalIgnoreCase) >= 0) hint = "gradle";
                return new AppIconRequest
                {
                    Key = "sp:" + hint,
                    AppNameHint = hint,
                    IsDir = true,
                    Fallback = AppIconFallback.Folder
                };
            }

            var sec = item as SecItem;
            if (sec != null)
                return new AppIconRequest
                {
                    Key = "sec:" + (sec.Path ?? sec.Name ?? ""),
                    ExePath = sec.Path,
                    AppNameHint = sec.Name,
                    Fallback = AppIconFallback.Shield
                };

            var emp = item as EmptyOrShortcutItem;
            if (emp != null)
            {
                bool isDir = string.Equals(emp.Kind, "Empty Folder", StringComparison.OrdinalIgnoreCase);
                return new AppIconRequest
                {
                    Key = isDir ? "dir:generic" : ("ext:.lnk"),
                    IsDir = isDir,
                    Extension = isDir ? "" : ".lnk",
                    Fallback = isDir ? AppIconFallback.Folder : AppIconFallback.File
                };
            }

            return null;
        }

        static string SafeExt(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try { return (Path.GetExtension(path) ?? "").ToLowerInvariant(); }
            catch { return ""; }
        }

        static bool IsPerFileExt(string ext)
        {
            return ext == ".exe" || ext == ".msi" || ext == ".lnk" || ext == ".ico" || ext == ".cpl" || ext == ".scr";
        }
    }
}

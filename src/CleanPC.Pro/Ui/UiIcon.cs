using System;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanPC.Pro.Ui
{
    /// <summary>Caches and applies the crisp embedded application icon to every window and dialog.</summary>
    public static class UiIcon
    {
        static ImageSource _cached;
        static bool _loaded;

        public static ImageSource AppIcon
        {
            get
            {
                if (_loaded) return _cached;
                _loaded = true;
                try
                {
                    using (var ic = Icon.ExtractAssociatedIcon(AppInfo.ExePath))
                    {
                        if (ic != null)
                        {
                            var src = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            src.Freeze();
                            _cached = src;
                        }
                    }
                }
                catch (Exception e) { Log.Error("UiIcon extract", e); }
                return _cached;
            }
        }

        public static void Apply(Window win)
        {
            if (win == null) return;
            try
            {
                var src = AppIcon;
                if (src != null) win.Icon = src;
            }
            catch { }
        }
    }
}

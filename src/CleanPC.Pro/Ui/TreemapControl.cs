using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanPC.Pro.Ui
{
    /// <summary>
    /// Pure WPF Squarified Treemap rendered via cached DrawingVisual layers (zero third-party dependencies).
    /// Base tile layer rebuilds only on RootNode/resize/theme change; overlay layer handles 60 FPS hover &amp; selection.
    /// </summary>
    public class TreemapControl : FrameworkElement
    {
        const int MaxRenderedTiles = 250;

        public static readonly DependencyProperty RootNodeProperty =
            DependencyProperty.Register("RootNode", typeof(DiskNode), typeof(TreemapControl),
                new FrameworkPropertyMetadata(null, OnRootNodeChanged));

        public static readonly DependencyProperty SelectedNodeProperty =
            DependencyProperty.Register("SelectedNode", typeof(DiskNode), typeof(TreemapControl),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedNodeChanged));

        public DiskNode RootNode
        {
            get { return (DiskNode)GetValue(RootNodeProperty); }
            set { SetValue(RootNodeProperty, value); }
        }

        public DiskNode SelectedNode
        {
            get { return (DiskNode)GetValue(SelectedNodeProperty); }
            set { SetValue(SelectedNodeProperty, value); }
        }

        public event Action<DiskNode> NodeActivated;
        public event Action<DiskNode> OpenNodeRequested;
        public event Action<DiskNode> RecycleNodeRequested;

        sealed class TileRect
        {
            public DiskNode Node;
            public Rect Bounds;
            public bool IsOtherAggregate;
            public long OtherCount;
            public long OtherAllocated;
            public long OtherLogical;
        }

        readonly VisualCollection _visuals;
        readonly DrawingVisual _tilesVisual;
        readonly DrawingVisual _overlayVisual;
        readonly List<TileRect> _tiles = new List<TileRect>();
        readonly Dictionary<string, SolidColorBrush> _brushCache = new Dictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);
        readonly ToolTip _toolTip;
        TileRect _hoveredTile;
        DiskNode _ctxNode;

        static readonly Pen BorderPen;
        static readonly Pen HoverPen;
        static readonly Pen SelectPen;
        static readonly Pen SelectInnerPen;
        static readonly SolidColorBrush WhiteInk;
        static readonly SolidColorBrush WhiteSubInk;
        static readonly SolidColorBrush DarkInk;
        static readonly SolidColorBrush DarkSubInk;
        static readonly SolidColorBrush FolderStripeBrush;
        static readonly SolidColorBrush HoverFillBrush;
        static readonly Typeface UiTypeface;

        static TreemapControl()
        {
            BorderPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x18, 0x1B, 0x20)), 1.0));
            HoverPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)), 2.0));
            SelectPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x4C, 0xA3, 0xFF)), 2.5));
            SelectInnerPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), 1.0));
            WhiteInk = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)));
            WhiteSubInk = Freeze(new SolidColorBrush(Color.FromArgb(0xDA, 0xF1, 0xF5, 0xF9)));
            DarkInk = Freeze(new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x19)));
            DarkSubInk = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0x1E, 0x29, 0x3B)));
            FolderStripeBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
            HoverFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
            UiTypeface = new Typeface("Segoe UI");
        }

        static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }

        public TreemapControl()
        {
            _visuals = new VisualCollection(this);
            _tilesVisual = new DrawingVisual();
            _overlayVisual = new DrawingVisual();
            _visuals.Add(_tilesVisual);
            _visuals.Add(_overlayVisual);

            ClipToBounds = true;
            Focusable = true;
            SnapsToDevicePixels = true;

            _toolTip = new ToolTip
            {
                Placement = PlacementMode.Mouse,
                HorizontalOffset = 14,
                VerticalOffset = 14
            };
            ToolTipService.SetInitialShowDelay(this, 180);
            ToolTipService.SetShowDuration(this, 25000);
            ToolTipService.SetBetweenShowDelay(this, 0);

            ContextMenu = BuildContextMenu();
        }

        static void OnRootNodeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var ctrl = (TreemapControl)d;
            ctrl._hoveredTile = null;
            ctrl.ToolTip = null;
            ctrl.RebuildTiles();
            ctrl.RedrawOverlay();
        }

        static void OnSelectedNodeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var ctrl = (TreemapControl)d;
            ctrl.RedrawOverlay();
        }

        protected override int VisualChildrenCount { get { return _visuals.Count; } }

        protected override Visual GetVisualChild(int index)
        {
            if (index < 0 || index >= _visuals.Count) throw new ArgumentOutOfRangeException("index");
            return _visuals[index];
        }

        protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
        {
            return new PointHitTestResult(this, hitTestParameters.HitPoint);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            RebuildTiles();
            RedrawOverlay();
        }

        /// <summary>Forces a visual refresh after mutating the active folder's children (e.g. recycling a file).</summary>
        public void RefreshVisuals()
        {
            _hoveredTile = null;
            RebuildTiles();
            RedrawOverlay();
        }

        Brush Res(string key, Brush fallback)
        {
            var b = TryFindResource(key) as Brush;
            return b ?? fallback;
        }

        SolidColorBrush GetTileBrush(string hex)
        {
            string key = string.IsNullOrEmpty(hex) ? "#6B7280" : hex;
            SolidColorBrush b;
            if (_brushCache.TryGetValue(key, out b)) return b;
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(key);
                b = new SolidColorBrush(c);
            }
            catch
            {
                b = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            }
            b.Freeze();
            _brushCache[key] = b;
            return b;
        }

        static bool IsLightColor(Color c)
        {
            double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
            return lum > 165.0;
        }

        void RebuildTiles()
        {
            _tiles.Clear();
            double w = ActualWidth;
            double h = ActualHeight;

            using (var dc = _tilesVisual.RenderOpen())
            {
                if (w <= 2 || h <= 2) return;

                var bg = Res("SurfaceBrush", Brushes.DimGray);
                dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));

                var root = RootNode;
                if (root == null || root.Children == null || root.Children.Count == 0)
                {
                    DrawEmptyMessage(dc, w, h, root == null
                        ? "Scan a drive or folder to visualize disk usage as a squarified treemap."
                        : "This folder is empty.");
                    return;
                }

                // Collect positive-weight items (prefer AllocatedBytes; fallback to SizeBytes if entire folder is resident/0-alloc)
                bool useAlloc = root.AllocatedBytes > 0;
                var items = new List<TileRect>();
                double totalWeight = 0;

                int count = root.Children.Count;
                int limit = Math.Min(count, MaxRenderedTiles);
                for (int i = 0; i < limit; i++)
                {
                    var ch = root.Children[i];
                    long wt = useAlloc ? ch.AllocatedBytes : ch.SizeBytes;
                    if (wt <= 0) continue;
                    items.Add(new TileRect { Node = ch });
                    totalWeight += wt;
                }

                if (count > MaxRenderedTiles)
                {
                    long otherCount = 0;
                    long otherAlloc = 0;
                    long otherLogical = 0;
                    for (int i = MaxRenderedTiles; i < count; i++)
                    {
                        var ch = root.Children[i];
                        otherCount++;
                        otherAlloc += ch.AllocatedBytes;
                        otherLogical += ch.SizeBytes;
                    }
                    long otherWt = useAlloc ? otherAlloc : otherLogical;
                    if (otherWt > 0)
                    {
                        var otherNode = new DiskNode
                        {
                            Name = "Other (" + otherCount.ToString("N0") + " smaller items)",
                            IsDir = false,
                            AllocatedBytes = otherAlloc,
                            SizeBytes = otherLogical,
                            Category = "Other",
                            ColorHex = "#5A6270"
                        };
                        items.Add(new TileRect
                        {
                            Node = otherNode,
                            IsOtherAggregate = true,
                            OtherCount = otherCount,
                            OtherAllocated = otherAlloc,
                            OtherLogical = otherLogical
                        });
                        totalWeight += otherWt;
                    }
                }

                if (items.Count == 0 || totalWeight <= 0)
                {
                    DrawEmptyMessage(dc, w, h, "No files with non-zero disk size in this folder.");
                    return;
                }

                // Sort descending by weight for optimal squarification
                items.Sort((a, b) =>
                {
                    long wa = useAlloc ? a.Node.AllocatedBytes : a.Node.SizeBytes;
                    long wb = useAlloc ? b.Node.AllocatedBytes : b.Node.SizeBytes;
                    return wb.CompareTo(wa);
                });

                var weights = new double[items.Count];
                for (int i = 0; i < items.Count; i++)
                    weights[i] = useAlloc ? items[i].Node.AllocatedBytes : items[i].Node.SizeBytes;

                Squarify(items, weights, 0, items.Count, new Rect(0, 0, w, h), totalWeight);

                double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                for (int i = 0; i < items.Count; i++)
                {
                    var t = items[i];
                    var r = t.Bounds;
                    if (r.Width < 1 || r.Height < 1) continue;
                    _tiles.Add(t);

                    var brush = GetTileBrush(t.Node.ColorHex);
                    dc.DrawRectangle(brush, BorderPen, new Rect(r.X + 0.5, r.Y + 0.5, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1)));

                    // Subtle top strip distinguishing folders from individual files
                    if (t.Node.IsDir && r.Width >= 14 && r.Height >= 10)
                        dc.DrawRectangle(FolderStripeBrush, null, new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), 3));

                    if (r.Width >= 64 && r.Height >= 20)
                    {
                        bool light = IsLightColor(brush.Color);
                        var nameInk = light ? DarkInk : WhiteInk;
                        var subInk = light ? DarkSubInk : WhiteSubInk;

                        double padX = 5;
                        double padY = t.Node.IsDir ? 5 : 3;
                        double availW = Math.Max(1, r.Width - padX * 2);
                        double availH = Math.Max(1, r.Height - padY - 2);

                        dc.PushClip(new RectangleGeometry(new Rect(r.X + padX, r.Y + padY, availW, availH)));
                        try
                        {
                            string title = t.Node.Name ?? "";
                            var nameFt = new FormattedText(title, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                UiTypeface, 11.5, nameInk, dpi)
                            {
                                MaxTextWidth = availW,
                                MaxLineCount = 1,
                                Trimming = TextTrimming.CharacterEllipsis
                            };
                            dc.DrawText(nameFt, new Point(r.X + padX, r.Y + padY));

                            if (r.Height >= 38)
                            {
                                string sub = (useAlloc ? t.Node.AllocatedText : t.Node.SizeText) +
                                             (t.Node.IsDir ? "  •  Folder" : "");
                                var subFt = new FormattedText(sub, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                    UiTypeface, 10.0, subInk, dpi)
                                {
                                    MaxTextWidth = availW,
                                    MaxLineCount = 1,
                                    Trimming = TextTrimming.CharacterEllipsis
                                };
                                dc.DrawText(subFt, new Point(r.X + padX, r.Y + padY + 15));
                            }
                        }
                        finally
                        {
                            dc.Pop();
                        }
                    }
                }
            }
        }

        void DrawEmptyMessage(DrawingContext dc, double w, double h, string msg)
        {
            var text = Res("TextDimBrush", Brushes.Gray);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var ft = new FormattedText(msg, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, UiTypeface, 13, text, dpi)
            {
                MaxTextWidth = Math.Max(40, w - 32),
                TextAlignment = TextAlignment.Center
            };
            dc.DrawText(ft, new Point((w - ft.MaxTextWidth) / 2.0, Math.Max(16, (h - ft.Height) / 2.0)));
        }

        void RedrawOverlay()
        {
            using (var dc = _overlayVisual.RenderOpen())
            {
                var sel = SelectedNode;
                TileRect selTile = null;
                if (sel != null)
                {
                    for (int i = 0; i < _tiles.Count; i++)
                    {
                        if (!_tiles[i].IsOtherAggregate && ReferenceEquals(_tiles[i].Node, sel))
                        {
                            selTile = _tiles[i];
                            break;
                        }
                    }
                }

                if (_hoveredTile != null && _hoveredTile != selTile)
                {
                    var r = _hoveredTile.Bounds;
                    if (r.Width >= 2 && r.Height >= 2)
                    {
                        dc.DrawRectangle(HoverFillBrush, HoverPen, new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2)));
                    }
                }

                if (selTile != null)
                {
                    var r = selTile.Bounds;
                    if (r.Width >= 2 && r.Height >= 2)
                    {
                        dc.DrawRectangle(null, SelectPen, new Rect(r.X + 1.25, r.Y + 1.25, Math.Max(0, r.Width - 2.5), Math.Max(0, r.Height - 2.5)));
                        if (r.Width >= 6 && r.Height >= 6)
                            dc.DrawRectangle(null, SelectInnerPen, new Rect(r.X + 3, r.Y + 3, Math.Max(0, r.Width - 6), Math.Max(0, r.Height - 6)));
                    }
                }
            }
        }

        // ---- Squarified Treemap layout (Bruls, Huizinga, van Wijk) ----

        static void Squarify(List<TileRect> items, double[] weights, int start, int count, Rect rect, double totalWeight)
        {
            if (count <= 0 || totalWeight <= 0 || rect.Width <= 0 || rect.Height <= 0) return;

            double areaScale = (rect.Width * rect.Height) / totalWeight;
            int idx = start;
            int end = start + count;
            Rect remaining = rect;

            while (idx < end && remaining.Width > 0.01 && remaining.Height > 0.01)
            {
                bool horizontal = remaining.Width >= remaining.Height;
                double side = horizontal ? remaining.Height : remaining.Width;
                if (side <= 0.01) break;

                int rowStart = idx;
                double rowArea = weights[idx] * areaScale;
                double rowMin = rowArea;
                double rowMax = rowArea;
                double bestWorst = WorstAspect(rowArea, rowMin, rowMax, side);
                idx++;

                while (idx < end)
                {
                    double nextArea = weights[idx] * areaScale;
                    double newSum = rowArea + nextArea;
                    double newMin = nextArea < rowMin ? nextArea : rowMin;
                    double newMax = nextArea > rowMax ? nextArea : rowMax;
                    double newWorst = WorstAspect(newSum, newMin, newMax, side);
                    if (newWorst <= bestWorst)
                    {
                        rowArea = newSum;
                        rowMin = newMin;
                        rowMax = newMax;
                        bestWorst = newWorst;
                        idx++;
                    }
                    else
                    {
                        break;
                    }
                }

                // Lay out rowStart .. idx-1 along the short side
                double thickness = rowArea / side;
                if (double.IsNaN(thickness) || double.IsInfinity(thickness) || thickness < 0) thickness = 0;

                if (horizontal)
                {
                    double curY = remaining.Y;
                    for (int k = rowStart; k < idx; k++)
                    {
                        double a = weights[k] * areaScale;
                        double segH = thickness > 0 ? a / thickness : 0;
                        if (k == idx - 1) segH = Math.Max(0, remaining.Bottom - curY);
                        items[k].Bounds = new Rect(remaining.X, curY, Math.Min(thickness, remaining.Width), Math.Max(0, segH));
                        curY += segH;
                    }
                    double nextX = remaining.X + thickness;
                    remaining = new Rect(nextX, remaining.Y, Math.Max(0, remaining.Right - nextX), remaining.Height);
                }
                else
                {
                    double curX = remaining.X;
                    for (int k = rowStart; k < idx; k++)
                    {
                        double a = weights[k] * areaScale;
                        double segW = thickness > 0 ? a / thickness : 0;
                        if (k == idx - 1) segW = Math.Max(0, remaining.Right - curX);
                        items[k].Bounds = new Rect(curX, remaining.Y, Math.Max(0, segW), Math.Min(thickness, remaining.Height));
                        curX += segW;
                    }
                    double nextY = remaining.Y + thickness;
                    remaining = new Rect(remaining.X, nextY, remaining.Width, Math.Max(0, remaining.Bottom - nextY));
                }
            }
        }

        static double WorstAspect(double sumArea, double minArea, double maxArea, double side)
        {
            if (sumArea <= 0 || minArea <= 0 || side <= 0) return double.MaxValue;
            double s2 = sumArea * sumArea;
            double w2 = side * side;
            double r1 = (w2 * maxArea) / s2;
            double r2 = s2 / (w2 * minArea);
            return r1 > r2 ? r1 : r2;
        }

        // ---- Hit testing, hover tooltip, clicks & context menu ----

        TileRect HitTestTile(Point pt)
        {
            for (int i = _tiles.Count - 1; i >= 0; i--)
            {
                if (_tiles[i].Bounds.Contains(pt)) return _tiles[i];
            }
            return null;
        }

        string FormatTileTooltip(TileRect t)
        {
            var n = t.Node;
            if (t.IsOtherAggregate)
            {
                return n.Name +
                       "\nAllocated: " + Fmt.Size(t.OtherAllocated) + "   Logical: " + Fmt.Size(t.OtherLogical) +
                       "\nCombined smaller items omitted from the visual map to stay fast. Browse the Folder Tree above to inspect all entries.";
            }
            double pct = RootNode != null && RootNode.AllocatedBytes > 0
                ? n.AllocatedBytes * 100.0 / RootNode.AllocatedBytes
                : n.PercentOfParent;
            string line1 = n.Name + (n.IsDir ? "  [Folder]" : "  [" + (string.IsNullOrEmpty(n.Category) ? "File" : n.Category) + "]");
            string line2 = "Allocated: " + n.AllocatedText + "   Logical: " + n.SizeText +
                           "   (" + pct.ToString("0.0") + "% of folder, " + n.PercentText + " of scan)";
            string line3 = n.IsDir
                ? n.FileCount.ToString("N0") + " file(s) • " + n.FolderCount.ToString("N0") + " subfolder(s) — Double-click to zoom in."
                : n.TooltipWhat;
            return line1 + "\n" + line2 + "\n" + line3 + "\n" + n.FullPath;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hit = HitTestTile(e.GetPosition(this));
            if (hit != _hoveredTile)
            {
                _hoveredTile = hit;
                RedrawOverlay();
                if (hit != null)
                {
                    _toolTip.Content = FormatTileTooltip(hit);
                    ToolTip = _toolTip;
                }
                else
                {
                    _toolTip.IsOpen = false;
                    ToolTip = null;
                }
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredTile != null)
            {
                _hoveredTile = null;
                RedrawOverlay();
            }
            _toolTip.IsOpen = false;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            var hit = HitTestTile(e.GetPosition(this));
            if (hit == null || hit.IsOtherAggregate) return;
            SelectedNode = hit.Node;
            if (e.ClickCount == 2)
            {
                var h = NodeActivated;
                if (h != null) h(hit.Node);
            }
            e.Handled = true;
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            var hit = HitTestTile(e.GetPosition(this));
            if (hit != null && !hit.IsOtherAggregate)
            {
                SelectedNode = hit.Node;
                _ctxNode = hit.Node;
            }
            else
            {
                _ctxNode = null;
            }
        }

        MenuItem _miZoom;
        MenuItem _miOpen;
        MenuItem _miCopy;
        MenuItem _miRecycle;

        ContextMenu BuildContextMenu()
        {
            var cm = new ContextMenu();
            _miZoom = new MenuItem { Header = "Zoom Into Folder" };
            _miZoom.Click += (s, e) => { var n = _ctxNode; if (n != null && n.IsDir && NodeActivated != null) NodeActivated(n); };

            _miOpen = new MenuItem { Header = "Open in Explorer" };
            _miOpen.Click += (s, e) => { var n = _ctxNode; if (n != null && OpenNodeRequested != null) OpenNodeRequested(n); };

            _miCopy = new MenuItem { Header = "Copy Path" };
            _miCopy.Click += (s, e) =>
            {
                var n = _ctxNode;
                if (n != null && !string.IsNullOrEmpty(n.FullPath))
                {
                    try { Clipboard.SetText(n.FullPath); } catch { }
                }
            };

            _miRecycle = new MenuItem { Header = "Send File to Recycle Bin" };
            _miRecycle.Click += (s, e) => { var n = _ctxNode; if (n != null && !n.IsDir && RecycleNodeRequested != null) RecycleNodeRequested(n); };

            cm.Items.Add(_miZoom);
            cm.Items.Add(_miOpen);
            cm.Items.Add(_miCopy);
            cm.Items.Add(new Separator());
            cm.Items.Add(_miRecycle);
            cm.Opened += (s, e) => UpdateContextMenuState();
            return cm;
        }

        protected override void OnContextMenuOpening(ContextMenuEventArgs e)
        {
            base.OnContextMenuOpening(e);
            bool byKeyboard = e.CursorLeft < 0 || e.CursorTop < 0;
            if (byKeyboard && _ctxNode == null) _ctxNode = SelectedNode;
            if (_ctxNode == null)
            {
                e.Handled = true;
                return;
            }
            UpdateContextMenuState();
        }

        void UpdateContextMenuState()
        {
            var n = _ctxNode;
            bool valid = n != null && !string.IsNullOrEmpty(n.FullPath);
            _miZoom.IsEnabled = valid && n.IsDir;
            _miOpen.IsEnabled = valid;
            _miCopy.IsEnabled = valid;
            string why = "";
            _miRecycle.IsEnabled = valid && !n.IsDir && CleanGuard.CheckUserFile(n.FullPath, out why);
            _miRecycle.ToolTip = !valid || n.IsDir ? null : (_miRecycle.IsEnabled ? "Moves this file to the Recycle Bin (restorable)." : "Blocked: " + why);
        }
    }
}

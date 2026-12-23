using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using GameHelper.Core;
using GameHelper.Core.Config;
using GameHelper.Core.Screen;
using Region = GameHelper.Core.Screen.Region;

namespace GameHelper.RegionEditor
{
    // Transparent, topmost, fullscreen overlay that draws each config region as a
    // draggable/resizable box directly over whatever is behind it (a fullscreened
    // screenshot or the live game). Reads and writes the same settings.jsonc as the
    // agent, using the identical anchor math the analyzer uses to crop regions.
    //
    // Coordinates are relative to the game *client* area; for a borderless/fullscreen
    // game or a fullscreen screenshot, that is the whole screen — which is exactly the
    // overlay's canvas, so what you see is what the analyzer crops.
    public static class RegionEditorApp
    {
        /// <summary>Runs the editor for <paramref name="profile"/>'s settings (its config must
        /// implement IScreenRegionConfig). Call from an [STAThread] Main.</summary>
        public static int Run(IGameProfile profile)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            return app.Run(new EditorWindow(profile));
        }
    }

    internal sealed class EditorWindow : Window
    {
        // Palette cycled across regions so neighbouring boxes stay distinguishable.
        static readonly Color[] Palette =
        {
            Color.FromRgb(0x48,0xd5,0x97), Color.FromRgb(0xff,0xcf,0x5a), Color.FromRgb(0x5a,0xb0,0xff),
            Color.FromRgb(0xff,0x5a,0x6a), Color.FromRgb(0xc0,0x8a,0xff), Color.FromRgb(0x5a,0xff,0xe0),
            Color.FromRgb(0xff,0x9a,0x3a), Color.FromRgb(0x9a,0xd0,0x4a), Color.FromRgb(0xff,0x7a,0xc0),
        };

        readonly string _configPath;
        readonly IGameProfile _profile;
        readonly IScreenRegionConfig _cfg;
        readonly Canvas _canvas = new Canvas();
        readonly Image _backdrop = new Image { Stretch = Stretch.Fill, Opacity = 1.0 };
        readonly List<Box> _boxes = new List<Box>();
        readonly TextBlock _status = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        Box _selected;

        public EditorWindow(IGameProfile profile)
        {
            _profile = profile;
            _configPath = HelperConfig.DefaultConfigPath(profile.Name);
            _cfg = LoadRegionConfig();

            Title = "Game Helper — Region Editor";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Topmost = true;
            WindowState = WindowState.Maximized;
            Background = new SolidColorBrush(Color.FromArgb(0x18, 0, 0, 0)); // faint tint so you can see the overlay is live

            var root = new Grid();
            root.Children.Add(_backdrop);          // optional loaded screenshot, behind everything
            root.Children.Add(_canvas);            // region boxes
            root.Children.Add(BuildToolbar());     // top strip, drawn last = on top
            Content = root;

            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Loaded += (s, e) => Rebuild();
        }

        UIElement BuildToolbar()
        {
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x1b, 0x1f, 0x2a)),
                Margin = new Thickness(0),
            };
            bar.Children.Add(new TextBlock
            {
                Text = "  🎯 Region Editor   ", Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            });
            bar.Children.Add(MakeButton("Open image", (s, e) => OpenImage()));
            bar.Children.Add(MakeButton("Reload", (s, e) => { _cfg_ReloadInto(); Rebuild(); }));
            bar.Children.Add(MakeButton("Save", (s, e) => Save()));

            bar.Children.Add(new TextBlock { Text = "  BG ", Foreground = Brushes.Silver, VerticalAlignment = VerticalAlignment.Center });
            var op = new Slider { Minimum = 0, Maximum = 1, Value = 1, Width = 90, VerticalAlignment = VerticalAlignment.Center };
            op.ValueChanged += (s, e) => _backdrop.Opacity = op.Value;
            bar.Children.Add(op);

            bar.Children.Add(new TextBlock
            {
                Text = "   drag = move · corner = resize · Esc = quit    ",
                Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center,
            });
            bar.Children.Add(_status);
            SetStatus("loaded " + _configPath);

            // Keep the toolbar itself from stealing region interactions below it.
            var host = new Border { Child = bar, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            return host;
        }

        static Button MakeButton(string text, RoutedEventHandler onClick)
        {
            var b = new Button
            {
                Content = text, Margin = new Thickness(4, 4, 0, 4), Padding = new Thickness(8, 3, 8, 3),
                Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(0x24, 0x2a, 0x38)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2a, 0x30, 0x40)),
            };
            b.Click += onClick;
            return b;
        }

        void SetStatus(string s) => _status.Text = "   " + s + "   ";

        IScreenRegionConfig LoadRegionConfig()
        {
            var cfg = HelperConfig.LoadOrCreate(_configPath, _profile.CreateDefaultConfig);
            return cfg as IScreenRegionConfig
                ?? throw new InvalidOperationException($"The '{_profile.Name}' profile has no editable screen regions.");
        }

        // Reflection over the regions object so every Region property is editable automatically.
        IEnumerable<PropertyInfo> RegionProps() =>
            _cfg.RegionSet.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType == typeof(Region) && p.CanWrite);

        void _cfg_ReloadInto()
        {
            var fresh = LoadRegionConfig();
            foreach (var p in RegionProps())
                p.SetValue(_cfg.RegionSet, p.GetValue(fresh.RegionSet));
        }

        void Rebuild()
        {
            _canvas.Children.Clear();
            _boxes.Clear();
            int i = 0;
            foreach (var p in RegionProps())
            {
                var region = (Region)p.GetValue(_cfg.RegionSet);
                if (region == null) continue;
                var box = new Box(this, p.Name, region, _cfg.UsesSafeArea(p.Name), Palette[i % Palette.Length]);
                _boxes.Add(box);
                _canvas.Children.Add(box.Root);
                i++;
            }
            LayoutBoxes();
        }

        // Regions are computed in physical pixels, like the analyzer does on a captured frame; WPF
        // lays out in device-independent units, which differ from pixels when display scaling is on.
        internal double PixelsPerUnit => VisualTreeHelper.GetDpi(this).DpiScaleX;
        internal int FrameWidth => (int)Math.Round(_canvas.ActualWidth * PixelsPerUnit);
        internal int FrameHeight => (int)Math.Round(_canvas.ActualHeight * PixelsPerUnit);

        internal void LayoutBoxes()
        {
            foreach (var b in _boxes) b.Layout();
        }

        internal void Select(Box box)
        {
            _selected = box;
            foreach (var b in _boxes) b.SetSelected(b == box);
            SetStatus(box.Name + $"  anchor={box.Region.Anchor}  X={box.Region.X:0.###} Y={box.Region.Y:0.###} W={box.Region.W:0.###} H={box.Region.H:0.###}");
        }

        void OpenImage()
        {
            var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp|All files|*.*" };
            if (dlg.ShowDialog() == true)
            {
                try { _backdrop.Source = new BitmapImage(new Uri(dlg.FileName)); SetStatus("image: " + dlg.FileName); }
                catch (Exception ex) { SetStatus("image error: " + ex.Message); }
            }
        }

        void Save()
        {
            // Only the "Regions" block is rewritten; the rest of the file (comments included) stays.
            try { RegionSettings.Save(_configPath, _cfg.RegionSet, _cfg.RegionSectionName); SetStatus("saved → " + _configPath); }
            catch (Exception ex) { SetStatus("save error: " + ex.Message); }
        }
    }

    // One editable region: a colored border with a label and a corner resize grip.
    internal sealed class Box
    {
        readonly EditorWindow _owner;
        readonly Color _color;
        readonly Border _border;
        readonly TextBlock _label;
        readonly Thumb _move;
        readonly Thumb _resize;

        readonly bool _safeArea;

        public string Name { get; }
        public Region Region { get; }
        public Grid Root { get; }

        public Box(EditorWindow owner, string name, Region region, bool safeArea, Color color)
        {
            _owner = owner; Name = name; Region = region; _safeArea = safeArea; _color = color;

            Root = new Grid();

            _border = new Border
            {
                BorderThickness = new Thickness(1.5),
                BorderBrush = new SolidColorBrush(color),
                Background = new SolidColorBrush(Color.FromArgb(0x22, color.R, color.G, color.B)),
                IsHitTestVisible = false,
            };
            Root.Children.Add(_border);

            _label = new TextBlock
            {
                Text = name, Foreground = new SolidColorBrush(color), FontSize = 11,
                Margin = new Thickness(2, -15, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
                Background = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)),
            };
            Root.Children.Add(_label);

            // Full-area move thumb (transparent).
            _move = new Thumb
            {
                Opacity = 0, Cursor = Cursors.SizeAll,
                Template = TransparentThumbTemplate(),
            };
            _move.DragDelta += OnMove;
            _move.DragStarted += (s, e) => _owner.Select(this);
            Root.Children.Add(_move);

            // Corner resize grip.
            _resize = new Thumb
            {
                Width = 12, Height = 12, Cursor = Cursors.SizeNWSE,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Template = GripThumbTemplate(color),
            };
            _resize.DragDelta += OnResize;
            _resize.DragStarted += (s, e) => _owner.Select(this);
            Root.Children.Add(_resize);
        }

        public void SetSelected(bool sel)
        {
            _border.BorderThickness = new Thickness(sel ? 2.5 : 1.5);
            _border.Background = new SolidColorBrush(Color.FromArgb((byte)(sel ? 0x3a : 0x22), _color.R, _color.G, _color.B));
        }

        public void Layout()
        {
            int fw = _owner.FrameWidth, fh = _owner.FrameHeight;
            if (fw <= 0 || fh <= 0) return;
            // The same function the analyzer crops with, so the box is what gets read.
            var r = Region.ToRect(fw, fh, _safeArea);
            double scale = _owner.PixelsPerUnit;
            Canvas.SetLeft(Root, r.X / scale); Canvas.SetTop(Root, r.Y / scale);
            Root.Width = Math.Max(6, r.Width / scale); Root.Height = Math.Max(6, r.Height / scale);
        }

        void OnMove(object sender, DragDeltaEventArgs e)
        {
            Canvas.SetLeft(Root, Canvas.GetLeft(Root) + e.HorizontalChange);
            Canvas.SetTop(Root, Canvas.GetTop(Root) + e.VerticalChange);
            Commit();
        }

        void OnResize(object sender, DragDeltaEventArgs e)
        {
            Root.Width = Math.Max(6, Root.Width + e.HorizontalChange);
            Root.Height = Math.Max(6, Root.Height + e.VerticalChange);
            Commit();
        }

        // Push the pixel rect back into the region's normalized X/Y/W/H for its anchor.
        void Commit()
        {
            int fw = _owner.FrameWidth, fh = _owner.FrameHeight;
            if (fw <= 0 || fh <= 0) return;
            double scale = _owner.PixelsPerUnit;
            Region.SetFromRect(Canvas.GetLeft(Root) * scale, Canvas.GetTop(Root) * scale,
                Root.Width * scale, Root.Height * scale, fw, fh, _safeArea);
            _owner.Select(this);
        }

        static ControlTemplate TransparentThumbTemplate()
        {
            var f = new FrameworkElementFactory(typeof(Border));
            f.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            return new ControlTemplate(typeof(Thumb)) { VisualTree = f };
        }

        static ControlTemplate GripThumbTemplate(Color color)
        {
            var f = new FrameworkElementFactory(typeof(Border));
            f.SetValue(Border.BackgroundProperty, new SolidColorBrush(color));
            f.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            return new ControlTemplate(typeof(Thumb)) { VisualTree = f };
        }
    }
}

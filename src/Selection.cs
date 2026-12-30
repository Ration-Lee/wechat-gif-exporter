using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Drawing.Imaging;
using Bitmap = System.Drawing.Bitmap;
using GdiImage = System.Drawing.Image;

namespace GifKeeper
{
    // A preview keeps one decoder and one rendered frame. Never re-encode the original GIF.
    internal sealed class Player : IDisposable
    {
        readonly Image screen;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background);
        GdiImage image;
        MemoryStream input;
        int index, count;
        byte[] delay;
        public Player(Image target)
        {
            screen = target;
            timer.Tick += (s, e) => Next();
        }
        public void Play(GifData gif)
        {
            Dispose();
            if (gif == null)
                return;
            screen.Source = gif.Thumbnail;
            if (gif.Bytes == null)
                return;
            try
            {
                input = new MemoryStream(gif.Bytes, false);
                image = GdiImage.FromStream(input);
                index = 0;
                count = gif.Frames;
                try
                {
                    delay = image.GetPropertyItem(0x5100).Value;
                }
                catch (ArgumentException) { delay = null; }
                Next();
            }
            catch (Exception) { Dispose(); screen.Source = gif.Thumbnail; }
        }
        void Next()
        {
            if (image == null)
                return;
            try
            {
                image.SelectActiveFrame(FrameDimension.Time, index);
                screen.Source = Media.Wpf(image, 760);
                int ms = 100;
                if (delay != null && delay.Length >= (index + 1) * 4)
                    ms = Math.Min(60000, Math.Max(20, 10 * BitConverter.ToInt32(delay, index * 4)));
                index = (index + 1) % count;
                timer.Interval = TimeSpan.FromMilliseconds(ms);
                timer.Start();
            }
            catch (Exception) { timer.Stop(); }
        }
        public void Dispose()
        {
            timer.Stop();
            screen.Source = null;
            if (image != null)
                image.Dispose();
            if (input != null)
                input.Dispose();
            image = null;
            input = null;
            delay = null;
        }
    }

    internal sealed class Reference
    {
        public double Ratio;
        public byte[] Sample;
        public bool Fits(Sticker s)
        {
            return Math.Abs((double)s.Width / s.Height / Ratio - 1) < 0.14;
        }

        public static Reference Choose(Window parent, BitmapSource photo)
        {
            if (photo == null || photo.PixelWidth < 12 || photo.PixelHeight < 12 ||
                (long)photo.PixelWidth * photo.PixelHeight > 45000000)
                throw new InvalidDataException("图片尺寸超出限制");
            var win = new Window
            {
                Title = "框选要寻找的表情",
                Owner = parent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = parent.FontFamily,
                FontSize = 14,
                Background = Brushes.White,
                Width = Math.Min(1120, SystemParameters.WorkArea.Width * 0.91),
                Height = Math.Min(870, SystemParameters.WorkArea.Height * 0.89),
                MinWidth = 455,
                MinHeight = 340,
                ShowInTaskbar = false
            };
            var panel = new DockPanel { Margin = new Thickness(18) };
            win.Content = panel;
            var label = new TextBlock
            {
                Text = "拖动鼠标框住一张完整表情，尽量贴近图像边缘。截图仅在本机比对。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            };
            DockPanel.SetDock(label, Dock.Top);
            panel.Children.Add(label);
            var tools = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            DockPanel.SetDock(tools, Dock.Bottom);
            panel.Children.Add(tools);
            var find = new Button
            {
                Content = "匹配所选区域",
                MinWidth = 128,
                Height = 38,
                IsDefault = true,
                IsEnabled = false,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromRgb(0, 119, 100)),
                BorderThickness = new Thickness(0)
            };
            var entire = new Button { Content = "使用整张图", MinWidth = 108, Height = 38, Margin = new Thickness(0, 0, 12, 0) };
            var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 75, Height = 38, Margin = new Thickness(0, 0, 12, 0) };
            foreach (var b in new[] { find, entire, cancel })
            {
                DockPanel.SetDock(b, Dock.Right);
                tools.Children.Add(b);
            }
            var size = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            tools.Children.Add(size);
            var view = new Viewbox { Stretch = Stretch.Uniform, ClipToBounds = true };
            var surface = new Canvas
            {
                Width = photo.PixelWidth,
                Height = photo.PixelHeight,
                Background = Brushes.White,
                Cursor = System.Windows.Input.Cursors.Cross
            };
            view.Child = surface;
            panel.Children.Add(view);
            surface.Children.Add(new Image { Source = photo, Width = photo.PixelWidth, Height = photo.PixelHeight, Stretch = Stretch.Fill });
            var outline = new System.Windows.Shapes.Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0, 178, 122)),
                Fill = new SolidColorBrush(Color.FromArgb(35, 3, 200, 145)),
                StrokeThickness = Math.Max(2, photo.PixelWidth / 440.0),
                IsHitTestVisible = false
            };
            surface.Children.Add(outline);
            Point start = new Point();
            Int32Rect crop = Int32Rect.Empty;
            Action<Point> update = end =>
            {
                int x = (int)Math.Max(0, Math.Min(photo.PixelWidth, end.X)), y = (int)Math.Max(0, Math.Min(photo.PixelHeight, end.Y));
                int left = Math.Min(x, (int)start.X), top = Math.Min(y, (int)start.Y);
                crop = new Int32Rect(left, top, Math.Abs(x - (int)start.X), Math.Abs(y - (int)start.Y));
                Canvas.SetLeft(outline, left);
                Canvas.SetTop(outline, top);
                outline.Width = crop.Width;
                outline.Height = crop.Height;
                size.Text = crop.Width + " × " + crop.Height;
                find.IsEnabled = crop.Width >= 12 && crop.Height >= 12;
            };
            surface.MouseLeftButtonDown += (s, e) => { start = e.GetPosition(surface); surface.CaptureMouse(); update(start); };
            surface.MouseMove += (s, e) => { if (surface.IsMouseCaptured) update(e.GetPosition(surface)); };
            surface.MouseLeftButtonUp += (s, e) => { if (surface.IsMouseCaptured) { update(e.GetPosition(surface)); surface.ReleaseMouseCapture(); } };
            find.Click += (s, e) => win.DialogResult = true;
            entire.Click += (s, e) => { crop = new Int32Rect(0, 0, photo.PixelWidth, photo.PixelHeight); win.DialogResult = true; };
            if (win.ShowDialog() != true)
                return null;
            var frame = new CroppedBitmap(photo, crop);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                stream.Position = 0;
                using (var bmp = new Bitmap(stream))
                    return new Reference { Ratio = (double)crop.Width / crop.Height, Sample = Media.Sample(bmp) };
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using PixelFormats = System.Windows.Media.PixelFormats;

namespace GifKeeper
{
    internal sealed class GifData
    {
        public byte[] Bytes;
        public int Frames;
        public long DurationMs;
        public BitmapSource Thumbnail;
        public bool IsLocal;
        public double? Error;
        public int Best;
    }

    internal static class Media
    {
        const int Grid = 20;
        internal static string Hash(byte[] buf)
        {
            using (var md5 = MD5.Create())
                return BitConverter.ToString(md5.ComputeHash(buf)).Replace("-", "").ToLowerInvariant();
        }

        static int U16(byte[] data, int pos)
        {
            if (pos < 0 || pos + 2 > data.Length)
                throw Bad();
            return data[pos] | (data[pos + 1] << 8);
        }
        static InvalidDataException Bad()
        {
            return new InvalidDataException("GIF 数据不完整或尺寸异常");
        }
        static int Colors(int b)
        {
            return (b & 128) == 0 ? 0 : 3 * (2 << (b & 7));
        }
        static void ReadHeader(Sticker item, GifData gif)
        {
            byte[] b = gif.Bytes;
            if (b.Length < 14 || !(Encoding.ASCII.GetString(b, 0, 6) == "GIF89a" || Encoding.ASCII.GetString(b, 0, 6) == "GIF87a"))
                throw new InvalidDataException("原图不是 GIF");
            int w = U16(b, 6), h = U16(b, 8);
            if (w != item.Width || h != item.Height || w == 0 || h == 0 || (long)w * h > 12000000)
                throw Bad();
            int pos = 13 + Colors(b[10]), delay = 0;
            while (pos < b.Length)
            {
                byte marker = b[pos++];
                if (marker == 0x3B)
                {
                    if (gif.Frames < 2)
                        throw new InvalidDataException("这是静态表情");
                    return;
                }
                if (marker == 0)
                    continue;
                if (marker == 0x21)
                {
                    if (pos >= b.Length)
                        throw Bad();
                    byte label = b[pos++];
                    if (label == 0xf9 && pos + 6 <= b.Length && b[pos] == 4)
                        delay = U16(b, pos + 2) * 10;
                }
                else if (marker == 0x2C)
                {
                    if (pos + 10 > b.Length || U16(b, pos + 4) == 0 || U16(b, pos + 6) == 0 ||
                        U16(b, pos) + U16(b, pos + 4) > w || U16(b, pos + 2) + U16(b, pos + 6) > h)
                        throw Bad();
                    pos += 9 + Colors(b[pos + 8]);
                    if (pos >= b.Length || b[pos] < 2 || b[pos] > 8)
                        throw Bad();
                    pos++;
                    gif.Frames++;
                    gif.DurationMs += delay;
                    delay = 0;
                    if (gif.Frames > 1600 || (long)w * h * gif.Frames > 320000000)
                        throw new InvalidDataException("动画过大，已跳过");
                }
                else
                    throw Bad();
                while (pos < b.Length && b[pos] != 0)
                    pos += 1 + b[pos];
                if (pos >= b.Length)
                    throw Bad();
                pos++;
            }
            throw Bad();
        }

        // RGB grid, skipping the border so a one-pixel selection error is harmless.
        internal static byte[] Sample(Image img)
        {
            using (var bmp = Resize(img, Grid, Grid))
            {
                var data = new byte[(Grid - 2) * (Grid - 2) * 3];
                int i = 0;
                for (int y = 1; y < Grid - 1; y++)
                    for (int x = 1; x < Grid - 1; x++)
                    {
                        var c = bmp.GetPixel(x, y);
                        data[i++] = c.R;
                        data[i++] = c.G;
                        data[i++] = c.B;
                    }
                return data;
            }
        }
        static double Delta(byte[] a, byte[] b)
        {
            int sum = 0;
            for (int i = 0; i < a.Length; i++)
                sum += Math.Abs(a[i] - b[i]);
            return (double)sum / a.Length;
        }

        static Bitmap Resize(Image img, int w, int h)
        {
            var result = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(result))
            {
                g.Clear(System.Drawing.Color.FromArgb(249, 249, 249));
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, w, h), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
            }
            return result;
        }
        internal static BitmapSource Wpf(Image img, int max)
        {
            double f = Math.Min(1, max / (double)Math.Max(img.Width, img.Height));
            int w = Math.Max(1, (int)Math.Round(img.Width * f)), h = Math.Max(1, (int)Math.Round(img.Height * f));
            using (var bmp = Resize(img, w, h))
            {
                var rect = new Rectangle(0, 0, w, h);
                var d = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, d.Scan0, d.Stride * h, d.Stride);
                    source.Freeze();
                    return source;
                }
                finally { bmp.UnlockBits(d); }
            }
        }

        internal static GifData Check(Sticker item, byte[] bytes, byte[] reference, CancellationToken ct)
        {
            if (bytes.Length != item.Length || Hash(bytes) != item.Id)
                throw new InvalidDataException("文件大小或 MD5 不一致");
            var gif = new GifData { Bytes = bytes };
            ReadHeader(item, gif);
            using (var stream = new MemoryStream(bytes, false))
            using (var image = Image.FromStream(stream, false, true))
            {
                if (image.RawFormat.Guid != ImageFormat.Gif.Guid || image.GetFrameCount(FrameDimension.Time) != gif.Frames)
                    throw Bad();
                int n = reference == null ? 1 : gif.Frames;
                for (int i = 0; i < n; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    image.SelectActiveFrame(FrameDimension.Time, i);
                    if (reference != null)
                    {
                        double error = Delta(reference, Sample(image));
                        if (gif.Error.HasValue && gif.Error.Value <= error)
                            continue;
                        gif.Error = error;
                        gif.Best = i;
                    }
                    gif.Thumbnail = Wpf(image, 168);
                }
            }
            return gif;
        }

        static byte[] ReadExact(Stream source, int n, CancellationToken ct)
        {
            if (n < 1 || n > WeixinCache.MaxBytes)
                throw Bad();
            byte[] b = new byte[n];
            int pos = 0;
            while (pos < n)
            {
                ct.ThrowIfCancellationRequested();
                int amount = source.Read(b, pos, Math.Min(n - pos, 65536));
                if (amount <= 0)
                    throw Bad();
                pos += amount;
            }
            if (source.ReadByte() != -1)
                throw Bad();
            return b;
        }
        static byte[] Download(Uri link, int n, CancellationToken ct)
        {
            if (!WeixinCache.Allowed(link))
                throw new InvalidDataException("不是支持的微信图片链接");
            var request = (HttpWebRequest)WebRequest.Create(link);
            request.AllowAutoRedirect = false;
            request.UseDefaultCredentials = false;
            request.Credentials = null;
            request.CookieContainer = null;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            request.Timeout = 14000;
            request.ReadWriteTimeout = 14000;
            request.Accept = "image/gif,image/*,*/*";
            using (ct.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new InvalidDataException("链接失效，请重新打开表情");
                if (response.ContentLength >= 0 && response.ContentLength != n)
                    throw new InvalidDataException("文件大小与记录不符");
                using (Stream input = response.GetResponseStream())
                    return ReadExact(input, n, ct);
            }
        }
        internal static GifData Load(Sticker item, bool online, byte[] reference, CancellationToken ct)
        {
            foreach (var file in item.Local)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (new FileInfo(file).Length != item.Length)
                        continue;
                    byte[] b;
                    using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        b = ReadExact(s, item.Length, ct);
                    if (Hash(b) != item.Id)
                        continue;
                    var gif = Check(item, b, reference, ct);
                    gif.IsLocal = true;
                    return gif;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (!online)
                throw new InvalidDataException("无可用的本地原图，可尝试联网");
            string reason = "链接不可用，请在微信中重新打开表情";
            foreach (Uri link in item.Links)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var data = Download(link, item.Length, ct);
                    return Check(item, data, reference, ct);
                }
                catch (WebException ex)
                {
                    ct.ThrowIfCancellationRequested();
                    if (ex.Response != null)
                        ex.Response.Dispose();
                    reason = ex.Status == WebExceptionStatus.Timeout ? "请求超时，请重试" : "微信图片链接不可用，请重新打开表情";
                }
                catch (InvalidDataException ex) { reason = ex.Message; }
                catch (IOException) { reason = "图片传输中断，请重试"; }
            }
            throw new InvalidDataException(reason);
        }

        internal static string Save(string dir, Sticker item, GifData gif, out bool existed)
        {
            if (gif.Frames < 2 || gif.Bytes == null || gif.Bytes.Length != item.Length || Hash(gif.Bytes) != item.Id)
                throw Bad();
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, item.Id + ".gif");
            existed = File.Exists(path);
            if (existed)
            {
                if (new FileInfo(path).Length == item.Length && Hash(File.ReadAllBytes(path)) == item.Id)
                    return path;
                throw new IOException("同名文件内容不同，已保留原文件");
            }
            string temp = Path.Combine(dir, ".gif-" + Guid.NewGuid().ToString("N") + ".part");
            try
            {
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    f.Write(gif.Bytes, 0, gif.Bytes.Length);
                File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return path;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Controls;

namespace GifKeeper
{
    // No running Weixin process, user data or network required.
    internal static class OfflineTests
    {
        static int count;
        static void Assert(bool condition, string label)
        {
            if (!condition)
                throw new Exception("Failed: " + label);
            Console.WriteLine("PASS " + label);
            count++;
        }

        static void Reject<T>(Action check, string label) where T : Exception
        {
            try
            {
                check();
            }
            catch (T) { Assert(true, label); return; }
            throw new Exception("Expected rejection: " + label);
        }

        // Minimal 1x1 GIF. The first frame is black, the second is white.
        static byte[] SampleGif(bool animate)
        {
            var data = new List<byte>(Encoding.ASCII.GetBytes("GIF89a"));
            data.AddRange(new byte[] { 1, 0, 1, 0, 128, 0, 0, 0, 0, 0, 255, 255, 255 });
            for (int k = 0; k < (animate ? 2 : 1); k++)
            {
                data.AddRange(new byte[] { 33, 249, 4, 4, 10, 0, 0, 0, 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, (byte)(k == 0 ? 68 : 76), 1, 0 });
            }
            data.Add(59);
            return data.ToArray();
        }

        static Sticker Meta(byte[] b)
        {
            return new Sticker { Length = b.Length, Id = Media.Hash(b), Width = 1, Height = 1 };
        }
        static void TestTags()
        {
            var dict = new Dictionary<string, Sticker>();
            var image = Meta(SampleGif(true));
            string tag = "<emoji type=\"2\" md5=\"" + image.Id + "\" len=\"" + image.Length + "\" width=\"1\" height=\"1\" " +
                "cdnurl=\"http://wxapp.tc.qq.com/262/example?img=demo&amp;test=1\" />";
            WeixinCache.ParseTag(tag, true, dict);
            Assert(dict.Count == 0, "file transfer scope");
            var marked = tag.Replace("<emoji ", "<emoji tousername=\"filehelper\" ");
            foreach (var enc in new[] { Encoding.UTF8, Encoding.Unicode })
            {
                var buf = enc.GetBytes("prefix " + marked + " suffix");
                dict.Clear();
                WeixinCache.Extract(buf, buf.Length, true, dict);
                Assert(dict.Count == 1 && dict[image.Id].InHelper, "read " + enc.WebName + " tag");
            }
            WeixinCache.ParseTag(tag, false, dict);
            var d = dict[image.Id];
            Assert(dict.Count == 1 && d.Links.Count == 1, "deduplicate links");
            Assert(d.Links[0].Scheme == "https" && d.Links[0].Query == "?img=demo&test=1", "HTTPS and XML escaping");
            Assert(!WeixinCache.Allowed(new Uri("https://wxapp.tc.qq.com.invalid/262/photo?a=b")), "reject lookalike domain");
            Assert(!WeixinCache.Allowed(new Uri("https://x@wxapp.tc.qq.com/262/photo?a=b")), "reject URI user info");
            Assert(!WeixinCache.Allowed(new Uri("https://wxapp.tc.qq.com/other/photo?a=b")), "reject unexpected path");
            Assert(!WeixinCache.Allowed(new Uri("https://wxapp.tc.qq.com:8010/262/photo?a=b")), "reject unexpected port");
            dict.Clear();
            WeixinCache.ParseTag(tag.Replace(image.Id, "../bad"), false, dict);
            WeixinCache.ParseTag(tag.Replace("width=\"1\"", "width=\"4097\""), false, dict);
            WeixinCache.ParseTag(tag.Replace("len=\"" + image.Length + "\"", "len=\"999999999\""), false, dict);
            Assert(dict.Count == 0, "reject bad IDs and oversize data");
            var rows = new List<Row>();
            var first = Meta(SampleGif(true));
            var later = Meta(SampleGif(false));
            var again = Meta(SampleGif(true));
            again.InHelper = true;
            Desktop.Merge(rows, new List<Sticker> { first }, null);
            rows[0].Picked = true;
            Assert(Desktop.Merge(rows, new List<Sticker> { later }, null) == 1 && rows.Count == 2 && rows[0].Meta == later, "keep older rows on rescan");
            Assert(Desktop.Merge(rows, new List<Sticker> { again }, null) == 0 && rows[1].Picked && rows[1].Meta.InHelper, "update duplicate without dropping selection");
        }

        static void TestMedia(string folder)
        {
            var ct = CancellationToken.None;
            var bytes = SampleGif(true);
            var m = Meta(bytes);
            var g = Media.Check(m, bytes, null, ct);
            Assert(g.Frames == 2 && g.DurationMs == 200, "valid animated GIF and frame delays");
            Assert(g.Thumbnail.IsFrozen, "cross-thread preview");
            using (var img = new Bitmap(1, 1))
            {
                img.SetPixel(0, 0, Color.White);
                var match = Media.Check(m, bytes, Media.Sample(img), ct);
                Assert(match.Best == 1 && match.Error.HasValue, "compare later frame");
            }
            byte[] bad = (byte[])bytes.Clone();
            bad[17] = 0;
            Reject<InvalidDataException>(() => Media.Check(m, bad, null, ct), "wrong hash");
            var shortened = bytes.Take(bytes.Length - 1).ToArray();
            Reject<InvalidDataException>(() => Media.Check(Meta(shortened), shortened, null, ct), "missing trailer");
            var still = SampleGif(false);
            Reject<InvalidDataException>(() => Media.Check(Meta(still), still, null, ct), "reject static images");
            var oversized = Meta(bytes);
            oversized.Height = 5;
            Reject<InvalidDataException>(() => Media.Check(oversized, bytes, null, ct), "reject size mismatch");
            Reject<OperationCanceledException>(() => Media.Check(m, bytes, null, new CancellationToken(true)), "honor cancellation");
            Reject<InvalidDataException>(() => Media.Load(m, false, null, ct), "offline without local image");
            bool existed = false;
            string name = Media.Save(folder, m, g, out existed);
            Assert(!existed && File.ReadAllBytes(name).SequenceEqual(bytes), "preserve the exact GIF bytes");
            m.Local.Add(name);
            Assert(Media.Load(m, false, null, ct).IsLocal, "offline local copy");
            Media.Save(folder, m, g, out existed);
            Assert(existed, "skip verified duplicate");
            File.WriteAllText(name, "existing");
            Reject<IOException>(() => Media.Save(folder, m, g, out existed), "refuse conflict");
            Assert(File.ReadAllText(name) == "existing", "keep original file on conflict");
            Assert(Directory.GetFiles(folder, "*.part").Length == 0, "no unfinished export");
            File.Delete(name);
        }

        [STAThread]
        internal static int Main()
        {
            string folder = Path.Combine(Path.GetTempPath(), "GifKeeper-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                TestTags();
                TestMedia(folder);
                var ui = new Desktop();
                Assert(((RadioButton)ui.Win.FindName("HelperOnly")).IsChecked == true, "default UI scope");
                Assert(!((Button)ui.Win.FindName("Save")).IsEnabled, "cannot export an empty selection");
                ui.Win.Close();
                Console.WriteLine("Passed {0} checks.", count);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder); }
        }
    }
}

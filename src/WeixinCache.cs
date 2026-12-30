using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace GifKeeper
{
    // Immutable identifiers from sticker metadata. No message text or signed links are saved.
    internal sealed class Sticker
    {
        public string Id;
        public int Width, Height, Length;
        public bool InHelper;
        public readonly List<Uri> Links = new List<Uri>();
        public readonly List<string> Local = new List<string>();
        public string SizeText
        {
            get
            {
                return FormatBytes(Length);
            }
        }
        public string Resolution
        {
            get
            {
                return Width + " × " + Height;
            }
        }
        public static string FormatBytes(long n)
        {
            return n < 1048576 ? Math.Max(1, Math.Round(n / 1024.0)) + " KB" : (n / 1048576.0).ToString("0.##") + " MB";
        }
    }

    internal static class WeixinCache
    {
        // Deliberately no arbitrary process, address, filename or URL arguments.
        const int Block = 524288, Overlap = 12288;
        const uint ReadOnlyAccess = 0x1000 | 0x0400 | 0x0010;
        internal const int MaxBytes = 32 * 1024 * 1024;
        internal const string TrustedHost = "wxapp.tc.qq.com";
        const string Exe = "Weixin";
        [StructLayout(LayoutKind.Sequential)]
        struct Region
        {
            public IntPtr Address, Allocation;
            public uint Access, Padding;
            public UIntPtr Length;
            public uint State, Protection, Kind, Padding2;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern UIntPtr VirtualQueryEx(SafeProcessHandle handle, IntPtr pos, out Region info, UIntPtr bytes);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadProcessMemory(SafeProcessHandle handle, IntPtr pos, [Out] byte[] buf, UIntPtr count, out UIntPtr got);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out IntPtr token);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        static bool IsCurrentUser(SafeProcessHandle process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, 8, out token))
                return false; // TOKEN_QUERY for ownership only.
            try
            {
                using (var peer = new WindowsIdentity(token))
                using (var me = WindowsIdentity.GetCurrent())
                    return me.User != null && me.User.Equals(peer.User);
            }
            finally { CloseHandle(token); }
        }

        static bool IsDesktopWeixin(Process p)
        {
            using (var me = Process.GetCurrentProcess())
                if (p.MainWindowHandle == IntPtr.Zero || p.SessionId != me.SessionId)
                    return false;
            string path = p.MainModule.FileName;
            if (!String.Equals(Path.GetFileName(path), "Weixin.exe", StringComparison.OrdinalIgnoreCase))
                return false;
            var version = FileVersionInfo.GetVersionInfo(path);
            if (!String.Equals(version.CompanyName, "Tencent", StringComparison.OrdinalIgnoreCase)
                    || version.FileMajorPart != 4)
                return false;
            using (var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
                return cert.GetNameInfo(X509NameType.SimpleName, false).StartsWith("Tencent", StringComparison.OrdinalIgnoreCase);
        }

        internal static List<Sticker> Scan(bool helperOnly, CancellationToken ct)
        {
            if (IntPtr.Size != 8)
                throw new InvalidOperationException("请在 64 位 Windows 中运行此工具。");
            bool found = false;
            var result = new Dictionary<string, Sticker>(StringComparer.OrdinalIgnoreCase);
            var windows = Process.GetProcessesByName(Exe);
            try
            {
                foreach (var p in windows)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!IsDesktopWeixin(p))
                            continue;
                        using (var h = OpenProcess(ReadOnlyAccess, false, p.Id))
                        {
                            if (h.IsInvalid || !IsCurrentUser(h))
                                continue;
                            found = true;
                            ScanImages(h, helperOnly, result, ct);
                        }
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                    catch (System.Security.Cryptography.CryptographicException) { }
                }
            }
            finally { foreach (Process p in windows) p.Dispose(); }
            if (!found)
                throw new InvalidOperationException("未找到可读取的本机微信 4.x 主窗口。请用同一个 Windows 用户正常打开微信，显示聊天窗口后重试。");
            FindFiles(result, ct);
            var ordered = new List<Sticker>(result.Values);
            ordered.RemoveAll(s => s.Links.Count == 0 && s.Local.Count == 0);
            ordered.Sort((a, b) =>
            {
                int cmp = b.InHelper.CompareTo(a.InHelper);
                if (cmp == 0)
                    cmp = b.Length.CompareTo(a.Length);
                return cmp != 0 ? cmp : String.CompareOrdinal(a.Id, b.Id);
            });
            return ordered;
        }

        static void ScanImages(SafeProcessHandle h, bool helperOnly, Dictionary<string, Sticker> result, CancellationToken ct)
        {
            var buf = new byte[Block + Overlap];
            long address = 0;
            var infoSize = (UIntPtr)Marshal.SizeOf(typeof(Region));
            try
            {
                Region region;
                while (VirtualQueryEx(h, (IntPtr)address, out region, infoSize) != UIntPtr.Zero)
                {
                    ct.ThrowIfCancellationRequested();
                    long start = region.Address.ToInt64(), bytes = (long)region.Length.ToUInt64();
                    if (bytes <= 0 || start < 0 || start > long.MaxValue - bytes || start + bytes <= address)
                        break;
                    address = start + bytes;
                    if (region.State != 0x1000 || region.Kind != 0x20000 ||
                         (region.Protection != 2 && region.Protection != 4))
                        continue;
                    for (long k = 0; k < bytes; k += Block)
                    {
                        ct.ThrowIfCancellationRequested();
                        UIntPtr read;
                        int len = (int)Math.Min(bytes - k, buf.Length);
                        if (!ReadProcessMemory(h, (IntPtr)(start + k), buf, (UIntPtr)len, out read))
                            continue;
                        Extract(buf, (int)read.ToUInt64(), helperOnly, result);
                    }
                }
            }
            finally { Array.Clear(buf, 0, buf.Length); }
        }

        // Look only for bounded emoji tags in ASCII/UTF-8 or UTF-16LE. Do not decode surrounding text.
        static readonly byte[] Marker = Encoding.ASCII.GetBytes("<emoji");
        internal static void Extract(byte[] buf, int n, bool helperOnly, Dictionary<string, Sticker> result)
        {
            for (int i = 0; i < n - 24; i++)
            {
                if (buf[i] != 60)
                    continue;
                int step = buf[i + 1] == 0 ? 2 : 1;
                int m = 1;
                for (; m < Marker.Length; m++)
                    if (buf[i + m * step] != Marker[m] || (step == 2 && buf[i + m * step + 1] != 0))
                        break;
                if (m != Marker.Length || buf[i + m * step] > 32)
                    continue;
                int end = Math.Min(n - step + 1, i + Overlap);
                for (int j = i + step * m; j < end; j += step)
                {
                    if (buf[j] == 0 || buf[j] == 60)
                        break;
                    if (buf[j] != 62 || (step == 2 && buf[j + 1] != 0))
                        continue;
                    string tag = (step == 1 ? Encoding.UTF8 : Encoding.Unicode).GetString(buf, i, j - i + step);
                    ParseTag(tag, helperOnly, result);
                    i = j;
                    break;
                }
            }
        }

        static readonly Regex Fields = new Regex(
            @"\s(md5|width|height|len|cdnurl|type)=""([^""<>]*)""",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        static readonly Regex Helper = new Regex(@"\s(?:to|from)username=""filehelper""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Hex = new Regex(@"\A[a-f0-9A-F]{32}\z", RegexOptions.CultureInvariant);
        internal static bool Allowed(Uri u)
        {
            return u != null && u.IsAbsoluteUri && u.Scheme == "https" && u.IsDefaultPort &&
                   u.Host == TrustedHost && u.UserInfo.Length == 0 && u.Fragment.Length == 0 &&
                   u.AbsolutePath.StartsWith("/262/", StringComparison.Ordinal) && u.Query.Length > 1;
        }
        static Uri MediaUri(string value)
        {
            if (String.IsNullOrEmpty(value) || value.Length > 4096)
                return null;
            value = WebUtility.HtmlDecode(value);
            foreach (char c in value)
                if (c <= 32 || c > 126 || c == '\\')
                    return null;
            if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                value = "https://" + value.Substring(7);
            if (!value.StartsWith("https://" + TrustedHost + "/262/", StringComparison.OrdinalIgnoreCase))
                return null;
            Uri u;
            return Uri.TryCreate(value, UriKind.Absolute, out u) && Allowed(u) ? u : null;
        }
        internal static void ParseTag(string tag, bool helperOnly, Dictionary<string, Sticker> result)
        {
            bool helper = Helper.IsMatch(tag);
            if (helperOnly && !helper)
                return;
            var attrs = new Dictionary<string, string>();
            foreach (Match m in Fields.Matches(tag))
                attrs[m.Groups[1].Value] = m.Groups[2].Value;
            int w, h, n;
            string id, width, height, length, link, kind;
            if (!attrs.TryGetValue("md5", out id) || !Hex.IsMatch(id) ||
                !attrs.TryGetValue("len", out length) || !Int32.TryParse(length, out n) || n < 32 || n > MaxBytes ||
                !attrs.TryGetValue("width", out width) || !Int32.TryParse(width, out w) || w < 1 || w > 4096 ||
                !attrs.TryGetValue("height", out height) || !Int32.TryParse(height, out h) || h < 1 || h > 4096 ||
                (long)w * h > 12000000 || (attrs.TryGetValue("type", out kind) && kind != "2"))
                return;
            id = id.ToLowerInvariant();
            Uri url = attrs.TryGetValue("cdnurl", out link) ? MediaUri(link) : null;
            Sticker item;
            if (!result.TryGetValue(id, out item))
            {
                if (result.Count >= 2000)
                    return;
                result[id] = item = new Sticker { Id = id, Width = w, Height = h, Length = n };
            }
            if (item.Width != w || item.Height != h || item.Length != n)
                return;
            item.InHelper |= helper;
            if (url != null && item.Links.Count < 3 && !item.Links.Contains(url))
                item.Links.Add(url);
        }

        static void FindFiles(Dictionary<string, Sticker> result, CancellationToken ct)
        {
            if (result.Count == 0)
                return;
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "xwechat_files"));
            string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tencent", "xwechat", "config");
            try
            {
                if (Directory.Exists(config))
                    foreach (var file in Directory.GetFiles(config, "*.ini"))
                    {
                        if (new FileInfo(file).Length > 1024)
                            continue;
                        var path = File.ReadAllText(file).Trim('\0', '\r', '\n', ' ', '"');
                        if (Regex.IsMatch(path, @"^[A-Za-z]:\\") && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
                            new DriveInfo(path.Substring(0, 1)).DriveType == DriveType.Fixed)
                            roots.Add(Path.Combine(path, "xwechat_files"));
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            foreach (var root in roots)
            {
                if (!Directory.Exists(root))
                    continue;
                try
                {
                    foreach (string user in Directory.GetDirectories(root, "wxid_*"))
                    {
                        var dirs = new List<string> { Path.Combine(user, "business", "emoticon", "Persist") };
                        string cache = Path.Combine(user, "cache");
                        if (Directory.Exists(cache))
                            foreach (string month in Directory.GetDirectories(cache, "????-??"))
                                dirs.Add(Path.Combine(month, "Emoticon"));
                        foreach (string dir in dirs)
                        {
                            if (!Directory.Exists(dir))
                                continue;
                            foreach (var item in result.Values)
                            {
                                ct.ThrowIfCancellationRequested();
                                string file = Path.Combine(dir, item.Id.Substring(0, 2), item.Id);
                                if (File.Exists(file))
                                    item.Local.Add(file);
                            }
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}

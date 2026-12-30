using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("微信表情导出")]
[assembly: AssemblyProduct("WeChat GIF Exporter")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyCopyright("MIT · WeChat GIF Exporter contributors")]

namespace GifKeeper
{
    internal sealed class Row : INotifyPropertyChanged
    {
        public Sticker Meta;
        public GifData Gif;
        public string Saved;
        public string Failure;
        bool picked;
        public Action Changed;
        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh()
        {
            if (PropertyChanged != null)
                PropertyChanged(this, new PropertyChangedEventArgs(""));
        }
        public bool Picked
        {
            get
            {
                return picked;
            }
            set
            {
                if (picked == value)
                    return;
                picked = value;
                Refresh();
                if (Changed != null)
                    Changed();
            }
        }
        public string Id
        {
            get
            {
                return Meta.Id;
            }
        }
        public string Label
        {
            get
            {
                return Meta.Resolution + "    ·    " + Meta.SizeText;
            }
        }
        public string Info
        {
            get
            {
                return (Meta.InHelper ? "文件传输助手" : "已加载表情") + "   ·   " + Id.Substring(0, 8);
            }
        }
        public string Status
        {
            get
            {
                if (Failure != null)
                    return "未完成";
                if (Gif != null && Gif.Error.HasValue)
                    return Gif.Error.Value < 9 ? "高度相似" : (Gif.Error.Value < 24 ? "可能匹配" : "相似度低");
                if (Saved != null)
                    return "已导出";
                if (Gif != null)
                    return Gif.Frames + " 帧";
                return Meta.Local.Count > 0 ? "有缓存" : "待获取";
            }
        }
        public string Tip
        {
            get
            {
                return Failure ?? Saved ?? (Meta.Local.Count > 0 ?
          "已找到同名缓存，文件可能需要从微信取回" : "仅找到微信记录");
            }
        }
        public string Color
        {
            get
            {
                return Failure != null ? "#AF4922" : (Gif != null ? "#007764" : "#5B7479");
            }
        }
        public BitmapSource Thumb
        {
            get
            {
                return Gif == null ? null : Gif.Thumbnail;
            }
        }
    }
    internal sealed class Desktop
    {
        internal readonly Window Win;
        readonly ListBox rows;
        readonly List<Row> data = new List<Row>();
        readonly Player player;
        readonly CheckBox local, all;
        readonly RadioButton helper;
        readonly System.Windows.Controls.ProgressBar progress;
        bool busy, selectMany, scanned, closing;
        CancellationTokenSource cancel;
        string targetDir;
        Row Current
        {
            get
            {
                return rows.SelectedItem as Row;
            }
        }
        T N<T>(string key) where T : class
        {
            return (T)Win.FindName(key);
        }
        Button B(string key)
        {
            return N<Button>(key);
        }
        TextBlock T(string key)
        {
            return N<TextBlock>(key);
        }
        internal Desktop()
        {
            using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Win = (Window)XamlReader.Load(res);
            Win.MaxHeight = Math.Max(590, SystemParameters.WorkArea.Height);
            Win.SetCurrentValue(Window.HeightProperty, Math.Min(718, Win.MaxHeight));
            Win.MaxWidth = Math.Max(852, SystemParameters.WorkArea.Width);
            rows = N<ListBox>("Rows");
            local = N<CheckBox>("LocalOnly");
            helper = N<RadioButton>("HelperOnly");
            all = N<CheckBox>("PickAll");
            progress = N<System.Windows.Controls.ProgressBar>("Progress");
            player = new Player(N<Image>("Picture"));
            rows.ItemsSource = data;
            rows.SelectionChanged += (s, e) => RenderSelected();
            rows.MouseDoubleClick += async (s, e) =>
            {
                DependencyObject obj = e.OriginalSource as DependencyObject;
                if (!busy && Current != null && obj != null && ItemsControl.ContainerFromElement(rows, obj) is ListBoxItem)
                    await Run(new List<Row> { Current }, false, null);
            };
            B("Scan").Click += async (s, e) => await Scan();
            B("Cancel").Click += (s, e) => { if (cancel != null) cancel.Cancel(); };
            B("Preview").Click += async (s, e) => { if (Current != null) await Run(new List<Row> { Current }, false, null); };
            B("Save").Click += async (s, e) => await Run(Selected(false), true, null);
            B("PreviewList").Click += async (s, e) => await Run(Selected(true), false, null);
            B("Choose").Click += (s, e) => ChooseFolder();
            B("Open").Click += (s, e) => OpenFolder();
            B("Help").Click += (s, e) => Help();
            B("Match").Click += async (s, e) => await PickPicture(null, false);
            B("Clear").Click += (s, e) =>
            {
                ResetScope();
                Note("已清空本窗口的候选记录。已导出的文件和微信缓存均保留。", false);
            };
            all.Click += (s, e) =>
            {
                bool pick = all.IsChecked == true;
                selectMany = true;
                foreach (var r in data)
                    r.Picked = pick;
                selectMany = false;
                Controls();
            };
            helper.Checked += (s, e) => ResetScope();
            N<RadioButton>("AllChats").Checked += (s, e) => ResetScope();
            local.Click += (s, e) => Note(local.IsChecked == true ? "已启用仅本地模式，不会发送新的图片请求。" : "预览和导出时允许从微信图片服务器获取原图。", false);
            Win.PreviewKeyDown += async (s, e) =>
            {
                if (busy)
                    return;
                if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    await PickPicture(null, true);
                }
                else if (e.Key == Key.F5)
                {
                    e.Handled = true;
                    await Scan();
                }
            };
            Win.DragOver += (s, e) => { e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            Win.Drop += async (s, e) =>
            {
                if (busy || !e.Data.GetDataPresent(DataFormats.FileDrop))
                    return;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0)
                    await PickPicture(paths[0], false);
            };
            Win.Closing += (s, e) => { closing = true; if (cancel != null) cancel.Cancel(); player.Dispose(); };
            SetFolder(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "导出的表情"));
            Controls();
        }

        void Help()
        {
            MessageBox.Show(Win,
                "1. 在电脑微信打开文件传输助手，让要导出的表情播放。点击「扫描微信」或按 F5。\n\n" +
                "2. 选中一行获取预览。同一范围内多次扫描会合并结果。若有遗漏，可改用「所有已加载表情」。切换范围会清空本窗口列表。\n\n" +
                "3. 可选用「截图找图」、Ctrl+V 或拖入截图，框选一张完整表情。程序会比较尺寸相近的表情帧，结果仅供核对。\n\n" +
                "4. 没有勾选时导出当前行。勾选多张可批量导出。输出按微信的文件标识命名，重复文件会跳过。\n\n" +
                "本工具不是微信官方产品。扫描会读取当前用户的微信进程内存，可能经过其他数据，只提取表情信息，不保存扫描内容或链接。需要原图时仅请求 wxapp.tc.qq.com。请仅处理你有权保存的内容。",
                "微信表情导出  ·  1.0.0", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        void SetFolder(string path)
        {
            targetDir = path;
            T("Folder").Text = path;
            T("Folder").ToolTip = path;
            B("Open").IsEnabled = Directory.Exists(path);
        }
        void ChooseFolder()
        {
            using (var dlg = new Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择保存 GIF 的文件夹";
                dlg.SelectedPath = Directory.Exists(targetDir) ? targetDir : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (dlg.ShowDialog() == Forms.DialogResult.OK)
                    SetFolder(dlg.SelectedPath);
            }
        }
        void OpenFolder()
        {
            try
            {
                if (Directory.Exists(targetDir))
                    Process.Start(new ProcessStartInfo { FileName = targetDir, UseShellExecute = true, Verb = "open" });
                else
                    Note("目录不存在，请重新选择导出目录。", true);
            }
            catch (Exception) { Note("无法打开此目录，请检查文件夹权限。", true); }
        }

        void Note(string text, bool warning)
        {
            T("Status").Text = text;
            T("Status").ToolTip = text;
            N<System.Windows.Shapes.Ellipse>("Light").Fill = warning ? Brushes.DarkOrange : Brushes.SeaGreen;
        }
        void ResetScope()
        {
            if (busy)
                return;
            data.Clear();
            scanned = false;
            rows.Items.Refresh();
            T("EmptyTitle").Text = "从微信加载表情";
            T("EmptyHint").Text = helper.IsChecked == true ? "只查找带有文件传输助手标记的表情。" : "将查找微信当前加载的表情，可能包含其他聊天里的动图。";
            Note("已切换扫描范围，请点击「扫描微信」。", false);
            RenderSelected();
        }
        void Controls()
        {
            if (selectMany || closing)
                return;
            int n = data.Count(r => r.Picked);
            T("Count").Text = data.Count.ToString();
            T("Selection").Text = "已勾选 " + n + " 张";
            T("ScanText").Text = busy ? "处理中…" : (scanned ? "重新扫描" : "扫描微信");
            B("PreviewList").Content = n == 0 ? "预览列表" : "预览勾选";
            B("Save").Content = n == 0 ? "导出当前" : "导出 " + n + " 张";
            B("Preview").Content = Current != null && Current.Gif != null && Current.Gif.Bytes != null ? "重新播放" : "获取预览";
            all.IsChecked = data.Count > 0 && n == data.Count;
            all.IsEnabled = B("PreviewList").IsEnabled = !busy && data.Count > 0;
            rows.IsEnabled = !busy;
            B("Save").IsEnabled = !busy && (n > 0 || Current != null);
            B("Preview").IsEnabled = !busy && Current != null;
            B("Choose").IsEnabled = B("Scan").IsEnabled = B("Match").IsEnabled = helper.IsEnabled = local.IsEnabled = N<RadioButton>("AllChats").IsEnabled = !busy;
            B("Clear").IsEnabled = !busy && data.Count > 0;
            N<StackPanel>("Empty").Visibility = data.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            progress.Visibility = B("Cancel").Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }
        void RenderSelected()
        {
            if (closing)
                return;
            Row r = Current;
            GifData g = r == null ? null : r.Gif;
            player.Play(g);
            T("Verify").Text = g == null ? "" : (g.IsLocal ? "本地原图" : "微信原图") + "  ·  已校验";
            N<StackPanel>("NoPreview").Visibility = g == null ? Visibility.Visible : Visibility.Collapsed;
            T("PreviewHint").Text = r == null ? "选择表情后获取预览" : r.Failure ?? "点击「获取预览」查看这张动图";
            T("Details").Text = r == null ? "支持 GIF 原图与批量导出" :
                g == null ? r.Label : r.Meta.Resolution + "   ·   " + g.Frames + " 帧   ·   " + (g.DurationMs / 1000.0).ToString("0.##") + " 秒   ·   " + r.Meta.SizeText;
            T("Details").ToolTip = r == null ? null : "MD5  " + r.Id + (g != null && g.Error.HasValue ? "\n最接近截图的是第 " + (g.Best + 1) + " 帧" : "");
            Controls();
        }
        CancellationToken Begin(bool scanning, int max)
        {
            cancel = new CancellationTokenSource();
            busy = true;
            progress.IsIndeterminate = scanning;
            progress.Minimum = 0;
            progress.Maximum = Math.Max(1, max);
            progress.Value = 0;
            player.Dispose();
            Controls();
            return cancel.Token;
        }
        void End()
        {
            busy = false;
            cancel.Dispose();
            cancel = null;
            if (!closing)
                RenderSelected();
        }
        internal async Task Scan()
        {
            if (busy)
                return;
            bool only = helper.IsChecked == true;
            var token = Begin(true, 1);
            Note("正在本机查找已加载的表情信息…", false);
            try
            {
                var results = await Task.Run(() => WeixinCache.Scan(only, token), token);
                if (closing)
                    return;
                var previous = Current;
                int added = Merge(data, results, Controls);
                scanned = true;
                rows.Items.Refresh();
                if (data.Count > 0)
                    rows.SelectedItem = added > 0 || previous == null ? data[0] : previous;
                T("EmptyTitle").Text = "暂时没有找到表情";
                T("EmptyHint").Text = only ? "让表情在微信中播放后再扫描，或切换到「所有已加载表情」。" : "请在电脑微信打开目标聊天，等表情开始播放后再扫描。";
                Note("新增 " + added + " 张，共 " + data.Count + " 张。" + (only ? "如果有遗漏，请选择「所有已加载表情」再扫描。" : "已合并同一范围的结果。可用截图缩小范围。"), false);
            }
            catch (OperationCanceledException) { Note("已取消本次扫描。", false); }
            catch (InvalidOperationException e) { Note(e.Message, true); T("EmptyTitle").Text = "无法读取微信"; T("EmptyHint").Text = e.Message; }
            catch (Exception) { Note("无法读取微信。请检查版本和登录状态后重新扫描。", true); }
            finally { End(); }
        }
        // Weixin may evict records while the chat is still displayed. Keep earlier
        // results in this window only, until the scope changes or the user clears it.
        internal static int Merge(List<Row> existing, List<Sticker> incoming, Action changed)
        {
            var byId = existing.ToDictionary(r => r.Id);
            var fresh = new List<Row>();
            foreach (var item in incoming)
            {
                Row row;
                if (!byId.TryGetValue(item.Id, out row))
                {
                    if (existing.Count + fresh.Count >= 2000)
                        continue;
                    row = new Row { Meta = item, Changed = changed };
                    fresh.Add(row);
                    byId.Add(item.Id, row);
                    continue;
                }
                if (row.Meta.Width != item.Width || row.Meta.Height != item.Height ||
                    row.Meta.Length != item.Length)
                    continue;
                row.Meta.InHelper |= item.InHelper;
                var links = item.Links.Concat(row.Meta.Links).Distinct().Take(3).ToList();
                row.Meta.Links.Clear();
                row.Meta.Links.AddRange(links);
                foreach (var path in item.Local)
                    if (!row.Meta.Local.Contains(path))
                        row.Meta.Local.Add(path);
                row.Failure = null;
                row.Refresh();
            }
            existing.InsertRange(0, fresh);
            return fresh.Count;
        }
        List<Row> Selected(bool whole)
        {
            var items = data.Where(r => r.Picked).ToList();
            if (items.Count == 0)
            {
                if (whole)
                    items.AddRange(data);
                else if (Current != null)
                    items.Add(Current);
            }
            return items;
        }
        async Task PickPicture(string path, bool clipboard)
        {
            try
            {
                BitmapSource source;
                if (clipboard)
                {
                    if (!Clipboard.ContainsImage())
                    {
                        Note("剪贴板里没有图片，请复制一张截图。", true);
                        return;
                    }
                    source = Clipboard.GetImage();
                }
                else
                {
                    if (path == null)
                    {
                        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "截图|*.png;*.jpg;*.jpeg;*.bmp", Title = "选择截图，然后框选一张表情" };
                        if (picker.ShowDialog(Win) != true)
                            return;
                        path = picker.FileName;
                    }
                    if (!Path.IsPathRooted(path) || path.StartsWith(@"\\") ||
                       !new[] { ".png", ".jpg", ".jpeg", ".bmp" }.Contains(Path.GetExtension(path).ToLowerInvariant()) ||
                       new FileInfo(path).Length > 50 * 1024 * 1024)
                    {
                        Note("请选择本地 PNG、JPG 或 BMP 截图，大小不超过 50 MB。", true);
                        return;
                    }
                    using (var s = File.OpenRead(path))
                    {
                        source = BitmapFrame.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        source.Freeze();
                    }
                }
                var reference = Reference.Choose(Win, source);
                if (reference == null)
                    return;
                if (data.Count == 0)
                    await Scan();
                if (data.Count == 0 || closing)
                    return;
                var batch = data.Where(r => reference.Fits(r.Meta)).ToList();
                if (batch.Count == 0)
                {
                    Note("没有尺寸比例相近的表情。请重新框选，或切换范围再扫描。", true);
                    return;
                }
                await Run(batch, false, reference);
            }
            catch (Exception) { Note("无法打开该截图，请换用本地 PNG 或 JPG 图片。", true); }
        }
        internal async Task Run(List<Row> items, bool export, Reference reference)
        {
            if (items.Count == 0 || busy)
                return;
            bool online = local.IsChecked != true;
            var remote = items.Where(r => r.Gif == null || r.Gif.Bytes == null).ToList();
            bool match = reference != null;
            if (online && remote.Count > 0 && (items.Count > 1 || match))
            {
                string message = (match ? "有 " + items.Count + " 张表情的尺寸比例与选区相近，将在本机逐帧比对。" :
                    "准备" + (export ? "导出" : "预览") + " " + items.Count + " 张表情。") +
                    "\n\n优先使用本地原图。最多向微信图片服务器请求 " + remote.Count + " 张，约 " +
                    Sticker.FormatBytes(remote.Sum(r => (long)r.Meta.Length)) + "。截图和聊天内容不会上传。";
                if (MessageBox.Show(Win, message, "确认获取图片", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                    return;
            }
            var ct = Begin(false, items.Count);
            int saved = 0, skipped = 0, fail = 0, processed = 0;
            bool cancelled = false;
            string firstFailure = null;
            try
            {
                if (match)
                    foreach (var r in data)
                    {
                        if (r.Gif != null)
                            r.Gif.Error = null;
                        r.Refresh();
                    }
                foreach (var row in items)
                {
                    ct.ThrowIfCancellationRequested();
                    Note((match ? "逐帧比对" : (export ? "正在导出" : "正在载入预览")) + "   " + (processed + 1) + " / " + items.Count + "    " + row.Meta.Resolution, false);
                    row.Failure = null;
                    try
                    {
                        GifData g = row.Gif;
                        if (g == null || g.Bytes == null)
                            g = await Task.Run(() => Media.Load(row.Meta, online, match ? reference.Sample : null, ct), ct);
                        else if (match)
                        {
                            var previous = g;
                            g = await Task.Run(() => Media.Check(row.Meta, previous.Bytes, reference.Sample, ct), ct);
                            g.IsLocal = previous.IsLocal;
                        }
                        ct.ThrowIfCancellationRequested();
                        row.Gif = g;
                        if (export)
                        {
                            string output = targetDir;
                            bool existed = false;
                            row.Saved = await Task.Run(() => Media.Save(output, row.Meta, g, out existed), ct);
                            if (existed)
                                skipped++;
                            else
                                saved++;
                        }
                        Trim(row);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (InvalidDataException ex) { row.Failure = ex.Message; }
                    catch (UnauthorizedAccessException) { row.Failure = "没有写入权限，请更改导出目录。"; }
                    catch (IOException) { row.Failure = "写入失败，请检查目录权限或同名文件。"; }
                    catch (Exception) { row.Failure = "读取失败，请在微信中重新打开表情。"; }
                    if (row.Failure != null)
                    {
                        fail++;
                        if (firstFailure == null)
                            firstFailure = row.Failure;
                    }
                    processed++;
                    progress.Value = processed;
                    row.Refresh();
                }
            }
            catch (OperationCanceledException) { cancelled = true; }
            finally { End(); }
            if (closing)
                return;
            if (match)
            {
                var best = items.Where(r => r.Gif != null && r.Gif.Error.HasValue).OrderBy(r => r.Gif.Error).FirstOrDefault();
                if (best != null)
                {
                    selectMany = true;
                    foreach (var row in data)
                        row.Picked = false;
                    selectMany = false;
                    data.Sort((a, b) => Score(a).CompareTo(Score(b)));
                    rows.Items.Refresh();
                    rows.SelectedItem = best;
                    rows.ScrollIntoView(best);
                    RenderSelected();
                }
            }
            else if (!export && items.Count > 1)
            {
                var good = items.FirstOrDefault(r => r.Gif != null);
                if (good != null)
                {
                    rows.SelectedItem = good;
                    rows.ScrollIntoView(good);
                }
            }
            SetFolder(targetDir);
            string report = export ? "已导出 " + saved + " 张，跳过重复 " + skipped + " 张。" :
                match ? "已比对 " + (processed - fail) + " 张。相似度仅供参考，请核对预览后再导出。" : "已载入 " + (processed - fail) + " 张预览。";
            if (fail > 0)
                report += "  " + fail + " 张未完成。" + firstFailure;
            if (cancelled)
                report = "已取消。" + report;
            Note(report, fail > 0);
        }
        static double Score(Row row)
        {
            return row.Gif == null ? Double.MaxValue : row.Gif.Error ?? Double.MaxValue;
        }
        void Trim(Row keep)
        {
            long total = data.Sum(r => r.Gif == null || r.Gif.Bytes == null ? 0L : r.Gif.Bytes.Length);
            foreach (var row in data)
            {
                if (total <= 96L * 1024 * 1024)
                    return;
                if (row == keep || row == Current || row.Gif == null || row.Gif.Bytes == null)
                    continue;
                total -= row.Gif.Bytes.Length;
                row.Gif.Bytes = null;
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            try
            {
                var app = new Application();
                app.Run(new Desktop().Win);
            }
            catch (Exception)
            {
                MessageBox.Show("无法打开程序。请确认使用 64 位 Windows，并已安装 .NET Framework 4.8。", "微信表情导出");
            }
        }
    }
}

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

[assembly: AssemblyTitle("音渡 · KGG 音频转换")]
[assembly: AssemblyProduct("音渡")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Yindu
{
    internal class Track : INotifyPropertyChanged
    {
        internal string File, Result;
        internal long Size;
        internal int State;
        public string Title { get { return Path.GetFileNameWithoutExtension(File); } }
        public string Detail { get; private set; }
        public string Tip { get; private set; }
        public string Phase { get; private set; }
        public string InfoInk { get { return State == -1 ? "#B63E2C" : "#677780"; } }
        public string Ink { get { return State == -1 ? "#B63E2C" : State == 0 ? "#677780" : "#087965"; } }
        public ControlTemplate Glyph { get; private set; }
        public Visibility ShowResult { get { return Result == null ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility Mark { get { return State == 0 ? Visibility.Collapsed : Visibility.Visible; } }
        public event PropertyChangedEventHandler PropertyChanged;

        internal void Update(Window owner, int state, string value)
        {
            State = state;
            Result = state == 2 ? value : null;
            Phase = state == 0 ? "等待转换" : state == 1 ? value : state == 2 ? "已完成" : "转换失败";
            string info = MainUI.Bytes(Size) + "  ·  KGG";
            Detail = state == 2 ? info + "  →  " + Path.GetExtension(value).TrimStart('.').ToUpperInvariant()
                                : state == -1 ? value : info;
            string name = state == 2 ? "circle-check" : state == -1 ? "circle-alert" : "audio-lines";
            Glyph = (ControlTemplate)owner.FindResource("i-" + name);
            Tip = state == -1 ? value + "\n" + File : Result ?? File;
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(""));
        }
    }

    internal sealed class MainUI : INotifyPropertyChanged
    {
        internal Window Win;
        internal readonly ObservableCollection<Track> Songs = new ObservableCollection<Track>();
        readonly ListBox rows;
        readonly ComboBox quality;
        readonly RadioButton[] formats;
        readonly ProgressBar progress;
        readonly Dictionary<string, int> choices = new Dictionary<string, int>();
        string format = "wav", engine = Audio.FindEngine(), output, lastInput, previous, lastFile;
        Reader reader;
        bool busy, scanning, pendingClose;
        CancellationTokenSource stop;
        public bool CanEdit { get { return !busy && !scanning; } }
        public event PropertyChangedEventHandler PropertyChanged;
        internal static string Bytes(long b)
        {
            return b < 1048576 ? (b / 1024.0).ToString("0.#") + " KB" :
                b < 1073741824 ? (b / 1048576.0).ToString("0.##") + " MB" : (b / 1073741824.0).ToString("0.##") + " GB";
        }
        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
        internal T Get<T>(string name) where T:FrameworkElement { return (T)Win.FindName(name); }
        Button B(string id) { return Get<Button>(id); }
        TextBlock T(string id) { return Get<TextBlock>(id); }
        ControlTemplate Icon(string name) { return (ControlTemplate)Win.FindResource("i-" + name); }
        static Visibility V(bool show) { return show ? Visibility.Visible : Visibility.Collapsed; }
        void Status(string text, string icon)
        {
            T("Status").Text = text;
            T("Status").ToolTip = text;
            Control glyph = Get<Control>("FootIcon");
            glyph.Template = Icon(icon);
            glyph.Foreground = icon == "circle-alert" ? Brushes.Chocolate : (Brush)Win.FindResource("Green");
        }

        public MainUI()
        {
            using (Stream stream = Resource("ui.xaml")) Win = (Window)XamlReader.Load(stream);
            WindowChrome.SetWindowChrome(Win, new WindowChrome {
                ResizeBorderThickness = new Thickness(6), CaptionHeight = 0,
                GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
            });
            Win.Height = Math.Max(Win.MinHeight, Math.Min(Win.Height, SystemParameters.WorkArea.Height - 24));
            Win.Width = Math.Max(Win.MinWidth, Math.Min(Win.Width, SystemParameters.WorkArea.Width - 24));
            Win.TaskbarItemInfo = new TaskbarItemInfo();
            using (var stream = Resource("sleeve.png"))
            {
                var cover = new BitmapImage();
                cover.BeginInit(); cover.CacheOption = BitmapCacheOption.OnLoad; cover.StreamSource = stream; cover.EndInit();
                cover.Freeze();
                Get<Image>("Sleeve").Source = cover;
            }
            rows = Get<ListBox>("Rows");
            quality = Get<ComboBox>("Quality");
            progress = Get<ProgressBar>("Progress");
            rows.DataContext = this; rows.ItemsSource = Songs;
            formats = Get<UniformGrid>("Formats").Children.OfType<RadioButton>().ToArray();
            foreach (RadioButton button in formats) button.Checked += (s,e) => Configure((string)button.Tag);
            Configure(format);
            quality.SelectionChanged += delegate { if (quality.SelectedIndex >= 0) { choices[format] = quality.SelectedIndex; Refresh(); } };
            B("Min").Click += delegate { Win.WindowState = WindowState.Minimized; };
            B("Max").Click += delegate { Maximize(); };
            B("Exit").Click += delegate { Win.Close(); };
            B("Help").Click += delegate { About(); };
            Win.StateChanged += delegate {
                bool max = Win.WindowState == WindowState.Maximized;
                Get<Control>("MaxIcon").Template = Icon(max ? "copy" : "square");
                B("Max").ToolTip = max ? "还原" : "最大化";
                Get<Border>("Surface").Margin = new Thickness(max ? SystemParameters.WindowResizeBorderThickness.Left + 4 : 0);
            };
            Get<Grid>("Header").MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) {
                if (e.ClickCount == 2) Maximize();
                else if (e.LeftButton == MouseButtonState.Pressed && Win.WindowState != WindowState.Maximized) Win.DragMove();
            };
            B("Add").Click += PickFiles; B("More").Click += PickFiles;
            B("AddDir").Click += PickFolder; B("MoreDir").Click += PickFolder;
            B("Clear").Click += delegate { if (CanEdit) { Songs.Clear(); previous = lastFile = null; Refresh(); } };
            B("Choose").Click += Choose;
            B("Browse").Click += Choose;
            B("Reset").Click += delegate { SetFolder(null); };
            B("Open").Click += delegate { if (lastFile != null) Shell.Reveal(lastFile, false); };
            B("Start").Click += async delegate { await Start(); };
            rows.AddHandler(Button.ClickEvent, new RoutedEventHandler(RowClick));
            Win.PreviewDragOver += Drag;
            Win.PreviewDragEnter += Drag;
            Win.PreviewDragLeave += delegate { Get<Border>("DropHint").Visibility = Visibility.Collapsed; };
            Win.PreviewDrop += async delegate(object s, DragEventArgs e) {
                Get<Border>("DropHint").Visibility = Visibility.Collapsed;
                e.Handled = true;
                if (CanEdit && e.Data.GetDataPresent(DataFormats.FileDrop)) await Add((string[])e.Data.GetData(DataFormats.FileDrop));
            };
            Win.PreviewKeyDown += delegate(object s, KeyEventArgs e) {
                if (e.Key == Key.Escape && busy) { Cancel(); e.Handled = true; }
                if (!CanEdit) return;
                if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { PickFiles(this,null); e.Handled = true; }
                if (e.Key == Key.Delete && rows.SelectedItem != null && !quality.IsDropDownOpen) {
                    Songs.Remove((Track)rows.SelectedItem); Refresh(); e.Handled = true;
                }
            };
            Win.Closing += delegate(object s, CancelEventArgs e) {
                if (!CanEdit)
                {
                    e.Cancel = true;
                    if (!pendingClose && MessageBox.Show(Win,"停止当前任务并退出？已完成的文件会保留。","音渡",
                        MessageBoxButton.YesNo,MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        pendingClose = true;
                        if (CanEdit) Win.Dispatcher.BeginInvoke(new Action(Win.Close)); else Cancel();
                    }
                }
            };
            Refresh();
        }

        void Drag(object s, DragEventArgs e)
        {
            bool valid = CanEdit && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            Get<Border>("DropHint").Visibility = V(valid);
        }
        void Maximize() { Win.WindowState = Win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }
        void RowClick(object sender, RoutedEventArgs e)
        {
            Button b = e.OriginalSource as Button;
            Track t = b == null ? null : b.DataContext as Track;
            if (t == null) return;
            if ((string)b.Tag == "reveal" && t.Result != null) Shell.Reveal(t.Result, true);
            if ((string)b.Tag == "remove" && CanEdit) { Songs.Remove(t); Refresh(); }
        }

        void Configure(string tag)
        {
            format = tag;
            int pos;
            choices.TryGetValue(tag, out pos);
            quality.ItemsSource = Audio.Options[tag];
            quality.IsEnabled = tag != "raw";
            quality.SelectedIndex = pos;
        }
        string Preset { get { return format + "/" + quality.SelectedIndex + "/" + output; } }
        internal void SetFolder(string folder)
        {
            output = folder;
            T("Destination").Text = output ?? "与源文件相同";
            B("Choose").ToolTip = output ?? "选择输出目录";
            B("Reset").Visibility = V(output != null);
            Refresh();
        }
        string InitialFolder()
        {
            if (Directory.Exists(lastInput)) return lastInput;
            try
            {
                foreach (var disk in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
                {
                    var music = Path.Combine(disk.RootDirectory.FullName, "KuGou", "KugouMusic");
                    if (Directory.Exists(music)) return music;
                }
            }
            catch (IOException) { }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        }
        void Choose(object sender, RoutedEventArgs e)
        {
            string dir = Shell.Folder(Win, "选择输出目录", output ?? InitialFolder());
            if (dir != null) SetFolder(dir);
        }
        async void PickFiles(object sender, RoutedEventArgs e)
        {
            if (!CanEdit) return;
            var dialog = new OpenFileDialog { Title = "添加 KGG 文件", Multiselect = true, Filter = "酷狗音乐 (*.kgg)|*.kgg",
                InitialDirectory = InitialFolder(), RestoreDirectory = true };
            if (dialog.ShowDialog(Win) == true)
            {
                lastInput = Path.GetDirectoryName(dialog.FileName);
                await Add(dialog.FileNames);
            }
        }
        async void PickFolder(object sender, RoutedEventArgs e)
        {
            if (!CanEdit) return;
            string p = Shell.Folder(Win, "添加 KGG 文件夹", InitialFolder());
            if (p != null) { lastInput = p; await Add(new [] { p }); }
        }

        static List<Track> Scan(string[] paths, HashSet<string> known, CancellationToken token)
        {
            var all = new List<Track>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var todo = new Stack<string>(paths.Reverse());
            while (todo.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string path = todo.Pop();
                try
                {
                    path = Path.GetFullPath(path);
                    if (Directory.Exists(path))
                    {
                        if (!visited.Add(path)) continue;
                        foreach (string f in Directory.EnumerateFileSystemEntries(path))
                        {
                            token.ThrowIfCancellationRequested();
                            try {
                                if (Directory.Exists(f) && (File.GetAttributes(f) & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0)
                                    todo.Push(f);
                                else if (f.EndsWith(".kgg", StringComparison.OrdinalIgnoreCase)) todo.Push(f);
                            }
                            catch (UnauthorizedAccessException) { }
                            catch (IOException) { }
                        }
                    }
                    else if (path.EndsWith(".kgg", StringComparison.OrdinalIgnoreCase) && known.Add(path) && File.Exists(path))
                        all.Add(new Track { File = path, Size = new FileInfo(path).Length });
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
                catch (ArgumentException) { }
            }
            return all.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal async Task Add(string[] inputs)
        {
            if (inputs == null || inputs.Length == 0 || !CanEdit) return;
            stop = new CancellationTokenSource();
            var known = new HashSet<string>(Songs.Select(t => t.File), StringComparer.OrdinalIgnoreCase);
            scanning = true;
            Refresh();
            Status("正在查找 KGG 文件…", "folder");
            int before = Songs.Count;
            try
            {
                var all = await Task.Run(() => Scan(inputs,known,stop.Token));
                foreach (var song in all)
                {
                    song.Update(Win,0,null); Songs.Add(song);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                scanning = false;
                stop.Dispose(); stop = null;
                Refresh();
                if (pendingClose) Win.Close();
                else if (Songs.Count == before) Status("没有可添加的新 KGG 文件", "circle-alert");
            }
        }

        void Refresh()
        {
            bool any = Songs.Count != 0;
            Get<Grid>("Queue").Visibility = V(any);
            Get<Grid>("Empty").Visibility = V(!any);
            Get<Grid>("Empty").IsEnabled = CanEdit;
            Get<StackPanel>("Tools").IsEnabled = CanEdit;
            Get<Grid>("Settings").IsEnabled = CanEdit;
            T("Count").Text = Songs.Count + " 首";
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("CanEdit"));
            bool same = previous == Preset;
            int done = Songs.Count(t => t.State == 2), failed = Songs.Count(t => t.State == -1);
            lastFile = Songs.Where(t => t.Result != null).Select(t => t.Result).LastOrDefault();
            B("Open").Visibility = V(CanEdit && lastFile != null);
            B("Start").IsEnabled = any || !CanEdit;
            bool retry = any && same && failed > 0 && failed + done == Songs.Count;
            bool repeat = any && same && done == Songs.Count;
            T("StartText").Text = !CanEdit ? "停止" : retry ? "重试失败项" : repeat ? "再次转换" : "开始转换";
            Get<Control>("StartIcon").Template = Icon(!CanEdit ? "circle-stop" : retry || repeat ? "rotate-ccw" : "arrow-right-left");
            progress.Visibility = V(!CanEdit);
            progress.IsIndeterminate = scanning || (busy && Songs.Count <= 1);
            if (!CanEdit) return;
            if (any && same && failed + done == Songs.Count)
            {
                Status("已完成 " + done + " 首" + (failed > 0 ? "，失败 " + failed + " 首" : ""),
                    failed > 0 ? "circle-alert" : "circle-check");
            }
            else if (any)
            {
                var queue = Songs.Where(t => !same || t.State != 2).ToList();
                Status("待转换 " + queue.Count + " 首   ·   " + Bytes(queue.Sum(t => t.Size)), "list-music");
            }
            else if (reader == null) Status("未选择 KGG 读取器", "hard-drive");
            else if (engine == null && format != "raw") Status("未找到 FFmpeg", "circle-alert");
            else Status("本地读取器已就绪", "hard-drive");
        }
        void Cancel()
        {
            if (stop == null) return;
            B("Start").IsEnabled = false;
            T("StartText").Text = "停止中";
            stop.Cancel();
        }
        bool PickEngine()
        {
            var choose = new OpenFileDialog { Title="选择 FFmpeg 编码器", Filter="FFmpeg (ffmpeg.exe)|ffmpeg.exe", RestoreDirectory=true };
            if (choose.ShowDialog(Win) != true) return false;
            if (!String.Equals(Path.GetFileName(choose.FileName), "ffmpeg.exe", StringComparison.OrdinalIgnoreCase)) return false;
            engine = choose.FileName;
            Refresh();
            return true;
        }
        bool PickReader()
        {
            var pick = new OpenFileDialog { Title = "选择可信的 KGG 读取器", Filter = "本地读取器 (*.exe;*.py)|*.exe;*.py", RestoreDirectory = true };
            if (pick.ShowDialog(Win) != true) return false;
            string app = pick.FileName;
            string python = null;
            if (String.Equals(Path.GetExtension(app), ".py", StringComparison.OrdinalIgnoreCase))
            {
                var pythonPick = new OpenFileDialog { Title = "选择 Python 3 解释器", Filter = "Python (python.exe)|python.exe", RestoreDirectory = true };
                if (pythonPick.ShowDialog(Win) != true) return false;
                python = pythonPick.FileName;
            }
            string prompt = "允许执行以下本地程序？\n\n" + app + (python == null ? "" : "\n" + python) +
                "\n\n外部程序可访问当前账户的文件。请确认来源可信。";
            if (MessageBox.Show(Win, prompt, "确认读取器", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                                MessageBoxResult.No) != MessageBoxResult.Yes) return false;
            reader = new Reader(app, python);
            Refresh();
            return true;
        }
        void About()
        {
            if (!CanEdit) return;
            var menu = new ContextMenu();
            var select = new MenuItem { Header = "选择 KGG 读取器…" };
            var encoder = new MenuItem { Header = "选择 FFmpeg…" };
            var about = new MenuItem { Header = "关于音渡" };
            select.Click += delegate { PickReader(); };
            encoder.Click += delegate { PickEngine(); };
            about.Click += delegate { MessageBox.Show(Win, "音渡 1.0.0 · 公开版\n仅限个人学习，禁止商用。\n\n图标：Lucide", "关于音渡"); };
            menu.Items.Add(select); menu.Items.Add(encoder); menu.Items.Add(new Separator()); menu.Items.Add(about);
            menu.PlacementTarget = B("Help"); menu.Placement = PlacementMode.Bottom; menu.IsOpen = true;
        }

        internal async Task Start()
        {
            if (!CanEdit) { Cancel(); return; }
            if (Songs.Count == 0) return;
            if (reader == null && !PickReader()) return;
            if (format != "raw" && !File.Exists(engine) && !PickEngine()) return;
            bool resume = Preset == previous && Songs.Any(t => t.State != 2);
            var tasks = Songs.Where(t => !resume || t.State != 2).ToArray();
            foreach (var t in tasks) t.Update(Win,0,null);
            previous = Preset;
            string dest = output, type = format;
            int index = quality.SelectedIndex;
            busy = true;
            stop = new CancellationTokenSource();
            var token = stop.Token;
            progress.Maximum = tasks.Length;
            progress.Value = 0;
            Refresh();
            Win.TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Normal;
            try
            {
                if (tasks.Length > 0)
                {
                    int number = 0;
                    foreach (var song in tasks)
                    {
                        if (token.IsCancellationRequested) break;
                        number++;
                        Status("正在转换  " + number + " / " + tasks.Length + "    " + song.Title, "audio-lines");
                        if (rows.IsLoaded) rows.ScrollIntoView(song);
                        try
                        {
                            string path = await Task.Run(() => Audio.Export(reader, song.File, dest, engine, type, index,
                                msg => Win.Dispatcher.Invoke(() => song.Update(Win,1,msg)), token));
                            song.Update(Win,2,path);
                        }
                        catch (OperationCanceledException) { song.Update(Win,0,null); break; }
                        catch (Exception ex) { song.Update(Win,-1,Audio.Error(ex)); }
                        progress.Value = number;
                        Win.TaskbarItemInfo.ProgressValue = number / (double)tasks.Length;
                    }
                }
            }
            finally
            {
                busy = false;
                stop.Dispose(); stop = null;
                Win.TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
                Refresh();
                if (token.IsCancellationRequested) Status("已停止，已完成 " + Songs.Count(t => t.State == 2) + " 首", "circle-stop");
                if (pendingClose) Win.Close();
            }
        }

        [STAThread] static void Main(string[] args)
        {
            var app = new Application();
            app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) {
                e.Handled = true;
                MessageBox.Show(Audio.Error(e.Exception), "音渡", MessageBoxButton.OK, MessageBoxImage.Warning);
            };
            try
            {
                var view = new MainUI();
                view.Win.Loaded += async delegate {
                    view.Get<Grid>("Empty").BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.5,1,TimeSpan.FromMilliseconds(170)));
                    if (args.Length > 0) await view.Add(args);
                };
                app.Run(view.Win);
            }
            catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message,"音渡",MessageBoxButton.OK,MessageBoxImage.Error); }
        }
    }
}

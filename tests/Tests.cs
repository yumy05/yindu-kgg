using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Yindu;

class Tests
{
    static void Assert(bool value, string why)
    {
        if (!value) throw new Exception(why);
    }

    // Synthetic reader: emit a short mono tone. Never opens a real input or catalog.
    static int Stub(string[] args)
    {
        if (args.Length != 4 || args[1] != "--out" || args[3] != "--no-transcode") return 3;
        if (Path.GetFileName(args[0]) == "invalid.kgg") return 4;
        const int count = 22050;
        using (var b = new BinaryWriter(File.Open(Path.Combine(args[2], "sample.wav"), FileMode.CreateNew)))
        {
            b.Write(0x46464952); b.Write(36 + count * 2); b.Write(0x45564157);
            b.Write(0x20746d66); b.Write(16); b.Write((short)1); b.Write((short)1);
            b.Write(44100); b.Write(88200); b.Write((short)2); b.Write((short)16);
            b.Write(0x61746164); b.Write(count * 2);
            for (int i=0; i<count; i++) b.Write((short)(5000 * Math.Sin(440 * 2 * Math.PI * i / 44100)));
        }
        return 0;
    }

    static void Preview()
    {
        var app = new Application();
        var ui = new MainUI();
        var view = (FrameworkElement)ui.Win.Content;
        var size = new Size(792,594);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var img = new RenderTargetBitmap(792,594,96,96,PixelFormats.Pbgra32);
        img.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(img));
        using (var output = File.Create("bin/preview.png")) png.Save(output);
        app.Shutdown();
    }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == "--screenshot") { Preview(); return 0; }
            if (args.Length > 0) return Stub(args);
            string root = Path.GetFullPath(Path.Combine("bin", "test-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(root);
            string engine = Audio.FindEngine();
            Assert(engine != null, "FFmpeg not found.");
            var reader = new Reader(Assembly.GetExecutingAssembly().Location, null);
            string file = Path.Combine(root, "测试 & demo.kgg");
            File.WriteAllText(file, "example");
            foreach (string fmt in Audio.Options.Keys)
            {
                string result = Audio.Export(reader, file, root, engine, fmt, 0, delegate {}, CancellationToken.None);
                Assert(Path.GetExtension(result) == "." + (fmt == "raw" ? "wav" : fmt), "Bad extension");
                Assert(new FileInfo(result).Length > 100, "Missing audio");
                if (fmt == "raw") Assert(result.EndsWith(" (1).wav"), "Unexpected overwrite");
                Console.WriteLine("OK " + fmt);
            }
            string invalid = Path.Combine(root,"invalid.kgg");
            File.WriteAllText(invalid, "invalid");
            try
            {
                Audio.Export(reader, invalid, root, engine, "wav", 0, delegate {}, CancellationToken.None);
                return 5;
            }
            catch (InvalidDataException) { }
            Assert(!Directory.EnumerateDirectories(root).Any(), "Temporary output left behind");
            Assert(File.ReadAllText(file) == "example", "Source changed");
            foreach (string path in Directory.EnumerateFiles(root)) File.Delete(path);
            Directory.Delete(root, false);
            Console.WriteLine("OK failure handling, cleanup and source preservation");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}

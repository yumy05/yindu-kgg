using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Yindu
{
    // A different empty directory per input keeps two files with the same name independent.
    internal sealed class StagingFolder : IDisposable
    {
        internal readonly string PathName;

        internal StagingFolder(string directory)
        {
            PathName = Path.Combine(directory, ".yd-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(PathName)) throw new IOException();
            Directory.CreateDirectory(PathName);
        }

        public void Dispose()
        {
            try
            {
                if ((File.GetAttributes(PathName) & FileAttributes.ReparsePoint) != 0) return;
                foreach (var file in Directory.EnumerateFiles(PathName))
                    File.Delete(file);
                Directory.Delete(PathName, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class Reader
    {
        readonly string program, interpreter;
        static readonly string[] Extensions = { ".ogg", ".opus", ".aac", ".m4a", ".wav", ".flac", ".mp3" };

        internal Reader(string file, string python)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext != (python == null ? ".exe" : ".py") ||
                (python != null && !String.Equals(Path.GetFileName(python), "python.exe", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("请选择受支持的读取器。");
            program = Path.GetFullPath(file);
            interpreter = python == null ? null : Path.GetFullPath(python);
        }

        internal string Extract(string file, string folder, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!File.Exists(program) || (interpreter != null && !File.Exists(interpreter)))
                throw new InvalidDataException("找不到读取器，请重新选择。");
            if (!String.Equals(Path.GetExtension(file), ".kgg", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 KGG 文件。");
            string args = (interpreter != null ? "-I -B \"" + program + "\" " : "") +
                "\"" + Path.GetFullPath(file) + "\" --out \"" + folder + "\" --no-transcode";
            var info = new ProcessStartInfo(interpreter ?? program, args) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
                RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true
            };
            // Discard external diagnostics rather than collecting filenames or library data.
            using (var job = Process.Start(info))
            {
                job.StandardInput.Close();
                job.OutputDataReceived += delegate { };
                job.ErrorDataReceived += delegate { };
                job.BeginOutputReadLine();
                job.BeginErrorReadLine();
                using (cancel.Register(delegate {
                    try { if (!job.HasExited) job.Kill(); } catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                })) job.WaitForExit();
                cancel.ThrowIfCancellationRequested();
                if (job.ExitCode != 0)
                    throw new InvalidDataException("读取器未能处理此文件，请检查文件、授权和读取器环境。");
            }
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("读取器输出目录无效。");
            var output = Directory.EnumerateFiles(folder).Where(
                path => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).Take(2).ToList();
            if (output.Count != 1 || (File.GetAttributes(output[0]) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(output[0]).Length == 0)
                throw new InvalidDataException("读取器需要输出一个有效的音频文件。");
            return output[0];
        }
    }
}

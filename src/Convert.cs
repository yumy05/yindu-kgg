using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Yindu
{
    internal static class Audio
    {
        internal static readonly Dictionary<string, string[]> Options = new Dictionary<string, string[]>
        {
            {"wav", new [] {"16 位 PCM", "24 位 PCM", "32 位浮点"}},
            {"flac", new [] {"16 位", "24 位"}},
            {"mp3", new [] {"320 kbps", "256 kbps", "192 kbps", "128 kbps"}},
            {"m4a", new [] {"256 kbps", "192 kbps", "128 kbps"}},
            {"raw", new [] {"不转码"}}
        };

        internal static string FindEngine()
        {
            string user = Environment.GetEnvironmentVariable("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var bins = new List<string> {
                Path.Combine(user, @"scoop\apps\ffmpeg\current\bin"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"ffmpeg\bin"),
                Path.Combine(Path.GetPathRoot(Environment.SystemDirectory), @"ffmpeg\bin")
            };
            string scoop = Environment.GetEnvironmentVariable("SCOOP");
            if (!String.IsNullOrWhiteSpace(scoop)) bins.Add(Path.Combine(scoop, @"apps\ffmpeg\current\bin"));
            bins.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            foreach (string entry in bins)
            {
                try
                {
                    string p = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
                    if (!Regex.IsMatch(p, @"^[a-zA-Z]:[\\/]")) continue;
                    string exe = Path.GetFullPath(Path.Combine(p, "ffmpeg.exe"));
                    if (File.Exists(exe)) return exe;
                }
                catch (Exception) { }
            }
            return null;
        }

        static string Run(string engine, string args, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(engine, "-nostdin -hide_banner -nostats -xerror -n " + args) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(engine)
            };
            start.EnvironmentVariables.Remove("FFREPORT");
            var log = new StringBuilder();
            using (var job = new Process { StartInfo = start })
            {
                job.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                    if (e.Data == null) return;
                    if (log.Length > 32768) log.Remove(0, 16384);
                    log.AppendLine(e.Data.Length > 2048 ? e.Data.Substring(0,2048) : e.Data);
                };
                job.Start();
                job.BeginErrorReadLine();
                using (cancel.Register(delegate {
                    try { if (!job.HasExited) job.Kill(); } catch (Exception) { }
                })) { job.WaitForExit(); }
                cancel.ThrowIfCancellationRequested();
                string text = log.ToString();
                if (job.ExitCode == 0) return text;
                if (text.Contains("No space left")) throw new IOException("输出磁盘空间不足。");
                if (text.Contains("Permission denied")) throw new IOException("当前目录不可写，请更换输出目录。");
                if (text.Contains("Unknown encoder")) throw new InvalidDataException("FFmpeg 不支持此编码，请换一种格式。");
                throw new InvalidDataException("音频转码失败。请检查文件是否完整，或尝试原始格式。");
            }
        }

        static string Input(string file)
        {
            return "-protocol_whitelist file -i \"" + file + "\" -map 0:a:0 ";
        }

        static double Peak(string engine, string file, CancellationToken cancel)
        {
            string result = Run(engine, Input(file) +
                "-af astats=measure_perchannel=none:measure_overall=Peak_level+Number_of_samples -c:a pcm_f32le -f null -", cancel);
            Match m = Regex.Match(result, @"Peak level dB:\s*([-0-9.]+|[-]?inf)");
            double peak;
            if (!Regex.IsMatch(result, @"Number of samples:\s*[1-9]") || !m.Success)
                throw new InvalidDataException("未能读取有效音频，请检查文件或 FFmpeg 版本。");
            if (!Double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out peak)) return 0;
            return peak > 0 ? Math.Ceiling((peak + 0.1) * 10) / 10 : 0;
        }

        static string EncodeArgs(string output, string format, int index, double reduce)
        {
            var filter = new List<string>();
            string codec;
            if (reduce > 0) filter.Add("volume=-" + reduce.ToString("0.0", CultureInfo.InvariantCulture) + "dB");
            if (format == "wav" || format == "flac")
            {
                if (index == 0) filter.Add("aresample=osf=s16:dither_method=triangular");
                if (format == "flac") codec = "-c:a flac -compression_level 5 -sample_fmt " + (index == 0 ? "s16" : "s32");
                else codec = "-c:a " + new [] { "pcm_s16le", "pcm_s24le", "pcm_f32le" }[index];
            }
            else
            {
                string rate = Options[format][index].Split(' ')[0];
                codec = (format == "mp3" ? "-c:a libmp3lame -id3v2_version 3" : "-c:a aac -movflags +faststart") + " -b:a " + rate + "k";
            }
            return "-map_metadata 0 -map_metadata 0:s:a:0 -metadata end= -metadata endserial= -metadata endgran= " +
                (filter.Count == 0 ? "" : "-af " + String.Join(",", filter) + " ") + codec + " \"" + output + "\"";
        }

        static string Publish(string temp, string outputDir, string file, string ext)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            for (int n = 0; n < 10000; n++)
            {
                string path = Path.Combine(outputDir, name + (n == 0 ? "" : " (" + n + ")") + "." + ext);
                try { File.Move(temp, path); return path; }
                catch (IOException) { if (!File.Exists(path) && !Directory.Exists(path)) throw; }
            }
            throw new IOException("同名文件过多，请更换输出目录。");
        }

        public static string Export(Reader reader, string file, string directory, string engine, string format,
                                    int index, Action<string> status, CancellationToken cancel)
        {
            if (String.IsNullOrEmpty(directory)) directory = Path.GetDirectoryName(file);
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("输出目录不存在，请重新选择。");
            if (engine == null && format != "raw") throw new InvalidDataException("没有找到 FFmpeg，请先选择 ffmpeg.exe。");
            cancel.ThrowIfCancellationRequested();
            status("读取音频");
            if (!File.Exists(file)) throw new FileNotFoundException();
            using (var stage = new StagingFolder(directory))
            {
                string source = reader.Extract(file, stage.PathName, cancel);
                string target = Path.Combine(stage.PathName, Guid.NewGuid().ToString("N") + "." + format);
                if (format == "raw")
                {
                    if (engine != null)
                    {
                        status("校验音频");
                        Run(engine, "-v error " + Input(source) + "-abort_on empty_output -f null -", cancel);
                    }
                    cancel.ThrowIfCancellationRequested();
                    return Publish(source, directory, file, Path.GetExtension(source).TrimStart('.').ToLowerInvariant());
                }
                double adjust = 0;
                if (format != "wav" || index != 2)
                {
                    status("分析峰值");
                    adjust = Peak(engine, source, cancel);
                }
                status("转为 " + format.ToUpperInvariant());
                Run(engine, "-v error " + Input(source) + "-abort_on empty_output " + EncodeArgs(target, format, index, adjust), cancel);
                if (!File.Exists(target) || new FileInfo(target).Length < 44)
                    throw new InvalidDataException("没有生成有效音频。");
                cancel.ThrowIfCancellationRequested();
                return Publish(target, directory, file, format);
            }
        }

        public static string Error(Exception e)
        {
            if (e is UnauthorizedAccessException) return "没有读写权限，请检查源文件并更换输出目录。";
            if (e is FileNotFoundException) return "源文件已移动或删除。";
            if (e is PathTooLongException) return "路径过长，请选择较短的输出目录。";
            if (e is System.ComponentModel.Win32Exception) return "无法启动 FFmpeg，请检查程序路径。";
            if (e is InvalidDataException || e is DirectoryNotFoundException) return e.Message;
            if (e is IOException) return "文件读写失败，请检查磁盘空间、目录和权限。";
            return "处理失败，请核对读取器与编码器设置。";
        }
    }
}

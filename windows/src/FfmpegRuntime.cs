using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AudioForge
{
    public sealed class AudioEngineCapabilities
    {
        public bool HasMp3 { get; set; }
        public bool HasOpus { get; set; }
        public bool HasAac { get; set; }
        public bool HasVorbis { get; set; }
        public string FfmpegVersion { get; set; }
        public string FriendlySummary { get; set; }

        public AudioEngineCapabilities()
        {
            FfmpegVersion = "Offline FFmpeg";
            FriendlySummary = "Initializing Audio Engine...";
        }
    }

    public sealed class FfmpegRunResult
    {
        public int ExitCode { get; set; }
        public string StderrText { get; set; }
        public bool WasCancelled { get; set; }
    }

    public static class FfmpegRuntime
    {
        private const string BundleResourceName = "ffmpeg_bundle.zip";
        private static readonly object _extractLock = new object();
        private static readonly object _probeLock = new object();
        private static readonly object _procLock = new object();
        private static readonly HashSet<Process> _activeProcesses = new HashSet<Process>();
        private static string _cachedFfmpegPath;
        private static AudioEngineCapabilities _cachedCapabilities;
        private static volatile bool _isSuspended;

        [DllImport("ntdll.dll", PreserveSig = false)]
        private static extern void NtSuspendProcess(IntPtr processHandle);

        [DllImport("ntdll.dll", PreserveSig = false)]
        private static extern void NtResumeProcess(IntPtr processHandle);

        public static string GetManagedToolsDir()
        {
            string overrideDir = Environment.GetEnvironmentVariable("AUDIOFORGE_TOOLS_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir))
            {
                return overrideDir.Trim();
            }
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "AudioForge", "tools");
        }

        public static string EnsureFfmpegPath()
        {
            string envOverride = Environment.GetEnvironmentVariable("AUDIOFORGE_TOOLS_DIR");
            if (string.IsNullOrWhiteSpace(envOverride) && !string.IsNullOrEmpty(_cachedFfmpegPath) && File.Exists(_cachedFfmpegPath))
            {
                return _cachedFfmpegPath;
            }

            lock (_extractLock)
            {
                string managedDir = GetManagedToolsDir();
                string managedExe = Path.Combine(managedDir, "ffmpeg.exe");

                if (File.Exists(managedExe) && new FileInfo(managedExe).Length > 1024 * 1024)
                {
                    if (string.IsNullOrWhiteSpace(envOverride)) _cachedFfmpegPath = managedExe;
                    return managedExe;
                }

                string extracted = ExtractEmbeddedFfmpeg(managedDir);
                if (!string.IsNullOrEmpty(extracted) && File.Exists(extracted))
                {
                    if (string.IsNullOrWhiteSpace(envOverride)) _cachedFfmpegPath = extracted;
                    return extracted;
                }

                if (string.IsNullOrWhiteSpace(envOverride))
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string[] candidates = new string[]
                    {
                        Path.Combine(baseDir, "tools", "ffmpeg.exe"),
                        Path.Combine(baseDir, "ffmpeg.exe")
                    };
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        if (File.Exists(candidates[i]))
                        {
                            _cachedFfmpegPath = candidates[i];
                            return candidates[i];
                        }
                    }
                }

                throw new FileNotFoundException("Embedded FFmpeg binary could not be extracted to " + managedExe);
            }
        }

        private static string ExtractEmbeddedFfmpeg(string targetDir)
        {
            string destPath = Path.Combine(targetDir, "ffmpeg.exe");
            using (Stream resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BundleResourceName))
            {
                if (resStream == null) return null;
                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);

                using (ZipArchive archive = new ZipArchive(resStream, ZipArchiveMode.Read, false))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (string.Equals(entry.Name, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            string partPath = destPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
                            try
                            {
                                using (Stream input = entry.Open())
                                using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
                                {
                                    byte[] buf = new byte[131072];
                                    int read;
                                    while ((read = input.Read(buf, 0, buf.Length)) > 0)
                                    {
                                        output.Write(buf, 0, read);
                                    }
                                    output.Flush(true);
                                }
                                if (!File.Exists(destPath))
                                {
                                    File.Move(partPath, destPath);
                                }
                            }
                            finally
                            {
                                if (File.Exists(partPath))
                                {
                                    try { File.Delete(partPath); } catch { }
                                }
                            }
                            return File.Exists(destPath) ? destPath : null;
                        }
                    }
                }
            }
            return null;
        }

        public static AudioEngineCapabilities ProbeAudioCapabilities()
        {
            if (_cachedCapabilities != null) return _cachedCapabilities;

            lock (_probeLock)
            {
                if (_cachedCapabilities != null) return _cachedCapabilities;

                AudioEngineCapabilities caps = new AudioEngineCapabilities();
                string stderrOut;
                byte[] outBytes = RunFfmpegCaptureStdoutBytes("-hide_banner -encoders", CancellationToken.None, out stderrOut);
                string text = (outBytes != null && outBytes.Length > 0) ? Encoding.UTF8.GetString(outBytes) : string.Empty;

                caps.HasMp3 = text.IndexOf("libmp3lame", StringComparison.OrdinalIgnoreCase) >= 0;
                caps.HasOpus = text.IndexOf("libopus", StringComparison.OrdinalIgnoreCase) >= 0;
                caps.HasAac = text.IndexOf(" aac ", StringComparison.OrdinalIgnoreCase) >= 0;
                caps.HasVorbis = text.IndexOf("libvorbis", StringComparison.OrdinalIgnoreCase) >= 0;

                List<string> codecs = new List<string>();
                if (caps.HasMp3) codecs.Add("MP3");
                if (caps.HasOpus) codecs.Add("Opus");
                if (caps.HasAac) codecs.Add("AAC");
                if (caps.HasVorbis) codecs.Add("OGG");

                if (codecs.Count > 0)
                {
                    caps.FriendlySummary = "Offline: " + string.Join(" \u2022 ", codecs.ToArray());
                }
                else
                {
                    caps.FriendlySummary = "Offline FFmpeg Ready";
                }

                _cachedCapabilities = caps;
                return caps;
            }
        }

        public static FfmpegRunResult RunFfmpeg(string arguments, Action<string> onStderrLine, CancellationToken ct, int timeoutMs)
        {
            string ffmpegPath = EnsureFfmpegPath();
            FfmpegRunResult result = new FfmpegRunResult();
            StringBuilder stderrBuilder = new StringBuilder();
            object sbLock = new object();

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = ffmpegPath;
            psi.Arguments = arguments;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardInput = true;
            psi.StandardErrorEncoding = Encoding.UTF8;

            Process proc = null;
            CancellationTokenRegistration cancelReg = default(CancellationTokenRegistration);
            try
            {
                proc = new Process();
                proc.StartInfo = psi;
                proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { };
                proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (sbLock)
                    {
                        if (stderrBuilder.Length < 200000)
                        {
                            stderrBuilder.AppendLine(e.Data);
                        }
                    }
                    if (onStderrLine != null)
                    {
                        try { onStderrLine(e.Data); } catch { }
                    }
                };

                proc.Start();
                RegisterProcess(proc);
                try { proc.StandardInput.Close(); } catch { }

                if (ct.CanBeCanceled)
                {
                    cancelReg = ct.Register(delegate
                    {
                        SafeKill(proc);
                    });
                }

                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                bool exited;
                if (timeoutMs > 0)
                {
                    exited = proc.WaitForExit(timeoutMs);
                    if (!exited)
                    {
                        SafeKill(proc);
                        result.ExitCode = -1;
                        result.StderrText = "FFmpeg timed out.";
                        return result;
                    }
                    proc.WaitForExit();
                }
                else
                {
                    proc.WaitForExit();
                }

                result.WasCancelled = ct.IsCancellationRequested;
                result.ExitCode = result.WasCancelled ? -2 : proc.ExitCode;
                lock (sbLock)
                {
                    result.StderrText = stderrBuilder.ToString();
                }
                return result;
            }
            finally
            {
                try { cancelReg.Dispose(); } catch { }
                if (proc != null)
                {
                    UnregisterProcess(proc);
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        public static byte[] RunFfmpegCaptureStdoutBytes(string arguments, CancellationToken ct, out string stderrOut)
        {
            string ffmpegPath = EnsureFfmpegPath();
            StringBuilder stderrBuilder = new StringBuilder();
            object sbLock = new object();

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = ffmpegPath;
            psi.Arguments = arguments;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardInput = true;
            psi.StandardErrorEncoding = Encoding.UTF8;

            Process proc = null;
            CancellationTokenRegistration cancelReg = default(CancellationTokenRegistration);
            try
            {
                proc = new Process();
                proc.StartInfo = psi;
                proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (sbLock)
                    {
                        if (stderrBuilder.Length < 8000) stderrBuilder.AppendLine(e.Data);
                    }
                };

                proc.Start();
                RegisterProcess(proc);
                try { proc.StandardInput.Close(); } catch { }

                if (ct.CanBeCanceled)
                {
                    cancelReg = ct.Register(delegate { SafeKill(proc); });
                }

                proc.BeginErrorReadLine();

                byte[] bytes;
                using (MemoryStream ms = new MemoryStream())
                {
                    proc.StandardOutput.BaseStream.CopyTo(ms);
                    bytes = ms.ToArray();
                }

                proc.WaitForExit();
                lock (sbLock)
                {
                    stderrOut = stderrBuilder.ToString();
                }
                if (proc.ExitCode != 0 || ct.IsCancellationRequested)
                {
                    return null;
                }
                return bytes;
            }
            finally
            {
                try { cancelReg.Dispose(); } catch { }
                if (proc != null)
                {
                    UnregisterProcess(proc);
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        private static void RegisterProcess(Process proc)
        {
            lock (_procLock)
            {
                _activeProcesses.Add(proc);
                if (_isSuspended)
                {
                    try { NtSuspendProcess(proc.Handle); } catch { }
                }
            }
        }

        private static void UnregisterProcess(Process proc)
        {
            lock (_procLock)
            {
                _activeProcesses.Remove(proc);
            }
        }

        public static void SuspendActiveProcesses()
        {
            lock (_procLock)
            {
                _isSuspended = true;
                foreach (Process p in _activeProcesses)
                {
                    try
                    {
                        if (!p.HasExited) NtSuspendProcess(p.Handle);
                    }
                    catch { }
                }
            }
        }

        public static void ResumeActiveProcesses()
        {
            lock (_procLock)
            {
                _isSuspended = false;
                foreach (Process p in _activeProcesses)
                {
                    try
                    {
                        if (!p.HasExited) NtResumeProcess(p.Handle);
                    }
                    catch { }
                }
            }
        }

        public static void KillAllActiveProcesses()
        {
            lock (_procLock)
            {
                _isSuspended = false;
                foreach (Process p in _activeProcesses)
                {
                    SafeKill(p);
                }
                _activeProcesses.Clear();
            }
        }

        private static void SafeKill(Process p)
        {
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    try { NtResumeProcess(p.Handle); } catch { }
                    p.Kill();
                }
            }
            catch { }
        }
    }
}

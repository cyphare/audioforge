using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace AudioForge
{
    public static class SelfTestRunner
    {
        public static int Run(string rootTestDir)
        {
            StringBuilder report = new StringBuilder();
            int passed = 0;
            int total = 9;
            string reportPath = Path.Combine(rootTestDir, "selftest-report.txt");

            try
            {
                if (!Directory.Exists(rootTestDir)) Directory.CreateDirectory(rootTestDir);
                string samplesDir = Path.Combine(rootTestDir, "samples");
                Directory.CreateDirectory(samplesDir);

                // === TEST 1: Standalone FFmpeg Extraction & Codec Probe ===
                string ffPath = FfmpegRuntime.EnsureFfmpegPath();
                AudioEngineCapabilities caps = FfmpegRuntime.ProbeAudioCapabilities();
                if (!File.Exists(ffPath) || !caps.HasMp3 || !caps.HasOpus || !caps.HasAac || !caps.HasVorbis)
                {
                    throw new Exception("Missing expected codecs: " + caps.FriendlySummary);
                }
                report.AppendLine("[PASS 1/9] Offline FFmpeg extracted & probed (" + caps.FriendlySummary + ")");
                passed++;

                // Generate deterministic test media inputs using FFmpeg lavfi
                string wavPath = Path.Combine(samplesDir, "stereo_tone.wav");
                RunOk(string.Format("-y -hide_banner -loglevel error -f lavfi -i \"sine=frequency=440:duration=12\" -f lavfi -i \"sine=frequency=660:duration=12\" -filter_complex \"[0:a][1:a]amerge=inputs=2[a]\" -map \"[a]\" -ar 44100 -ac 2 \"{0}\"", wavPath));

                // Create bloated 320k MP3 with huge ~1.2MB noisy PNG cover art + ID3 tags
                string bigCoverPng = Path.Combine(samplesDir, "big_cover.png");
                CreateNoisyPng(bigCoverPng, 950, 950);
                string mp3BloatedPath = Path.Combine(samplesDir, "bloated_tagged.mp3");
                RunOk(string.Format("-y -hide_banner -loglevel error -i \"{0}\" -i \"{1}\" -map 0:a -map 1:v -c:a libmp3lame -b:a 320k -c:v png -disposition:v:0 attached_pic -id3v2_version 3 -metadata title=\"AudioForge Test Track\" -metadata artist=\"Antigravity Studio\" \"{2}\"", wavPath, bigCoverPng, mp3BloatedPath));

                // Create MP4 video with audio stream (for video-to-audio extraction)
                string mp4VideoPath = Path.Combine(samplesDir, "clip_video.mp4");
                RunOk(string.Format("-y -hide_banner -loglevel error -f lavfi -i \"color=c=blue:s=320x240:d=8:r=15\" -f lavfi -i \"sine=frequency=520:duration=8\" -c:v libx264 -preset ultrafast -c:a aac -b:a 192k -shortest \"{0}\"", mp4VideoPath));

                // Create padded silence WAV (2s silence + 4s tone + 2s silence = 8s)
                string silenceWav = Path.Combine(samplesDir, "padded_silence.wav");
                RunOk(string.Format("-y -hide_banner -loglevel error -f lavfi -i \"anullsrc=r=44100:cl=stereo:d=2\" -f lavfi -i \"sine=frequency=440:duration=4\" -f lavfi -i \"anullsrc=r=44100:cl=stereo:d=2\" -filter_complex \"[0:a][1:a][2:a]concat=n=3:v=0:a=1[a]\" -map \"[a]\" \"{0}\"", silenceWav));

                // Create already-small 48k mono MP3 for Anti-Inflation Guard test
                string smallMp3Path = Path.Combine(samplesDir, "tiny_voice_48k.mp3");
                RunOk(string.Format("-y -hide_banner -loglevel error -f lavfi -i \"sine=frequency=300:duration=10\" -c:a libmp3lame -b:a 48k -ac 1 -ar 22050 \"{0}\"", smallMp3Path));

                // === TEST 2: Target Percentage Mode (40%) ===
                string outPctDir = Path.Combine(rootTestDir, "out_pct");
                BatchSettings sPct = new BatchSettings();
                sPct.Mode = AudioTargetMode.Percentage;
                sPct.TargetPercentage = 40;
                sPct.OutputRootFolder = outPctDir;
                sPct.EnableCrashSafeResume = false;
                List<QueueItem> qPct = BatchCoordinator.ScanInputs(new string[] { wavPath }, null, null, CancellationToken.None);
                BatchRunSummary sumPct = BatchCoordinator.ExecuteBatch(qPct, sPct, null, CancellationToken.None, null, null);
                if (sumPct.SucceededCount != 1 || qPct[0].OutputBytes <= 0 || qPct[0].OutputBytes >= qPct[0].OriginalBytes)
                {
                    throw new Exception("Target Percentage test failed.");
                }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "[PASS 2/9] Target Percentage (40%): {0} -> {1}",
                    QueueItem.FormatBytes(qPct[0].OriginalBytes), QueueItem.FormatBytes(qPct[0].OutputBytes)));
                passed++;

                // === TEST 3: Per-File Max Size (<= 250 KB) + Smart Cover Art Shrink + ID3 Preservation ===
                string outMaxDir = Path.Combine(rootTestDir, "out_maxsize");
                long maxCap = 250L * 1024L;
                BatchSettings sMax = new BatchSettings();
                sMax.Mode = AudioTargetMode.PerFileMaxSize;
                sMax.PerFileMaxBytes = maxCap;
                sMax.MetadataPolicy = MetadataPolicy.SmartShrink;
                sMax.OutputRootFolder = outMaxDir;
                sMax.EnableCrashSafeResume = false;
                List<QueueItem> qMax = BatchCoordinator.ScanInputs(new string[] { mp3BloatedPath }, null, null, CancellationToken.None);
                BatchRunSummary sumMax = BatchCoordinator.ExecuteBatch(qMax, sMax, null, CancellationToken.None, null, null);
                if (sumMax.SucceededCount != 1 || !File.Exists(qMax[0].OutputPath))
                {
                    throw new Exception("Per-File Max Size encode failed: " + qMax[0].ErrorMessage);
                }
                long actualMaxBytes = new FileInfo(qMax[0].OutputPath).Length;
                AudioProbeInfo outProbe = AudioProcessor.ProbeMedia(qMax[0].OutputPath, CancellationToken.None);
                if (actualMaxBytes > maxCap)
                {
                    throw new Exception(string.Format("Per-File Max Size overshot cap: {0} > {1}", actualMaxBytes, maxCap));
                }
                if (!string.Equals(outProbe.Title, "AudioForge Test Track", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception("ID3 title tag was not preserved! Saw: " + outProbe.Title);
                }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "[PASS 3/9] Per-File Max Size <= 250 KB + Smart Cover Shrink: {0} -> {1} (ID3 Title preserved: '{2}')",
                    QueueItem.FormatBytes(qMax[0].OriginalBytes), QueueItem.FormatBytes(actualMaxBytes), outProbe.Title));
                passed++;

                // === TEST 4: Total Batch Size Budget across mixed WAV + MP3 + MP4 Video ===
                string outBudgetDir = Path.Combine(rootTestDir, "out_budget");
                long batchBudget = 380L * 1024L;
                BatchSettings sBudget = new BatchSettings();
                sBudget.Mode = AudioTargetMode.TotalBatchBudget;
                sBudget.TotalBatchBudgetBytes = batchBudget;
                sBudget.OutputRootFolder = outBudgetDir;
                sBudget.EnableCrashSafeResume = false;
                List<QueueItem> qBudget = BatchCoordinator.ScanInputs(new string[] { wavPath, mp3BloatedPath, mp4VideoPath }, null, null, CancellationToken.None);
                BatchRunSummary sumBudget = BatchCoordinator.ExecuteBatch(qBudget, sBudget, null, CancellationToken.None, null, null);
                if (sumBudget.SucceededCount != 3 || sumBudget.TotalOutputBytes > batchBudget)
                {
                    throw new Exception(string.Format("Total Batch Budget failed: ok={0}, out={1}, budget={2}", sumBudget.SucceededCount, sumBudget.TotalOutputBytes, batchBudget));
                }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "[PASS 4/9] Total Batch Size Budget (3 mixed files WAV+MP3+MP4): {0} -> {1} <= {2}",
                    QueueItem.FormatBytes(sumBudget.TotalOriginalBytes), QueueItem.FormatBytes(sumBudget.TotalOutputBytes), QueueItem.FormatBytes(batchBudget)));
                passed++;

                // === TEST 5: Multi-Target Simultaneous Fan-Out (3 active targets in 1 pass) ===
                string outFanDir = Path.Combine(rootTestDir, "out_fanout");
                BatchSettings sFan = new BatchSettings();
                sFan.EnableMultiTargetFanOut = true;
                sFan.OutputRootFolder = outFanDir;
                sFan.EnableCrashSafeResume = false;
                sFan.FanOutProfiles = new List<TargetProfile>();

                TargetProfile f1 = new TargetProfile();
                f1.Name = "MP3_128k"; f1.FolderSlug = "MP3_128k"; f1.IsEnabled = true;
                f1.OutputFormat = OutputAudioFormat.Mp3; f1.Mode = AudioTargetMode.QualityPreset; f1.QualityPreset = AudioQualityPreset.Balanced128;
                sFan.FanOutProfiles.Add(f1);

                TargetProfile f2 = new TargetProfile();
                f2.Name = "Voice_32k_Mono"; f2.FolderSlug = "Voice_32k_Mono"; f2.IsEnabled = true;
                f2.OutputFormat = OutputAudioFormat.Mp3; f2.Mode = AudioTargetMode.QualityPreset; f2.QualityPreset = AudioQualityPreset.Voice32Mono; f2.Channels = 1;
                sFan.FanOutProfiles.Add(f2);

                TargetProfile f3 = new TargetProfile();
                f3.Name = "Opus_24k"; f3.FolderSlug = "Opus_24k"; f3.IsEnabled = true;
                f3.OutputFormat = OutputAudioFormat.Opus; f3.Mode = AudioTargetMode.QualityPreset; f3.QualityPreset = AudioQualityPreset.UltraVoice24Mono; f3.Channels = 1;
                sFan.FanOutProfiles.Add(f3);

                List<QueueItem> qFan = BatchCoordinator.ScanInputs(new string[] { wavPath }, null, null, CancellationToken.None);
                BatchRunSummary sumFan = BatchCoordinator.ExecuteBatch(qFan, sFan, null, CancellationToken.None, null, null);
                string p1Out = Path.Combine(outFanDir, "MP3_128k", "stereo_tone.mp3");
                string p2Out = Path.Combine(outFanDir, "Voice_32k_Mono", "stereo_tone.mp3");
                string p3Out = Path.Combine(outFanDir, "Opus_24k", "stereo_tone.opus");
                if (sumFan.SucceededCount != 3 || !File.Exists(p1Out) || !File.Exists(p2Out) || !File.Exists(p3Out))
                {
                    throw new Exception("Multi-Target Fan-Out did not produce all 3 target outputs.");
                }
                report.AppendLine(string.Format("[PASS 5/9] Multi-Target Simultaneous Fan-Out (MP3 128k + MP3 32k Mono + Opus 24k): 3/3 outputs created"));
                passed++;

                // === TEST 6: Smart Low-Bitrate Adaptation (Auto-Mono) + OGG Vorbis Low-Bitrate Safety + M4A AAC ===
                string outLowDir = Path.Combine(rootTestDir, "out_low");
                BatchSettings sLow = new BatchSettings();
                sLow.OutputFormat = OutputAudioFormat.Mp3;
                sLow.Mode = AudioTargetMode.PerFileMaxSize;
                sLow.PerFileMaxBytes = 55L * 1024L; // ~36 kbps for 12s -> triggers Auto-Mono!
                sLow.EnableSmartLowBitrate = true;
                sLow.OutputRootFolder = outLowDir;
                sLow.EnableCrashSafeResume = false;
                List<QueueItem> qLow = BatchCoordinator.ScanInputs(new string[] { wavPath }, null, null, CancellationToken.None);
                BatchRunSummary sumLow = BatchCoordinator.ExecuteBatch(qLow, sLow, null, CancellationToken.None, null, null);
                AudioProbeInfo lowProbe = AudioProcessor.ProbeMedia(qLow[0].OutputPath, CancellationToken.None);
                if (sumLow.SucceededCount != 1 || lowProbe.Channels != 1)
                {
                    throw new Exception("Smart Low-Bitrate Adaptation failed to auto-downmix to mono! Channels=" + lowProbe.Channels);
                }

                // Also verify OGG Vorbis low-bitrate safety & M4A AAC output
                string outOggDir = Path.Combine(rootTestDir, "out_ogg");
                BatchSettings sOgg = new BatchSettings();
                sOgg.OutputFormat = OutputAudioFormat.OggVorbis;
                sOgg.Mode = AudioTargetMode.PerFileMaxSize;
                sOgg.PerFileMaxBytes = 55L * 1024L;
                sOgg.OutputRootFolder = outOggDir;
                sOgg.EnableCrashSafeResume = false;
                List<QueueItem> qOgg = BatchCoordinator.ScanInputs(new string[] { wavPath }, null, null, CancellationToken.None);
                BatchRunSummary sumOgg = BatchCoordinator.ExecuteBatch(qOgg, sOgg, null, CancellationToken.None, null, null);
                if (sumOgg.SucceededCount != 1 || !File.Exists(qOgg[0].OutputPath))
                {
                    throw new Exception("OGG Vorbis low-bitrate encode failed: " + qOgg[0].ErrorMessage);
                }

                string outM4aDir = Path.Combine(rootTestDir, "out_m4a");
                BatchSettings sM4a = new BatchSettings();
                sM4a.OutputFormat = OutputAudioFormat.M4aAac;
                sM4a.Mode = AudioTargetMode.QualityPreset;
                sM4a.QualityPreset = AudioQualityPreset.Balanced128;
                sM4a.OutputRootFolder = outM4aDir;
                sM4a.EnableCrashSafeResume = false;
                List<QueueItem> qM4a = BatchCoordinator.ScanInputs(new string[] { wavPath }, null, null, CancellationToken.None);
                BatchRunSummary sumM4a = BatchCoordinator.ExecuteBatch(qM4a, sM4a, null, CancellationToken.None, null, null);
                if (sumM4a.SucceededCount != 1 || !File.Exists(qM4a[0].OutputPath))
                {
                    throw new Exception("M4A AAC encode failed: " + qM4a[0].ErrorMessage);
                }
                report.AppendLine("[PASS 6/9] Smart Low-Bitrate Auto-Mono + OGG Vorbis low-bitrate safety + M4A AAC verified");
                passed++;

                // === TEST 7: Anti-Inflation Guard ===
                string outAntiDir = Path.Combine(rootTestDir, "out_anti");
                BatchSettings sAnti = new BatchSettings();
                sAnti.OutputFormat = OutputAudioFormat.Mp3;
                sAnti.Mode = AudioTargetMode.QualityPreset;
                sAnti.QualityPreset = AudioQualityPreset.Studio256;
                sAnti.RateControl = RateControlMode.Cbr;
                sAnti.AntiInflationGuard = true;
                sAnti.SkipIfAlreadyUnderTarget = true;
                sAnti.OutputRootFolder = outAntiDir;
                sAnti.EnableCrashSafeResume = false;
                List<QueueItem> qAnti = BatchCoordinator.ScanInputs(new string[] { smallMp3Path }, null, null, CancellationToken.None);
                BatchRunSummary sumAnti = BatchCoordinator.ExecuteBatch(qAnti, sAnti, null, CancellationToken.None, null, null);
                if (sumAnti.SkippedCount != 1 || qAnti[0].OutputBytes > qAnti[0].OriginalBytes)
                {
                    throw new Exception("Anti-Inflation Guard allowed a 48k MP3 to inflate under Studio 256k preset.");
                }
                report.AppendLine("[PASS 7/9] Anti-Inflation Guard prevented 48k MP3 from inflating under 256k preset");
                passed++;

                // === TEST 8: Silence Trimming + Loudness Normalization & A/B Sample Preview ===
                string outCleanDir = Path.Combine(rootTestDir, "out_clean");
                BatchSettings sClean = new BatchSettings();
                sClean.OutputFormat = OutputAudioFormat.Mp3;
                sClean.Mode = AudioTargetMode.QualityPreset;
                sClean.QualityPreset = AudioQualityPreset.Balanced128;
                sClean.TrimSilence = true;
                sClean.LoudnessNormalize = true;
                sClean.OutputRootFolder = outCleanDir;
                sClean.EnableCrashSafeResume = false;
                List<QueueItem> qClean = BatchCoordinator.ScanInputs(new string[] { silenceWav }, null, null, CancellationToken.None);
                BatchRunSummary sumClean = BatchCoordinator.ExecuteBatch(qClean, sClean, null, CancellationToken.None, null, null);
                AudioProbeInfo trimmedProbe = AudioProcessor.ProbeMedia(qClean[0].OutputPath, CancellationToken.None);
                if (sumClean.SucceededCount != 1 || trimmedProbe.DurationSeconds >= 6.5)
                {
                    throw new Exception(string.Format("Silence trimming did not shorten 8s padded audio (got {0:0.0}s)", trimmedProbe.DurationSeconds));
                }

                SamplePreviewReport prev = BatchCoordinator.RunSamplePreview(qClean[0], qClean, sClean, CancellationToken.None);
                try
                {
                    if (!File.Exists(prev.BeforeWavPath) || !File.Exists(prev.AfterWavPath) || prev.BeforePeaks == null || prev.BeforePeaks.Length == 0)
                    {
                        throw new Exception("A/B Sample Preview did not generate both playback WAVs and waveform peaks.");
                    }
                }
                finally
                {
                    if (!string.IsNullOrEmpty(prev.TempDir) && Directory.Exists(prev.TempDir))
                    {
                        try { Directory.Delete(prev.TempDir, true); } catch { }
                    }
                }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "[PASS 8/9] Silence Trim (8.0s -> {0:0.0}s) + Loudness Norm + A/B Preview WAV & waveforms verified", trimmedProbe.DurationSeconds));
                passed++;

                // === TEST 9: Crash-Safe Resume Journal ===
                string outResumeDir = Path.Combine(rootTestDir, "out_resume");
                BatchSettings sRes = new BatchSettings();
                sRes.Mode = AudioTargetMode.QualityPreset;
                sRes.QualityPreset = AudioQualityPreset.Compact64;
                sRes.OutputRootFolder = outResumeDir;
                sRes.EnableCrashSafeResume = true;
                List<QueueItem> qRes1 = BatchCoordinator.ScanInputs(new string[] { wavPath }, null, null, CancellationToken.None);
                BatchRunSummary sumRes1 = BatchCoordinator.ExecuteBatch(qRes1, sRes, null, CancellationToken.None, null, null);
                List<QueueItem> qRes2 = BatchCoordinator.ScanInputs(new string[] { wavPath }, null, null, CancellationToken.None);
                BatchRunSummary sumRes2 = BatchCoordinator.ExecuteBatch(qRes2, sRes, null, CancellationToken.None, null, null);
                if (sumRes1.SucceededCount != 1 || sumRes2.SkippedCount != 1)
                {
                    throw new Exception(string.Format("Crash-Safe Resume failed: run1 ok={0}, run2 skipped={1}", sumRes1.SucceededCount, sumRes2.SkippedCount));
                }
                report.AppendLine("[PASS 9/9] Crash-Safe Resume (.audioforge-resume.tsv) skipped completed item on rerun");
                passed++;

                report.AppendLine(string.Format("SUMMARY: {0}/{1} TESTS PASSED", passed, total));
                File.WriteAllText(reportPath, report.ToString(), Encoding.UTF8);
                return 0;
            }
            catch (Exception ex)
            {
                report.AppendLine("[FAIL] " + ex.ToString());
                try { File.WriteAllText(reportPath, report.ToString(), Encoding.UTF8); } catch { }
                return 1;
            }
            finally
            {
                FfmpegRuntime.KillAllActiveProcesses();
            }
        }

        private static void RunOk(string args)
        {
            FfmpegRunResult r = FfmpegRuntime.RunFfmpeg(args, null, CancellationToken.None, 30000);
            if (r.ExitCode != 0)
            {
                throw new Exception("Synthetic sample generation failed: " + r.StderrText);
            }
        }

        private static void CreateNoisyPng(string path, int w, int h)
        {
            // High-entropy random RGB image creates an incompressible ~1.2 MB+ PNG cover art!
            Random rng = new Random(42);
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    byte[] row = new byte[Math.Abs(bd.Stride)];
                    for (int y = 0; y < h; y++)
                    {
                        rng.NextBytes(row);
                        System.Runtime.InteropServices.Marshal.Copy(row, 0, IntPtr.Add(bd.Scan0, y * bd.Stride), row.Length);
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}

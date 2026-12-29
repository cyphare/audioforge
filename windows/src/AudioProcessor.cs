using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AudioForge
{
    public static class AudioProcessor
    {
        private static readonly HashSet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".oga", ".opus",
            ".wma", ".aiff", ".aif", ".alac", ".amr", ".ape", ".wv", ".mka", ".ac3", ".dts", ".mp2"
        };

        private static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".flv", ".ts",
            ".mts", ".m2ts", ".m4v", ".3gp", ".mpg", ".mpeg", ".ogv", ".vob"
        };

        private static readonly int[] LameStandardBitrates = new int[]
        {
            8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320
        };

        private static readonly Regex RxDuration = new Regex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxTime = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAudioStream = new Regex(@"Stream\s+#\d+:\d+(?:\[[^\]]+\])?(?:\([^)]+\))?:\s*Audio:\s*([a-zA-Z0-9_]+)(.*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxSampleRate = new Regex(@"(\d{4,6})\s*Hz", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxBitrate = new Regex(@"(\d+)\s*kb/s", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxAttachedPic = new Regex(@"Stream\s+#\d+:\d+.*Video:.*(?:attached pic|mjpeg|png)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsAudioExtension(string ext)
        {
            return !string.IsNullOrEmpty(ext) && AudioExtensions.Contains(ext);
        }

        public static bool IsVideoExtension(string ext)
        {
            return !string.IsNullOrEmpty(ext) && VideoExtensions.Contains(ext);
        }

        public static bool IsSupportedExtension(string ext)
        {
            return IsAudioExtension(ext) || IsVideoExtension(ext);
        }

        public static SourceMediaKind ClassifyExtension(string ext)
        {
            if (string.Equals(ext, ".mp3", StringComparison.OrdinalIgnoreCase)) return SourceMediaKind.Mp3;
            if (IsAudioExtension(ext)) return SourceMediaKind.OtherAudio;
            return SourceMediaKind.VideoExtract;
        }

        public static AudioProbeInfo ProbeMedia(string path, CancellationToken ct)
        {
            AudioProbeInfo info = new AudioProbeInfo();
            string args = string.Format("-hide_banner -i \"{0}\"", path);
            string text = string.Empty;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                FfmpegRunResult res = FfmpegRuntime.RunFfmpeg(args, null, ct, 60000);
                text = res.StderrText ?? string.Empty;
                if (text.IndexOf("Audio:", StringComparison.OrdinalIgnoreCase) >= 0) break;
                Thread.Sleep(300 * (attempt + 1));
            }

            Match md = RxDuration.Match(text);
            if (md.Success)
            {
                double h, m, s;
                double.TryParse(md.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out h);
                double.TryParse(md.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out m);
                double.TryParse(md.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out s);
                info.DurationSeconds = h * 3600.0 + m * 60.0 + s;
            }

            string ext = Path.GetExtension(path);
            bool isAudioContainer = IsAudioExtension(ext);

            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (!info.HasAudioStream)
                {
                    Match ma = RxAudioStream.Match(line);
                    if (ma.Success)
                    {
                        info.HasAudioStream = true;
                        info.AudioCodec = ma.Groups[1].Value.Trim().ToLowerInvariant();
                        string tail = ma.Groups[2].Value;
                        Match msr = RxSampleRate.Match(tail);
                        if (msr.Success)
                        {
                            int sr;
                            if (int.TryParse(msr.Groups[1].Value, out sr) && sr > 0) info.SampleRateHz = sr;
                        }
                        if (tail.IndexOf("mono", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            info.Channels = 1;
                        }
                        else if (tail.IndexOf("stereo", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            info.Channels = 2;
                        }
                        else if (tail.IndexOf("5.1", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            info.Channels = 6;
                        }
                        Match mbr = RxBitrate.Match(tail);
                        if (mbr.Success)
                        {
                            int br;
                            if (int.TryParse(mbr.Groups[1].Value, out br) && br > 0) info.BitrateKbps = br;
                        }
                    }
                }

                if (isAudioContainer && !info.HasAttachedCoverArt && RxAttachedPic.IsMatch(line))
                {
                    info.HasAttachedCoverArt = true;
                }

                string trimmed = line.Trim();
                if (trimmed.StartsWith("title", StringComparison.OrdinalIgnoreCase) && trimmed.IndexOf(':') > 0 && string.IsNullOrEmpty(info.Title))
                {
                    info.Title = ExtractTagValue(trimmed);
                }
                else if (trimmed.StartsWith("artist", StringComparison.OrdinalIgnoreCase) && trimmed.IndexOf(':') > 0 && string.IsNullOrEmpty(info.Artist))
                {
                    info.Artist = ExtractTagValue(trimmed);
                }
                else if (trimmed.StartsWith("album", StringComparison.OrdinalIgnoreCase) && !trimmed.StartsWith("album_artist", StringComparison.OrdinalIgnoreCase) && trimmed.IndexOf(':') > 0 && string.IsNullOrEmpty(info.Album))
                {
                    info.Album = ExtractTagValue(trimmed);
                }
            }

            if (info.BitrateKbps <= 0 && info.DurationSeconds > 0.25 && isAudioContainer && File.Exists(path))
            {
                long len = new FileInfo(path).Length;
                info.BitrateKbps = Math.Max(8, (int)Math.Round((len * 8.0) / info.DurationSeconds / 1000.0));
            }

            return info;
        }

        private static string ExtractTagValue(string trimmedLine)
        {
            int idx = trimmedLine.IndexOf(':');
            if (idx < 0 || idx + 1 >= trimmedLine.Length) return string.Empty;
            return trimmedLine.Substring(idx + 1).Trim();
        }

        public static int SnapLameBitrateDown(int kbps)
        {
            if (kbps <= LameStandardBitrates[0]) return LameStandardBitrates[0];
            int best = LameStandardBitrates[0];
            for (int i = 0; i < LameStandardBitrates.Length; i++)
            {
                if (LameStandardBitrates[i] <= kbps)
                {
                    best = LameStandardBitrates[i];
                }
                else
                {
                    break;
                }
            }
            return best;
        }

        public static int NormalizeSampleRateForCodec(OutputAudioFormat format, int requestedHz)
        {
            if (requestedHz <= 0) return 0;
            if (format == OutputAudioFormat.Opus)
            {
                int[] validOpus = new int[] { 8000, 12000, 16000, 24000, 48000 };
                int best = 48000;
                int bestDiff = int.MaxValue;
                for (int i = 0; i < validOpus.Length; i++)
                {
                    int diff = Math.Abs(validOpus[i] - requestedHz);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        best = validOpus[i];
                    }
                }
                return best;
            }
            if (format == OutputAudioFormat.Mp3)
            {
                int[] validMp3 = new int[] { 8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000 };
                int best = 44100;
                int bestDiff = int.MaxValue;
                for (int i = 0; i < validMp3.Length; i++)
                {
                    int diff = Math.Abs(validMp3[i] - requestedHz);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        best = validMp3[i];
                    }
                }
                return best;
            }
            if (requestedHz > 48000) return 48000;
            if (requestedHz < 8000) return 8000;
            return requestedHz;
        }

        public static int GetMinCodecBitrate(OutputAudioFormat format)
        {
            if (format == OutputAudioFormat.Opus) return 6;
            if (format == OutputAudioFormat.Mp3) return 8;
            if (format == OutputAudioFormat.M4aAac) return 16;
            return 24; // Ogg Vorbis safe floor
        }

        private static int GetPresetKbps(AudioQualityPreset preset)
        {
            if (preset == AudioQualityPreset.Studio256) return 256;
            if (preset == AudioQualityPreset.High192) return 192;
            if (preset == AudioQualityPreset.Balanced128) return 128;
            if (preset == AudioQualityPreset.Compact64) return 64;
            if (preset == AudioQualityPreset.Voice32Mono) return 32;
            return 24;
        }

        public static EncodingPlan ComputeEncodingPlan(
            AudioProbeInfo probe,
            TargetProfile profile,
            BatchSettings settings,
            long resolvedTargetBytes,
            long coverArtBytes)
        {
            EncodingPlan plan = new EncodingPlan();
            plan.OutputFormat = profile.OutputFormat;
            plan.OutputExtension = TargetProfile.FormatFileExtension(profile.OutputFormat);
            plan.TargetMaxBytes = resolvedTargetBytes;
            plan.IsByteCapped = resolvedTargetBytes > 0 && profile.Mode != AudioTargetMode.QualityPreset;

            if (profile.OutputFormat == OutputAudioFormat.Opus) plan.CodecName = "libopus";
            else if (profile.OutputFormat == OutputAudioFormat.M4aAac) plan.CodecName = "aac";
            else if (profile.OutputFormat == OutputAudioFormat.OggVorbis) plan.CodecName = "libvorbis";
            else plan.CodecName = "libmp3lame";

            int minKbps = GetMinCodecBitrate(profile.OutputFormat);
            int maxKbps = 320;
            double duration = Math.Max(0.25, probe.DurationSeconds > 0 ? probe.DurationSeconds : 10.0);

            int effectiveKbps;
            bool useVbrQuality = false;
            double vbrVal = 4.0;
            bool useAbr = false;

            if (plan.IsByteCapped)
            {
                long containerOverhead = (profile.OutputFormat == OutputAudioFormat.M4aAac) ? 8192L : 4096L;
                long audioBudget = Math.Max(2048L, resolvedTargetBytes - coverArtBytes - containerOverhead);
                int computedKbps = (int)Math.Floor(((audioBudget * 8.0) / duration / 1000.0) * 0.95);
                if (profile.CustomBitrateKbps > 0)
                {
                    computedKbps = Math.Min(computedKbps, profile.CustomBitrateKbps);
                }
                effectiveKbps = Math.Max(minKbps, Math.Min(maxKbps, computedKbps));

                if (profile.OutputFormat == OutputAudioFormat.Mp3)
                {
                    if (profile.RateControl == RateControlMode.Cbr)
                    {
                        effectiveKbps = SnapLameBitrateDown(effectiveKbps);
                        useAbr = false;
                    }
                    else
                    {
                        // ABR hits exact intermediate byte budgets cleanly for MP3
                        useAbr = true;
                    }
                }
            }
            else
            {
                if (profile.CustomBitrateKbps > 0)
                {
                    effectiveKbps = Math.Max(minKbps, Math.Min(maxKbps, profile.CustomBitrateKbps));
                    useVbrQuality = false;
                }
                else
                {
                    if (profile.QualityPreset == AudioQualityPreset.Studio256) { effectiveKbps = 256; vbrVal = 0; }
                    else if (profile.QualityPreset == AudioQualityPreset.High192) { effectiveKbps = 192; vbrVal = 2; }
                    else if (profile.QualityPreset == AudioQualityPreset.Balanced128) { effectiveKbps = 128; vbrVal = 5; }
                    else if (profile.QualityPreset == AudioQualityPreset.Compact64) { effectiveKbps = 64; vbrVal = 8; }
                    else if (profile.QualityPreset == AudioQualityPreset.Voice32Mono) { effectiveKbps = 32; vbrVal = 9; }
                    else { effectiveKbps = 24; vbrVal = 9; }

                    if (profile.RateControl == RateControlMode.Vbr ||
                        (profile.RateControl == RateControlMode.Auto && (profile.OutputFormat == OutputAudioFormat.Mp3 || profile.OutputFormat == OutputAudioFormat.OggVorbis) && effectiveKbps >= 96))
                    {
                        if (profile.OutputFormat == OutputAudioFormat.Mp3)
                        {
                            useVbrQuality = true;
                        }
                        else if (profile.OutputFormat == OutputAudioFormat.OggVorbis)
                        {
                            useVbrQuality = true;
                            if (profile.QualityPreset == AudioQualityPreset.Studio256) vbrVal = 8;
                            else if (profile.QualityPreset == AudioQualityPreset.High192) vbrVal = 6;
                            else if (profile.QualityPreset == AudioQualityPreset.Balanced128) vbrVal = 4;
                            else vbrVal = 1;
                        }
                    }
                }

                if (profile.OutputFormat == OutputAudioFormat.Mp3 && !useVbrQuality && profile.RateControl == RateControlMode.Cbr)
                {
                    effectiveKbps = SnapLameBitrateDown(effectiveKbps);
                }
            }

            // Channel selection
            int channels = profile.Channels;
            if (channels == 0)
            {
                if (!plan.IsByteCapped && profile.CustomBitrateKbps <= 0 &&
                    (profile.QualityPreset == AudioQualityPreset.Voice32Mono || profile.QualityPreset == AudioQualityPreset.UltraVoice24Mono))
                {
                    channels = 1;
                }
                else
                {
                    channels = Math.Max(1, Math.Min(2, probe.Channels > 0 ? probe.Channels : 2));
                }

                if (settings.EnableSmartLowBitrate)
                {
                    int monoThreshold = (profile.OutputFormat == OutputAudioFormat.Opus) ? 28 : 56;
                    if (effectiveKbps < monoThreshold && channels > 1)
                    {
                        channels = 1;
                        plan.SmartMonoApplied = true;
                    }
                }
            }

            // Sample rate selection
            int sr = profile.SampleRateHz;
            if (sr == 0)
            {
                int srcSr = probe.SampleRateHz > 0 ? Math.Min(48000, probe.SampleRateHz) : 44100;
                if (profile.OutputFormat == OutputAudioFormat.Opus)
                {
                    sr = (effectiveKbps < 24) ? 24000 : 48000;
                }
                else if (settings.EnableSmartLowBitrate)
                {
                    if (effectiveKbps < 32) sr = 16000;
                    else if (effectiveKbps < 56) sr = 22050;
                    else if (effectiveKbps < 96) sr = Math.Min(srcSr, 32000);
                    else sr = srcSr;
                }
                else
                {
                    sr = srcSr;
                }
            }

            // Enforce OGG Vorbis low-bitrate codec constraint
            if (profile.OutputFormat == OutputAudioFormat.OggVorbis && !useVbrQuality)
            {
                if (effectiveKbps < 48)
                {
                    if (profile.Channels == 2)
                    {
                        effectiveKbps = 48;
                        sr = Math.Min(sr, 22050);
                    }
                    else
                    {
                        channels = 1;
                        effectiveKbps = Math.Max(24, effectiveKbps);
                        sr = Math.Min(sr, effectiveKbps < 32 ? 16000 : 22050);
                        plan.SmartMonoApplied = true;
                    }
                }
            }

            sr = NormalizeSampleRateForCodec(profile.OutputFormat, sr);

            // LAME MP3 constraint: MPEG-1 (>= 32kHz) requires >= 32 kbps; below 32 kbps requires MPEG-2/2.5 (<= 24 kHz)
            if (profile.OutputFormat == OutputAudioFormat.Mp3 && effectiveKbps < 32 && sr >= 32000)
            {
                sr = effectiveKbps < 16 ? 12000 : 22050;
            }
            // LAME MP3 constraint: MPEG-2/2.5 (<= 24 kHz) maxes out at 160 kbps (or 64 kbps for <= 12 kHz)
            if (profile.OutputFormat == OutputAudioFormat.Mp3 && sr <= 24000 && effectiveKbps > 160)
            {
                effectiveKbps = 160;
            }
            if (profile.OutputFormat == OutputAudioFormat.Mp3 && sr <= 12000 && effectiveKbps > 64)
            {
                effectiveKbps = 64;
            }

            plan.UseVbrQuality = useVbrQuality;
            plan.VbrQualityValue = vbrVal;
            plan.UseAbr = useAbr;
            plan.BitrateKbps = effectiveKbps;
            plan.SampleRateHz = sr;
            plan.Channels = channels;
            plan.SummaryLabel = BuildPlanSummary(plan);
            return plan;
        }

        public static string BuildPlanSummary(EncodingPlan plan)
        {
            string fmt = TargetProfile.FormatExtensionLabel(plan.OutputFormat);
            string ch = plan.Channels == 1 ? "Mono" : "Stereo";
            string rateStr = plan.UseVbrQuality
                ? string.Format(CultureInfo.InvariantCulture, "VBR q{0:0}", plan.VbrQualityValue)
                : string.Format("{0}k{1}", plan.BitrateKbps, plan.UseAbr ? " ABR" : "");
            return string.Format(CultureInfo.InvariantCulture, "{0} {1} \u2022 {2:0.#}kHz {3}", fmt, rateStr, plan.SampleRateHz / 1000.0, ch);
        }

        public static string ExtractAndShrinkCoverArt(
            string sourcePath,
            string tempDir,
            long maxAllowedCoverBytes,
            int maxDimPx,
            int jpegQuality,
            CancellationToken ct,
            out long actualCoverBytes)
        {
            actualCoverBytes = 0;
            string rawPng = Path.Combine(tempDir, "cover_raw_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png");
            string shrunkJpg = Path.Combine(tempDir, "cover_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".jpg");
            try
            {
                string extractArgs = string.Format("-y -hide_banner -loglevel error -i \"{0}\" -an -vframes 1 \"{1}\"", sourcePath, rawPng);
                FfmpegRunResult res = FfmpegRuntime.RunFfmpeg(extractArgs, null, ct, 15000);
                if (res.ExitCode != 0 || !File.Exists(rawPng) || new FileInfo(rawPng).Length == 0)
                {
                    return null;
                }

                bool ok = ResizeToJpeg(rawPng, shrunkJpg, maxDimPx, jpegQuality);
                if (!ok || !File.Exists(shrunkJpg)) return null;

                long len = new FileInfo(shrunkJpg).Length;
                if (maxAllowedCoverBytes > 0 && len > maxAllowedCoverBytes)
                {
                    ResizeToJpeg(rawPng, shrunkJpg, Math.Min(240, maxDimPx), Math.Min(62, jpegQuality));
                    len = File.Exists(shrunkJpg) ? new FileInfo(shrunkJpg).Length : 0;
                }
                if (maxAllowedCoverBytes > 0 && len > maxAllowedCoverBytes)
                {
                    try { File.Delete(shrunkJpg); } catch { }
                    return null;
                }

                actualCoverBytes = len;
                return shrunkJpg;
            }
            catch
            {
                if (File.Exists(shrunkJpg)) { try { File.Delete(shrunkJpg); } catch { } }
                return null;
            }
            finally
            {
                if (File.Exists(rawPng)) { try { File.Delete(rawPng); } catch { } }
            }
        }

        private static bool ResizeToJpeg(string inputImgPath, string outJpgPath, int maxDimPx, int quality)
        {
            using (Image src = Image.FromFile(inputImgPath))
            {
                int w = src.Width;
                int h = src.Height;
                if (w <= 0 || h <= 0) return false;

                double scale = Math.Min(1.0, (double)maxDimPx / Math.Max(w, h));
                int nw = Math.Max(16, (int)Math.Round(w * scale));
                int nh = Math.Max(16, (int)Math.Round(h * scale));

                using (Bitmap dst = new Bitmap(nw, nh, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(dst))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.Clear(Color.Black);
                        g.DrawImage(src, 0, 0, nw, nh);
                    }

                    ImageCodecInfo jpgCodec = GetJpegEncoder();
                    if (jpgCodec == null)
                    {
                        dst.Save(outJpgPath, ImageFormat.Jpeg);
                        return true;
                    }

                    using (EncoderParameters ep = new EncoderParameters(1))
                    {
                        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                        dst.Save(outJpgPath, jpgCodec, ep);
                    }
                    return true;
                }
            }
        }

        private static ImageCodecInfo GetJpegEncoder()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < codecs.Length; i++)
            {
                if (codecs[i].FormatID == ImageFormat.Jpeg.Guid) return codecs[i];
            }
            return null;
        }

        public static string BuildAudioFilterChain(BatchSettings settings, double durationSeconds)
        {
            List<string> filters = new List<string>();
            if (settings.TrimSilence)
            {
                if (durationSeconds <= 900.0)
                {
                    filters.Add("silenceremove=start_periods=1:start_duration=0.12:start_threshold=-48dB");
                    filters.Add("areverse");
                    filters.Add("silenceremove=start_periods=1:start_duration=0.20:start_threshold=-48dB");
                    filters.Add("areverse");
                }
                else
                {
                    filters.Add("silenceremove=start_periods=1:start_duration=0.15:start_threshold=-48dB:stop_periods=-1:stop_duration=1.5:stop_threshold=-50dB");
                }
            }
            if (settings.LoudnessNormalize)
            {
                filters.Add("loudnorm=I=-16:TP=-1.5:LRA=11");
            }
            return filters.Count > 0 ? string.Join(",", filters.ToArray()) : null;
        }

        public static ProcessResult EncodeSingleProfile(
            QueueItem item,
            TargetProfile profile,
            BatchSettings settings,
            string resolvedOutputDir,
            long resolvedTargetBytes,
            bool isSamplePreview,
            Action<double> onProgress,
            CancellationToken ct)
        {
            ProcessResult res = new ProcessResult();
            res.SourcePath = item.SourcePath;
            res.OriginalBytes = item.OriginalBytes;
            res.OutputExtension = TargetProfile.FormatFileExtension(profile.OutputFormat);

            AudioProbeInfo probe = ProbeMedia(item.SourcePath, ct);
            if (!probe.HasAudioStream)
            {
                res.Success = false;
                res.ErrorMessage = "Could not read audio stream (probe failed after 3 tries; file may be corrupt or locked).";
                return res;
            }
            res.DurationSeconds = probe.DurationSeconds;
            item.ProbedDurationSeconds = probe.DurationSeconds;

            string srcExt = Path.GetExtension(item.SourcePath);
            bool sameExtension = string.Equals(srcExt, res.OutputExtension, StringComparison.OrdinalIgnoreCase);
            bool hasCleanupFilters = settings.TrimSilence || settings.LoudnessNormalize;

            // Pre-encode Anti-Inflation / Skip already under target check
            if (!isSamplePreview && settings.AntiInflationGuard && settings.SkipIfAlreadyUnderTarget &&
                !hasCleanupFilters && sameExtension && profile.Channels == 0 && profile.SampleRateHz == 0)
            {
                bool alreadyUnderSizeCap = profile.Mode == AudioTargetMode.PerFileMaxSize &&
                    resolvedTargetBytes > 0 && item.OriginalBytes <= resolvedTargetBytes &&
                    (profile.CustomBitrateKbps == 0 || (probe.BitrateKbps > 0 && probe.BitrateKbps <= (int)(profile.CustomBitrateKbps * 1.05)));

                int requestedPresetKbps = profile.CustomBitrateKbps > 0 ? profile.CustomBitrateKbps : GetPresetKbps(profile.QualityPreset);
                bool alreadyUnderBitratePreset = profile.Mode == AudioTargetMode.QualityPreset &&
                    probe.BitrateKbps > 0 && probe.BitrateKbps <= (int)(requestedPresetKbps * 1.05);

                if (alreadyUnderSizeCap || alreadyUnderBitratePreset)
                {
                    res.Success = true;
                    res.Skipped = true;
                    res.SkipReason = alreadyUnderSizeCap ? "Already \u2264 target" : "Already \u2264 target bitrate";
                    res.OutputPath = item.SourcePath;
                    res.OutputBytes = item.OriginalBytes;
                    res.OutputBitrateKbps = probe.BitrateKbps;
                    res.OutputSampleRateHz = probe.SampleRateHz;
                    res.OutputChannels = probe.Channels;
                    res.FormatSummary = alreadyUnderSizeCap
                        ? ("Skipped (Already \u2264 " + QueueItem.FormatBytes(resolvedTargetBytes) + ")")
                        : string.Format("Skipped (Already {0}k \u2264 {1}k)", probe.BitrateKbps, requestedPresetKbps);
                    return res;
                }
            }

            if (!Directory.Exists(resolvedOutputDir))
            {
                Directory.CreateDirectory(resolvedOutputDir);
            }

            string baseName = Path.GetFileNameWithoutExtension(item.SourcePath);
            string finalDestPath = BatchCoordinator.ResolveFinalOutputPath(
                item.SourcePath, resolvedOutputDir, baseName, res.OutputExtension, settings, isSamplePreview);

            string workTempDir = Path.Combine(Path.GetTempPath(), "AudioForge_Work_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(workTempDir);
            string tmpOutPath = Path.Combine(resolvedOutputDir, baseName + ".audioforge." + Guid.NewGuid().ToString("N").Substring(0, 6) + res.OutputExtension);

            string shrunkCoverPath = null;
            long coverBytes = 0;
            bool includeOriginalCover = false;
            string coverSummary = "None";

            try
            {
                bool outputSupportsAttachedPic = (profile.OutputFormat == OutputAudioFormat.Mp3 || profile.OutputFormat == OutputAudioFormat.M4aAac);
                bool canAttachCover = item.Kind != SourceMediaKind.VideoExtract && probe.HasAttachedCoverArt && outputSupportsAttachedPic;

                if (settings.MetadataPolicy == MetadataPolicy.StripAll)
                {
                    coverSummary = "Stripped";
                }
                else if (canAttachCover)
                {
                    if (settings.MetadataPolicy == MetadataPolicy.SmartShrink)
                    {
                        bool isByteCapped = resolvedTargetBytes > 0 && profile.Mode != AudioTargetMode.QualityPreset;
                        if (isByteCapped && resolvedTargetBytes < 180L * 1024L)
                        {
                            coverSummary = "Omitted (tight cap)";
                        }
                        else
                        {
                            long maxCover = isByteCapped
                                ? Math.Min(28L * 1024L, (long)(resolvedTargetBytes * 0.12))
                                : 60L * 1024L;
                            int maxDim = isByteCapped ? 360 : 500;
                            int jpgQ = isByteCapped ? 78 : 82;
                            shrunkCoverPath = ExtractAndShrinkCoverArt(item.SourcePath, workTempDir, maxCover, maxDim, jpgQ, ct, out coverBytes);
                            if (!string.IsNullOrEmpty(shrunkCoverPath))
                            {
                                coverSummary = "Shrunk (" + QueueItem.FormatBytes(coverBytes) + ")";
                            }
                            else
                            {
                                coverSummary = "Omitted (budget)";
                            }
                        }
                    }
                    else if (settings.MetadataPolicy == MetadataPolicy.KeepOriginal)
                    {
                        // Estimate original cover size by extracting temporarily so bitrate budget stays accurate
                        long estLen = EstimateOriginalCoverBytes(item.SourcePath, workTempDir, ct);
                        bool isByteCapped = resolvedTargetBytes > 0 && profile.Mode != AudioTargetMode.QualityPreset;
                        if (isByteCapped && estLen > (long)(resolvedTargetBytes * 0.85))
                        {
                            coverSummary = "Omitted (cover > cap)";
                        }
                        else
                        {
                            includeOriginalCover = true;
                            coverBytes = estLen;
                            coverSummary = "Original kept";
                        }
                    }
                }
                else
                {
                    coverSummary = settings.MetadataPolicy == MetadataPolicy.StripAll ? "Stripped" : "Tags preserved";
                }

                EncodingPlan plan = ComputeEncodingPlan(probe, profile, settings, resolvedTargetBytes, coverBytes);
                string afChain = BuildAudioFilterChain(settings, probe.DurationSeconds);

                // Encode + Overshoot Correction Loop (up to 3 total attempts for byte-capped targets)
                int maxAttempts = plan.IsByteCapped ? 3 : 1;
                bool allowCoverThisAttempt = (!string.IsNullOrEmpty(shrunkCoverPath) || includeOriginalCover);
                EncodingPlan currentPlan = plan;

                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (File.Exists(tmpOutPath)) { try { File.Delete(tmpOutPath); } catch { } }

                    string ffArgs = BuildFfmpegEncodeArgs(
                        item.SourcePath,
                        tmpOutPath,
                        currentPlan,
                        settings.MetadataPolicy,
                        allowCoverThisAttempt ? shrunkCoverPath : null,
                        allowCoverThisAttempt && includeOriginalCover,
                        afChain,
                        0.0,
                        0.0);

                    FfmpegRunResult run = FfmpegRuntime.RunFfmpeg(ffArgs, delegate(string line)
                    {
                        if (onProgress != null && probe.DurationSeconds > 0.1)
                        {
                            Match mt = RxTime.Match(line);
                            if (mt.Success)
                            {
                                double h, m, s;
                                double.TryParse(mt.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out h);
                                double.TryParse(mt.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out m);
                                double.TryParse(mt.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out s);
                                double curSec = h * 3600.0 + m * 60.0 + s;
                                double pct = Math.Max(0.0, Math.Min(0.99, curSec / probe.DurationSeconds));
                                onProgress(pct);
                            }
                        }
                    }, ct, 0);

                    if (run.WasCancelled)
                    {
                        res.Success = false;
                        res.ErrorMessage = "Cancelled";
                        return res;
                    }

                    if (run.ExitCode != 0 || !File.Exists(tmpOutPath) || new FileInfo(tmpOutPath).Length == 0)
                    {
                        // If attached cover muxing caused failure on unusual source, retry once without cover
                        if (allowCoverThisAttempt)
                        {
                            allowCoverThisAttempt = false;
                            coverSummary = "Tags only (fallback)";
                            continue;
                        }
                        res.Success = false;
                        res.ErrorMessage = SummarizeFfmpegError(run.StderrText);
                        return res;
                    }

                    long actualLen = new FileInfo(tmpOutPath).Length;
                    if (!currentPlan.IsByteCapped || actualLen <= resolvedTargetBytes)
                    {
                        break;
                    }

                    // Overshoot correction!
                    int minKbps = GetMinCodecBitrate(currentPlan.OutputFormat);
                    if (attempt + 1 < maxAttempts)
                    {
                        double ratio = (double)resolvedTargetBytes / Math.Max(1L, actualLen);
                        int scaledKbps = (int)Math.Floor(currentPlan.BitrateKbps * ratio * 0.90);
                        if (scaledKbps >= currentPlan.BitrateKbps) scaledKbps = currentPlan.BitrateKbps - 8;
                        scaledKbps = Math.Max(minKbps, scaledKbps);

                        if (attempt == maxAttempts - 2 && allowCoverThisAttempt)
                        {
                            // Drop cover art on final tight retry so audio hits cap cleanly
                            allowCoverThisAttempt = false;
                            coverBytes = 0;
                            coverSummary = "Omitted (overshoot fix)";
                        }

                        TargetProfile retryProfile = profile.Clone();
                        retryProfile.CustomBitrateKbps = scaledKbps;
                        retryProfile.Mode = AudioTargetMode.QualityPreset; // force explicit bitrate
                        retryProfile.RateControl = (profile.OutputFormat == OutputAudioFormat.Mp3) ? RateControlMode.Cbr : RateControlMode.Auto;
                        EncodingPlan nextPlan = ComputeEncodingPlan(probe, retryProfile, settings, 0, 0);
                        nextPlan.IsByteCapped = true;
                        nextPlan.TargetMaxBytes = resolvedTargetBytes;
                        nextPlan.BitrateKbps = (profile.OutputFormat == OutputAudioFormat.Mp3) ? SnapLameBitrateDown(scaledKbps) : scaledKbps;
                        if (profile.OutputFormat == OutputAudioFormat.Mp3 && nextPlan.BitrateKbps < 32 && nextPlan.SampleRateHz >= 32000)
                        {
                            nextPlan.SampleRateHz = 16000;
                        }
                        if (profile.OutputFormat == OutputAudioFormat.OggVorbis && nextPlan.BitrateKbps < 48)
                        {
                            nextPlan.Channels = 1;
                            nextPlan.BitrateKbps = Math.Max(24, nextPlan.BitrateKbps);
                            nextPlan.SampleRateHz = Math.Min(nextPlan.SampleRateHz, 22050);
                        }
                        nextPlan.SummaryLabel = BuildPlanSummary(nextPlan);
                        currentPlan = nextPlan;
                    }
                }

                long finalEncodedBytes = new FileInfo(tmpOutPath).Length;

                // Post-encode Anti-Inflation Guard
                if (!isSamplePreview && settings.AntiInflationGuard && !hasCleanupFilters && sameExtension && finalEncodedBytes >= item.OriginalBytes)
                {
                    try { File.Delete(tmpOutPath); } catch { }
                    if (settings.OutputMode == OutputDestinationMode.ReplaceOriginals || settings.SkipIfAlreadyUnderTarget)
                    {
                        res.Success = true;
                        res.Skipped = true;
                        res.SkipReason = "Anti-inflation (already smaller)";
                        res.OutputPath = item.SourcePath;
                        res.OutputBytes = item.OriginalBytes;
                        res.OutputBitrateKbps = probe.BitrateKbps;
                        res.OutputSampleRateHz = probe.SampleRateHz;
                        res.OutputChannels = probe.Channels;
                        res.FormatSummary = "Skipped (Anti-Inflation)";
                        res.CoverArtSummary = coverSummary;
                        return res;
                    }
                    else
                    {
                        File.Copy(item.SourcePath, tmpOutPath, true);
                        finalEncodedBytes = item.OriginalBytes;
                        currentPlan.SummaryLabel = "Copied Original (Anti-Inflation)";
                    }
                }

                bool replaceViaRecycle = !isSamplePreview && settings.OutputMode == OutputDestinationMode.ReplaceOriginals;
                BatchCoordinator.CommitTempFile(tmpOutPath, finalDestPath, item.SourcePath, settings, replaceViaRecycle);

                res.Success = true;
                res.OutputPath = finalDestPath;
                res.OutputBytes = finalEncodedBytes;
                res.OutputBitrateKbps = currentPlan.BitrateKbps;
                res.OutputSampleRateHz = currentPlan.SampleRateHz;
                res.OutputChannels = currentPlan.Channels;
                res.FormatSummary = currentPlan.SummaryLabel;
                res.CoverArtSummary = coverSummary;
                return res;
            }
            catch (OperationCanceledException)
            {
                res.Success = false;
                res.ErrorMessage = "Cancelled";
                return res;
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.ErrorMessage = ex.Message;
                return res;
            }
            finally
            {
                if (File.Exists(tmpOutPath)) { try { File.Delete(tmpOutPath); } catch { } }
                if (Directory.Exists(workTempDir)) { try { Directory.Delete(workTempDir, true); } catch { } }
            }
        }

        private static long EstimateOriginalCoverBytes(string sourcePath, string tempDir, CancellationToken ct)
        {
            string probeImg = Path.Combine(tempDir, "origcov_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".bin");
            try
            {
                string args = string.Format("-y -hide_banner -loglevel error -i \"{0}\" -an -c:v copy -vframes 1 -f rawvideo \"{1}\"", sourcePath, probeImg);
                FfmpegRunResult r = FfmpegRuntime.RunFfmpeg(args, null, ct, 10000);
                if (r.ExitCode == 0 && File.Exists(probeImg))
                {
                    return new FileInfo(probeImg).Length;
                }
            }
            catch { }
            finally
            {
                if (File.Exists(probeImg)) { try { File.Delete(probeImg); } catch { } }
            }
            return 0;
        }

        public static string BuildFfmpegEncodeArgs(
            string sourcePath,
            string destPath,
            EncodingPlan plan,
            MetadataPolicy metadataPolicy,
            string externalCoverJpgPath,
            bool copyOriginalCoverStream,
            string afChain,
            double seekStartSeconds,
            double clipDurationSeconds)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("-y -hide_banner -loglevel info");

            if (seekStartSeconds > 0.01)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, " -ss {0:0.###}", seekStartSeconds);
            }
            sb.AppendFormat(" -i \"{0}\"", sourcePath);

            bool attachExternalCover = !string.IsNullOrEmpty(externalCoverJpgPath) && File.Exists(externalCoverJpgPath);
            if (attachExternalCover)
            {
                sb.AppendFormat(" -i \"{0}\"", externalCoverJpgPath);
            }

            if (clipDurationSeconds > 0.05)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, " -t {0:0.###}", clipDurationSeconds);
            }

            // Stream mapping
            if (attachExternalCover)
            {
                sb.Append(" -map 0:a:0 -map 1:v:0 -c:v copy -disposition:v:0 attached_pic");
            }
            else if (copyOriginalCoverStream)
            {
                sb.Append(" -map 0:a:0 -map 0:v:0 -c:v copy -disposition:v:0 attached_pic");
            }
            else
            {
                sb.Append(" -map 0:a:0 -vn");
            }

            // Metadata
            if (metadataPolicy == MetadataPolicy.StripAll)
            {
                sb.Append(" -map_metadata -1");
            }
            else
            {
                sb.Append(" -map_metadata 0");
            }

            // Audio filter chain
            if (!string.IsNullOrEmpty(afChain))
            {
                sb.AppendFormat(" -af \"{0}\"", afChain);
            }

            // Sample rate and channels
            if (plan.SampleRateHz > 0)
            {
                sb.AppendFormat(" -ar {0}", plan.SampleRateHz);
            }
            if (plan.Channels > 0)
            {
                sb.AppendFormat(" -ac {0}", plan.Channels);
            }

            // Codec & bitrate/quality flags
            sb.AppendFormat(" -c:a {0}", plan.CodecName);

            if (plan.OutputFormat == OutputAudioFormat.Mp3)
            {
                if (plan.UseVbrQuality)
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture, " -q:a {0:0}", plan.VbrQualityValue);
                }
                else
                {
                    sb.AppendFormat(" -b:a {0}k", plan.BitrateKbps);
                    if (plan.UseAbr) sb.Append(" -abr 1");
                }
                sb.Append(" -id3v2_version 3 -write_xing 1");
            }
            else if (plan.OutputFormat == OutputAudioFormat.Opus)
            {
                sb.AppendFormat(" -b:a {0}k", plan.BitrateKbps);
                sb.Append(plan.IsByteCapped ? " -vbr constrained" : " -vbr on");
            }
            else if (plan.OutputFormat == OutputAudioFormat.M4aAac)
            {
                sb.AppendFormat(" -b:a {0}k -movflags +faststart", plan.BitrateKbps);
            }
            else if (plan.OutputFormat == OutputAudioFormat.OggVorbis)
            {
                if (plan.UseVbrQuality)
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture, " -q:a {0:0.#}", plan.VbrQualityValue);
                }
                else
                {
                    sb.AppendFormat(" -b:a {0}k", plan.BitrateKbps);
                }
            }

            sb.AppendFormat(" \"{0}\"", destPath);
            return sb.ToString();
        }

        public static void BuildAbPreviewClips(
            QueueItem item,
            AudioProbeInfo probe,
            EncodingPlan plan,
            BatchSettings settings,
            string tempDir,
            CancellationToken ct,
            out string beforeWavPath,
            out string afterWavPath,
            out string compressedClipPath,
            out double clipStartSec,
            out double clipDurSec,
            out float[] beforePeaks,
            out float[] afterPeaks)
        {
            double totalDur = Math.Max(0.5, probe.DurationSeconds > 0 ? probe.DurationSeconds : 10.0);
            if (totalDur <= 30.0)
            {
                clipStartSec = 0.0;
                clipDurSec = totalDur;
            }
            else
            {
                clipStartSec = Math.Min(15.0, totalDur * 0.20);
                clipDurSec = Math.Min(20.0, totalDur - clipStartSec);
            }

            beforeWavPath = Path.Combine(tempDir, "before_play.wav");
            compressedClipPath = Path.Combine(tempDir, "after_clip" + plan.OutputExtension);
            afterWavPath = Path.Combine(tempDir, "after_play.wav");

            // 1. Decode Original slice to 44.1kHz stereo 16-bit PCM WAV for universal WPF playback
            string beforeArgs = string.Format(
                CultureInfo.InvariantCulture,
                "-y -hide_banner -loglevel error -ss {0:0.###} -i \"{1}\" -t {2:0.###} -vn -map_metadata -1 -c:a pcm_s16le -ar 44100 -ac 2 \"{3}\"",
                clipStartSec, item.SourcePath, clipDurSec, beforeWavPath);
            FfmpegRunResult r1 = FfmpegRuntime.RunFfmpeg(beforeArgs, null, ct, 30000);
            if (r1.ExitCode != 0 || !File.Exists(beforeWavPath))
            {
                throw new InvalidOperationException("Failed to extract original preview clip: " + SummarizeFfmpegError(r1.StderrText));
            }

            // 2. Encode slice with the exact target plan & filters
            string afChain = BuildAudioFilterChain(settings, clipDurSec);
            string encArgs = BuildFfmpegEncodeArgs(
                item.SourcePath,
                compressedClipPath,
                plan,
                MetadataPolicy.StripAll,
                null,
                false,
                afChain,
                clipStartSec,
                clipDurSec);
            FfmpegRunResult r2 = FfmpegRuntime.RunFfmpeg(encArgs, null, ct, 45000);
            if (r2.ExitCode != 0 || !File.Exists(compressedClipPath))
            {
                throw new InvalidOperationException("Failed to encode compressed preview clip: " + SummarizeFfmpegError(r2.StderrText));
            }

            // 3. Decode compressed clip back to PCM WAV so WPF MediaPlayer plays MP3/Opus/M4A/OGG reliably with exact codec sound
            string afterDecodeArgs = string.Format(
                "-y -hide_banner -loglevel error -i \"{0}\" -vn -map_metadata -1 -c:a pcm_s16le -ar 44100 -ac 2 \"{1}\"",
                compressedClipPath, afterWavPath);
            FfmpegRunResult r3 = FfmpegRuntime.RunFfmpeg(afterDecodeArgs, null, ct, 30000);
            if (r3.ExitCode != 0 || !File.Exists(afterWavPath))
            {
                throw new InvalidOperationException("Failed to prepare compressed playback WAV: " + SummarizeFfmpegError(r3.StderrText));
            }

            beforePeaks = ReadWavWaveformPeaks(beforeWavPath, 140);
            afterPeaks = ReadWavWaveformPeaks(afterWavPath, 140);
        }

        public static float[] ReadWavWaveformPeaks(string wavPath, int barCount)
        {
            float[] peaks = new float[barCount];
            try
            {
                byte[] bytes = File.ReadAllBytes(wavPath);
                if (bytes.Length < 44) return peaks;

                // Locate "data" chunk cleanly even if extra chunks precede it
                int dataOffset = 12;
                int dataLen = 0;
                while (dataOffset + 8 <= bytes.Length)
                {
                    string chunkId = Encoding.ASCII.GetString(bytes, dataOffset, 4);
                    int chunkSize = BitConverter.ToInt32(bytes, dataOffset + 4);
                    dataOffset += 8;
                    if (chunkId == "data")
                    {
                        dataLen = Math.Min(chunkSize, bytes.Length - dataOffset);
                        break;
                    }
                    if (chunkSize < 0) break;
                    dataOffset += chunkSize + (chunkSize % 2);
                }

                if (dataLen <= 4) return peaks;
                int totalSamples = dataLen / 2;
                int samplesPerBar = Math.Max(1, totalSamples / barCount);

                for (int b = 0; b < barCount; b++)
                {
                    int startSample = b * samplesPerBar;
                    int endSample = Math.Min(totalSamples, startSample + samplesPerBar);
                    int step = Math.Max(1, (endSample - startSample) / 128);
                    float maxAbs = 0f;
                    for (int s = startSample; s < endSample; s += step)
                    {
                        int byteIdx = dataOffset + s * 2;
                        if (byteIdx + 1 >= bytes.Length) break;
                        short sample = BitConverter.ToInt16(bytes, byteIdx);
                        float amp = Math.Abs(sample / 32768f);
                        if (amp > maxAbs) maxAbs = amp;
                    }
                    peaks[b] = maxAbs;
                }
            }
            catch { }
            return peaks;
        }

        private static string SummarizeFfmpegError(string stderr)
        {
            if (string.IsNullOrWhiteSpace(stderr)) return "FFmpeg failed with non-zero exit code.";
            string[] lines = stderr.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> tail = new List<string>();
            int start = Math.Max(0, lines.Length - 3);
            for (int i = start; i < lines.Length; i++) tail.Add(lines[i].Trim());
            return string.Join(" | ", tail.ToArray());
        }
    }
}

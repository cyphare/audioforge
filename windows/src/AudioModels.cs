using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;

namespace AudioForge
{
    public enum SourceMediaKind
    {
        Mp3,
        OtherAudio,
        VideoExtract
    }

    public enum OutputAudioFormat
    {
        Mp3,
        Opus,
        M4aAac,
        OggVorbis
    }

    public enum AudioTargetMode
    {
        Percentage,
        PerFileMaxSize,
        TotalBatchBudget,
        QualityPreset
    }

    public enum AudioQualityPreset
    {
        Studio256,
        High192,
        Balanced128,
        Compact64,
        Voice32Mono,
        UltraVoice24Mono
    }

    public enum RateControlMode
    {
        Auto,
        Cbr,
        Vbr
    }

    public enum MetadataPolicy
    {
        SmartShrink,
        KeepOriginal,
        StripAll
    }

    public enum OutputDestinationMode
    {
        SeparateFolder,
        NextToOriginals,
        ReplaceOriginals
    }

    public enum ItemStatus
    {
        Queued,
        Processing,
        Done,
        Skipped,
        Failed,
        Cancelled
    }

    public sealed class TargetProfile : INotifyPropertyChanged
    {
        private bool _isEnabled;
        private string _name;

        public string Id { get; set; }
        public string FolderSlug { get; set; }
        public OutputAudioFormat OutputFormat { get; set; }
        public AudioTargetMode Mode { get; set; }
        public int TargetPercentage { get; set; }
        public long PerFileMaxBytes { get; set; }
        public long TotalBatchBudgetBytes { get; set; }
        public AudioQualityPreset QualityPreset { get; set; }
        public RateControlMode RateControl { get; set; }
        public int CustomBitrateKbps { get; set; }
        public int SampleRateHz { get; set; }
        public int Channels { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;

        public bool IsEnabled
        {
            get { return _isEnabled; }
            set
            {
                if (_isEnabled != value)
                {
                    _isEnabled = value;
                    Notify("IsEnabled");
                }
            }
        }

        public string Name
        {
            get { return _name; }
            set
            {
                if (_name != value)
                {
                    _name = value;
                    Notify("Name");
                }
            }
        }

        public string SummaryText
        {
            get
            {
                string fmt = FormatExtensionLabel(OutputFormat);
                if (Mode == AudioTargetMode.Percentage)
                {
                    return string.Format("{0} \u2022 {1}% size", fmt, TargetPercentage);
                }
                if (Mode == AudioTargetMode.PerFileMaxSize)
                {
                    return string.Format("{0} \u2022 \u2264 {1}", fmt, QueueItem.FormatBytes(PerFileMaxBytes));
                }
                if (Mode == AudioTargetMode.TotalBatchBudget)
                {
                    return string.Format("{0} \u2022 Batch {1}", fmt, QueueItem.FormatBytes(TotalBatchBudgetBytes));
                }
                if (CustomBitrateKbps > 0)
                {
                    return string.Format("{0} \u2022 {1} kbps{2}", fmt, CustomBitrateKbps, Channels == 1 ? " Mono" : string.Empty);
                }
                return string.Format("{0} \u2022 {1}", fmt, PresetShortLabel(QualityPreset));
            }
        }

        public TargetProfile()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            _name = "Balanced 128k MP3";
            FolderSlug = "Balanced_128k_MP3";
            _isEnabled = false;
            OutputFormat = OutputAudioFormat.Mp3;
            Mode = AudioTargetMode.QualityPreset;
            TargetPercentage = 50;
            PerFileMaxBytes = 2L * 1024L * 1024L;
            TotalBatchBudgetBytes = 50L * 1024L * 1024L;
            QualityPreset = AudioQualityPreset.Balanced128;
            RateControl = RateControlMode.Auto;
            CustomBitrateKbps = 0;
            SampleRateHz = 0;
            Channels = 0;
        }

        public TargetProfile Clone()
        {
            TargetProfile c = new TargetProfile();
            c.Id = Id;
            c.Name = Name;
            c.FolderSlug = FolderSlug;
            c.IsEnabled = IsEnabled;
            c.OutputFormat = OutputFormat;
            c.Mode = Mode;
            c.TargetPercentage = TargetPercentage;
            c.PerFileMaxBytes = PerFileMaxBytes;
            c.TotalBatchBudgetBytes = TotalBatchBudgetBytes;
            c.QualityPreset = QualityPreset;
            c.RateControl = RateControl;
            c.CustomBitrateKbps = CustomBitrateKbps;
            c.SampleRateHz = SampleRateHz;
            c.Channels = Channels;
            return c;
        }

        public static List<TargetProfile> CreateDefaultFanOutProfiles()
        {
            List<TargetProfile> list = new List<TargetProfile>();

            TargetProfile p1 = new TargetProfile();
            p1.Name = "Music 192k MP3";
            p1.FolderSlug = "Music_192k_MP3";
            p1.IsEnabled = true;
            p1.OutputFormat = OutputAudioFormat.Mp3;
            p1.Mode = AudioTargetMode.QualityPreset;
            p1.QualityPreset = AudioQualityPreset.High192;
            list.Add(p1);

            TargetProfile p2 = new TargetProfile();
            p2.Name = "Standard 128k MP3";
            p2.FolderSlug = "Standard_128k_MP3";
            p2.IsEnabled = false;
            p2.OutputFormat = OutputAudioFormat.Mp3;
            p2.Mode = AudioTargetMode.QualityPreset;
            p2.QualityPreset = AudioQualityPreset.Balanced128;
            list.Add(p2);

            TargetProfile p3 = new TargetProfile();
            p3.Name = "Compact 64k MP3";
            p3.FolderSlug = "Compact_64k_MP3";
            p3.IsEnabled = false;
            p3.OutputFormat = OutputAudioFormat.Mp3;
            p3.Mode = AudioTargetMode.QualityPreset;
            p3.QualityPreset = AudioQualityPreset.Compact64;
            list.Add(p3);

            TargetProfile p4 = new TargetProfile();
            p4.Name = "Voice 32k Mono MP3";
            p4.FolderSlug = "Voice_32k_Mono_MP3";
            p4.IsEnabled = true;
            p4.OutputFormat = OutputAudioFormat.Mp3;
            p4.Mode = AudioTargetMode.QualityPreset;
            p4.QualityPreset = AudioQualityPreset.Voice32Mono;
            p4.Channels = 1;
            list.Add(p4);

            TargetProfile p5 = new TargetProfile();
            p5.Name = "UltraVoice 24k Opus";
            p5.FolderSlug = "UltraVoice_24k_Opus";
            p5.IsEnabled = false;
            p5.OutputFormat = OutputAudioFormat.Opus;
            p5.Mode = AudioTargetMode.QualityPreset;
            p5.QualityPreset = AudioQualityPreset.UltraVoice24Mono;
            p5.Channels = 1;
            list.Add(p5);

            TargetProfile p6 = new TargetProfile();
            p6.Name = "Discord <= 10MB MP3";
            p6.FolderSlug = "Discord_10MB_MP3";
            p6.IsEnabled = false;
            p6.OutputFormat = OutputAudioFormat.Mp3;
            p6.Mode = AudioTargetMode.PerFileMaxSize;
            p6.PerFileMaxBytes = 9800000L;
            list.Add(p6);

            return list;
        }

        public static string SanitizeFolderSlug(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Target";
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = name.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char ch = chars[i];
                if (ch == ' ' || ch == '/' || ch == '\\' || ch == ':' || ch == '<' || ch == '>' || ch == '=' || ch == '.')
                {
                    chars[i] = '_';
                }
                else
                {
                    for (int j = 0; j < invalid.Length; j++)
                    {
                        if (ch == invalid[j]) { chars[i] = '_'; break; }
                    }
                }
            }
            string s = new string(chars);
            while (s.IndexOf("__", StringComparison.Ordinal) >= 0) s = s.Replace("__", "_");
            s = s.Trim('_');
            return string.IsNullOrEmpty(s) ? "Target" : s;
        }

        public static string FormatExtensionLabel(OutputAudioFormat fmt)
        {
            if (fmt == OutputAudioFormat.Opus) return "OPUS";
            if (fmt == OutputAudioFormat.M4aAac) return "M4A";
            if (fmt == OutputAudioFormat.OggVorbis) return "OGG";
            return "MP3";
        }

        public static string FormatFileExtension(OutputAudioFormat fmt)
        {
            if (fmt == OutputAudioFormat.Opus) return ".opus";
            if (fmt == OutputAudioFormat.M4aAac) return ".m4a";
            if (fmt == OutputAudioFormat.OggVorbis) return ".ogg";
            return ".mp3";
        }

        public static string PresetShortLabel(AudioQualityPreset preset)
        {
            if (preset == AudioQualityPreset.Studio256) return "Studio 256k";
            if (preset == AudioQualityPreset.High192) return "High 192k";
            if (preset == AudioQualityPreset.Balanced128) return "Balanced 128k";
            if (preset == AudioQualityPreset.Compact64) return "Compact 64k";
            if (preset == AudioQualityPreset.Voice32Mono) return "Voice 32k Mono";
            return "Ultra 24k Mono";
        }

        private void Notify(string prop)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(prop));
        }
    }

    public sealed class BatchSettings
    {
        public OutputAudioFormat OutputFormat { get; set; }
        public AudioTargetMode Mode { get; set; }
        public int TargetPercentage { get; set; }
        public long PerFileMaxBytes { get; set; }
        public long TotalBatchBudgetBytes { get; set; }
        public AudioQualityPreset QualityPreset { get; set; }

        public bool EnableMultiTargetFanOut { get; set; }
        public List<TargetProfile> FanOutProfiles { get; set; }

        public RateControlMode RateControl { get; set; }
        public int CustomBitrateKbps { get; set; }
        public int SampleRateHz { get; set; }
        public int Channels { get; set; }

        public bool EnableSmartLowBitrate { get; set; }
        public bool AntiInflationGuard { get; set; }
        public bool SkipIfAlreadyUnderTarget { get; set; }

        public MetadataPolicy MetadataPolicy { get; set; }
        public bool TrimSilence { get; set; }
        public bool LoudnessNormalize { get; set; }

        public bool PreserveTimestamps { get; set; }
        public bool EnableCrashSafeResume { get; set; }

        public OutputDestinationMode OutputMode { get; set; }
        public string OutputRootFolder { get; set; }

        public BatchSettings()
        {
            OutputFormat = OutputAudioFormat.Mp3;
            Mode = AudioTargetMode.Percentage;
            TargetPercentage = 50;
            PerFileMaxBytes = 2L * 1024L * 1024L;
            TotalBatchBudgetBytes = 50L * 1024L * 1024L;
            QualityPreset = AudioQualityPreset.Balanced128;

            EnableMultiTargetFanOut = false;
            FanOutProfiles = TargetProfile.CreateDefaultFanOutProfiles();

            RateControl = RateControlMode.Auto;
            CustomBitrateKbps = 0;
            SampleRateHz = 0;
            Channels = 0;

            EnableSmartLowBitrate = true;
            AntiInflationGuard = true;
            SkipIfAlreadyUnderTarget = true;

            MetadataPolicy = MetadataPolicy.SmartShrink;
            TrimSilence = false;
            LoudnessNormalize = false;

            PreserveTimestamps = true;
            EnableCrashSafeResume = true;

            OutputMode = OutputDestinationMode.SeparateFolder;
            OutputRootFolder = string.Empty;
        }

        public TargetProfile BuildPrimaryProfile()
        {
            TargetProfile p = new TargetProfile();
            p.Id = "primary";
            p.IsEnabled = true;
            p.OutputFormat = OutputFormat;
            p.Mode = Mode;
            p.TargetPercentage = TargetPercentage;
            p.PerFileMaxBytes = PerFileMaxBytes;
            p.TotalBatchBudgetBytes = TotalBatchBudgetBytes;
            p.QualityPreset = QualityPreset;
            p.RateControl = RateControl;
            p.CustomBitrateKbps = CustomBitrateKbps;
            p.SampleRateHz = SampleRateHz;
            p.Channels = Channels;
            p.Name = p.SummaryText;
            p.FolderSlug = TargetProfile.SanitizeFolderSlug(p.Name);
            return p;
        }

        public List<TargetProfile> GetActiveProfiles()
        {
            List<TargetProfile> active = new List<TargetProfile>();
            if (EnableMultiTargetFanOut && FanOutProfiles != null)
            {
                for (int i = 0; i < FanOutProfiles.Count; i++)
                {
                    if (FanOutProfiles[i].IsEnabled)
                    {
                        active.Add(FanOutProfiles[i].Clone());
                    }
                }
            }
            if (active.Count == 0)
            {
                active.Add(BuildPrimaryProfile());
            }
            return active;
        }

        public BatchSettings Clone()
        {
            BatchSettings c = new BatchSettings();
            c.OutputFormat = OutputFormat;
            c.Mode = Mode;
            c.TargetPercentage = TargetPercentage;
            c.PerFileMaxBytes = PerFileMaxBytes;
            c.TotalBatchBudgetBytes = TotalBatchBudgetBytes;
            c.QualityPreset = QualityPreset;
            c.EnableMultiTargetFanOut = EnableMultiTargetFanOut;
            c.FanOutProfiles = new List<TargetProfile>();
            if (FanOutProfiles != null)
            {
                for (int i = 0; i < FanOutProfiles.Count; i++)
                {
                    c.FanOutProfiles.Add(FanOutProfiles[i].Clone());
                }
            }
            c.RateControl = RateControl;
            c.CustomBitrateKbps = CustomBitrateKbps;
            c.SampleRateHz = SampleRateHz;
            c.Channels = Channels;
            c.EnableSmartLowBitrate = EnableSmartLowBitrate;
            c.AntiInflationGuard = AntiInflationGuard;
            c.SkipIfAlreadyUnderTarget = SkipIfAlreadyUnderTarget;
            c.MetadataPolicy = MetadataPolicy;
            c.TrimSilence = TrimSilence;
            c.LoudnessNormalize = LoudnessNormalize;
            c.PreserveTimestamps = PreserveTimestamps;
            c.EnableCrashSafeResume = EnableCrashSafeResume;
            c.OutputMode = OutputMode;
            c.OutputRootFolder = OutputRootFolder;
            return c;
        }
    }

    public sealed class AudioProbeInfo
    {
        public double DurationSeconds { get; set; }
        public string AudioCodec { get; set; }
        public int SampleRateHz { get; set; }
        public int Channels { get; set; }
        public int BitrateKbps { get; set; }
        public bool HasAudioStream { get; set; }
        public bool HasAttachedCoverArt { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Album { get; set; }

        public AudioProbeInfo()
        {
            AudioCodec = "unknown";
            SampleRateHz = 44100;
            Channels = 2;
            Title = string.Empty;
            Artist = string.Empty;
            Album = string.Empty;
        }
    }

    public sealed class EncodingPlan
    {
        public OutputAudioFormat OutputFormat { get; set; }
        public string CodecName { get; set; }
        public string OutputExtension { get; set; }
        public bool UseVbrQuality { get; set; }
        public double VbrQualityValue { get; set; }
        public bool UseAbr { get; set; }
        public int BitrateKbps { get; set; }
        public int SampleRateHz { get; set; }
        public int Channels { get; set; }
        public long TargetMaxBytes { get; set; }
        public bool IsByteCapped { get; set; }
        public bool SmartMonoApplied { get; set; }
        public string SummaryLabel { get; set; }
    }

    public sealed class ProcessResult
    {
        public bool Success { get; set; }
        public bool Skipped { get; set; }
        public string SkipReason { get; set; }
        public string SourcePath { get; set; }
        public string OutputPath { get; set; }
        public long OriginalBytes { get; set; }
        public long OutputBytes { get; set; }
        public double DurationSeconds { get; set; }
        public int OutputBitrateKbps { get; set; }
        public int OutputSampleRateHz { get; set; }
        public int OutputChannels { get; set; }
        public string OutputExtension { get; set; }
        public string FormatSummary { get; set; }
        public string CoverArtSummary { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class SamplePreviewReport
    {
        public QueueItem SourceItem { get; set; }
        public AudioProbeInfo Probe { get; set; }
        public EncodingPlan Plan { get; set; }
        public ProcessResult Result { get; set; }
        public string TempDir { get; set; }
        public string BeforeWavPath { get; set; }
        public string AfterWavPath { get; set; }
        public string CompressedClipPath { get; set; }
        public double ClipStartSeconds { get; set; }
        public double ClipDurationSeconds { get; set; }
        public float[] BeforePeaks { get; set; }
        public float[] AfterPeaks { get; set; }
        public double ElapsedSeconds { get; set; }
        public long ProjectedTrackOutputBytes { get; set; }
        public long ProjectedBatchOutputBytes { get; set; }
        public double ProjectedBatchSeconds { get; set; }
        public int TotalBatchCount { get; set; }
        public long TotalBatchOriginalBytes { get; set; }
        public int ActiveProfileCount { get; set; }
    }

    public sealed class BatchRunSummary
    {
        public int TotalJobs { get; set; }
        public int SucceededCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public int CancelledCount { get; set; }
        public long TotalOriginalBytes { get; set; }
        public long TotalOutputBytes { get; set; }
        public double ElapsedSeconds { get; set; }
    }

    public sealed class QueueItem : INotifyPropertyChanged
    {
        private ItemStatus _status;
        private string _statusText;
        private double _progressPct;
        private string _durationText;
        private string _outputSummary;
        private string _outputSizeText;
        private string _savingsText;
        private Brush _statusBrush;
        private Brush _savingsBrush;
        private string _targetText;

        public string SourcePath { get; private set; }
        public string RootBaseDir { get; private set; }
        public string RelativeFolder { get; private set; }
        public string FileName { get; private set; }
        public string DisplayLocation { get; private set; }
        public SourceMediaKind Kind { get; private set; }
        public string KindBadge { get; private set; }
        public Brush KindBrush { get; private set; }
        public long OriginalBytes { get; private set; }
        public string OriginalSizeText { get; private set; }
        public long LastWriteUtcTicks { get; private set; }
        public double ProbedDurationSeconds { get; set; }

        public string OutputPath { get; set; }
        public long OutputBytes { get; set; }
        public string ErrorMessage { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;

        public QueueItem(string sourcePath, string rootBaseDir, string relativeFolder, SourceMediaKind kind, long sizeBytes, long lastWriteUtcTicks)
        {
            SourcePath = sourcePath;
            RootBaseDir = rootBaseDir ?? string.Empty;
            RelativeFolder = relativeFolder ?? string.Empty;
            FileName = Path.GetFileName(sourcePath);
            DisplayLocation = string.IsNullOrEmpty(RelativeFolder) ? FileName : (RelativeFolder + "\\" + FileName);
            Kind = kind;
            if (kind == SourceMediaKind.Mp3)
            {
                KindBadge = "MP3";
                KindBrush = Theme.Primary;
            }
            else if (kind == SourceMediaKind.OtherAudio)
            {
                KindBadge = Path.GetExtension(sourcePath).TrimStart('.').ToUpperInvariant();
                if (string.IsNullOrEmpty(KindBadge)) KindBadge = "AUDIO";
                KindBrush = Theme.Success;
            }
            else
            {
                KindBadge = "VID\u2192AUD";
                KindBrush = Theme.Purple;
            }

            OriginalBytes = sizeBytes;
            OriginalSizeText = FormatBytes(sizeBytes);
            LastWriteUtcTicks = lastWriteUtcTicks;

            _status = ItemStatus.Queued;
            _statusText = "Queued";
            _statusBrush = Theme.TextMuted;
            _durationText = "\u2014";
            _outputSummary = "\u2014";
            _outputSizeText = "\u2014";
            _savingsText = "\u2014";
            _savingsBrush = Theme.TextMuted;
            _targetText = "Auto";
        }

        public ItemStatus Status
        {
            get { return _status; }
            set { if (_status != value) { _status = value; Notify("Status"); } }
        }

        public string StatusText
        {
            get { return _statusText; }
            set { if (_statusText != value) { _statusText = value; Notify("StatusText"); } }
        }

        public double ProgressPct
        {
            get { return _progressPct; }
            set { if (Math.Abs(_progressPct - value) > 0.005) { _progressPct = value; Notify("ProgressPct"); } }
        }

        public string DurationText
        {
            get { return _durationText; }
            set { if (_durationText != value) { _durationText = value; Notify("DurationText"); } }
        }

        public string TargetText
        {
            get { return _targetText; }
            set { if (_targetText != value) { _targetText = value; Notify("TargetText"); } }
        }

        public string OutputSummary
        {
            get { return _outputSummary; }
            set { if (_outputSummary != value) { _outputSummary = value; Notify("OutputSummary"); } }
        }

        public string OutputSizeText
        {
            get { return _outputSizeText; }
            set { if (_outputSizeText != value) { _outputSizeText = value; Notify("OutputSizeText"); } }
        }

        public string SavingsText
        {
            get { return _savingsText; }
            set { if (_savingsText != value) { _savingsText = value; Notify("SavingsText"); } }
        }

        public Brush StatusBrush
        {
            get { return _statusBrush; }
            set { if (_statusBrush != value) { _statusBrush = value; Notify("StatusBrush"); } }
        }

        public Brush SavingsBrush
        {
            get { return _savingsBrush; }
            set { if (_savingsBrush != value) { _savingsBrush = value; Notify("SavingsBrush"); } }
        }

        public void ResetForRun()
        {
            Status = ItemStatus.Queued;
            StatusText = "Queued";
            StatusBrush = Theme.TextMuted;
            ProgressPct = 0.0;
            OutputSummary = "\u2014";
            OutputSizeText = "\u2014";
            SavingsText = "\u2014";
            SavingsBrush = Theme.TextMuted;
            OutputPath = null;
            OutputBytes = 0;
            ErrorMessage = null;
        }

        private void Notify(string prop)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(prop));
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:0.#} KB", bytes / 1024.0);
            if (bytes < 1024L * 1024L * 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:0.##} MB", bytes / (1024.0 * 1024.0));
            return string.Format(CultureInfo.InvariantCulture, "{0:0.##} GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }

        public static string FormatDuration(double sec)
        {
            if (sec <= 0.01) return "\u2014";
            int total = (int)Math.Round(sec);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", h, m, s);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", m, s);
        }
    }
}

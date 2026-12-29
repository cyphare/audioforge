using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualBasic.FileIO;

namespace AudioForge
{
    internal sealed class ResumeEntry
    {
        public string SourcePath;
        public string ProfileSlug;
        public long SourceBytes;
        public long LastWriteUtcTicks;
        public string OutputPath;
        public long OutputBytes;
        public string FormatSummary;
    }

    public static class BatchCoordinator
    {
        private static readonly object _reserveLock = new object();
        private static HashSet<string> _reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private sealed class BatchBudgetTracker
        {
            private readonly object _lock = new object();
            private long _remainingOrigBytes;
            private long _remainingBudgetBytes;

            public BatchBudgetTracker(long totalOrigBytes, long totalBudgetBytes)
            {
                _remainingOrigBytes = Math.Max(1L, totalOrigBytes);
                _remainingBudgetBytes = Math.Max(4096L, (long)(totalBudgetBytes * 0.97));
            }

            public long ClaimBudget(long itemOrigBytes)
            {
                lock (_lock)
                {
                    if (_remainingOrigBytes <= 0) return Math.Max(4096L, _remainingBudgetBytes);
                    double share = (double)itemOrigBytes / (double)_remainingOrigBytes;
                    if (share > 1.0) share = 1.0;
                    long alloc = Math.Max(4096L, (long)(_remainingBudgetBytes * share));
                    _remainingOrigBytes = Math.Max(0L, _remainingOrigBytes - itemOrigBytes);
                    _remainingBudgetBytes = Math.Max(4096L, _remainingBudgetBytes - alloc);
                    return alloc;
                }
            }

            public void ReconcileActual(long claimedBudget, long actualOutputBytes)
            {
                lock (_lock)
                {
                    long delta = claimedBudget - actualOutputBytes;
                    _remainingBudgetBytes = Math.Max(4096L, _remainingBudgetBytes + delta);
                }
            }
        }

        public static List<QueueItem> ScanInputs(string[] droppedPaths, HashSet<string> existingPaths, Action<int> onScanProgress, CancellationToken ct)
        {
            List<QueueItem> discovered = new List<QueueItem>();
            if (droppedPaths == null || droppedPaths.Length == 0) return discovered;

            for (int i = 0; i < droppedPaths.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                string p = droppedPaths[i];
                if (string.IsNullOrWhiteSpace(p)) continue;

                try
                {
                    if (File.Exists(p))
                    {
                        QueueItem item = TryCreateQueueItem(p, Path.GetDirectoryName(p), string.Empty, existingPaths);
                        if (item != null)
                        {
                            discovered.Add(item);
                            if (onScanProgress != null && (discovered.Count % 100 == 0)) onScanProgress(discovered.Count);
                        }
                    }
                    else if (Directory.Exists(p))
                    {
                        string rootDir = Path.GetFullPath(p).TrimEnd('\\', '/');
                        Stack<string> dirs = new Stack<string>();
                        dirs.Push(rootDir);

                        while (dirs.Count > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            string curDir = dirs.Pop();

                            string[] subDirs = null;
                            try { subDirs = Directory.GetDirectories(curDir); } catch { }
                            if (subDirs != null)
                            {
                                for (int d = subDirs.Length - 1; d >= 0; d--)
                                {
                                    dirs.Push(subDirs[d]);
                                }
                            }

                            string[] files = null;
                            try { files = Directory.GetFiles(curDir); } catch { }
                            if (files == null) continue;

                            string relFolder = ComputeRelativePath(rootDir, curDir);
                            for (int f = 0; f < files.Length; f++)
                            {
                                QueueItem item = TryCreateQueueItem(files[f], rootDir, relFolder, existingPaths);
                                if (item != null)
                                {
                                    discovered.Add(item);
                                    if (onScanProgress != null && (discovered.Count % 100 == 0)) onScanProgress(discovered.Count);
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            if (onScanProgress != null) onScanProgress(discovered.Count);
            return discovered;
        }

        private static QueueItem TryCreateQueueItem(string filePath, string rootBaseDir, string relFolder, HashSet<string> existingPaths)
        {
            string full;
            try { full = Path.GetFullPath(filePath); } catch { return null; }

            string fileName = Path.GetFileName(full);
            if (fileName.IndexOf(".audioforge.", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            if (string.Equals(fileName, ".audioforge-resume.tsv", StringComparison.OrdinalIgnoreCase)) return null;

            string ext = Path.GetExtension(full);
            if (!AudioProcessor.IsSupportedExtension(ext)) return null;

            if (existingPaths != null)
            {
                if (existingPaths.Contains(full)) return null;
                existingPaths.Add(full);
            }

            try
            {
                FileInfo fi = new FileInfo(full);
                if (!fi.Exists || fi.Length <= 0) return null;
                SourceMediaKind kind = AudioProcessor.ClassifyExtension(ext);
                return new QueueItem(full, rootBaseDir, relFolder, kind, fi.Length, fi.LastWriteTimeUtc.Ticks);
            }
            catch
            {
                return null;
            }
        }

        public static string ComputeRelativePath(string rootDir, string childDir)
        {
            if (string.IsNullOrEmpty(rootDir) || string.IsNullOrEmpty(childDir)) return string.Empty;
            string r = rootDir.TrimEnd('\\', '/');
            string c = childDir.TrimEnd('\\', '/');
            if (string.Equals(r, c, StringComparison.OrdinalIgnoreCase)) return string.Empty;
            if (c.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return c.Substring(r.Length + 1);
            }
            return string.Empty;
        }

        public static string ResolveOutputDirectory(QueueItem item, BatchSettings settings, string fanOutProfileSlug)
        {
            string resolved;
            bool forceSeparate = !string.IsNullOrEmpty(fanOutProfileSlug);
            if (settings.OutputMode == OutputDestinationMode.SeparateFolder || forceSeparate)
            {
                string rootOut = settings.OutputRootFolder;
                if (string.IsNullOrWhiteSpace(rootOut))
                {
                    string fallbackBase = !string.IsNullOrEmpty(item.RootBaseDir)
                        ? item.RootBaseDir
                        : Path.GetDirectoryName(item.SourcePath);
                    rootOut = fallbackBase.TrimEnd('\\', '/') + "_AudioForge";
                }
                if (forceSeparate)
                {
                    rootOut = Path.Combine(rootOut, fanOutProfileSlug);
                }
                resolved = string.IsNullOrEmpty(item.RelativeFolder)
                    ? rootOut
                    : Path.Combine(rootOut, item.RelativeFolder);
            }
            else
            {
                resolved = Path.GetDirectoryName(item.SourcePath);
            }
            try { if (!string.IsNullOrEmpty(resolved)) resolved = Path.GetFullPath(resolved); } catch { }
            return resolved;
        }

        public static string ResolveFinalOutputPath(
            string sourcePath,
            string resolvedOutputDir,
            string baseNameNoExt,
            string targetExt,
            BatchSettings settings,
            bool isSamplePreview)
        {
            if (isSamplePreview)
            {
                return Path.Combine(resolvedOutputDir, baseNameNoExt + "_preview" + targetExt);
            }

            if (settings.OutputMode == OutputDestinationMode.ReplaceOriginals)
            {
                return Path.Combine(Path.GetDirectoryName(sourcePath), baseNameNoExt + targetExt);
            }

            if (settings.OutputMode == OutputDestinationMode.NextToOriginals)
            {
                string dir = Path.GetDirectoryName(sourcePath);
                string cand = Path.Combine(dir, baseNameNoExt + targetExt);
                if (string.Equals(cand, sourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    cand = Path.Combine(dir, baseNameNoExt + "_compressed" + targetExt);
                }
                return ReserveUniquePath(cand, sourcePath);
            }

            string baseCandidate = Path.Combine(resolvedOutputDir, baseNameNoExt + targetExt);
            return ReserveUniquePath(baseCandidate, null);
        }

        private static string ReserveUniquePath(string candidate, string avoidEqualsPath)
        {
            lock (_reserveLock)
            {
                string dir = Path.GetDirectoryName(candidate) ?? string.Empty;
                string name = Path.GetFileNameWithoutExtension(candidate);
                string ext = Path.GetExtension(candidate);

                string cur = candidate;
                int counter = 2;
                while (_reservedPaths.Contains(cur)
                    || (!string.IsNullOrEmpty(avoidEqualsPath) && string.Equals(cur, avoidEqualsPath, StringComparison.OrdinalIgnoreCase)))
                {
                    cur = Path.Combine(dir, string.Format("{0} ({1}){2}", name, counter, ext));
                    counter++;
                }
                _reservedPaths.Add(cur);
                return cur;
            }
        }

        public static void ResetPathReservations()
        {
            lock (_reserveLock)
            {
                _reservedPaths.Clear();
            }
        }

        public static void CommitTempFile(
            string tmpPath,
            string finalDestPath,
            string sourcePath,
            BatchSettings settings,
            bool replaceOriginalViaRecycleBin)
        {
            FileInfo srcInfo = new FileInfo(sourcePath);
            DateTime origCreateUtc = srcInfo.CreationTimeUtc;
            DateTime origWriteUtc = srcInfo.LastWriteTimeUtc;

            if (!File.Exists(tmpPath) || new FileInfo(tmpPath).Length == 0)
            {
                throw new IOException("Encoded audio output was empty or missing.");
            }

            if (settings.PreserveTimestamps)
            {
                try
                {
                    File.SetCreationTimeUtc(tmpPath, origCreateUtc);
                    File.SetLastWriteTimeUtc(tmpPath, origWriteUtc);
                }
                catch { }
            }

            if (replaceOriginalViaRecycleBin)
            {
                if (File.Exists(sourcePath))
                {
                    FileSystem.DeleteFile(sourcePath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                }
                if (File.Exists(finalDestPath))
                {
                    File.Delete(finalDestPath);
                }
                File.Move(tmpPath, finalDestPath);
            }
            else
            {
                if (File.Exists(finalDestPath))
                {
                    File.Delete(finalDestPath);
                }
                File.Move(tmpPath, finalDestPath);
            }

            if (settings.PreserveTimestamps)
            {
                try
                {
                    File.SetCreationTimeUtc(finalDestPath, origCreateUtc);
                    File.SetLastWriteTimeUtc(finalDestPath, origWriteUtc);
                }
                catch { }
            }
        }

        public static long ComputeItemTargetBytes(QueueItem item, TargetProfile profile, long totalBatchOrigBytes)
        {
            if (profile.Mode == AudioTargetMode.QualityPreset) return 0;
            if (profile.Mode == AudioTargetMode.Percentage)
            {
                int pct = Math.Max(5, Math.Min(98, profile.TargetPercentage));
                return Math.Max(4096L, (long)(item.OriginalBytes * (pct / 100.0)));
            }
            if (profile.Mode == AudioTargetMode.PerFileMaxSize)
            {
                return Math.Max(8192L, profile.PerFileMaxBytes);
            }
            if (profile.Mode == AudioTargetMode.TotalBatchBudget)
            {
                if (totalBatchOrigBytes <= 0) return item.OriginalBytes;
                double share = (double)item.OriginalBytes / (double)totalBatchOrigBytes;
                return Math.Max(4096L, (long)(profile.TotalBatchBudgetBytes * 0.97 * share));
            }
            return 0;
        }

        public static string DescribeTargetForItem(QueueItem item, BatchSettings settings, long totalBatchOrigBytes)
        {
            List<TargetProfile> active = settings.GetActiveProfiles();
            if (settings.EnableMultiTargetFanOut && active.Count > 1)
            {
                return string.Format("Fan-Out ({0} targets)", active.Count);
            }
            TargetProfile p = active[0];
            string fmt = TargetProfile.FormatExtensionLabel(p.OutputFormat);
            if (p.Mode == AudioTargetMode.QualityPreset)
            {
                if (p.CustomBitrateKbps > 0) return string.Format("{0} {1}k", fmt, p.CustomBitrateKbps);
                return string.Format("{0} {1}", fmt, TargetProfile.PresetShortLabel(p.QualityPreset));
            }
            if (p.Mode == AudioTargetMode.Percentage)
            {
                long tb = ComputeItemTargetBytes(item, p, totalBatchOrigBytes);
                return string.Format("{0} {1}% (~{2})", fmt, p.TargetPercentage, QueueItem.FormatBytes(tb));
            }
            if (p.Mode == AudioTargetMode.PerFileMaxSize)
            {
                return string.Format("{0} \u2264 {1}", fmt, QueueItem.FormatBytes(p.PerFileMaxBytes));
            }
            if (p.Mode == AudioTargetMode.TotalBatchBudget)
            {
                long tb = ComputeItemTargetBytes(item, p, totalBatchOrigBytes);
                return string.Format("{0} Budget ~{1}", fmt, QueueItem.FormatBytes(tb));
            }
            return "Auto";
        }

        public static BatchRunSummary ExecuteBatch(
            List<QueueItem> allItems,
            BatchSettings settings,
            ManualResetEventSlim pauseGate,
            CancellationToken ct,
            Action<QueueItem, bool> onItemUpdated,
            Action<int, int, long, long> onAggregateProgress)
        {
            Stopwatch sw = Stopwatch.StartNew();
            ResetPathReservations();

            BatchRunSummary summary = new BatchRunSummary();
            if (allItems == null || allItems.Count == 0)
            {
                summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
                return summary;
            }

            List<TargetProfile> profiles = settings.GetActiveProfiles();
            bool isMultiFanOut = settings.EnableMultiTargetFanOut && profiles.Count > 1;
            BatchSettings effectiveSettings = settings.Clone();
            if (isMultiFanOut && effectiveSettings.OutputMode == OutputDestinationMode.ReplaceOriginals)
            {
                effectiveSettings.OutputMode = OutputDestinationMode.SeparateFolder;
            }

            long totalOrigBytesSinglePass = 0;
            for (int i = 0; i < allItems.Count; i++) totalOrigBytesSinglePass += allItems[i].OriginalBytes;

            // Per-profile TotalBatchBudget trackers
            Dictionary<string, BatchBudgetTracker> budgetTrackers = new Dictionary<string, BatchBudgetTracker>();
            for (int p = 0; p < profiles.Count; p++)
            {
                if (profiles[p].Mode == AudioTargetMode.TotalBatchBudget)
                {
                    budgetTrackers[profiles[p].Id] = new BatchBudgetTracker(totalOrigBytesSinglePass, profiles[p].TotalBatchBudgetBytes);
                }
            }

            string journalPath = GetResumeJournalPath(effectiveSettings, allItems[0]);
            Dictionary<string, ResumeEntry> resumeMap = effectiveSettings.EnableCrashSafeResume
                ? LoadResumeJournal(journalPath)
                : new Dictionary<string, ResumeEntry>(StringComparer.OrdinalIgnoreCase);
            object journalLock = new object();

            int totalJobs = allItems.Count * profiles.Count;
            object statsLock = new object();
            int completedJobs = 0;

            ParallelOptions pOpts = new ParallelOptions();
            pOpts.MaxDegreeOfParallelism = Math.Max(2, Math.Min(8, Environment.ProcessorCount));
            pOpts.CancellationToken = ct;

            try
            {
                Parallel.ForEach(allItems, pOpts, delegate(QueueItem item)
                {
                    if (pauseGate != null) pauseGate.Wait(ct);
                    ct.ThrowIfCancellationRequested();

                    item.Status = ItemStatus.Processing;
                    item.StatusText = isMultiFanOut ? string.Format("Encoding 0/{0}...", profiles.Count) : "Encoding 0%";
                    item.StatusBrush = Theme.Primary;
                    if (onItemUpdated != null) onItemUpdated(item, false);

                    long itemTotalOutBytes = 0;
                    int itemSuccessProfiles = 0;
                    int itemSkippedProfiles = 0;
                    int itemFailedProfiles = 0;
                    string lastSummary = string.Empty;
                    string lastOutPath = null;
                    string lastError = null;

                    for (int pIdx = 0; pIdx < profiles.Count; pIdx++)
                    {
                        if (pauseGate != null) pauseGate.Wait(ct);
                        ct.ThrowIfCancellationRequested();

                        TargetProfile prof = profiles[pIdx];
                        string slug = isMultiFanOut ? TargetProfile.SanitizeFolderSlug(prof.FolderSlug ?? prof.Name) : string.Empty;
                        string rKey = MakeResumeKey(item.SourcePath, slug, item.OriginalBytes, item.LastWriteUtcTicks);

                        BatchBudgetTracker tracker = null;
                        budgetTrackers.TryGetValue(prof.Id, out tracker);

                        ResumeEntry prev;
                        if (effectiveSettings.EnableCrashSafeResume && resumeMap.TryGetValue(rKey, out prev) && File.Exists(prev.OutputPath))
                        {
                            long existLen = new FileInfo(prev.OutputPath).Length;
                            if (existLen > 0)
                            {
                                if (tracker != null)
                                {
                                    long claimed = tracker.ClaimBudget(item.OriginalBytes);
                                    tracker.ReconcileActual(claimed, existLen);
                                }
                                itemSkippedProfiles++;
                                itemTotalOutBytes += existLen;
                                lastOutPath = prev.OutputPath;
                                lastSummary = string.IsNullOrEmpty(prev.FormatSummary) ? "Resumed" : prev.FormatSummary;

                                lock (statsLock)
                                {
                                    completedJobs++;
                                    summary.TotalJobs++;
                                    summary.SkippedCount++;
                                    summary.TotalOriginalBytes += item.OriginalBytes;
                                    summary.TotalOutputBytes += existLen;
                                    if (onAggregateProgress != null) onAggregateProgress(completedJobs, totalJobs, summary.TotalOriginalBytes, summary.TotalOutputBytes);
                                }
                                continue;
                            }
                        }

                        long targetBytes = 0;
                        long claimedBudget = 0;
                        if (tracker != null)
                        {
                            claimedBudget = tracker.ClaimBudget(item.OriginalBytes);
                            targetBytes = claimedBudget;
                        }
                        else
                        {
                            targetBytes = ComputeItemTargetBytes(item, prof, totalOrigBytesSinglePass);
                        }

                        string outDir = ResolveOutputDirectory(item, effectiveSettings, slug);
                        int capturedIdx = pIdx;
                        ProcessResult pr = AudioProcessor.EncodeSingleProfile(
                            item,
                            prof,
                            effectiveSettings,
                            outDir,
                            targetBytes,
                            false,
                            delegate(double pct)
                            {
                                double overall = (capturedIdx + pct) / profiles.Count;
                                item.ProgressPct = overall;
                                item.StatusText = isMultiFanOut
                                    ? string.Format("Target {0}/{1} ({2:0}%)", capturedIdx + 1, profiles.Count, pct * 100.0)
                                    : string.Format("Encoding {0:0}%", pct * 100.0);
                            },
                            ct);

                        if (pr.Success)
                        {
                            if (tracker != null)
                            {
                                tracker.ReconcileActual(claimedBudget, pr.OutputBytes);
                            }

                            if (pr.Skipped) itemSkippedProfiles++;
                            else itemSuccessProfiles++;

                            itemTotalOutBytes += pr.OutputBytes;
                            lastOutPath = pr.OutputPath;
                            lastSummary = pr.FormatSummary;

                            if (effectiveSettings.EnableCrashSafeResume && !string.IsNullOrEmpty(pr.OutputPath))
                            {
                                AppendResumeEntry(journalPath, journalLock, item, slug, pr);
                            }

                            lock (statsLock)
                            {
                                completedJobs++;
                                summary.TotalJobs++;
                                if (pr.Skipped) summary.SkippedCount++;
                                else summary.SucceededCount++;
                                summary.TotalOriginalBytes += item.OriginalBytes;
                                summary.TotalOutputBytes += pr.OutputBytes;
                                if (onAggregateProgress != null) onAggregateProgress(completedJobs, totalJobs, summary.TotalOriginalBytes, summary.TotalOutputBytes);
                            }
                        }
                        else
                        {
                            itemFailedProfiles++;
                            lastError = pr.ErrorMessage;
                            lock (statsLock)
                            {
                                completedJobs++;
                                summary.TotalJobs++;
                                if (ct.IsCancellationRequested) summary.CancelledCount++;
                                else summary.FailedCount++;
                                if (onAggregateProgress != null) onAggregateProgress(completedJobs, totalJobs, summary.TotalOriginalBytes, summary.TotalOutputBytes);
                            }
                        }
                    }

                    // Finalize QueueItem UI state
                    item.DurationText = QueueItem.FormatDuration(item.ProbedDurationSeconds);
                    item.OutputPath = lastOutPath;
                    item.OutputBytes = itemTotalOutBytes;

                    if (itemFailedProfiles > 0 && itemSuccessProfiles == 0 && itemSkippedProfiles == 0)
                    {
                        item.Status = ct.IsCancellationRequested ? ItemStatus.Cancelled : ItemStatus.Failed;
                        item.StatusText = ct.IsCancellationRequested ? "Cancelled" : "Failed";
                        item.StatusBrush = ct.IsCancellationRequested ? Theme.Warning : Theme.Danger;
                        item.OutputSummary = lastError ?? "Error";
                        item.ErrorMessage = lastError;
                    }
                    else if (itemSkippedProfiles == profiles.Count)
                    {
                        item.Status = ItemStatus.Skipped;
                        item.StatusText = "Skipped";
                        item.StatusBrush = Theme.Warning;
                        item.ProgressPct = 1.0;
                        item.OutputSummary = isMultiFanOut ? string.Format("{0} targets skipped/resumed", profiles.Count) : lastSummary;
                        item.OutputSizeText = QueueItem.FormatBytes(itemTotalOutBytes);
                        ApplySavingsFormatting(item, item.OriginalBytes * profiles.Count, itemTotalOutBytes);
                    }
                    else
                    {
                        item.Status = ItemStatus.Done;
                        item.StatusText = itemFailedProfiles > 0
                            ? string.Format("Partial ({0}/{1})", itemSuccessProfiles + itemSkippedProfiles, profiles.Count)
                            : "Done";
                        item.StatusBrush = itemFailedProfiles > 0 ? Theme.Warning : Theme.Success;
                        item.ProgressPct = 1.0;
                        item.OutputSummary = isMultiFanOut
                            ? string.Format("{0} targets exported", itemSuccessProfiles + itemSkippedProfiles)
                            : lastSummary;
                        item.OutputSizeText = QueueItem.FormatBytes(itemTotalOutBytes);
                        ApplySavingsFormatting(item, item.OriginalBytes * profiles.Count, itemTotalOutBytes);
                    }

                    if (onItemUpdated != null) onItemUpdated(item, true);
                });
            }
            catch (OperationCanceledException)
            {
                for (int i = 0; i < allItems.Count; i++)
                {
                    if (allItems[i].Status == ItemStatus.Queued || allItems[i].Status == ItemStatus.Processing)
                    {
                        allItems[i].Status = ItemStatus.Cancelled;
                        allItems[i].StatusText = "Cancelled";
                        allItems[i].StatusBrush = Theme.Warning;
                    }
                }
            }

            summary.ElapsedSeconds = sw.Elapsed.TotalSeconds;
            return summary;
        }

        private static void ApplySavingsFormatting(QueueItem item, long origBytes, long outBytes)
        {
            if (origBytes <= 0)
            {
                item.SavingsText = "\u2014";
                item.SavingsBrush = Theme.TextMuted;
                return;
            }
            double deltaPct = ((double)(outBytes - origBytes) / origBytes) * 100.0;
            item.SavingsText = string.Format(CultureInfo.InvariantCulture, "{0:+0.0;-0.0;0.0}%", deltaPct);
            item.SavingsBrush = deltaPct <= 0.0 ? Theme.Success : Theme.Warning;
        }

        public static SamplePreviewReport RunSamplePreview(
            QueueItem sampleItem,
            List<QueueItem> allItems,
            BatchSettings settings,
            CancellationToken ct)
        {
            Stopwatch sw = Stopwatch.StartNew();
            List<TargetProfile> active = settings.GetActiveProfiles();
            TargetProfile primary = active[0];

            long totalBatchOrig = 0;
            if (allItems != null)
            {
                for (int i = 0; i < allItems.Count; i++) totalBatchOrig += allItems[i].OriginalBytes;
            }
            if (totalBatchOrig <= 0) totalBatchOrig = sampleItem.OriginalBytes;

            AudioProbeInfo probe = AudioProcessor.ProbeMedia(sampleItem.SourcePath, ct);
            if (!probe.HasAudioStream)
            {
                throw new InvalidOperationException("No audio stream found in selected file.");
            }
            sampleItem.ProbedDurationSeconds = probe.DurationSeconds;
            sampleItem.DurationText = QueueItem.FormatDuration(probe.DurationSeconds);

            long targetBytes = ComputeItemTargetBytes(sampleItem, primary, totalBatchOrig);
            long estCoverBytes = (settings.MetadataPolicy == MetadataPolicy.SmartShrink && probe.HasAttachedCoverArt &&
                                  (primary.OutputFormat == OutputAudioFormat.Mp3 || primary.OutputFormat == OutputAudioFormat.M4aAac) &&
                                  (targetBytes == 0 || targetBytes >= 180L * 1024L))
                ? 20L * 1024L
                : 0L;

            EncodingPlan plan = AudioProcessor.ComputeEncodingPlan(probe, primary, settings, targetBytes, estCoverBytes);

            string tempDir = Path.Combine(Path.GetTempPath(), "AudioForge_Preview_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);

            string beforeWav, afterWav, compClip;
            double clipStart, clipDur;
            float[] beforePeaks, afterPeaks;
            AudioProcessor.BuildAbPreviewClips(
                sampleItem, probe, plan, settings, tempDir, ct,
                out beforeWav, out afterWav, out compClip, out clipStart, out clipDur, out beforePeaks, out afterPeaks);

            long clipBytes = File.Exists(compClip) ? new FileInfo(compClip).Length : 0;
            double fullDur = Math.Max(0.25, probe.DurationSeconds > 0 ? probe.DurationSeconds : clipDur);
            double scale = fullDur / Math.Max(0.25, clipDur);
            long projectedTrackBytes = (long)Math.Round(clipBytes * scale) + estCoverBytes;
            if (plan.IsByteCapped && targetBytes > 0 && projectedTrackBytes > targetBytes)
            {
                projectedTrackBytes = targetBytes;
            }
            if (settings.AntiInflationGuard && !settings.TrimSilence && !settings.LoudnessNormalize &&
                string.Equals(Path.GetExtension(sampleItem.SourcePath), plan.OutputExtension, StringComparison.OrdinalIgnoreCase) &&
                projectedTrackBytes > sampleItem.OriginalBytes)
            {
                projectedTrackBytes = sampleItem.OriginalBytes;
            }

            double ratio = sampleItem.OriginalBytes > 0 ? (double)projectedTrackBytes / sampleItem.OriginalBytes : 0.5;
            long projectedBatchBytes = (long)Math.Round(totalBatchOrig * ratio) * active.Count;
            if (primary.Mode == AudioTargetMode.TotalBatchBudget && active.Count == 1)
            {
                projectedBatchBytes = Math.Min(projectedBatchBytes, primary.TotalBatchBudgetBytes);
            }

            double elapsed = sw.Elapsed.TotalSeconds;
            int totalCount = (allItems != null && allItems.Count > 0) ? allItems.Count : 1;
            double workers = Math.Max(2.0, Math.Min(8.0, Environment.ProcessorCount));
            double fullTrackEstSec = Math.Max(0.15, elapsed * scale);
            double projectedBatchSec = (fullTrackEstSec * totalCount * active.Count) / workers;

            ProcessResult fakeRes = new ProcessResult();
            fakeRes.Success = true;
            fakeRes.SourcePath = sampleItem.SourcePath;
            fakeRes.OutputPath = compClip;
            fakeRes.OriginalBytes = sampleItem.OriginalBytes;
            fakeRes.OutputBytes = projectedTrackBytes;
            fakeRes.DurationSeconds = fullDur;
            fakeRes.OutputBitrateKbps = plan.BitrateKbps;
            fakeRes.OutputSampleRateHz = plan.SampleRateHz;
            fakeRes.OutputChannels = plan.Channels;
            fakeRes.OutputExtension = plan.OutputExtension;
            fakeRes.FormatSummary = plan.SummaryLabel;

            SamplePreviewReport report = new SamplePreviewReport();
            report.SourceItem = sampleItem;
            report.Probe = probe;
            report.Plan = plan;
            report.Result = fakeRes;
            report.TempDir = tempDir;
            report.BeforeWavPath = beforeWav;
            report.AfterWavPath = afterWav;
            report.CompressedClipPath = compClip;
            report.ClipStartSeconds = clipStart;
            report.ClipDurationSeconds = clipDur;
            report.BeforePeaks = beforePeaks;
            report.AfterPeaks = afterPeaks;
            report.ElapsedSeconds = elapsed;
            report.ProjectedTrackOutputBytes = projectedTrackBytes;
            report.ProjectedBatchOutputBytes = projectedBatchBytes;
            report.ProjectedBatchSeconds = projectedBatchSec;
            report.TotalBatchCount = totalCount;
            report.TotalBatchOriginalBytes = totalBatchOrig;
            report.ActiveProfileCount = active.Count;
            return report;
        }

        private static string GetResumeJournalPath(BatchSettings settings, QueueItem sample)
        {
            string dir;
            if (!string.IsNullOrWhiteSpace(settings.OutputRootFolder))
            {
                dir = settings.OutputRootFolder;
            }
            else if (sample != null)
            {
                dir = ResolveOutputDirectory(sample, settings, string.Empty);
            }
            else
            {
                dir = Path.GetTempPath();
            }
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, ".audioforge-resume.tsv");
        }

        private static string MakeResumeKey(string sourcePath, string profileSlug, long sizeBytes, long ticks)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}", sourcePath, profileSlug ?? string.Empty, sizeBytes, ticks);
        }

        private static Dictionary<string, ResumeEntry> LoadResumeJournal(string journalPath)
        {
            Dictionary<string, ResumeEntry> map = new Dictionary<string, ResumeEntry>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(journalPath)) return map;
            try
            {
                string[] lines = File.ReadAllLines(journalPath, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string[] parts = lines[i].Split('\t');
                    if (parts.Length < 7) continue;
                    long srcBytes, ticks, outBytes;
                    if (!long.TryParse(parts[2], out srcBytes)) continue;
                    if (!long.TryParse(parts[3], out ticks)) continue;
                    if (!long.TryParse(parts[5], out outBytes)) continue;

                    ResumeEntry e = new ResumeEntry();
                    e.SourcePath = parts[0];
                    e.ProfileSlug = parts[1];
                    e.SourceBytes = srcBytes;
                    e.LastWriteUtcTicks = ticks;
                    e.OutputPath = parts[4];
                    e.OutputBytes = outBytes;
                    e.FormatSummary = parts[6];
                    map[MakeResumeKey(e.SourcePath, e.ProfileSlug, e.SourceBytes, e.LastWriteUtcTicks)] = e;
                }
            }
            catch { }
            return map;
        }

        private static void AppendResumeEntry(string journalPath, object journalLock, QueueItem item, string profileSlug, ProcessResult pr)
        {
            lock (journalLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(journalPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    string line = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}{7}",
                        item.SourcePath,
                        profileSlug ?? string.Empty,
                        item.OriginalBytes,
                        item.LastWriteUtcTicks,
                        pr.OutputPath,
                        pr.OutputBytes,
                        (pr.FormatSummary ?? string.Empty).Replace('\t', ' '),
                        Environment.NewLine);
                    File.AppendAllText(journalPath, line, Encoding.UTF8);
                }
                catch { }
            }
        }
    }
}

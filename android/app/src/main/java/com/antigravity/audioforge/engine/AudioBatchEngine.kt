package com.antigravity.audioforge.engine

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.antigravity.audioforge.model.AbPreviewData
import com.antigravity.audioforge.model.AudioProbeInfo
import com.antigravity.audioforge.model.AudioQueueItem
import com.antigravity.audioforge.model.AudioTargetMode
import com.antigravity.audioforge.model.BatchSettings
import com.antigravity.audioforge.model.EncodedOutput
import com.antigravity.audioforge.model.EncodingPlan
import com.antigravity.audioforge.model.MetadataPolicy
import com.antigravity.audioforge.model.OutputAudioFormat
import com.antigravity.audioforge.model.QueueItemStatus
import com.antigravity.audioforge.model.RateControlMode
import com.antigravity.audioforge.model.SourceMediaKind
import com.antigravity.audioforge.model.TargetProfile
import com.antigravity.audioforge.model.formatBytes
import com.antigravity.audioforge.storage.AudioStorage
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import java.io.File
import java.io.FileOutputStream
import java.util.Locale
import kotlin.coroutines.coroutineContext
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

object AudioBatchEngine {

    private fun extractAndShrinkCover(
        ctx: Context,
        sourceFile: File,
        workDir: File,
        maxAllowedBytes: Long,
        maxDimPx: Int,
        jpegQuality: Int
    ): File? {
        val rawPng = File(workDir, "cov_raw_${System.nanoTime()}.png")
        val shrunkJpg = File(workDir, "cov_${System.nanoTime()}.jpg")
        try {
            val res = FfmpegBridge.runRaw(
                ctx,
                listOf("-loglevel", "error", "-i", sourceFile.absolutePath, "-an", "-vframes", "1", rawPng.absolutePath)
            )
            if (res.exitCode != 0 || !rawPng.exists() || rawPng.length() == 0L) return null

            if (!resizeToJpeg(rawPng, shrunkJpg, maxDimPx, jpegQuality)) return null
            if (maxAllowedBytes > 0L && shrunkJpg.length() > maxAllowedBytes) {
                resizeToJpeg(rawPng, shrunkJpg, min(240, maxDimPx), min(62, jpegQuality))
            }
            if (maxAllowedBytes > 0L && shrunkJpg.length() > maxAllowedBytes) {
                shrunkJpg.delete()
                return null
            }
            return shrunkJpg
        } catch (_: Exception) {
            shrunkJpg.delete()
            return null
        } finally {
            rawPng.delete()
        }
    }

    private fun resizeToJpeg(srcImg: File, dstJpg: File, maxDimPx: Int, quality: Int): Boolean {
        val bmp = BitmapFactory.decodeFile(srcImg.absolutePath) ?: return false
        try {
            val w = bmp.width
            val h = bmp.height
            if (w <= 0 || h <= 0) return false
            val scale = min(1.0, maxDimPx.toDouble() / max(w, h).toDouble())
            val nw = max(16, (w * scale).roundToInt())
            val nh = max(16, (h * scale).roundToInt())
            val scaled = if (nw != w || nh != h) Bitmap.createScaledBitmap(bmp, nw, nh, true) else bmp
            try {
                FileOutputStream(dstJpg).use { out ->
                    scaled.compress(Bitmap.CompressFormat.JPEG, quality, out)
                }
                return dstJpg.exists() && dstJpg.length() > 0L
            } finally {
                if (scaled !== bmp) scaled.recycle()
            }
        } finally {
            bmp.recycle()
        }
    }

    private fun estimateOriginalCoverBytes(ctx: Context, sourceFile: File, workDir: File): Long {
        val probe = File(workDir, "origcov_${System.nanoTime()}.bin")
        return try {
            val r = FfmpegBridge.runRaw(
                ctx,
                listOf("-loglevel", "error", "-i", sourceFile.absolutePath, "-an", "-c:v", "copy", "-vframes", "1", "-f", "rawvideo", probe.absolutePath)
            )
            if (r.exitCode == 0 && probe.exists()) probe.length() else 0L
        } catch (_: Exception) {
            0L
        } finally {
            probe.delete()
        }
    }

    private fun buildEncodeArgs(
        sourceFile: File,
        destFile: File,
        plan: EncodingPlan,
        metadataPolicy: MetadataPolicy,
        externalCoverJpg: File?,
        copyOriginalCover: Boolean,
        afChain: String?,
        seekStartSec: Double = 0.0,
        clipDurSec: Double = 0.0
    ): List<String> {
        val args = mutableListOf("-loglevel", "info")
        if (seekStartSec > 0.01) {
            args += listOf("-ss", String.format(Locale.US, "%.3f", seekStartSec))
        }
        args += listOf("-i", sourceFile.absolutePath)

        val attachExternal = externalCoverJpg != null && externalCoverJpg.exists()
        if (attachExternal) {
            args += listOf("-i", externalCoverJpg!!.absolutePath)
        }
        if (clipDurSec > 0.05) {
            args += listOf("-t", String.format(Locale.US, "%.3f", clipDurSec))
        }

        when {
            attachExternal -> args += listOf("-map", "0:a:0", "-map", "1:v:0", "-c:v", "copy", "-disposition:v:0", "attached_pic")
            copyOriginalCover -> args += listOf("-map", "0:a:0", "-map", "0:v:0", "-c:v", "copy", "-disposition:v:0", "attached_pic")
            else -> args += listOf("-map", "0:a:0", "-vn")
        }

        if (metadataPolicy == MetadataPolicy.STRIP_ALL) {
            args += listOf("-map_metadata", "-1")
        } else {
            args += listOf("-map_metadata", "0")
        }

        if (!afChain.isNullOrBlank()) {
            args += listOf("-af", afChain)
        }
        if (plan.sampleRateHz > 0) {
            args += listOf("-ar", plan.sampleRateHz.toString())
        }
        if (plan.channels > 0) {
            args += listOf("-ac", plan.channels.toString())
        }

        args += listOf("-c:a", plan.codecName)
        when (plan.outputFormat) {
            OutputAudioFormat.MP3 -> {
                if (plan.useVbrQuality) {
                    args += listOf("-q:a", String.format(Locale.US, "%.0f", plan.vbrQualityValue))
                } else {
                    args += listOf("-b:a", "${plan.bitrateKbps}k")
                    if (plan.useAbr) args += listOf("-abr", "1")
                }
                args += listOf("-id3v2_version", "3", "-write_xing", "1")
            }
            OutputAudioFormat.OPUS -> {
                args += listOf("-b:a", "${plan.bitrateKbps}k", "-vbr", if (plan.isByteCapped) "constrained" else "on")
            }
            OutputAudioFormat.M4A_AAC -> {
                args += listOf("-b:a", "${plan.bitrateKbps}k", "-movflags", "+faststart")
            }
            OutputAudioFormat.OGG_VORBIS -> {
                if (plan.useVbrQuality) {
                    args += listOf("-q:a", String.format(Locale.US, "%.1f", plan.vbrQualityValue))
                } else {
                    args += listOf("-b:a", "${plan.bitrateKbps}k")
                }
            }
        }

        args += destFile.absolutePath
        return args
    }

    suspend fun runBatch(
        ctx: Context,
        items: List<AudioQueueItem>,
        settings: BatchSettings,
        isPaused: () -> Boolean,
        onItemUpdate: (AudioQueueItem) -> Unit,
        onOutputReady: (EncodedOutput) -> Unit,
        onBatchProgress: (doneJobs: Int, totalJobs: Int, origBytes: Long, outBytes: Long) -> Unit
    ) = withContext(Dispatchers.IO) {
        val profiles = settings.activeProfiles()
        val isFanOut = settings.enableMultiTargetFanOut && profiles.size > 1
        val totalOrigSingle = items.sumOf { it.originalBytes }

        val trackers = HashMap<String, AudioCompressionPlanner.BatchBudgetTracker>()
        for (p in profiles) {
            if (p.mode == AudioTargetMode.TOTAL_BATCH_BUDGET) {
                trackers[p.id] = AudioCompressionPlanner.BatchBudgetTracker(totalOrigSingle, p.totalBatchBudgetBytes)
            }
        }

        val totalJobs = items.size * profiles.size
        var completedJobs = 0
        var aggOrigBytes = 0L
        var aggOutBytes = 0L

        val outCacheDir = File(ctx.cacheDir, "outputs").apply { mkdirs() }

        for (item in items) {
            while (isPaused()) {
                coroutineContext.ensureActive()
                delay(150)
            }
            coroutineContext.ensureActive()

            var currentItem = item.copy(
                status = QueueItemStatus.PROCESSING,
                statusText = if (isFanOut) "Encoding 0/${profiles.size}..." else "Probing...",
                progress = 0.02f,
                errorMessage = null
            )
            onItemUpdate(currentItem)

            val probe = try {
                FfmpegBridge.probeMedia(ctx, item.localCacheFile)
            } catch (e: Exception) {
                if (e is CancellationException) throw e
                AudioProbeInfo()
            }

            if (!probe.hasAudioStream) {
                currentItem = currentItem.copy(
                    status = QueueItemStatus.FAILED,
                    statusText = "Failed",
                    errorMessage = "No audio stream found"
                )
                onItemUpdate(currentItem)
                completedJobs += profiles.size
                onBatchProgress(completedJobs, totalJobs, aggOrigBytes, aggOutBytes)
                continue
            }

            currentItem = currentItem.copy(durationSeconds = probe.durationSeconds)

            var itemOutSum = 0L
            var itemOk = 0
            var itemSkipped = 0
            var itemFailed = 0
            var lastSummary = ""
            var lastError: String? = null

            for ((pIdx, prof) in profiles.withIndex()) {
                while (isPaused()) {
                    coroutineContext.ensureActive()
                    delay(150)
                }
                coroutineContext.ensureActive()

                val tracker = trackers[prof.id]
                val claimed = tracker?.claimBudget(item.originalBytes) ?: 0L
                val targetBytes = if (tracker != null) {
                    claimed
                } else {
                    AudioCompressionPlanner.computeItemTargetBytes(item.originalBytes, prof, totalOrigSingle)
                }

                try {
                    val result = encodeSingleProfile(
                        ctx = ctx,
                        item = currentItem,
                        probe = probe,
                        profile = prof,
                        settings = settings,
                        resolvedTargetBytes = targetBytes,
                        outCacheDir = outCacheDir,
                        profileSlug = if (isFanOut) TargetProfile.sanitizeSlug(prof.folderSlug.ifBlank { prof.name }) else null,
                        onProgress = { pct ->
                            val overall = (pIdx + pct) / profiles.size.toFloat()
                            currentItem = currentItem.copy(
                                progress = overall,
                                statusText = if (isFanOut) {
                                    "Target ${pIdx + 1}/${profiles.size} (${(pct * 100).toInt()}%)"
                                } else {
                                    "Encoding ${(pct * 100).toInt()}%"
                                }
                            )
                            onItemUpdate(currentItem)
                        }
                    )

                    tracker?.reconcileActual(claimed, result.outputBytes)
                    if (result.skipped) itemSkipped++ else itemOk++
                    itemOutSum += result.outputBytes
                    lastSummary = result.formatSummary
                    onOutputReady(result)

                    completedJobs++
                    aggOrigBytes += item.originalBytes
                    aggOutBytes += result.outputBytes
                    onBatchProgress(completedJobs, totalJobs, aggOrigBytes, aggOutBytes)
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    itemFailed++
                    lastError = e.message ?: "Encode failed"
                    completedJobs++
                    onBatchProgress(completedJobs, totalJobs, aggOrigBytes, aggOutBytes)
                }
            }

            currentItem = when {
                itemFailed > 0 && itemOk == 0 && itemSkipped == 0 -> currentItem.copy(
                    status = QueueItemStatus.FAILED,
                    statusText = "Failed",
                    errorMessage = lastError,
                    outputSummary = lastError ?: "Failed"
                )
                itemSkipped == profiles.size -> currentItem.copy(
                    status = QueueItemStatus.SKIPPED,
                    statusText = "Skipped",
                    progress = 1f,
                    outputBytes = itemOutSum,
                    outputSummary = if (isFanOut) "${profiles.size} skipped" else lastSummary
                )
                else -> currentItem.copy(
                    status = QueueItemStatus.DONE,
                    statusText = "Done",
                    progress = 1f,
                    outputBytes = itemOutSum,
                    outputSummary = if (isFanOut) "${itemOk + itemSkipped} targets saved" else lastSummary
                )
            }
            onItemUpdate(currentItem)
        }
    }

    private fun encodeSingleProfile(
        ctx: Context,
        item: AudioQueueItem,
        probe: AudioProbeInfo,
        profile: TargetProfile,
        settings: BatchSettings,
        resolvedTargetBytes: Long,
        outCacheDir: File,
        profileSlug: String?,
        onProgress: (Float) -> Unit
    ): EncodedOutput {
        val srcExt = item.displayName.substringAfterLast('.', "").lowercase()
        val stem = AudioStorage.sanitizeFileName(item.displayName.substringBeforeLast('.'))
        val outExt = profile.outputFormat.ext
        val outFileName = "$stem.$outExt"

        val subFolder = listOfNotNull(
            profileSlug?.takeIf { it.isNotBlank() },
            item.relativeFolder.takeIf { it.isNotBlank() }
        ).joinToString("/").takeIf { it.isNotBlank() }

        // Pre-skip check
        if (AudioCompressionPlanner.shouldPreSkipAlreadyUnderTarget(srcExt, item.originalBytes, probe, profile, settings, resolvedTargetBytes)) {
            val copyCache = File(outCacheDir, "${System.nanoTime()}_$outFileName")
            item.localCacheFile.copyTo(copyCache, overwrite = true)
            val savedPath = AudioStorage.publishOutput(ctx, copyCache, outFileName, profile.outputFormat.mime, subFolder, settings.customOutputTreeUri)
            return EncodedOutput(
                displayName = outFileName,
                profileLabel = profileSlug ?: profile.summary(),
                cacheFile = copyCache,
                savedDisplayPath = savedPath,
                mimeType = profile.outputFormat.mime,
                originalBytes = item.originalBytes,
                outputBytes = item.originalBytes,
                formatSummary = "Skipped (Already \u2264 ${formatBytes(resolvedTargetBytes)})",
                coverSummary = "Preserved",
                skipped = true
            )
        }

        val workDir = File(ctx.cacheDir, "work_${System.nanoTime()}").apply { mkdirs() }
        val tmpOut = File(workDir, "enc.$outExt")
        try {
            val supportsPic = profile.outputFormat == OutputAudioFormat.MP3 || profile.outputFormat == OutputAudioFormat.M4A_AAC
            val canAttachCover = item.kind != SourceMediaKind.VIDEO_EXTRACT && probe.hasAttachedCoverArt && supportsPic

            var shrunkCover: File? = null
            var coverBytes = 0L
            var keepOrigCover = false
            var coverSummary = if (settings.metadataPolicy == MetadataPolicy.STRIP_ALL) "Stripped" else "Tags kept"

            if (canAttachCover && settings.metadataPolicy == MetadataPolicy.SMART_SHRINK) {
                val isCapped = resolvedTargetBytes > 0L && profile.mode != AudioTargetMode.QUALITY_PRESET
                if (isCapped && resolvedTargetBytes < 180L * 1024L) {
                    coverSummary = "Omitted (tight cap)"
                } else {
                    val maxCov = if (isCapped) min(28L * 1024L, (resolvedTargetBytes * 0.12).toLong()) else 60L * 1024L
                    shrunkCover = extractAndShrinkCover(ctx, item.localCacheFile, workDir, maxCov, if (isCapped) 360 else 500, if (isCapped) 78 else 82)
                    if (shrunkCover != null) {
                        coverBytes = shrunkCover.length()
                        coverSummary = "Shrunk (${formatBytes(coverBytes)})"
                    } else {
                        coverSummary = "Omitted (budget)"
                    }
                }
            } else if (canAttachCover && settings.metadataPolicy == MetadataPolicy.KEEP_ORIGINAL) {
                val est = estimateOriginalCoverBytes(ctx, item.localCacheFile, workDir)
                val isCapped = resolvedTargetBytes > 0L && profile.mode != AudioTargetMode.QUALITY_PRESET
                if (isCapped && est > (resolvedTargetBytes * 0.85).toLong()) {
                    coverSummary = "Omitted (cover > cap)"
                } else {
                    keepOrigCover = true
                    coverBytes = est
                    coverSummary = "Original kept"
                }
            }

            var currentPlan = AudioCompressionPlanner.computeEncodingPlan(probe, profile, settings, resolvedTargetBytes, coverBytes)
            val afChain = AudioCompressionPlanner.buildAudioFilterChain(settings, probe.durationSeconds)
            val maxAttempts = if (currentPlan.isByteCapped) 3 else 1
            var allowCover = shrunkCover != null || keepOrigCover

            for (attempt in 0 until maxAttempts) {
                if (tmpOut.exists()) tmpOut.delete()
                val args = buildEncodeArgs(
                    sourceFile = item.localCacheFile,
                    destFile = tmpOut,
                    plan = currentPlan,
                    metadataPolicy = settings.metadataPolicy,
                    externalCoverJpg = if (allowCover) shrunkCover else null,
                    copyOriginalCover = allowCover && keepOrigCover,
                    afChain = afChain
                )
                val exec = FfmpegBridge.runRaw(ctx, args, probe.durationSeconds, onProgress)
                if (exec.exitCode != 0 || !tmpOut.exists() || tmpOut.length() == 0L) {
                    if (allowCover) {
                        allowCover = false
                        coverSummary = "Tags only (fallback)"
                        continue
                    }
                    val tail = exec.output.trim().lines().takeLast(3).joinToString(" | ")
                    throw IllegalStateException("FFmpeg failed: $tail")
                }

                val actualLen = tmpOut.length()
                if (!currentPlan.isByteCapped || actualLen <= resolvedTargetBytes) break

                if (attempt + 1 < maxAttempts) {
                    val nextKbps = AudioCompressionPlanner.computeOvershootRetryKbps(
                        currentPlan.bitrateKbps, actualLen, resolvedTargetBytes, currentPlan.outputFormat
                    )
                    if (attempt == maxAttempts - 2 && allowCover) {
                        allowCover = false
                        coverSummary = "Omitted (overshoot fix)"
                    }
                    val retryProfile = profile.copy(
                        mode = AudioTargetMode.QUALITY_PRESET,
                        customBitrateKbps = nextKbps,
                        rateControl = if (profile.outputFormat == OutputAudioFormat.MP3) RateControlMode.CBR else RateControlMode.AUTO
                    )
                    val baseNext = AudioCompressionPlanner.computeEncodingPlan(probe, retryProfile, settings, 0L, 0L)
                    currentPlan = baseNext.copy(
                        isByteCapped = true,
                        targetMaxBytes = resolvedTargetBytes,
                        bitrateKbps = nextKbps
                    )
                }
            }

            val finalFile = File(outCacheDir, "${System.nanoTime()}_$outFileName")
            var summary = currentPlan.summaryLabel()
            var wasSkipped = false

            if (AudioCompressionPlanner.shouldTriggerAntiInflation(srcExt, outExt, item.originalBytes, tmpOut.length(), settings)) {
                item.localCacheFile.copyTo(finalFile, overwrite = true)
                summary = "Original Kept (Anti-Inflation)"
                wasSkipped = true
            } else {
                tmpOut.copyTo(finalFile, overwrite = true)
            }

            val savedPath = AudioStorage.publishOutput(ctx, finalFile, outFileName, profile.outputFormat.mime, subFolder, settings.customOutputTreeUri)
            return EncodedOutput(
                displayName = outFileName,
                profileLabel = profileSlug ?: profile.summary(),
                cacheFile = finalFile,
                savedDisplayPath = savedPath,
                mimeType = profile.outputFormat.mime,
                originalBytes = item.originalBytes,
                outputBytes = finalFile.length(),
                formatSummary = summary,
                coverSummary = coverSummary,
                skipped = wasSkipped
            )
        } finally {
            workDir.deleteRecursively()
        }
    }

    suspend fun generateAbPreview(
        ctx: Context,
        sampleItem: AudioQueueItem,
        allItems: List<AudioQueueItem>,
        settings: BatchSettings
    ): AbPreviewData = withContext(Dispatchers.IO) {
        val active = settings.activeProfiles()
        val primary = active.first()
        val totalBatchOrig = allItems.sumOf { it.originalBytes }.coerceAtLeast(sampleItem.originalBytes)

        val probe = FfmpegBridge.probeMedia(ctx, sampleItem.localCacheFile)
        if (!probe.hasAudioStream) throw IllegalStateException("No audio stream found in selected file.")

        val targetBytes = AudioCompressionPlanner.computeItemTargetBytes(sampleItem.originalBytes, primary, totalBatchOrig)
        val estCover = if (settings.metadataPolicy == MetadataPolicy.SMART_SHRINK && probe.hasAttachedCoverArt &&
            (primary.outputFormat == OutputAudioFormat.MP3 || primary.outputFormat == OutputAudioFormat.M4A_AAC) &&
            (targetBytes == 0L || targetBytes >= 180L * 1024L)
        ) 20L * 1024L else 0L

        val plan = AudioCompressionPlanner.computeEncodingPlan(probe, primary, settings, targetBytes, estCover)

        val fullDur = max(0.5, if (probe.durationSeconds > 0.0) probe.durationSeconds else 10.0)
        val clipStart = if (fullDur <= 30.0) 0.0 else min(15.0, fullDur * 0.20)
        val clipDur = if (fullDur <= 30.0) fullDur else min(20.0, fullDur - clipStart)

        val tempDir = File(ctx.cacheDir, "ab_preview_${System.nanoTime()}").apply { mkdirs() }
        val origWav = File(tempDir, "orig_a.wav")
        val compClip = File(tempDir, "comp_b.${plan.outputExt}")
        val compWav = File(tempDir, "comp_b_play.wav")

        val r1 = FfmpegBridge.runRaw(
            ctx,
            listOf(
                "-loglevel", "error",
                "-ss", String.format(Locale.US, "%.3f", clipStart),
                "-i", sampleItem.localCacheFile.absolutePath,
                "-t", String.format(Locale.US, "%.3f", clipDur),
                "-vn", "-map_metadata", "-1",
                "-c:a", "pcm_s16le", "-ar", "44100", "-ac", "2",
                origWav.absolutePath
            )
        )
        if (r1.exitCode != 0 || !origWav.exists()) {
            throw IllegalStateException("Could not decode original preview clip")
        }

        val afChain = AudioCompressionPlanner.buildAudioFilterChain(settings, clipDur)
        val encArgs = buildEncodeArgs(
            sourceFile = sampleItem.localCacheFile,
            destFile = compClip,
            plan = plan,
            metadataPolicy = MetadataPolicy.STRIP_ALL,
            externalCoverJpg = null,
            copyOriginalCover = false,
            afChain = afChain,
            seekStartSec = clipStart,
            clipDurSec = clipDur
        )
        val r2 = FfmpegBridge.runRaw(ctx, encArgs)
        if (r2.exitCode != 0 || !compClip.exists()) {
            throw IllegalStateException("Could not encode compressed preview clip")
        }

        // Decode compressed clip to WAV so Android MediaPlayer plays all formats (including Opus/OGG) with zero seek drift
        val r3 = FfmpegBridge.runRaw(
            ctx,
            listOf(
                "-loglevel", "error",
                "-i", compClip.absolutePath,
                "-vn", "-map_metadata", "-1",
                "-c:a", "pcm_s16le", "-ar", "44100", "-ac", "2",
                compWav.absolutePath
            )
        )
        val playableB = if (r3.exitCode == 0 && compWav.exists()) compWav else compClip

        val scale = fullDur / max(0.25, clipDur)
        var projectedTrack = (compClip.length() * scale).toLong() + estCover
        if (plan.isByteCapped && targetBytes > 0L && projectedTrack > targetBytes) {
            projectedTrack = targetBytes
        }
        val ratio = if (sampleItem.originalBytes > 0L) projectedTrack.toDouble() / sampleItem.originalBytes.toDouble() else 0.5
        var projectedBatch = (totalBatchOrig * ratio).toLong() * active.size
        if (primary.mode == AudioTargetMode.TOTAL_BATCH_BUDGET && active.size == 1) {
            projectedBatch = min(projectedBatch, primary.totalBatchBudgetBytes)
        }

        AbPreviewData(
            sourceItem = sampleItem,
            probe = probe,
            plan = plan,
            originalClipFile = origWav,
            compressedClipFile = playableB,
            clipStartSeconds = clipStart,
            clipDurationSeconds = clipDur,
            projectedTrackBytes = projectedTrack,
            projectedBatchBytes = projectedBatch,
            totalBatchOriginalBytes = totalBatchOrig,
            totalBatchCount = allItems.size.coerceAtLeast(1),
            activeProfileCount = active.size,
            tempDir = tempDir
        )
    }
}

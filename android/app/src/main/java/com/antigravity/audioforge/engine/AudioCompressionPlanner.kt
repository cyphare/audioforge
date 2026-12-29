package com.antigravity.audioforge.engine

import com.antigravity.audioforge.model.AudioProbeInfo
import com.antigravity.audioforge.model.AudioQualityPreset
import com.antigravity.audioforge.model.AudioTargetMode
import com.antigravity.audioforge.model.BatchSettings
import com.antigravity.audioforge.model.EncodingPlan
import com.antigravity.audioforge.model.OutputAudioFormat
import com.antigravity.audioforge.model.RateControlMode
import com.antigravity.audioforge.model.SourceMediaKind
import com.antigravity.audioforge.model.TargetProfile
import kotlin.math.abs
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min

object AudioCompressionPlanner {

    private val AUDIO_EXTS = setOf(
        "mp3", "wav", "flac", "m4a", "aac", "ogg", "oga", "opus",
        "wma", "aiff", "aif", "alac", "amr", "ape", "wv", "mka", "ac3", "dts", "mp2"
    )

    private val VIDEO_EXTS = setOf(
        "mp4", "mkv", "mov", "avi", "webm", "wmv", "flv", "ts",
        "mts", "m2ts", "m4v", "3gp", "mpg", "mpeg", "ogv", "vob"
    )

    private val LAME_CBR_BITRATES = intArrayOf(
        8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320
    )

    fun isAudioExtension(ext: String): Boolean = ext.trimStart('.').lowercase() in AUDIO_EXTS
    fun isVideoExtension(ext: String): Boolean = ext.trimStart('.').lowercase() in VIDEO_EXTS
    fun isSupportedExtension(ext: String): Boolean = isAudioExtension(ext) || isVideoExtension(ext)

    fun classifyExtension(ext: String): SourceMediaKind {
        val clean = ext.trimStart('.').lowercase()
        return when {
            clean == "mp3" -> SourceMediaKind.MP3
            clean in AUDIO_EXTS -> SourceMediaKind.OTHER_AUDIO
            else -> SourceMediaKind.VIDEO_EXTRACT
        }
    }

    fun minCodecBitrate(format: OutputAudioFormat): Int = when (format) {
        OutputAudioFormat.OPUS -> 6
        OutputAudioFormat.MP3 -> 8
        OutputAudioFormat.M4A_AAC -> 16
        OutputAudioFormat.OGG_VORBIS -> 24
    }

    fun snapLameBitrateDown(kbps: Int): Int {
        if (kbps <= LAME_CBR_BITRATES.first()) return LAME_CBR_BITRATES.first()
        var best = LAME_CBR_BITRATES.first()
        for (br in LAME_CBR_BITRATES) {
            if (br <= kbps) best = br else break
        }
        return best
    }

    fun normalizeSampleRateForCodec(format: OutputAudioFormat, requestedHz: Int): Int {
        if (requestedHz <= 0) return 0
        val valid = when (format) {
            OutputAudioFormat.OPUS -> intArrayOf(8000, 12000, 16000, 24000, 48000)
            OutputAudioFormat.MP3 -> intArrayOf(8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000)
            OutputAudioFormat.M4A_AAC, OutputAudioFormat.OGG_VORBIS -> return requestedHz.coerceIn(8000, 48000)
        }
        return valid.minByOrNull { abs(it - requestedHz) } ?: 48000
    }

    fun computeItemTargetBytes(originalBytes: Long, profile: TargetProfile, totalBatchOrigBytes: Long): Long {
        return when (profile.mode) {
            AudioTargetMode.QUALITY_PRESET -> 0L
            AudioTargetMode.PERCENTAGE -> {
                val pct = profile.targetPercentage.coerceIn(5, 98)
                max(4096L, (originalBytes * (pct / 100.0)).toLong())
            }
            AudioTargetMode.PER_FILE_MAX_SIZE -> max(8192L, profile.perFileMaxBytes)
            AudioTargetMode.TOTAL_BATCH_BUDGET -> {
                if (totalBatchOrigBytes <= 0L) originalBytes
                else {
                    val share = originalBytes.toDouble() / totalBatchOrigBytes.toDouble()
                    max(4096L, (profile.totalBatchBudgetBytes * 0.97 * share).toLong())
                }
            }
        }
    }

    fun computeEncodingPlan(
        probe: AudioProbeInfo,
        profile: TargetProfile,
        settings: BatchSettings,
        resolvedTargetBytes: Long,
        coverArtBytes: Long
    ): EncodingPlan {
        val isByteCapped = resolvedTargetBytes > 0L && profile.mode != AudioTargetMode.QUALITY_PRESET
        val minKbps = minCodecBitrate(profile.outputFormat)
        val maxKbps = 320
        val duration = max(0.25, if (probe.durationSeconds > 0.0) probe.durationSeconds else 10.0)

        var effectiveKbps: Int
        var useVbrQuality = false
        var vbrVal = 4.0
        var useAbr = false

        if (isByteCapped) {
            val overhead = if (profile.outputFormat == OutputAudioFormat.M4A_AAC) 8192L else 4096L
            val audioBudget = max(2048L, resolvedTargetBytes - coverArtBytes - overhead)
            var computed = floor(((audioBudget * 8.0) / duration / 1000.0) * 0.95).toInt()
            if (profile.customBitrateKbps > 0) {
                computed = min(computed, profile.customBitrateKbps)
            }
            effectiveKbps = computed.coerceIn(minKbps, maxKbps)
            if (profile.outputFormat == OutputAudioFormat.MP3) {
                if (profile.rateControl == RateControlMode.CBR) {
                    effectiveKbps = snapLameBitrateDown(effectiveKbps)
                } else {
                    useAbr = true
                }
            }
        } else {
            if (profile.customBitrateKbps > 0) {
                effectiveKbps = profile.customBitrateKbps.coerceIn(minKbps, maxKbps)
            } else {
                effectiveKbps = profile.qualityPreset.kbps
                vbrVal = profile.qualityPreset.mp3VbrQ.toDouble()
                val wantsVbr = profile.rateControl == RateControlMode.VBR ||
                    (profile.rateControl == RateControlMode.AUTO &&
                        (profile.outputFormat == OutputAudioFormat.MP3 || profile.outputFormat == OutputAudioFormat.OGG_VORBIS) &&
                        effectiveKbps >= 96)
                if (wantsVbr) {
                    if (profile.outputFormat == OutputAudioFormat.MP3) {
                        useVbrQuality = true
                    } else if (profile.outputFormat == OutputAudioFormat.OGG_VORBIS) {
                        useVbrQuality = true
                        vbrVal = when (profile.qualityPreset) {
                            AudioQualityPreset.STUDIO_256 -> 8.0
                            AudioQualityPreset.HIGH_192 -> 6.0
                            AudioQualityPreset.BALANCED_128 -> 4.0
                            else -> 1.0
                        }
                    }
                }
            }
            if (profile.outputFormat == OutputAudioFormat.MP3 && !useVbrQuality && profile.rateControl == RateControlMode.CBR) {
                effectiveKbps = snapLameBitrateDown(effectiveKbps)
            }
        }

        var smartMonoApplied = false
        var channels = profile.channels
        if (channels == 0) {
            channels = if (!isByteCapped && profile.customBitrateKbps <= 0 && profile.qualityPreset.defaultMono) {
                1
            } else {
                (if (probe.channels > 0) probe.channels else 2).coerceIn(1, 2)
            }
            if (settings.enableSmartLowBitrate) {
                val monoThreshold = if (profile.outputFormat == OutputAudioFormat.OPUS) 28 else 56
                if (effectiveKbps < monoThreshold && channels > 1) {
                    channels = 1
                    smartMonoApplied = true
                }
            }
        }

        var sr = profile.sampleRateHz
        if (sr == 0) {
            val srcSr = if (probe.sampleRateHz > 0) min(48000, probe.sampleRateHz) else 44100
            sr = when {
                profile.outputFormat == OutputAudioFormat.OPUS -> if (effectiveKbps < 24) 24000 else 48000
                settings.enableSmartLowBitrate -> when {
                    effectiveKbps < 32 -> 16000
                    effectiveKbps < 56 -> 22050
                    effectiveKbps < 96 -> min(srcSr, 32000)
                    else -> srcSr
                }
                else -> srcSr
            }
        }

        // Enforce OGG Vorbis low-bitrate constraints
        if (profile.outputFormat == OutputAudioFormat.OGG_VORBIS && !useVbrQuality && effectiveKbps < 48) {
            if (profile.channels == 2) {
                effectiveKbps = 48
                sr = min(sr, 22050)
            } else {
                channels = 1
                effectiveKbps = max(24, effectiveKbps)
                sr = min(sr, if (effectiveKbps < 32) 16000 else 22050)
                smartMonoApplied = true
            }
        }

        sr = normalizeSampleRateForCodec(profile.outputFormat, sr)

        // Enforce LAME MP3 MPEG-1 / MPEG-2 / MPEG-2.5 sample-rate & bitrate pairings
        if (profile.outputFormat == OutputAudioFormat.MP3) {
            if (effectiveKbps < 32 && sr >= 32000) {
                sr = if (effectiveKbps < 16) 12000 else 22050
            }
            if (sr <= 24000 && effectiveKbps > 160) effectiveKbps = 160
            if (sr <= 12000 && effectiveKbps > 64) effectiveKbps = 64
        }

        return EncodingPlan(
            outputFormat = profile.outputFormat,
            codecName = profile.outputFormat.codec,
            outputExt = profile.outputFormat.ext,
            useVbrQuality = useVbrQuality,
            vbrQualityValue = vbrVal,
            useAbr = useAbr,
            bitrateKbps = effectiveKbps,
            sampleRateHz = sr,
            channels = channels,
            targetMaxBytes = resolvedTargetBytes,
            isByteCapped = isByteCapped,
            smartMonoApplied = smartMonoApplied
        )
    }

    fun computeOvershootRetryKbps(
        currentKbps: Int,
        actualBytes: Long,
        targetBytes: Long,
        format: OutputAudioFormat
    ): Int {
        val ratio = targetBytes.toDouble() / max(1L, actualBytes).toDouble()
        var scaled = floor(currentKbps * ratio * 0.90).toInt()
        if (scaled >= currentKbps) scaled = currentKbps - 8
        val clamped = max(minCodecBitrate(format), scaled)
        return if (format == OutputAudioFormat.MP3) snapLameBitrateDown(clamped) else clamped
    }

    fun shouldPreSkipAlreadyUnderTarget(
        sourceExt: String,
        originalBytes: Long,
        probe: AudioProbeInfo,
        profile: TargetProfile,
        settings: BatchSettings,
        resolvedTargetBytes: Long
    ): Boolean {
        val hasCleanup = settings.trimSilence || settings.loudnessNormalize
        if (!settings.antiInflationGuard || !settings.skipIfAlreadyUnderTarget || hasCleanup) return false
        if (!sourceExt.trimStart('.').equals(profile.outputFormat.ext, ignoreCase = true)) return false
        if (profile.channels != 0 || profile.sampleRateHz != 0) return false
        if (profile.mode == AudioTargetMode.PER_FILE_MAX_SIZE && resolvedTargetBytes > 0L && originalBytes <= resolvedTargetBytes) {
            return profile.customBitrateKbps == 0 || (probe.bitrateKbps in 1..(profile.customBitrateKbps * 1.05).toInt())
        }
        if (profile.mode == AudioTargetMode.QUALITY_PRESET) {
            val targetKbps = if (profile.customBitrateKbps > 0) profile.customBitrateKbps else profile.qualityPreset.kbps
            return probe.bitrateKbps in 1..(targetKbps * 1.05).toInt()
        }
        return false
    }

    fun shouldTriggerAntiInflation(
        sourceExt: String,
        targetExt: String,
        originalBytes: Long,
        encodedBytes: Long,
        settings: BatchSettings
    ): Boolean {
        if (!settings.antiInflationGuard || settings.trimSilence || settings.loudnessNormalize) return false
        if (!sourceExt.trimStart('.').equals(targetExt.trimStart('.'), ignoreCase = true)) return false
        return encodedBytes >= originalBytes
    }

    fun buildAudioFilterChain(settings: BatchSettings, durationSeconds: Double): String? {
        val filters = mutableListOf<String>()
        if (settings.trimSilence) {
            if (durationSeconds <= 900.0) {
                filters += "silenceremove=start_periods=1:start_duration=0.12:start_threshold=-48dB"
                filters += "areverse"
                filters += "silenceremove=start_periods=1:start_duration=0.20:start_threshold=-48dB"
                filters += "areverse"
            } else {
                filters += "silenceremove=start_periods=1:start_duration=0.15:start_threshold=-48dB:stop_periods=-1:stop_duration=1.5:stop_threshold=-50dB"
            }
        }
        if (settings.loudnessNormalize) {
            filters += "loudnorm=I=-16:TP=-1.5:LRA=11"
        }
        return if (filters.isEmpty()) null else filters.joinToString(",")
    }

    class BatchBudgetTracker(totalOrigBytes: Long, totalBudgetBytes: Long) {
        private var remainingOrigBytes: Long = max(1L, totalOrigBytes)
        private var remainingBudgetBytes: Long = max(4096L, (totalBudgetBytes * 0.97).toLong())

        @Synchronized
        fun claimBudget(itemOrigBytes: Long): Long {
            if (remainingOrigBytes <= 0L) return max(4096L, remainingBudgetBytes)
            val share = (itemOrigBytes.toDouble() / remainingOrigBytes.toDouble()).coerceAtMost(1.0)
            val alloc = max(4096L, (remainingBudgetBytes * share).toLong())
            remainingOrigBytes = max(0L, remainingOrigBytes - itemOrigBytes)
            remainingBudgetBytes = max(4096L, remainingBudgetBytes - alloc)
            return alloc
        }

        @Synchronized
        fun reconcileActual(claimedBudget: Long, actualOutputBytes: Long) {
            val delta = claimedBudget - actualOutputBytes
            remainingBudgetBytes = max(4096L, remainingBudgetBytes + delta)
        }
    }
}

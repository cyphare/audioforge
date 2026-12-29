package com.antigravity.audioforge.model

import java.io.File
import java.util.Locale
import java.util.UUID

enum class SourceMediaKind(val badge: String) {
    MP3("MP3"),
    OTHER_AUDIO("AUDIO"),
    VIDEO_EXTRACT("VID\u2192AUD")
}

enum class OutputAudioFormat(val ext: String, val label: String, val mime: String, val codec: String) {
    MP3("mp3", "MP3", "audio/mpeg", "libmp3lame"),
    OPUS("opus", "Opus", "audio/ogg", "libopus"),
    M4A_AAC("m4a", "M4A", "audio/mp4", "aac"),
    OGG_VORBIS("ogg", "OGG", "audio/ogg", "libvorbis")
}

enum class AudioTargetMode(val title: String) {
    PERCENTAGE("Target %"),
    PER_FILE_MAX_SIZE("Max File Size"),
    TOTAL_BATCH_BUDGET("Total Batch Budget"),
    QUALITY_PRESET("Quality Preset")
}

enum class PlatformQuickTarget(val label: String, val maxBytes: Long) {
    DISCORD_10MB("Discord 10MB", 9_800_000L),
    WHATSAPP_16MB("WhatsApp 16MB", 15_500_000L),
    EMAIL_25MB("Email 25MB", 24_500_000L),
    VOICE_2MB("Voice 2MB", 2L * 1024L * 1024L),
    TINY_500KB("Tiny 500KB", 500L * 1024L)
}

enum class AudioQualityPreset(val label: String, val kbps: Int, val mp3VbrQ: Int, val defaultMono: Boolean) {
    STUDIO_256("Studio High (256k)", 256, 0, false),
    HIGH_192("High Music (192k)", 192, 2, false),
    BALANCED_128("Balanced (128k)", 128, 5, false),
    COMPACT_64("Compact (64k)", 64, 8, false),
    VOICE_32_MONO("Voice (32k Mono)", 32, 9, true),
    ULTRA_24_MONO("Ultra Voice (24k Mono)", 24, 9, true)
}

enum class RateControlMode(val label: String) {
    AUTO("Auto"),
    CBR("CBR"),
    VBR("VBR")
}

enum class MetadataPolicy(val label: String) {
    SMART_SHRINK("Smart Shrink Cover + Keep ID3"),
    KEEP_ORIGINAL("Keep Original Cover + ID3"),
    STRIP_ALL("Strip All Metadata & Cover")
}

enum class QueueItemStatus {
    QUEUED,
    PROCESSING,
    DONE,
    SKIPPED,
    FAILED,
    CANCELLED
}

data class TargetProfile(
    val id: String = UUID.randomUUID().toString().take(8),
    val name: String,
    val folderSlug: String,
    val enabled: Boolean = false,
    val outputFormat: OutputAudioFormat = OutputAudioFormat.MP3,
    val mode: AudioTargetMode = AudioTargetMode.QUALITY_PRESET,
    val targetPercentage: Int = 50,
    val perFileMaxBytes: Long = 2L * 1024L * 1024L,
    val totalBatchBudgetBytes: Long = 50L * 1024L * 1024L,
    val qualityPreset: AudioQualityPreset = AudioQualityPreset.BALANCED_128,
    val rateControl: RateControlMode = RateControlMode.AUTO,
    val customBitrateKbps: Int = 0,
    val sampleRateHz: Int = 0,
    val channels: Int = 0
) {
    fun summary(): String {
        val fmt = outputFormat.label
        return when (mode) {
            AudioTargetMode.PERCENTAGE -> "$fmt \u2022 $targetPercentage% size"
            AudioTargetMode.PER_FILE_MAX_SIZE -> "$fmt \u2022 \u2264 ${formatBytes(perFileMaxBytes)}"
            AudioTargetMode.TOTAL_BATCH_BUDGET -> "$fmt \u2022 Batch ${formatBytes(totalBatchBudgetBytes)}"
            AudioTargetMode.QUALITY_PRESET -> {
                if (customBitrateKbps > 0) {
                    "$fmt \u2022 ${customBitrateKbps}k${if (channels == 1) " Mono" else ""}"
                } else {
                    "$fmt \u2022 ${qualityPreset.label}"
                }
            }
        }
    }

    companion object {
        fun defaultFanOutProfiles(): List<TargetProfile> = listOf(
            TargetProfile(
                id = "p_192",
                name = "Music 192k MP3",
                folderSlug = "Music_192k_MP3",
                enabled = true,
                outputFormat = OutputAudioFormat.MP3,
                mode = AudioTargetMode.QUALITY_PRESET,
                qualityPreset = AudioQualityPreset.HIGH_192
            ),
            TargetProfile(
                id = "p_128",
                name = "Standard 128k MP3",
                folderSlug = "Standard_128k_MP3",
                enabled = false,
                outputFormat = OutputAudioFormat.MP3,
                mode = AudioTargetMode.QUALITY_PRESET,
                qualityPreset = AudioQualityPreset.BALANCED_128
            ),
            TargetProfile(
                id = "p_64",
                name = "Compact 64k MP3",
                folderSlug = "Compact_64k_MP3",
                enabled = false,
                outputFormat = OutputAudioFormat.MP3,
                mode = AudioTargetMode.QUALITY_PRESET,
                qualityPreset = AudioQualityPreset.COMPACT_64
            ),
            TargetProfile(
                id = "p_32",
                name = "Voice 32k Mono MP3",
                folderSlug = "Voice_32k_Mono_MP3",
                enabled = true,
                outputFormat = OutputAudioFormat.MP3,
                mode = AudioTargetMode.QUALITY_PRESET,
                qualityPreset = AudioQualityPreset.VOICE_32_MONO,
                channels = 1
            ),
            TargetProfile(
                id = "p_opus",
                name = "UltraVoice 24k Opus",
                folderSlug = "UltraVoice_24k_Opus",
                enabled = false,
                outputFormat = OutputAudioFormat.OPUS,
                mode = AudioTargetMode.QUALITY_PRESET,
                qualityPreset = AudioQualityPreset.ULTRA_24_MONO,
                channels = 1
            ),
            TargetProfile(
                id = "p_discord",
                name = "Discord \u2264 10MB MP3",
                folderSlug = "Discord_10MB_MP3",
                enabled = false,
                outputFormat = OutputAudioFormat.MP3,
                mode = AudioTargetMode.PER_FILE_MAX_SIZE,
                perFileMaxBytes = PlatformQuickTarget.DISCORD_10MB.maxBytes
            )
        )

        fun sanitizeSlug(raw: String): String {
            val cleaned = raw.trim().replace(Regex("""[^A-Za-z0-9_-]+"""), "_").trim('_')
            return cleaned.ifEmpty { "Target" }
        }
    }
}

data class BatchSettings(
    val outputFormat: OutputAudioFormat = OutputAudioFormat.MP3,
    val mode: AudioTargetMode = AudioTargetMode.PERCENTAGE,
    val targetPercentage: Int = 50,
    val perFileMaxBytes: Long = 2L * 1024L * 1024L,
    val totalBatchBudgetBytes: Long = 50L * 1024L * 1024L,
    val qualityPreset: AudioQualityPreset = AudioQualityPreset.BALANCED_128,
    val enableMultiTargetFanOut: Boolean = false,
    val fanOutProfiles: List<TargetProfile> = TargetProfile.defaultFanOutProfiles(),
    val rateControl: RateControlMode = RateControlMode.AUTO,
    val customBitrateKbps: Int = 0,
    val sampleRateHz: Int = 0,
    val channels: Int = 0,
    val enableSmartLowBitrate: Boolean = true,
    val antiInflationGuard: Boolean = true,
    val skipIfAlreadyUnderTarget: Boolean = true,
    val metadataPolicy: MetadataPolicy = MetadataPolicy.SMART_SHRINK,
    val trimSilence: Boolean = false,
    val loudnessNormalize: Boolean = false,
    val customOutputTreeUri: String? = null
) {
    fun buildPrimaryProfile(): TargetProfile {
        val base = TargetProfile(
            id = "primary",
            name = "",
            folderSlug = "",
            enabled = true,
            outputFormat = outputFormat,
            mode = mode,
            targetPercentage = targetPercentage,
            perFileMaxBytes = perFileMaxBytes,
            totalBatchBudgetBytes = totalBatchBudgetBytes,
            qualityPreset = qualityPreset,
            rateControl = rateControl,
            customBitrateKbps = customBitrateKbps,
            sampleRateHz = sampleRateHz,
            channels = channels
        )
        val summary = base.summary()
        return base.copy(name = summary, folderSlug = TargetProfile.sanitizeSlug(summary))
    }

    fun activeProfiles(): List<TargetProfile> {
        if (enableMultiTargetFanOut) {
            val enabled = fanOutProfiles.filter { it.enabled }
            if (enabled.isNotEmpty()) return enabled
        }
        return listOf(buildPrimaryProfile())
    }
}

data class AudioProbeInfo(
    val durationSeconds: Double = 0.0,
    val audioCodec: String = "unknown",
    val sampleRateHz: Int = 44100,
    val channels: Int = 2,
    val bitrateKbps: Int = 0,
    val hasAudioStream: Boolean = false,
    val hasAttachedCoverArt: Boolean = false,
    val title: String = "",
    val artist: String = ""
)

data class EncodingPlan(
    val outputFormat: OutputAudioFormat,
    val codecName: String,
    val outputExt: String,
    val useVbrQuality: Boolean,
    val vbrQualityValue: Double,
    val useAbr: Boolean,
    val bitrateKbps: Int,
    val sampleRateHz: Int,
    val channels: Int,
    val targetMaxBytes: Long,
    val isByteCapped: Boolean,
    val smartMonoApplied: Boolean
) {
    fun summaryLabel(): String {
        val ch = if (channels == 1) "Mono" else "Stereo"
        val rate = if (useVbrQuality) {
            String.format(Locale.US, "VBR q%.0f", vbrQualityValue)
        } else {
            "${bitrateKbps}k${if (useAbr) " ABR" else ""}"
        }
        return String.format(Locale.US, "%s %s \u2022 %.1fkHz %s", outputFormat.label, rate, sampleRateHz / 1000.0, ch)
    }
}

data class AudioQueueItem(
    val id: String = UUID.randomUUID().toString().take(8),
    val displayName: String,
    val relativeFolder: String = "",
    val localCacheFile: File,
    val kind: SourceMediaKind,
    val originalBytes: Long,
    val durationSeconds: Double = 0.0,
    val status: QueueItemStatus = QueueItemStatus.QUEUED,
    val statusText: String = "Queued",
    val progress: Float = 0f,
    val outputSummary: String = "",
    val outputBytes: Long = 0L,
    val errorMessage: String? = null
)

data class EncodedOutput(
    val id: String = UUID.randomUUID().toString().take(8),
    val displayName: String,
    val profileLabel: String,
    val cacheFile: File,
    val savedDisplayPath: String,
    val mimeType: String,
    val originalBytes: Long,
    val outputBytes: Long,
    val formatSummary: String,
    val coverSummary: String,
    val skipped: Boolean = false
)

data class AbPreviewData(
    val sourceItem: AudioQueueItem,
    val probe: AudioProbeInfo,
    val plan: EncodingPlan,
    val originalClipFile: File,
    val compressedClipFile: File,
    val clipStartSeconds: Double,
    val clipDurationSeconds: Double,
    val projectedTrackBytes: Long,
    val projectedBatchBytes: Long,
    val totalBatchOriginalBytes: Long,
    val totalBatchCount: Int,
    val activeProfileCount: Int,
    val tempDir: File
)

fun formatBytes(bytes: Long): String {
    val b = bytes.coerceAtLeast(0L)
    return when {
        b < 1024L -> "$b B"
        b < 1024L * 1024L -> String.format(Locale.US, "%.1f KB", b / 1024.0)
        b < 1024L * 1024L * 1024L -> String.format(Locale.US, "%.2f MB", b / (1024.0 * 1024.0))
        else -> String.format(Locale.US, "%.2f GB", b / (1024.0 * 1024.0 * 1024.0))
    }
}

fun formatDuration(sec: Double): String {
    if (sec <= 0.01) return "\u2014"
    val total = Math.round(sec).toInt()
    val h = total / 3600
    val m = (total % 3600) / 60
    val s = total % 60
    return if (h > 0) String.format(Locale.US, "%d:%02d:%02d", h, m, s)
    else String.format(Locale.US, "%d:%02d", m, s)
}

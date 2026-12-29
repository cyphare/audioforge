package com.antigravity.audioforge.engine

import android.content.Context
import com.antigravity.audioforge.model.AudioProbeInfo
import com.yausername.ffmpeg.FFmpeg
import java.io.BufferedReader
import java.io.File
import java.io.InputStreamReader
import java.util.Collections

data class FfmpegExecResult(
    val exitCode: Int,
    val output: String
)

object FfmpegBridge {
    @Volatile private var ready = false
    private val activeProcesses = Collections.synchronizedSet(HashSet<Process>())

    private val rxDuration = Regex("""Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)""", RegexOption.IGNORE_CASE)
    private val rxTime = Regex("""time=(\d+):(\d+):(\d+(?:\.\d+)?)""", RegexOption.IGNORE_CASE)
    private val rxAudioStream = Regex("""Stream\s+#\d+:\d+(?:\[[^\]]+])?(?:\([^)]+\))?:\s*Audio:\s*([a-zA-Z0-9_]+)(.*)""", RegexOption.IGNORE_CASE)
    private val rxSampleRate = Regex("""(\d{4,6})\s*Hz""", RegexOption.IGNORE_CASE)
    private val rxBitrate = Regex("""(\d+)\s*kb/s""", RegexOption.IGNORE_CASE)
    private val rxAttachedPic = Regex("""Stream\s+#\d+:\d+.*Video:.*(?:attached pic|mjpeg|png)""", RegexOption.IGNORE_CASE)

    fun ensureInit(ctx: Context) {
        if (!ready) {
            synchronized(this) {
                if (!ready) {
                    FFmpeg.getInstance().init(ctx.applicationContext)
                    ready = true
                }
            }
        }
    }

    private fun ffmpegBinary(ctx: Context): File = File(ctx.applicationInfo.nativeLibraryDir, "libffmpeg.so")
    private fun ffmpegLibDir(ctx: Context): File = File(ctx.noBackupFilesDir, "youtubedl-android/packages/ffmpeg/usr/lib")

    fun engineBadgeSummary(ctx: Context): String {
        return runCatching {
            val res = runRaw(ctx, listOf("-hide_banner", "-encoders"))
            val codecs = mutableListOf<String>()
            if (res.output.contains("libmp3lame", ignoreCase = true)) codecs += "MP3"
            if (res.output.contains("libopus", ignoreCase = true)) codecs += "Opus"
            if (res.output.contains(" aac ", ignoreCase = true)) codecs += "AAC"
            if (res.output.contains("libvorbis", ignoreCase = true)) codecs += "OGG"
            if (codecs.isNotEmpty()) "Offline Ready: ${codecs.joinToString(" \u2022 ")}" else "Offline FFmpeg Ready"
        }.getOrDefault("Offline FFmpeg Ready")
    }

    fun runRaw(
        ctx: Context,
        args: List<String>,
        durationForProgress: Double = 0.0,
        onProgress: ((Float) -> Unit)? = null
    ): FfmpegExecResult {
        ensureInit(ctx)
        val bin = ffmpegBinary(ctx)
        if (!bin.exists()) {
            throw IllegalStateException("Bundled libffmpeg.so missing from native library dir")
        }

        val cmd = ArrayList<String>(args.size + 4)
        cmd += bin.absolutePath
        cmd += "-y"
        cmd += "-hide_banner"
        cmd += "-nostdin"
        cmd.addAll(args)

        val pb = ProcessBuilder(cmd).redirectErrorStream(true)
        pb.environment()["LD_LIBRARY_PATH"] = ffmpegLibDir(ctx).absolutePath
        pb.environment()["TMPDIR"] = ctx.cacheDir.absolutePath

        val proc = pb.start()
        activeProcesses.add(proc)
        val sb = StringBuilder()
        try {
            BufferedReader(InputStreamReader(proc.inputStream)).use { reader ->
                var line: String?
                while (reader.readLine().also { line = it } != null) {
                    val text = line ?: continue
                    if (sb.length < 16000) sb.appendLine(text)
                    if (onProgress != null && durationForProgress > 0.1) {
                        val mt = rxTime.find(text)
                        if (mt != null) {
                            val h = mt.groupValues[1].toDoubleOrNull() ?: 0.0
                            val m = mt.groupValues[2].toDoubleOrNull() ?: 0.0
                            val s = mt.groupValues[3].toDoubleOrNull() ?: 0.0
                            val sec = h * 3600.0 + m * 60.0 + s
                            onProgress((sec / durationForProgress).toFloat().coerceIn(0f, 0.99f))
                        }
                    }
                }
            }
            val code = proc.waitFor()
            return FfmpegExecResult(code, sb.toString())
        } finally {
            activeProcesses.remove(proc)
            runCatching { proc.destroy() }
        }
    }

    fun probeMedia(ctx: Context, file: File): AudioProbeInfo {
        val res = runRaw(ctx, listOf("-i", file.absolutePath))
        val text = res.output
        var duration = 0.0
        rxDuration.find(text)?.let { md ->
            val h = md.groupValues[1].toDoubleOrNull() ?: 0.0
            val m = md.groupValues[2].toDoubleOrNull() ?: 0.0
            val s = md.groupValues[3].toDoubleOrNull() ?: 0.0
            duration = h * 3600.0 + m * 60.0 + s
        }

        val isAudioContainer = AudioCompressionPlanner.isAudioExtension(file.extension)
        var hasAudio = false
        var codec = "unknown"
        var sampleRate = 44100
        var channels = 2
        var bitrate = 0
        var hasCover = false
        var title = ""
        var artist = ""

        for (rawLine in text.lines()) {
            if (!hasAudio) {
                rxAudioStream.find(rawLine)?.let { ma ->
                    hasAudio = true
                    codec = ma.groupValues[1].trim().lowercase()
                    val tail = ma.groupValues[2]
                    rxSampleRate.find(tail)?.groupValues?.get(1)?.toIntOrNull()?.let { if (it > 0) sampleRate = it }
                    channels = when {
                        tail.contains("mono", ignoreCase = true) -> 1
                        tail.contains("5.1", ignoreCase = true) -> 6
                        else -> 2
                    }
                    rxBitrate.find(tail)?.groupValues?.get(1)?.toIntOrNull()?.let { if (it > 0) bitrate = it }
                }
            }
            if (isAudioContainer && !hasCover && rxAttachedPic.containsMatchIn(rawLine)) {
                hasCover = true
            }
            val t = rawLine.trim()
            if (title.isEmpty() && t.startsWith("title", ignoreCase = true) && t.contains(':')) {
                title = t.substringAfter(':').trim()
            } else if (artist.isEmpty() && t.startsWith("artist", ignoreCase = true) && t.contains(':')) {
                artist = t.substringAfter(':').trim()
            }
        }

        if (bitrate <= 0 && duration > 0.25 && isAudioContainer && file.exists()) {
            bitrate = ((file.length() * 8.0) / duration / 1000.0).toInt().coerceAtLeast(8)
        }

        return AudioProbeInfo(
            durationSeconds = duration,
            audioCodec = codec,
            sampleRateHz = sampleRate,
            channels = channels,
            bitrateKbps = bitrate,
            hasAudioStream = hasAudio,
            hasAttachedCoverArt = hasCover,
            title = title,
            artist = artist
        )
    }

    fun cancelAllActive() {
        val snapshot = synchronized(activeProcesses) { activeProcesses.toList() }
        for (p in snapshot) {
            runCatching { p.destroyForcibly() }
        }
    }
}

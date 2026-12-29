package com.antigravity.audioforge

import com.antigravity.audioforge.engine.AudioCompressionPlanner
import com.antigravity.audioforge.model.*
import org.junit.Assert.*
import org.junit.Test

class AudioCompressionPlannerTest {

    @Test
    fun lameCbrBitrateAlwaysSnapsDown() {
        assertEquals(96, AudioCompressionPlanner.snapLameBitrateDown(105))
        assertEquals(128, AudioCompressionPlanner.snapLameBitrateDown(128))
        assertEquals(8, AudioCompressionPlanner.snapLameBitrateDown(5))
        assertEquals(320, AudioCompressionPlanner.snapLameBitrateDown(400))
    }

    @Test
    fun opusSampleRateNormalizesInvalidHz() {
        assertEquals(48000, AudioCompressionPlanner.normalizeSampleRateForCodec(OutputAudioFormat.OPUS, 44100))
        assertEquals(24000, AudioCompressionPlanner.normalizeSampleRateForCodec(OutputAudioFormat.OPUS, 22050))
        assertEquals(16000, AudioCompressionPlanner.normalizeSampleRateForCodec(OutputAudioFormat.OPUS, 16000))
    }

    @Test
    fun coverArtBudgetSubtractedFromTargetBitrate() {
        val probe = AudioProbeInfo(durationSeconds = 60.0, sampleRateHz = 44100, channels = 2, hasAudioStream = true)
        val profile = TargetProfile(
            name = "Max 300KB",
            folderSlug = "Max_300KB",
            outputFormat = OutputAudioFormat.MP3,
            mode = AudioTargetMode.PER_FILE_MAX_SIZE,
            perFileMaxBytes = 300L * 1024L,
            rateControl = RateControlMode.CBR
        )
        val planNoCover = AudioCompressionPlanner.computeEncodingPlan(probe, profile, BatchSettings(), 300L * 1024L, 0L)
        val planBigCover = AudioCompressionPlanner.computeEncodingPlan(probe, profile, BatchSettings(), 300L * 1024L, 120L * 1024L)
        assertTrue("Expected lower audio kbps when cover art consumes budget", planBigCover.bitrateKbps < planNoCover.bitrateKbps)
    }

    @Test
    fun smartLowBitrateTriggersAutoMonoAndSteppedSampleRate() {
        val probe = AudioProbeInfo(durationSeconds = 180.0, sampleRateHz = 44100, channels = 2, hasAudioStream = true)
        val profile = TargetProfile(
            name = "Small Voice",
            folderSlug = "Small_Voice",
            outputFormat = OutputAudioFormat.MP3,
            mode = AudioTargetMode.PER_FILE_MAX_SIZE,
            perFileMaxBytes = 800L * 1024L // ~34 kbps over 3 minutes
        )
        val plan = AudioCompressionPlanner.computeEncodingPlan(probe, profile, BatchSettings(enableSmartLowBitrate = true), 800L * 1024L, 0L)
        assertEquals(1, plan.channels)
        assertTrue(plan.smartMonoApplied)
        assertTrue("Expected stepped down sample rate <= 24000 Hz, got ${plan.sampleRateHz}", plan.sampleRateHz <= 24000)
    }

    @Test
    fun vorbisLowBitrateSafetyEnforcesMonoAndFloor() {
        val probe = AudioProbeInfo(durationSeconds = 300.0, sampleRateHz = 48000, channels = 2, hasAudioStream = true)
        val profile = TargetProfile(
            name = "Tiny OGG",
            folderSlug = "Tiny_OGG",
            outputFormat = OutputAudioFormat.OGG_VORBIS,
            mode = AudioTargetMode.PER_FILE_MAX_SIZE,
            perFileMaxBytes = 500L * 1024L // ~12 kbps raw -> must clamp to safe Vorbis 24k mono
        )
        val plan = AudioCompressionPlanner.computeEncodingPlan(probe, profile, BatchSettings(), 500L * 1024L, 0L)
        assertEquals(1, plan.channels)
        assertTrue(plan.bitrateKbps >= 24)
        assertTrue(plan.sampleRateHz <= 22050)
    }

    @Test
    fun totalBatchBudgetRedistributesSlackAcrossItems() {
        val totalBudget = 1_000_000L
        val tracker = AudioCompressionPlanner.BatchBudgetTracker(totalOrigBytes = 4_000_000L, totalBudgetBytes = totalBudget)
        val c1 = tracker.claimBudget(2_000_000L)
        // First item came in much smaller than its claim -> returns slack
        tracker.reconcileActual(c1, 200_000L)
        val c2 = tracker.claimBudget(2_000_000L)
        assertTrue("Second item should receive redistributed slack ($c2 > $c1)", c2 > c1)
        assertTrue("Combined outputs must stay <= total budget", 200_000L + c2 <= totalBudget)
    }

    @Test
    fun multiTargetFanOutReturnsCheckedProfilesOrPrimaryFallback() {
        val sOff = BatchSettings(enableMultiTargetFanOut = false)
        assertEquals(1, sOff.activeProfiles().size)

        val sOn = BatchSettings(enableMultiTargetFanOut = true)
        assertEquals(2, sOn.activeProfiles().size) // Default has Music 192k + Voice 32k enabled

        val sNoneChecked = BatchSettings(
            enableMultiTargetFanOut = true,
            fanOutProfiles = TargetProfile.defaultFanOutProfiles().map { it.copy(enabled = false) }
        )
        assertEquals(1, sNoneChecked.activeProfiles().size) // Falls back to primary safely
    }

    @Test
    fun antiInflationGuardPreventsGrowingSameFormatMp3() {
        val settings = BatchSettings(antiInflationGuard = true, trimSilence = false, loudnessNormalize = false)
        assertTrue(AudioCompressionPlanner.shouldTriggerAntiInflation("mp3", "mp3", 100_000L, 140_000L, settings))
        assertFalse(AudioCompressionPlanner.shouldTriggerAntiInflation("wav", "mp3", 100_000L, 140_000L, settings))
        assertFalse(AudioCompressionPlanner.shouldTriggerAntiInflation("mp3", "mp3", 100_000L, 80_000L, settings))

        val withTrim = settings.copy(trimSilence = true)
        assertFalse(AudioCompressionPlanner.shouldTriggerAntiInflation("mp3", "mp3", 100_000L, 140_000L, withTrim))
    }

    @Test
    fun silenceTrimGuardsLongAudioFromAreverse() {
        val s = BatchSettings(trimSilence = true, loudnessNormalize = true)
        val shortChain = AudioCompressionPlanner.buildAudioFilterChain(s, 180.0)!!
        val longChain = AudioCompressionPlanner.buildAudioFilterChain(s, 3600.0)!!
        assertTrue(shortChain.contains("areverse"))
        assertFalse(longChain.contains("areverse"))
        assertTrue(longChain.contains("loudnorm"))
    }
}

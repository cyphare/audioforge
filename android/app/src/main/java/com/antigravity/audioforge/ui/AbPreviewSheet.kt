package com.antigravity.audioforge.ui

import android.media.MediaPlayer
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Headphones
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.antigravity.audioforge.model.AbPreviewData
import com.antigravity.audioforge.model.formatBytes
import com.antigravity.audioforge.model.formatDuration
import kotlinx.coroutines.delay
import java.util.Locale

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AbPreviewSheet(
    preview: AbPreviewData,
    onDismiss: () -> Unit
) {
    var playingCompressed by remember { mutableStateOf(true) }
    var isPlaying by remember { mutableStateOf(false) }
    var positionMs by remember { mutableIntStateOf(0) }
    var durationMs by remember { mutableIntStateOf((preview.clipDurationSeconds * 1000).toInt().coerceAtLeast(1000)) }

    val playerHolder = remember { mutableStateOf<MediaPlayer?>(null) }

    fun stopPlayer() {
        runCatching {
            playerHolder.value?.stop()
            playerHolder.value?.release()
        }
        playerHolder.value = null
        isPlaying = false
    }

    fun startTrack(compressed: Boolean) {
        val resumeMs = runCatching { playerHolder.value?.currentPosition }.getOrNull() ?: positionMs
        stopPlayer()
        val file = if (compressed) preview.compressedClipFile else preview.originalClipFile
        if (!file.exists()) return
        runCatching {
            val mp = MediaPlayer().apply {
                setDataSource(file.absolutePath)
                prepare()
                durationMs = duration.coerceAtLeast(1000)
                if (resumeMs in 50 until (duration - 150)) {
                    seekTo(resumeMs)
                }
                setOnCompletionListener {
                    isPlaying = false
                    positionMs = 0
                }
                start()
            }
            playerHolder.value = mp
            playingCompressed = compressed
            isPlaying = true
        }
    }

    LaunchedEffect(isPlaying) {
        while (isPlaying) {
            runCatching {
                playerHolder.value?.let { mp ->
                    if (mp.isPlaying) {
                        positionMs = mp.currentPosition
                    }
                }
            }
            delay(100)
        }
    }

    DisposableEffect(preview.tempDir) {
        onDispose {
            stopPlayer()
            runCatching { preview.tempDir.deleteRecursively() }
        }
    }

    val deltaPct = if (preview.sourceItem.originalBytes > 0L) {
        ((preview.projectedTrackBytes - preview.sourceItem.originalBytes).toDouble() / preview.sourceItem.originalBytes.toDouble()) * 100.0
    } else 0.0

    ModalBottomSheet(
        onDismissRequest = {
            stopPlayer()
            onDismiss()
        },
        containerColor = PanelColor,
        contentColor = TextPrimaryColor
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 18.dp)
                .padding(bottom = 26.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(Icons.Default.Headphones, contentDescription = null, tint = SkyAccent, modifier = Modifier.size(22.dp))
                Spacer(Modifier.width(8.dp))
                Column(Modifier.weight(1f)) {
                    Text("A/B Audio Sample Preview", fontWeight = FontWeight.Bold, fontSize = 16.sp, color = TextPrimaryColor)
                    Text(
                        preview.sourceItem.displayName,
                        fontSize = 12.sp,
                        color = TextMutedColor,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
                Surface(
                    shape = RoundedCornerShape(8.dp),
                    color = if (deltaPct <= 0) OkGreenSoft else WarnAmberSoft,
                    border = BorderStroke(1.dp, if (deltaPct <= 0) OkGreen else WarnAmber)
                ) {
                    Text(
                        String.format(Locale.US, "%+.1f%%", deltaPct),
                        modifier = Modifier.padding(horizontal = 9.dp, vertical = 4.dp),
                        fontWeight = FontWeight.Bold,
                        fontSize = 12.5.sp,
                        color = if (deltaPct <= 0) OkGreen else WarnAmber
                    )
                }
            }

            // Comparison cards
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Surface(
                    modifier = Modifier.weight(1f),
                    shape = RoundedCornerShape(10.dp),
                    color = PanelInnerColor,
                    border = BorderStroke(1.dp, if (isPlaying && !playingCompressed) SkyAccent else LineColor)
                ) {
                    Column(Modifier.padding(10.dp)) {
                        Text("A \u2022 ORIGINAL", fontSize = 10.5.sp, fontWeight = FontWeight.Bold, color = TextMutedColor)
                        Spacer(Modifier.height(3.dp))
                        Text(formatBytes(preview.sourceItem.originalBytes), fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                        Text(
                            "${preview.probe.audioCodec.uppercase()} ${preview.probe.bitrateKbps}k \u2022 ${if (preview.probe.channels == 1) "Mono" else "Stereo"}",
                            fontSize = 11.sp,
                            color = TextMutedColor
                        )
                    }
                }
                Surface(
                    modifier = Modifier.weight(1f),
                    shape = RoundedCornerShape(10.dp),
                    color = PanelInnerColor,
                    border = BorderStroke(1.dp, if (isPlaying && playingCompressed) OkGreen else LineColor)
                ) {
                    Column(Modifier.padding(10.dp)) {
                        Text("B \u2022 COMPRESSED", fontSize = 10.5.sp, fontWeight = FontWeight.Bold, color = OkGreen)
                        Spacer(Modifier.height(3.dp))
                        Text("~${formatBytes(preview.projectedTrackBytes)}", fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = OkGreen)
                        Text(
                            preview.plan.summaryLabel(),
                            fontSize = 11.sp,
                            color = TextMutedColor,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                    }
                }
            }

            // Synced A/B buttons
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(
                    onClick = { startTrack(false) },
                    modifier = Modifier.weight(1f),
                    border = BorderStroke(1.dp, if (isPlaying && !playingCompressed) SkyAccent else LineColor),
                    colors = ButtonDefaults.outlinedButtonColors(
                        containerColor = if (isPlaying && !playingCompressed) AccentSoft else Color.Transparent,
                        contentColor = TextPrimaryColor
                    )
                ) {
                    Icon(Icons.Default.PlayArrow, null, Modifier.size(16.dp))
                    Spacer(Modifier.width(4.dp))
                    Text("Listen A", fontSize = 12.5.sp)
                }

                Button(
                    onClick = { startTrack(true) },
                    modifier = Modifier.weight(1f),
                    colors = ButtonDefaults.buttonColors(
                        containerColor = if (isPlaying && playingCompressed) OkGreen else SkyAccent,
                        contentColor = Color.White
                    )
                ) {
                    Icon(Icons.Default.PlayArrow, null, Modifier.size(16.dp))
                    Spacer(Modifier.width(4.dp))
                    Text("Listen B", fontSize = 12.5.sp)
                }

                OutlinedButton(
                    onClick = { stopPlayer(); positionMs = 0 },
                    border = BorderStroke(1.dp, LineColor),
                    colors = ButtonDefaults.outlinedButtonColors(contentColor = TextMutedColor),
                    contentPadding = PaddingValues(horizontal = 12.dp)
                ) {
                    Icon(Icons.Default.Stop, "Stop", Modifier.size(18.dp))
                }
            }

            // Scrubber
            Column {
                Slider(
                    value = positionMs.toFloat().coerceIn(0f, durationMs.toFloat()),
                    onValueChange = { v ->
                        positionMs = v.toInt()
                        runCatching { playerHolder.value?.seekTo(positionMs) }
                    },
                    valueRange = 0f..durationMs.toFloat(),
                    colors = SliderDefaults.colors(
                        thumbColor = if (playingCompressed) OkGreen else SkyAccent,
                        activeTrackColor = if (playingCompressed) OkGreen else SkyAccent
                    )
                )
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    Text(
                        if (isPlaying) {
                            if (playingCompressed) "Playing B: Compressed" else "Playing A: Original"
                        } else "Switch A \u2194 B mid-clip in sync",
                        fontSize = 11.sp,
                        color = if (isPlaying) (if (playingCompressed) OkGreen else SkyAccent) else TextMutedColor
                    )
                    Text(
                        "${formatDuration(positionMs / 1000.0)} / ${formatDuration(durationMs / 1000.0)}",
                        fontSize = 11.sp,
                        color = TextMutedColor
                    )
                }
            }

            // Projected Batch Banner
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(10.dp))
                    .background(AccentSoft)
                    .padding(11.dp)
            ) {
                val profNote = if (preview.activeProfileCount > 1) " \u00D7 ${preview.activeProfileCount} targets" else ""
                Text(
                    "Projected Batch (${preview.totalBatchCount} files$profNote): ${formatBytes(preview.totalBatchOriginalBytes)} \u2192 ~${formatBytes(preview.projectedBatchBytes)}",
                    fontSize = 12.sp,
                    color = TextPrimaryColor,
                    fontWeight = FontWeight.Medium
                )
            }
        }
    }
}

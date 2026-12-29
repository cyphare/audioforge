package com.antigravity.audioforge.ui

import android.content.Intent
import android.media.MediaPlayer
import android.net.Uri
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.antigravity.audioforge.engine.AudioBatchEngine
import com.antigravity.audioforge.engine.FfmpegBridge
import com.antigravity.audioforge.model.*
import com.antigravity.audioforge.storage.AudioStorage
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Locale
import kotlin.math.roundToInt

val BgColor = Color(0xFF0B0F17)
val PanelColor = Color(0xFF131926)
val PanelInnerColor = Color(0xFF1C2436)
val LineColor = Color(0xFF253047)
val SkyAccent = Color(0xFF0EA5E9)
val AccentSoft = Color(0xFF11263D)
val PurpleAccent = Color(0xFFA855F7)
val OkGreen = Color(0xFF10B981)
val OkGreenSoft = Color(0xFF0F2E26)
val WarnAmber = Color(0xFFF59E0B)
val WarnAmberSoft = Color(0xFF332611)
val DangerRed = Color(0xFFEF4444)
val TextPrimaryColor = Color(0xFFF8FAFC)
val TextSecondaryColor = Color(0xFFCBD5E1)
val TextMutedColor = Color(0xFF94A3B8)

private val AudioForgeDarkScheme = darkColorScheme(
    primary = SkyAccent,
    onPrimary = Color.White,
    background = BgColor,
    onBackground = TextPrimaryColor,
    surface = PanelColor,
    onSurface = TextPrimaryColor,
    surfaceVariant = PanelInnerColor,
    onSurfaceVariant = TextSecondaryColor,
    outline = LineColor
)

@Composable
fun AudioForgeApp(incomingUris: List<Uri>) {
    val ctx = LocalContext.current
    val scope = rememberCoroutineScope()

    var selectedTab by remember { mutableIntStateOf(0) } // 0=Queue, 1=Targets, 2=Outputs
    var engineStatus by remember { mutableStateOf("Initializing offline FFmpeg...") }
    var settings by remember { mutableStateOf(BatchSettings()) }
    val queue = remember { mutableStateListOf<AudioQueueItem>() }
    val outputs = remember { mutableStateListOf<EncodedOutput>() }

    var isRunning by remember { mutableStateOf(false) }
    var isPaused by remember { mutableStateOf(false) }
    var batchJob by remember { mutableStateOf<Job?>(null) }
    var batchProgress by remember { mutableFloatStateOf(0f) }
    var batchStatusText by remember { mutableStateOf("Ready \u2014 pick MP3s, audio, or videos to compress offline") }

    var activePreview by remember { mutableStateOf<AbPreviewData?>(null) }
    var previewLoading by remember { mutableStateOf(false) }

    // Inline output playback
    var playingOutputId by remember { mutableStateOf<String?>(null) }
    val outputPlayer = remember { mutableStateOf<MediaPlayer?>(null) }

    fun stopInlinePlayer() {
        runCatching {
            outputPlayer.value?.stop()
            outputPlayer.value?.release()
        }
        outputPlayer.value = null
        playingOutputId = null
    }

    DisposableEffect(Unit) {
        onDispose {
            stopInlinePlayer()
            FfmpegBridge.cancelAllActive()
        }
    }

    LaunchedEffect(Unit) {
        engineStatus = withContext(Dispatchers.IO) { FfmpegBridge.engineBadgeSummary(ctx) }
    }

    fun importUris(uris: List<Uri>) {
        if (uris.isEmpty()) return
        scope.launch {
            batchStatusText = "Importing ${uris.size} file(s)..."
            val imported = withContext(Dispatchers.IO) {
                uris.mapNotNull { runCatching { AudioStorage.importSingleUri(ctx, it) }.getOrNull() }
            }
            queue.addAll(imported)
            batchStatusText = "Added ${imported.size} file(s) (${queue.size} in queue)"
        }
    }

    LaunchedEffect(incomingUris) {
        if (incomingUris.isNotEmpty()) importUris(incomingUris)
    }

    val filePicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        importUris(uris)
    }

    val folderPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { treeUri ->
        if (treeUri != null) {
            scope.launch {
                batchStatusText = "Scanning selected folder..."
                val imported = withContext(Dispatchers.IO) { AudioStorage.importFolderTree(ctx, treeUri) }
                queue.addAll(imported)
                batchStatusText = "Imported ${imported.size} file(s) from folder"
            }
        }
    }

    val outputFolderPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { treeUri ->
        if (treeUri != null) {
            runCatching {
                ctx.contentResolver.takePersistableUriPermission(
                    treeUri,
                    Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
                )
            }
            settings = settings.copy(customOutputTreeUri = treeUri.toString())
            Toast.makeText(ctx, "Custom output folder selected", Toast.LENGTH_SHORT).show()
        }
    }

    fun openAbPreview(item: AudioQueueItem) {
        if (previewLoading || isRunning) return
        scope.launch {
            previewLoading = true
            batchStatusText = "Building A/B preview for ${item.displayName}..."
            try {
                activePreview = AudioBatchEngine.generateAbPreview(ctx, item, queue.toList(), settings)
                batchStatusText = "A/B Preview ready"
            } catch (e: Exception) {
                Toast.makeText(ctx, "Preview failed: ${e.message}", Toast.LENGTH_LONG).show()
                batchStatusText = "Preview failed"
            } finally {
                previewLoading = false
            }
        }
    }

    fun startBatch() {
        if (isRunning || queue.isEmpty()) return
        stopInlinePlayer()
        for (i in queue.indices) {
            queue[i] = queue[i].copy(status = QueueItemStatus.QUEUED, statusText = "Queued", progress = 0f, errorMessage = null)
        }
        val snapshot = queue.toList()
        val currentSettings = settings
        isRunning = true
        isPaused = false
        batchProgress = 0f
        batchStatusText = "Starting batch compression..."

        batchJob = scope.launch {
            try {
                AudioBatchEngine.runBatch(
                    ctx = ctx,
                    items = snapshot,
                    settings = currentSettings,
                    isPaused = { isPaused },
                    onItemUpdate = { updated ->
                        scope.launch(Dispatchers.Main) {
                            val idx = queue.indexOfFirst { it.id == updated.id }
                            if (idx >= 0) queue[idx] = updated
                        }
                    },
                    onOutputReady = { out ->
                        scope.launch(Dispatchers.Main) {
                            outputs.add(0, out)
                        }
                    },
                    onBatchProgress = { done, total, origB, outB ->
                        scope.launch(Dispatchers.Main) {
                            batchProgress = if (total > 0) done.toFloat() / total.toFloat() else 0f
                            val saved = (origB - outB).coerceAtLeast(0L)
                            val pct = if (origB > 0L) (saved * 100.0 / origB) else 0.0
                            batchStatusText = String.format(Locale.US, "%d/%d targets \u2022 Saved %s (%.1f%%)", done, total, formatBytes(saved), pct)
                        }
                    }
                )
                batchProgress = 1f
                batchStatusText = "Batch complete \u2014 outputs saved to Downloads/AudioForge"
            } catch (_: CancellationException) {
                batchStatusText = "Batch cancelled"
            } catch (e: Exception) {
                batchStatusText = "Error: ${e.message}"
            } finally {
                isRunning = false
                isPaused = false
                batchJob = null
            }
        }
    }

    MaterialTheme(colorScheme = AudioForgeDarkScheme) {
        Scaffold(
            containerColor = BgColor,
            topBar = {
                Surface(color = PanelColor, tonalElevation = 2.dp) {
                    Column(
                        Modifier
                            .fillMaxWidth()
                            .statusBarsPadding()
                            .padding(horizontal = 14.dp, vertical = 10.dp)
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Box(
                                modifier = Modifier
                                    .size(34.dp)
                                    .clip(RoundedCornerShape(9.dp))
                                    .background(SkyAccent),
                                contentAlignment = Alignment.Center
                            ) {
                                Icon(Icons.Default.GraphicEq, contentDescription = null, tint = Color.White, modifier = Modifier.size(21.dp))
                            }
                            Spacer(Modifier.width(10.dp))
                            Column(Modifier.weight(1f)) {
                                Text("AudioForge", fontSize = 17.sp, fontWeight = FontWeight.Bold, color = TextPrimaryColor)
                                Text(engineStatus, fontSize = 11.sp, color = OkGreen, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                            FilledTonalIconButton(
                                onClick = { filePicker.launch(arrayOf("audio/*", "video/*")) },
                                colors = IconButtonDefaults.filledTonalIconButtonColors(containerColor = PanelInnerColor, contentColor = SkyAccent)
                            ) {
                                Icon(Icons.Default.Add, "Add files")
                            }
                            Spacer(Modifier.width(6.dp))
                            FilledTonalIconButton(
                                onClick = { folderPicker.launch(null) },
                                colors = IconButtonDefaults.filledTonalIconButtonColors(containerColor = PanelInnerColor, contentColor = TextPrimaryColor)
                            ) {
                                Icon(Icons.Default.CreateNewFolder, "Add folder")
                            }
                        }
                    }
                }
            },
            bottomBar = {
                Surface(color = PanelColor, border = BorderStroke(1.dp, LineColor)) {
                    Column(Modifier.navigationBarsPadding()) {
                        // Sticky Execution Strip
                        Column(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 8.dp)) {
                            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                                Column(Modifier.weight(1f)) {
                                    Text(batchStatusText, fontSize = 11.5.sp, color = TextSecondaryColor, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    if (isRunning || previewLoading) {
                                        Spacer(Modifier.height(4.dp))
                                        if (previewLoading) {
                                            LinearProgressIndicator(Modifier.fillMaxWidth().height(4.dp), color = SkyAccent, trackColor = LineColor)
                                        } else {
                                            LinearProgressIndicator(progress = { batchProgress }, modifier = Modifier.fillMaxWidth().height(4.dp), color = SkyAccent, trackColor = LineColor)
                                        }
                                    }
                                }
                                Spacer(Modifier.width(10.dp))
                                if (isRunning) {
                                    OutlinedButton(
                                        onClick = { isPaused = !isPaused },
                                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                                        border = BorderStroke(1.dp, WarnAmber)
                                    ) {
                                        Text(if (isPaused) "Resume" else "Pause", fontSize = 12.sp, color = WarnAmber)
                                    }
                                    Spacer(Modifier.width(6.dp))
                                    Button(
                                        onClick = {
                                            batchJob?.cancel()
                                            FfmpegBridge.cancelAllActive()
                                        },
                                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                                        colors = ButtonDefaults.buttonColors(containerColor = DangerRed)
                                    ) {
                                        Text("Stop", fontSize = 12.sp)
                                    }
                                } else {
                                    Button(
                                        onClick = { startBatch() },
                                        enabled = queue.isNotEmpty() && !previewLoading,
                                        colors = ButtonDefaults.buttonColors(containerColor = SkyAccent),
                                        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 8.dp)
                                    ) {
                                        Icon(Icons.Default.PlayArrow, null, Modifier.size(16.dp))
                                        Spacer(Modifier.width(4.dp))
                                        val profCount = settings.activeProfiles().size
                                        Text(if (profCount > 1) "Run ($profCount\u00D7)" else "Compress", fontSize = 12.5.sp, fontWeight = FontWeight.SemiBold)
                                    }
                                }
                            }
                        }

                        HorizontalDivider(color = LineColor)

                        NavigationBar(containerColor = PanelColor, tonalElevation = 0.dp) {
                            NavigationBarItem(
                                selected = selectedTab == 0,
                                onClick = { selectedTab = 0 },
                                icon = { Icon(Icons.Default.QueueMusic, null) },
                                label = { Text("Queue (${queue.size})") }
                            )
                            NavigationBarItem(
                                selected = selectedTab == 1,
                                onClick = { selectedTab = 1 },
                                icon = { Icon(Icons.Default.Tune, null) },
                                label = {
                                    val c = settings.activeProfiles().size
                                    Text(if (c > 1) "Targets ($c\u00D7)" else "Targets")
                                }
                            )
                            NavigationBarItem(
                                selected = selectedTab == 2,
                                onClick = { selectedTab = 2 },
                                icon = { Icon(Icons.Default.FolderZip, null) },
                                label = { Text("Outputs (${outputs.size})") }
                            )
                        }
                    }
                }
            }
        ) { innerPad ->
            Box(Modifier.fillMaxSize().padding(innerPad)) {
                when (selectedTab) {
                    0 -> QueueTab(
                        queue = queue,
                        settings = settings,
                        isRunning = isRunning,
                        onAddFiles = { filePicker.launch(arrayOf("audio/*", "video/*")) },
                        onAddFolder = { folderPicker.launch(null) },
                        onPreviewItem = { openAbPreview(it) },
                        onRemoveItem = { item -> if (!isRunning) queue.remove(item) },
                        onClearAll = { if (!isRunning) queue.clear() }
                    )
                    1 -> TargetsTab(
                        settings = settings,
                        onSettingsChange = { settings = it },
                        onPickOutputFolder = { outputFolderPicker.launch(null) }
                    )
                    2 -> OutputsTab(
                        outputs = outputs,
                        playingOutputId = playingOutputId,
                        onTogglePlay = { out ->
                            if (playingOutputId == out.id) {
                                stopInlinePlayer()
                            } else {
                                stopInlinePlayer()
                                runCatching {
                                    val mp = MediaPlayer().apply {
                                        setDataSource(out.cacheFile.absolutePath)
                                        prepare()
                                        setOnCompletionListener { playingOutputId = null }
                                        start()
                                    }
                                    outputPlayer.value = mp
                                    playingOutputId = out.id
                                }.onFailure {
                                    AudioStorage.openOutput(ctx, out)
                                }
                            }
                        },
                        onOpen = { AudioStorage.openOutput(ctx, it) },
                        onShare = { AudioStorage.shareOutput(ctx, it) },
                        onShareAll = { AudioStorage.shareMultipleOutputs(ctx, outputs.toList()) },
                        onClearOutputs = { stopInlinePlayer(); outputs.clear() }
                    )
                }
            }
        }
    }

    activePreview?.let { prev ->
        AbPreviewSheet(
            preview = prev,
            onDismiss = { activePreview = null }
        )
    }
}

@Composable
private fun QueueTab(
    queue: List<AudioQueueItem>,
    settings: BatchSettings,
    isRunning: Boolean,
    onAddFiles: () -> Unit,
    onAddFolder: () -> Unit,
    onPreviewItem: (AudioQueueItem) -> Unit,
    onRemoveItem: (AudioQueueItem) -> Unit,
    onClearAll: () -> Unit
) {
    val totalBytes = queue.sumOf { it.originalBytes }
    val activeProfiles = settings.activeProfiles()

    Column(Modifier.fillMaxSize().padding(14.dp)) {
        // Active target summary banner
        Surface(
            shape = RoundedCornerShape(12.dp),
            color = PanelColor,
            border = BorderStroke(1.dp, LineColor),
            modifier = Modifier.fillMaxWidth()
        ) {
            Row(Modifier.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(
                        "${queue.size} queued \u2022 ${formatBytes(totalBytes)}",
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 13.5.sp,
                        color = TextPrimaryColor
                    )
                    Text(
                        if (activeProfiles.size > 1) "Multi-Target Fan-Out: ${activeProfiles.size} active profiles"
                        else "Target: ${activeProfiles.first().summary()}",
                        fontSize = 11.5.sp,
                        color = SkyAccent
                    )
                }
                if (queue.isNotEmpty() && !isRunning) {
                    TextButton(onClick = onClearAll) { Text("Clear", color = TextMutedColor, fontSize = 12.sp) }
                }
            }
        }

        Spacer(Modifier.height(10.dp))

        if (queue.isEmpty()) {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.padding(24.dp)) {
                    Icon(Icons.Default.AudioFile, null, tint = SkyAccent, modifier = Modifier.size(52.dp))
                    Spacer(Modifier.height(12.dp))
                    Text("Add MP3s, Audio, or Videos", fontSize = 16.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(4.dp))
                    Text(
                        "Pick multiple files or an entire folder. Compress into Target %, Max Size (Discord/WhatsApp/Email), Total Batch Budget, or Multi-Target Fan-Out offline.",
                        fontSize = 12.sp,
                        color = TextMutedColor
                    )
                    Spacer(Modifier.height(16.dp))
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Button(onClick = onAddFiles, colors = ButtonDefaults.buttonColors(containerColor = SkyAccent)) {
                            Icon(Icons.Default.Add, null, Modifier.size(16.dp))
                            Spacer(Modifier.width(5.dp))
                            Text("Pick Files")
                        }
                        OutlinedButton(onClick = onAddFolder, border = BorderStroke(1.dp, LineColor)) {
                            Icon(Icons.Default.CreateNewFolder, null, Modifier.size(16.dp))
                            Spacer(Modifier.width(5.dp))
                            Text("Pick Folder")
                        }
                    }
                }
            }
        } else {
            LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxSize()) {
                items(queue, key = { it.id }) { item ->
                    Surface(
                        shape = RoundedCornerShape(10.dp),
                        color = PanelColor,
                        border = BorderStroke(1.dp, LineColor),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(Modifier.padding(11.dp)) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Surface(
                                    shape = RoundedCornerShape(5.dp),
                                    color = BgColor,
                                    border = BorderStroke(
                                        1.dp,
                                        when (item.kind) {
                                            SourceMediaKind.MP3 -> SkyAccent
                                            SourceMediaKind.OTHER_AUDIO -> OkGreen
                                            SourceMediaKind.VIDEO_EXTRACT -> PurpleAccent
                                        }
                                    )
                                ) {
                                    Text(
                                        item.kind.badge,
                                        modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp),
                                        fontSize = 9.5.sp,
                                        fontWeight = FontWeight.Bold,
                                        color = when (item.kind) {
                                            SourceMediaKind.MP3 -> SkyAccent
                                            SourceMediaKind.OTHER_AUDIO -> OkGreen
                                            SourceMediaKind.VIDEO_EXTRACT -> PurpleAccent
                                        }
                                    )
                                }
                                Spacer(Modifier.width(8.dp))
                                Column(Modifier.weight(1f)) {
                                    Text(item.displayName, fontWeight = FontWeight.Medium, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    val meta = buildString {
                                        append(formatBytes(item.originalBytes))
                                        if (item.durationSeconds > 0.1) append(" \u2022 ${formatDuration(item.durationSeconds)}")
                                        if (item.outputSummary.isNotBlank()) append(" \u2022 ${item.outputSummary}")
                                    }
                                    Text(meta, fontSize = 11.sp, color = TextMutedColor, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                }
                                IconButton(
                                    onClick = { onPreviewItem(item) },
                                    enabled = !isRunning,
                                    modifier = Modifier.size(34.dp)
                                ) {
                                    Icon(Icons.Default.Headphones, "A/B Preview", tint = SkyAccent, modifier = Modifier.size(18.dp))
                                }
                                if (!isRunning) {
                                    IconButton(onClick = { onRemoveItem(item) }, modifier = Modifier.size(32.dp)) {
                                        Icon(Icons.Default.Close, "Remove", tint = TextMutedColor, modifier = Modifier.size(16.dp))
                                    }
                                }
                            }
                            if (item.status == QueueItemStatus.PROCESSING) {
                                Spacer(Modifier.height(6.dp))
                                LinearProgressIndicator(progress = { item.progress }, modifier = Modifier.fillMaxWidth().height(4.dp), color = SkyAccent, trackColor = LineColor)
                                Text(item.statusText, fontSize = 10.5.sp, color = SkyAccent, modifier = Modifier.padding(top = 2.dp))
                            } else if (item.status != QueueItemStatus.QUEUED) {
                                val stColor = when (item.status) {
                                    QueueItemStatus.DONE -> OkGreen
                                    QueueItemStatus.SKIPPED -> WarnAmber
                                    QueueItemStatus.FAILED -> DangerRed
                                    else -> TextMutedColor
                                }
                                Text(
                                    "${item.statusText}${if (item.outputBytes > 0) " \u2022 ${formatBytes(item.outputBytes)}" else ""}",
                                    fontSize = 11.sp,
                                    color = stColor,
                                    fontWeight = FontWeight.SemiBold,
                                    modifier = Modifier.padding(top = 4.dp)
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun TargetsTab(
    settings: BatchSettings,
    onSettingsChange: (BatchSettings) -> Unit,
    onPickOutputFolder: () -> Unit
) {
    var maxSizeInput by remember(settings.perFileMaxBytes) {
        mutableStateOf(
            if (settings.perFileMaxBytes < 1024L * 1024L) (settings.perFileMaxBytes / 1024L).toString()
            else String.format(Locale.US, "%.1f", settings.perFileMaxBytes / (1024.0 * 1024.0))
        )
    }
    var maxSizeInKb by remember(settings.perFileMaxBytes) { mutableStateOf(settings.perFileMaxBytes < 1024L * 1024L) }

    var batchBudgetInput by remember(settings.totalBatchBudgetBytes) {
        mutableStateOf(String.format(Locale.US, "%.0f", settings.totalBatchBudgetBytes / (1024.0 * 1024.0)))
    }
    var customKbpsInput by remember(settings.customBitrateKbps) {
        mutableStateOf(if (settings.customBitrateKbps > 0) settings.customBitrateKbps.toString() else "")
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // 1. Output Format
        SectionCard("1. Output Audio Format") {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutputAudioFormat.entries.forEach { fmt ->
                    FilterChip(
                        selected = settings.outputFormat == fmt,
                        onClick = { onSettingsChange(settings.copy(outputFormat = fmt)) },
                        label = { Text(fmt.label, fontSize = 12.sp) },
                        modifier = Modifier.weight(1f)
                    )
                }
            }
        }

        // 2. Target Mode + Platform Quick-Targets
        SectionCard("2. Compression Target Mode") {
            Row(
                Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                AudioTargetMode.entries.forEach { m ->
                    FilterChip(
                        selected = settings.mode == m,
                        onClick = { onSettingsChange(settings.copy(mode = m)) },
                        label = { Text(m.title, fontSize = 11.5.sp) }
                    )
                }
            }
            Spacer(Modifier.height(10.dp))

            when (settings.mode) {
                AudioTargetMode.PERCENTAGE -> {
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text("Target Size Ratio", fontSize = 12.5.sp, color = TextSecondaryColor)
                        Text("${settings.targetPercentage}%", fontWeight = FontWeight.Bold, color = SkyAccent)
                    }
                    Slider(
                        value = settings.targetPercentage.toFloat(),
                        onValueChange = { onSettingsChange(settings.copy(targetPercentage = (it / 5f).roundToInt() * 5)) },
                        valueRange = 10f..95f,
                        steps = 16
                    )
                }
                AudioTargetMode.PER_FILE_MAX_SIZE -> {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedTextField(
                            value = maxSizeInput,
                            onValueChange = { v ->
                                maxSizeInput = v
                                val parsed = v.toDoubleOrNull()
                                if (parsed != null && parsed > 0) {
                                    val mult = if (maxSizeInKb) 1024L else 1024L * 1024L
                                    onSettingsChange(settings.copy(perFileMaxBytes = (parsed * mult).toLong().coerceAtLeast(8192L)))
                                }
                            },
                            label = { Text("Max Size") },
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                            singleLine = true,
                            modifier = Modifier.weight(1f)
                        )
                        FilterChip(
                            selected = maxSizeInKb,
                            onClick = {
                                maxSizeInKb = true
                                val p = maxSizeInput.toDoubleOrNull() ?: 500.0
                                onSettingsChange(settings.copy(perFileMaxBytes = (p * 1024L).toLong().coerceAtLeast(8192L)))
                            },
                            label = { Text("KB") }
                        )
                        FilterChip(
                            selected = !maxSizeInKb,
                            onClick = {
                                maxSizeInKb = false
                                val p = maxSizeInput.toDoubleOrNull() ?: 2.0
                                onSettingsChange(settings.copy(perFileMaxBytes = (p * 1024L * 1024L).toLong().coerceAtLeast(8192L)))
                            },
                            label = { Text("MB") }
                        )
                    }
                    Spacer(Modifier.height(8.dp))
                    Text("Platform Quick-Targets:", fontSize = 11.5.sp, color = TextMutedColor)
                    Spacer(Modifier.height(4.dp))
                    Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        PlatformQuickTarget.entries.forEach { qt ->
                            AssistChip(
                                onClick = { onSettingsChange(settings.copy(perFileMaxBytes = qt.maxBytes)) },
                                label = { Text(qt.label, fontSize = 11.5.sp, color = SkyAccent) }
                            )
                        }
                    }
                }
                AudioTargetMode.TOTAL_BATCH_BUDGET -> {
                    OutlinedTextField(
                        value = batchBudgetInput,
                        onValueChange = { v ->
                            batchBudgetInput = v
                            val mb = v.toDoubleOrNull()
                            if (mb != null && mb > 0) {
                                onSettingsChange(settings.copy(totalBatchBudgetBytes = (mb * 1024L * 1024L).toLong().coerceAtLeast(65536L)))
                            }
                        },
                        label = { Text("Total Batch Budget (MB)") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                    Text(
                        "Fits the entire queue into this total byte cap with dynamic slack redistribution.",
                        fontSize = 11.sp,
                        color = TextMutedColor,
                        modifier = Modifier.padding(top = 4.dp)
                    )
                }
                AudioTargetMode.QUALITY_PRESET -> {
                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        AudioQualityPreset.entries.forEach { preset ->
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(8.dp))
                                    .background(if (settings.qualityPreset == preset) AccentSoft else Color.Transparent)
                                    .clickable { onSettingsChange(settings.copy(qualityPreset = preset)) }
                                    .padding(horizontal = 8.dp, vertical = 6.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                RadioButton(selected = settings.qualityPreset == preset, onClick = { onSettingsChange(settings.copy(qualityPreset = preset)) })
                                Spacer(Modifier.width(6.dp))
                                Text(preset.label, fontSize = 13.sp)
                            }
                        }
                    }
                }
            }
        }

        // 3. Multi-Target Simultaneous Fan-Out
        SectionCard("3. Multi-Target Simultaneous Fan-Out") {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Export Multiple Targets at Once", fontSize = 13.sp, fontWeight = FontWeight.Medium)
                    Text("Each file exports into per-target subfolders in 1 run", fontSize = 11.sp, color = TextMutedColor)
                }
                Switch(
                    checked = settings.enableMultiTargetFanOut,
                    onCheckedChange = { onSettingsChange(settings.copy(enableMultiTargetFanOut = it)) }
                )
            }
            if (settings.enableMultiTargetFanOut) {
                Spacer(Modifier.height(8.dp))
                settings.fanOutProfiles.forEach { prof ->
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(8.dp))
                            .background(PanelInnerColor)
                            .padding(horizontal = 8.dp, vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Checkbox(
                            checked = prof.enabled,
                            onCheckedChange = { checked ->
                                val updated = settings.fanOutProfiles.map { if (it.id == prof.id) it.copy(enabled = checked) else it }
                                onSettingsChange(settings.copy(fanOutProfiles = updated))
                            }
                        )
                        Column(Modifier.weight(1f)) {
                            Text(prof.name, fontSize = 12.5.sp, fontWeight = FontWeight.SemiBold)
                            Text(prof.summary(), fontSize = 11.sp, color = TextMutedColor)
                        }
                        IconButton(onClick = {
                            onSettingsChange(settings.copy(fanOutProfiles = settings.fanOutProfiles.filterNot { it.id == prof.id }))
                        }) {
                            Icon(Icons.Default.DeleteOutline, "Remove", tint = TextMutedColor, modifier = Modifier.size(18.dp))
                        }
                    }
                    Spacer(Modifier.height(5.dp))
                }
                OutlinedButton(
                    onClick = {
                        val added = settings.buildPrimaryProfile().copy(
                            id = java.util.UUID.randomUUID().toString().take(8),
                            enabled = true
                        )
                        onSettingsChange(settings.copy(fanOutProfiles = settings.fanOutProfiles + added))
                    },
                    modifier = Modifier.fillMaxWidth(),
                    border = BorderStroke(1.dp, SkyAccent)
                ) {
                    Icon(Icons.Default.Add, null, Modifier.size(16.dp), tint = SkyAccent)
                    Spacer(Modifier.width(5.dp))
                    Text("Add Current Target Settings to Fan-Out", color = SkyAccent, fontSize = 12.sp)
                }
            }
        }

        // 4. Manual Overrides & Smart Audio Quality
        SectionCard("4. Encoding Overrides & Smart Quality") {
            Text("Rate Control", fontSize = 11.5.sp, color = TextMutedColor)
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                RateControlMode.entries.forEach { rc ->
                    FilterChip(
                        selected = settings.rateControl == rc,
                        onClick = { onSettingsChange(settings.copy(rateControl = rc)) },
                        label = { Text(rc.label, fontSize = 12.sp) },
                        modifier = Modifier.weight(1f)
                    )
                }
            }
            Spacer(Modifier.height(6.dp))
            OutlinedTextField(
                value = customKbpsInput,
                onValueChange = { v ->
                    customKbpsInput = v
                    val kbps = v.toIntOrNull()?.coerceIn(0, 320) ?: 0
                    onSettingsChange(settings.copy(customBitrateKbps = kbps))
                },
                label = { Text("Custom Bitrate Override kbps (blank = Auto)") },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(8.dp))
            Text("Sample Rate", fontSize = 11.5.sp, color = TextMutedColor)
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf(0 to "Auto", 48000 to "48k", 44100 to "44.1k", 32000 to "32k", 22050 to "22k", 16000 to "16k").forEach { (hz, lbl) ->
                    FilterChip(
                        selected = settings.sampleRateHz == hz,
                        onClick = { onSettingsChange(settings.copy(sampleRateHz = hz)) },
                        label = { Text(lbl, fontSize = 11.5.sp) }
                    )
                }
            }
            Spacer(Modifier.height(6.dp))
            Text("Channels", fontSize = 11.5.sp, color = TextMutedColor)
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf(0 to "Auto", 2 to "Stereo", 1 to "Mono").forEach { (ch, lbl) ->
                    FilterChip(
                        selected = settings.channels == ch,
                        onClick = { onSettingsChange(settings.copy(channels = ch)) },
                        label = { Text(lbl, fontSize = 12.sp) },
                        modifier = Modifier.weight(1f)
                    )
                }
            }
            Spacer(Modifier.height(6.dp))
            ToggleRow("Smart Low-Bitrate Auto-Mono (<56k)", settings.enableSmartLowBitrate) {
                onSettingsChange(settings.copy(enableSmartLowBitrate = it))
            }
            ToggleRow("Anti-Inflation Guard (never grow MP3)", settings.antiInflationGuard) {
                onSettingsChange(settings.copy(antiInflationGuard = it))
            }
        }

        // 5. ID3 Metadata, Cover Art & Cleanup
        SectionCard("5. ID3 Tags, Album Art & Cleanup") {
            MetadataPolicy.entries.forEach { pol ->
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(8.dp))
                        .background(if (settings.metadataPolicy == pol) AccentSoft else Color.Transparent)
                        .clickable { onSettingsChange(settings.copy(metadataPolicy = pol)) }
                        .padding(horizontal = 6.dp, vertical = 4.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    RadioButton(selected = settings.metadataPolicy == pol, onClick = { onSettingsChange(settings.copy(metadataPolicy = pol)) })
                    Spacer(Modifier.width(6.dp))
                    Text(pol.label, fontSize = 12.5.sp)
                }
            }
            HorizontalDivider(color = LineColor, modifier = Modifier.padding(vertical = 6.dp))
            ToggleRow("Trim Leading & Trailing Silence", settings.trimSilence) {
                onSettingsChange(settings.copy(trimSilence = it))
            }
            ToggleRow("Loudness Normalization (-16 LUFS)", settings.loudnessNormalize) {
                onSettingsChange(settings.copy(loudnessNormalize = it))
            }
        }

        // 6. Output Folder
        SectionCard("6. Output Folder") {
            Text(
                if (settings.customOutputTreeUri.isNullOrBlank()) "Default: Downloads/AudioForge/" else "Custom folder selected via SAF",
                fontSize = 12.sp,
                color = TextSecondaryColor
            )
            Spacer(Modifier.height(8.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = onPickOutputFolder, border = BorderStroke(1.dp, LineColor)) {
                    Text("Choose Custom Folder", fontSize = 12.sp)
                }
                if (!settings.customOutputTreeUri.isNullOrBlank()) {
                    TextButton(onClick = { onSettingsChange(settings.copy(customOutputTreeUri = null)) }) {
                        Text("Reset to Downloads", fontSize = 12.sp)
                    }
                }
            }
        }
    }
}

@Composable
private fun OutputsTab(
    outputs: List<EncodedOutput>,
    playingOutputId: String?,
    onTogglePlay: (EncodedOutput) -> Unit,
    onOpen: (EncodedOutput) -> Unit,
    onShare: (EncodedOutput) -> Unit,
    onShareAll: () -> Unit,
    onClearOutputs: () -> Unit
) {
    Column(Modifier.fillMaxSize().padding(14.dp)) {
        if (outputs.isEmpty()) {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Icon(Icons.Default.LibraryMusic, null, tint = TextMutedColor, modifier = Modifier.size(48.dp))
                    Spacer(Modifier.height(10.dp))
                    Text("No compressed outputs yet", fontWeight = FontWeight.SemiBold)
                    Text("Completed files save to Downloads/AudioForge", fontSize = 12.sp, color = TextMutedColor)
                }
            }
        } else {
            Row(Modifier.fillMaxWidth().padding(bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("${outputs.size} compressed file(s)", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                OutlinedButton(onClick = onShareAll, border = BorderStroke(1.dp, SkyAccent)) {
                    Icon(Icons.Default.Share, null, Modifier.size(15.dp), tint = SkyAccent)
                    Spacer(Modifier.width(5.dp))
                    Text("Share All", color = SkyAccent, fontSize = 12.sp)
                }
                Spacer(Modifier.width(6.dp))
                TextButton(onClick = onClearOutputs) { Text("Clear", color = TextMutedColor, fontSize = 12.sp) }
            }
            LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(outputs, key = { it.id }) { o ->
                    val deltaPct = if (o.originalBytes > 0L) ((o.outputBytes - o.originalBytes) * 100.0 / o.originalBytes) else 0.0
                    Surface(
                        shape = RoundedCornerShape(10.dp),
                        color = PanelColor,
                        border = BorderStroke(1.dp, LineColor),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(Modifier.padding(11.dp)) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                IconButton(onClick = { onTogglePlay(o) }, modifier = Modifier.size(34.dp)) {
                                    Icon(
                                        if (playingOutputId == o.id) Icons.Default.Stop else Icons.Default.PlayArrow,
                                        "Play",
                                        tint = if (playingOutputId == o.id) OkGreen else SkyAccent
                                    )
                                }
                                Spacer(Modifier.width(6.dp))
                                Column(Modifier.weight(1f)) {
                                    Text(o.displayName, fontWeight = FontWeight.SemiBold, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    Text(
                                        "${o.formatSummary} \u2022 ${formatBytes(o.originalBytes)} \u2192 ${formatBytes(o.outputBytes)}",
                                        fontSize = 11.sp,
                                        color = TextMutedColor,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis
                                    )
                                    Text(o.savedDisplayPath, fontSize = 10.5.sp, color = SkyAccent, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                }
                                Surface(
                                    shape = RoundedCornerShape(6.dp),
                                    color = if (deltaPct <= 0) OkGreenSoft else WarnAmberSoft
                                ) {
                                    Text(
                                        String.format(Locale.US, "%+.0f%%", deltaPct),
                                        modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp),
                                        fontSize = 11.sp,
                                        fontWeight = FontWeight.Bold,
                                        color = if (deltaPct <= 0) OkGreen else WarnAmber
                                    )
                                }
                            }
                            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                                TextButton(onClick = { onOpen(o) }) { Text("Open", fontSize = 12.sp) }
                                TextButton(onClick = { onShare(o) }) { Text("Share", fontSize = 12.sp) }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun SectionCard(title: String, content: @Composable ColumnScope.() -> Unit) {
    Surface(
        shape = RoundedCornerShape(12.dp),
        color = PanelColor,
        border = BorderStroke(1.dp, LineColor),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(Modifier.padding(13.dp)) {
            Text(title, fontWeight = FontWeight.Bold, fontSize = 13.5.sp, color = TextPrimaryColor)
            Spacer(Modifier.height(8.dp))
            content()
        }
    }
}

@Composable
private fun ToggleRow(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(label, fontSize = 12.5.sp, color = TextSecondaryColor, modifier = Modifier.weight(1f))
        Switch(checked = checked, onCheckedChange = onCheckedChange)
    }
}

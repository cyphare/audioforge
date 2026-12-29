package com.antigravity.audioforge.storage

import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.widget.Toast
import androidx.annotation.RequiresApi
import androidx.core.content.FileProvider
import com.antigravity.audioforge.engine.AudioCompressionPlanner
import com.antigravity.audioforge.model.AudioQueueItem
import com.antigravity.audioforge.model.EncodedOutput
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream

object AudioStorage {

    fun importSingleUri(ctx: Context, uri: Uri, relativeFolder: String = ""): AudioQueueItem? {
        val name = queryDisplayName(ctx, uri)
        val ext = name.substringAfterLast('.', "").lowercase()
        if (!AudioCompressionPlanner.isSupportedExtension(ext)) return null

        val inDir = File(ctx.cacheDir, "inputs").apply { mkdirs() }
        val safeName = sanitizeFileName(name)
        val localFile = File(inDir, "${System.nanoTime()}_$safeName")
        ctx.contentResolver.openInputStream(uri)?.use { inp ->
            FileOutputStream(localFile).use { out -> inp.copyTo(out, 64 * 1024) }
        } ?: return null

        if (!localFile.exists() || localFile.length() <= 0L) {
            localFile.delete()
            return null
        }

        return AudioQueueItem(
            displayName = name,
            relativeFolder = relativeFolder,
            localCacheFile = localFile,
            kind = AudioCompressionPlanner.classifyExtension(ext),
            originalBytes = localFile.length()
        )
    }

    fun importFolderTree(ctx: Context, treeUri: Uri): List<AudioQueueItem> {
        val rootDocId = runCatching { DocumentsContract.getTreeDocumentId(treeUri) }.getOrNull() ?: return emptyList()
        val imported = mutableListOf<AudioQueueItem>()
        walkTree(ctx, treeUri, rootDocId, "", imported)
        return imported
    }

    private fun walkTree(ctx: Context, treeUri: Uri, parentDocId: String, relPath: String, out: MutableList<AudioQueueItem>) {
        val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, parentDocId)
        val projection = arrayOf(
            DocumentsContract.Document.COLUMN_DOCUMENT_ID,
            DocumentsContract.Document.COLUMN_DISPLAY_NAME,
            DocumentsContract.Document.COLUMN_MIME_TYPE
        )
        runCatching {
            ctx.contentResolver.query(childrenUri, projection, null, null, null)?.use { c ->
                while (c.moveToNext()) {
                    val docId = c.getString(0) ?: continue
                    val childName = c.getString(1) ?: continue
                    val mime = c.getString(2) ?: ""
                    if (mime == DocumentsContract.Document.MIME_TYPE_DIR) {
                        val subRel = if (relPath.isEmpty()) childName else "$relPath/$childName"
                        walkTree(ctx, treeUri, docId, subRel, out)
                    } else {
                        val ext = childName.substringAfterLast('.', "").lowercase()
                        if (AudioCompressionPlanner.isSupportedExtension(ext)) {
                            val docUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, docId)
                            runCatching { importSingleUri(ctx, docUri, relPath) }.getOrNull()?.let { out += it }
                        }
                    }
                }
            }
        }
    }

    fun publishOutput(
        ctx: Context,
        sourceFile: File,
        requestedFileName: String,
        mimeType: String,
        subFolder: String?,
        customTreeUriString: String?
    ): String {
        val cleanSub = subFolder?.trim()?.takeIf { it.isNotEmpty() }?.let { sanitizeFolderPath(it) }

        if (!customTreeUriString.isNullOrBlank()) {
            val customLabel = runCatching {
                saveToCustomTree(ctx, Uri.parse(customTreeUriString), sourceFile, requestedFileName, mimeType, cleanSub)
            }.getOrNull()
            if (customLabel != null) return customLabel
        }

        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            saveToMediaStoreDownloads(ctx, sourceFile, requestedFileName, mimeType, cleanSub)
        } else {
            saveToLegacyDownloads(ctx, sourceFile, requestedFileName, mimeType, cleanSub)
        }
    }

    @RequiresApi(Build.VERSION_CODES.Q)
    private fun saveToMediaStoreDownloads(
        ctx: Context,
        sourceFile: File,
        fileName: String,
        mimeType: String,
        subFolder: String?
    ): String {
        val relPath = if (subFolder != null) {
            "${Environment.DIRECTORY_DOWNLOADS}/AudioForge/$subFolder/"
        } else {
            "${Environment.DIRECTORY_DOWNLOADS}/AudioForge/"
        }
        val resolver = ctx.contentResolver
        val finalName = resolveUniqueMediaStoreName(resolver, relPath, fileName)
        val cv = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, finalName)
            put(MediaStore.MediaColumns.MIME_TYPE, mimeType)
            put(MediaStore.MediaColumns.RELATIVE_PATH, relPath)
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        }
        val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, cv)
            ?: throw IllegalStateException("MediaStore could not save to Downloads/AudioForge")
        try {
            resolver.openOutputStream(uri)?.use { out ->
                FileInputStream(sourceFile).use { inp -> inp.copyTo(out, 64 * 1024) }
            } ?: throw IllegalStateException("Could not open Downloads output stream")
            resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
        } catch (e: Exception) {
            resolver.delete(uri, null, null)
            throw e
        }
        return "$relPath$finalName"
    }

    @RequiresApi(Build.VERSION_CODES.Q)
    private fun resolveUniqueMediaStoreName(
        resolver: android.content.ContentResolver,
        relPath: String,
        requestedName: String
    ): String {
        val dot = requestedName.lastIndexOf('.')
        val stem = if (dot > 0) requestedName.substring(0, dot) else requestedName
        val ext = if (dot > 0) requestedName.substring(dot) else ""
        var candidate = requestedName
        var n = 2
        while (n < 500) {
            val exists = resolver.query(
                MediaStore.Downloads.EXTERNAL_CONTENT_URI,
                arrayOf(MediaStore.MediaColumns._ID),
                "${MediaStore.MediaColumns.RELATIVE_PATH} = ? AND ${MediaStore.MediaColumns.DISPLAY_NAME} = ?",
                arrayOf(relPath, candidate),
                null
            )?.use { it.moveToFirst() } ?: false
            if (!exists) return candidate
            candidate = "$stem ($n)$ext"
            n++
        }
        return candidate
    }

    @Suppress("DEPRECATION")
    private fun saveToLegacyDownloads(
        ctx: Context,
        sourceFile: File,
        fileName: String,
        mimeType: String,
        subFolder: String?
    ): String {
        val base = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "AudioForge")
        val targetDir = if (subFolder != null) File(base, subFolder) else base
        if (!targetDir.exists()) targetDir.mkdirs()

        var target = File(targetDir, fileName)
        if (target.exists()) {
            val stem = fileName.substringBeforeLast('.')
            val ext = fileName.substringAfterLast('.', "")
            var n = 2
            while (target.exists() && n < 500) {
                target = File(targetDir, if (ext.isNotEmpty()) "$stem ($n).$ext" else "$stem ($n)")
                n++
            }
        }
        sourceFile.copyTo(target, overwrite = true)
        MediaScannerConnection.scanFile(ctx, arrayOf(target.absolutePath), arrayOf(mimeType), null)
        return target.absolutePath
    }

    private fun saveToCustomTree(
        ctx: Context,
        treeUri: Uri,
        sourceFile: File,
        fileName: String,
        mimeType: String,
        subFolder: String?
    ): String {
        val resolver = ctx.contentResolver
        val rootDocId = DocumentsContract.getTreeDocumentId(treeUri)
        var parentUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, rootDocId)
        var currentParentId = rootDocId

        if (subFolder != null) {
            for (seg in subFolder.split('/').filter { it.isNotBlank() }) {
                val existing = findChildFolder(resolver, treeUri, currentParentId, seg)
                if (existing != null) {
                    parentUri = existing.first
                    currentParentId = existing.second
                } else {
                    val created = DocumentsContract.createDocument(resolver, parentUri, DocumentsContract.Document.MIME_TYPE_DIR, seg)
                    if (created != null) {
                        parentUri = created
                        currentParentId = DocumentsContract.getDocumentId(created)
                    }
                }
            }
        }

        val docUri = DocumentsContract.createDocument(resolver, parentUri, mimeType, fileName)
            ?: throw IllegalStateException("Could not create file in custom folder")
        resolver.openOutputStream(docUri)?.use { out ->
            FileInputStream(sourceFile).use { inp -> inp.copyTo(out, 64 * 1024) }
        } ?: throw IllegalStateException("Could not write file to custom folder")

        return if (subFolder != null) "Custom/$subFolder/$fileName" else "Custom/$fileName"
    }

    private fun findChildFolder(
        resolver: android.content.ContentResolver,
        treeUri: Uri,
        parentDocId: String,
        folderName: String
    ): Pair<Uri, String>? {
        val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, parentDocId)
        resolver.query(
            childrenUri,
            arrayOf(
                DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                DocumentsContract.Document.COLUMN_MIME_TYPE
            ),
            null,
            null,
            null
        )?.use { c ->
            while (c.moveToNext()) {
                val id = c.getString(0)
                val name = c.getString(1)
                val mime = c.getString(2)
                if (mime == DocumentsContract.Document.MIME_TYPE_DIR && name.equals(folderName, ignoreCase = true)) {
                    return DocumentsContract.buildDocumentUriUsingTree(treeUri, id) to id
                }
            }
        }
        return null
    }

    fun openOutput(ctx: Context, output: EncodedOutput) {
        val uri = FileProvider.getUriForFile(ctx, "${ctx.packageName}.fileprovider", output.cacheFile)
        val intent = Intent(Intent.ACTION_VIEW)
            .setDataAndType(uri, output.mimeType)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        try {
            ctx.startActivity(intent)
        } catch (_: Exception) {
            Toast.makeText(ctx, "No player found \u2014 opening Share", Toast.LENGTH_SHORT).show()
            shareOutput(ctx, output)
        }
    }

    fun shareOutput(ctx: Context, output: EncodedOutput) {
        val uri = FileProvider.getUriForFile(ctx, "${ctx.packageName}.fileprovider", output.cacheFile)
        val intent = Intent(Intent.ACTION_SEND)
            .setType(output.mimeType)
            .putExtra(Intent.EXTRA_STREAM, uri)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        ctx.startActivity(Intent.createChooser(intent, "Share ${output.displayName}").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }

    fun shareMultipleOutputs(ctx: Context, outputs: List<EncodedOutput>) {
        if (outputs.isEmpty()) return
        if (outputs.size == 1) {
            shareOutput(ctx, outputs.first())
            return
        }
        val uris = ArrayList<Uri>(outputs.map {
            FileProvider.getUriForFile(ctx, "${ctx.packageName}.fileprovider", it.cacheFile)
        })
        val intent = Intent(Intent.ACTION_SEND_MULTIPLE)
            .setType("audio/*")
            .putParcelableArrayListExtra(Intent.EXTRA_STREAM, uris)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        ctx.startActivity(Intent.createChooser(intent, "Share ${outputs.size} compressed tracks").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }

    fun queryDisplayName(ctx: Context, uri: Uri): String {
        runCatching {
            ctx.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
                if (it.moveToFirst()) return it.getString(0)
            }
        }
        return uri.lastPathSegment?.substringAfterLast('/') ?: "audio.mp3"
    }

    fun sanitizeFileName(raw: String): String =
        raw.replace(Regex("""[\\/:*?"<>|]"""), "_").trim().ifEmpty { "audio.mp3" }

    private fun sanitizeFolderPath(raw: String): String =
        raw.split('/', '\\')
            .map { it.replace(Regex("""[:*?"<>|]"""), "_").trim() }
            .filter { it.isNotEmpty() && it != "." && it != ".." }
            .joinToString("/")
}

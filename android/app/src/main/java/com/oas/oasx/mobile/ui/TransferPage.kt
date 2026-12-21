package com.oas.oasx.mobile.ui

import android.content.Context
import android.net.Uri
import android.provider.OpenableColumns
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Card
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExposedDropdownMenuBox
import androidx.compose.material3.ExposedDropdownMenuDefaults
import androidx.compose.material3.FilterChip
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.oas.oasx.mobile.data.TransferApi
import com.oas.oasx.mobile.net.Api
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.nio.file.Files
import java.nio.file.LinkOption

private const val MaxImportBytes = 10L * 1024 * 1024

private data class ImportTarget(val config: String, val task: String, val byTask: Int)
private data class PendingImport(val uri: Uri, val target: ImportTarget)

fun safeExportFileName(config: String, task: String?, mode: String): String {
    val safeConfig = safeExportNamePart(config, "配置名")
    val safeMode = safeExportNamePart(mode, "导出模式")
    return if (task == null) "$safeConfig-$safeMode.json"
    else "$safeConfig-${safeExportNamePart(task, "任务名")}-$safeMode.json"
}

fun exportTargetFile(parent: File, name: String): File {
    if (!Files.isDirectory(parent.toPath(), LinkOption.NOFOLLOW_LINKS)) {
        throw IOException("导出目标目录不可用")
    }
    if (name.isBlank() || File(name).isAbsolute || name == "." || name.contains("..") ||
        name.any { it in "\\/:" || Character.isISOControl(it) }) {
        throw IOException("导出文件名无效")
    }
    val canonicalDir = parent.canonicalFile
    val file = File(canonicalDir, name)
    if (Files.isSymbolicLink(file.toPath())) throw IOException("导出目标不能是链接")
    val target = file.canonicalFile
    if (target.parentFile != canonicalDir ||
        !target.path.startsWith(canonicalDir.path + File.separator)) {
        throw IOException("导出路径越界")
    }
    if (target.isDirectory) throw IOException("导出目标是目录")
    return target
}

private fun safeExportNamePart(value: String, label: String): String {
    val filtered = value.filter { char ->
        char !in "\\/:" && !Character.isISOControl(char) &&
            char != '\u2028' && char != '\u2029'
    }.replace(Regex("\\.{2,}"), ".").trim()
    if (filtered.isBlank() || filtered == ".") {
        throw IllegalArgumentException("$label 不能用于导出文件名")
    }
    return filtered
}

/// 配置传输：导出（整份/单任务、备份/分享）与导入（选择 .json 文件）。
///
/// 对齐 WPF TransferPage。后端约定用 JSON 而非 multipart。
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TransferPage(onBack: () -> Unit, context: Context) {
    BackHandler(onBack = onBack)
    var caps by remember { mutableStateOf<TransferApi.Capabilities?>(null) }
    var configs by remember { mutableStateOf<List<String>>(emptyList()) }
    var config by remember { mutableStateOf<String?>(null) }
    var mode by remember { mutableStateOf("backup") }
    var byTask by remember { mutableIntStateOf(0) }   // 0=整份 1=单任务
    var tasks by remember { mutableStateOf<List<String>>(emptyList()) }
    var task by remember { mutableStateOf<String?>(null) }
    var preview by remember { mutableStateOf("") }
    var status by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var pickConfig by remember { mutableStateOf(false) }
    var pickTask by remember { mutableStateOf(false) }
    var importTarget by remember { mutableStateOf<ImportTarget?>(null) }
    var pendingImport by remember { mutableStateOf<PendingImport?>(null) }
    // 导出/预览与导入同款页面作用域协程：离开页面即取消，不再开裸线程
    val exportScope = rememberCoroutineScope()

    val importLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        val target = importTarget
        if (uri == null || target == null) {
            busy = false
            importTarget = null
            status = "未选择文件"
        } else {
            pendingImport = PendingImport(uri, target)
        }
    }

    LaunchedEffect(Unit) {
        try {
            caps = withContext(Dispatchers.IO) { TransferApi.capabilities() }
            configs = withContext(Dispatchers.IO) { Api.configList() }
            config = configs.firstOrNull()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            status = "初始化失败：${e.message?.take(80)}"
        }
    }

    LaunchedEffect(byTask, config) {
        if (byTask == 1 && tasks.isEmpty()) {
            try {
                tasks = withContext(Dispatchers.IO) {
                    val raw = Api.get("/script_menu")
                    val map = Api.json.decodeFromString<Map<String, List<String>>>(raw)
                    map.values.flatten().distinct().sorted()
                }
                task = tasks.firstOrNull()
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                status = "任务列表加载失败：${e.message?.take(80)}"
            }
        }
    }

    LaunchedEffect(pendingImport) {
        val pending = pendingImport ?: return@LaunchedEffect
        busy = true
        status = "导入中…"
        try {
            val raw = withContext(Dispatchers.IO) { readImportText(context, pending.uri) }
            val res = withContext(Dispatchers.IO) {
                if (pending.target.byTask == 1) {
                    TransferApi.importTask(pending.target.config, pending.target.task, raw)
                } else {
                    TransferApi.importConfig(raw)
                }
            }
            status = buildString {
                if (res.detail != null) append("失败：${res.detail}")
                else append("导入成功")
                res.name?.let { append(" · 配置名 $it") }
                res.warnings.forEach { append("\n· $it") }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            status = "导入失败：${e.message?.take(80)}"
        } finally {
            busy = false
            pendingImport = null
            importTarget = null
        }
    }

    val capOk = caps?.let { it.version == 1 && it.configImport && it.taskImport } == true

    Column(
        Modifier.fillMaxSize().padding(16.dp).verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        TextButton(onClick = onBack) { Text("← 返回") }
        Text("配置传输", style = MaterialTheme.typography.headlineSmall)
        Text(
            caps?.let { "后端支持 v${it.version} · 上限 ${it.maxBytes / 1024} KB" }
                ?: "读取后端能力…",
            style = MaterialTheme.typography.bodySmall,
            color = if (capOk) MaterialTheme.colorScheme.onSurfaceVariant
                    else MaterialTheme.colorScheme.error,
        )

        // ── 配置选择 ──
        ExposedDropdownMenuBox(expanded = pickConfig, onExpandedChange = { pickConfig = !pickConfig }) {
            OutlinedTextField(
                value = config ?: "（未选择）",
                onValueChange = {},
                readOnly = true,
                label = { Text("配置") },
                trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = pickConfig) },
                modifier = Modifier.menuAnchor().fillMaxWidth(),
                singleLine = true,
            )
            ExposedDropdownMenu(expanded = pickConfig, onDismissRequest = { pickConfig = false }) {
                configs.forEach { c ->
                    DropdownMenuItem(
                        text = { Text(c) },
                        onClick = { config = c; pickConfig = false },
                    )
                }
            }
        }

        // ── 范围 + 模式 ──
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            FilterChip(selected = byTask == 0, onClick = { byTask = 0 },
                label = { Text("整份配置", style = MaterialTheme.typography.bodySmall) })
            FilterChip(selected = byTask == 1, onClick = { byTask = 1 },
                label = { Text("单个任务", style = MaterialTheme.typography.bodySmall) })
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            FilterChip(selected = mode == "backup", onClick = { mode = "backup" },
                label = { Text("备份（含敏感）", style = MaterialTheme.typography.bodySmall) })
            FilterChip(selected = mode == "share", onClick = { mode = "share" },
                label = { Text("分享（脱敏）", style = MaterialTheme.typography.bodySmall) })
        }

        if (byTask == 1) {
            ExposedDropdownMenuBox(expanded = pickTask, onExpandedChange = { pickTask = !pickTask }) {
                OutlinedTextField(
                    value = task ?: "（未选择任务）",
                    onValueChange = {},
                    readOnly = true,
                    label = { Text("任务") },
                    trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = pickTask) },
                    modifier = Modifier.menuAnchor().fillMaxWidth(),
                    singleLine = true,
                )
                ExposedDropdownMenu(expanded = pickTask, onDismissRequest = { pickTask = false }) {
                    tasks.forEach { t ->
                        DropdownMenuItem(
                            text = { Text(t) },
                            onClick = { task = t; pickTask = false },
                        )
                    }
                }
            }
        }

        // ── 导出 ──
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            TextButton(
                enabled = capOk && !busy && config != null,
                onClick = {
                    val cfg = config ?: return@TextButton
                    val selectedTask = if (byTask == 1) task.orEmpty() else null
                    val selectedMode = mode
                    val name = try {
                        safeExportFileName(cfg, selectedTask, selectedMode)
                    } catch (error: IllegalArgumentException) {
                        status = "导出失败：${error.message}"
                        return@TextButton
                    }
                    busy = true
                    status = "生成中…"
                    exportScope.launch {
                        try {
                            val (path, excerpt) = withContext(Dispatchers.IO) {
                                val raw = if (selectedTask != null) {
                                    TransferApi.exportTask(cfg, selectedTask, selectedMode)
                                } else {
                                    TransferApi.exportConfig(cfg, selectedMode)
                                }
                                ensureActive()
                                saveToDownloads(context, name, raw) to raw.take(2000)
                            }
                            status = "已导出：$path"
                            preview = excerpt
                        } catch (e: CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            status = "导出失败：${e.message?.take(80)}"
                        } finally {
                            busy = false
                        }
                    }
                },
            ) { Text("导出到文件", style = MaterialTheme.typography.bodyMedium) }

            TextButton(
                enabled = capOk && !busy && config != null,
                onClick = {
                    val cfg = config ?: return@TextButton
                    val selectedTask = if (byTask == 1) task.orEmpty() else null
                    val selectedMode = mode
                    busy = true
                    exportScope.launch {
                        try {
                            val raw = withContext(Dispatchers.IO) {
                                if (selectedTask != null) TransferApi.exportTask(cfg, selectedTask, selectedMode)
                                else TransferApi.exportConfig(cfg, selectedMode)
                            }
                            preview = raw.take(2000)
                            status = "预览（前 2000 字符）"
                        } catch (e: CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            status = "预览失败：${e.message?.take(80)}"
                        } finally {
                            busy = false
                        }
                    }
                },
            ) { Text("预览", style = MaterialTheme.typography.bodyMedium) }
        }

        // ── 预览区 ──
        if (preview.isNotBlank()) {
            Card(Modifier.fillMaxWidth()) {
                Column(Modifier.padding(10.dp)) {
                    Text(preview, style = MaterialTheme.typography.labelSmall,
                        fontFamily = FontFamily.Monospace,
                        color = MaterialTheme.colorScheme.onSurface)
                }
            }
        }

        // ── 导入 ──
        Text("导入", style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.primary,
            modifier = Modifier.padding(top = 8.dp))
        Text(
            if (byTask == 1) "把任务参数写入所选配置"
            else "整份导入会新建配置（不覆盖已有）",
            style = MaterialTheme.typography.labelSmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        TextButton(
            enabled = capOk && !busy && config != null,
            onClick = {
                val cfg = config ?: return@TextButton
                importTarget = ImportTarget(cfg, task ?: "", byTask)
                busy = true
                status = "请选择 JSON 文件"
                try {
                    importLauncher.launch(arrayOf("application/json", "text/plain"))
                } catch (e: Exception) {
                    busy = false
                    importTarget = null
                    status = "无法打开文件选择器：${e.message?.take(80)}"
                }
            },
        ) { Text("选择文件并导入", style = MaterialTheme.typography.bodyMedium) }

        if (status.isNotBlank()) {
            Text(status, style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

/// 保存到应用外部文件目录（无需存储权限）：Android/data/<pkg>/files/OASX/
private fun saveToDownloads(context: Context, name: String, content: String): String {
    val base = File(
        context.getExternalFilesDir(null) ?: throw IOException("无法获取导出目录"),
        "OASX",
    )
    if (!base.exists() && !base.mkdirs()) throw IOException("无法创建导出目录")
    return writeExportFile(base, name, content).path
}

fun writeExportFile(base: File, name: String, content: String): File {
    val target = exportTargetFile(base, name)
    // 清理此前崩溃/断电遗留的导出临时文件，避免在导出目录堆积。
    // 只删超龄 1 小时的：并发导出正在写的临时文件不得误删。
    base.listFiles()
        ?.filter {
            it.name.startsWith(".oasx-export-") && it.name.endsWith(".tmp") &&
                it.lastModified() < System.currentTimeMillis() - 3_600_000
        }
        ?.forEach { runCatching { it.delete() } }
    // 原子替换：先写同目录临时文件并落盘，再 move 覆盖目标；
    // 崩溃/断电只会留下临时文件，不会把既有导出截断成半截。
    // 符号链接语义：move 覆盖的是链接本身（目标为符号链接时链接
    // 被替换为普通文件、链接目标不受影响），导出目录为应用私有
    // 目录，此语义可接受。
    val temp = Files.createTempFile(base.toPath(), ".oasx-export-", ".tmp")
    try {
        java.io.FileOutputStream(temp.toFile()).use { output ->
            output.write(content.toByteArray(Charsets.UTF_8))
            output.channel.force(true)
        }
        try {
            Files.move(
                temp, target.toPath(),
                java.nio.file.StandardCopyOption.ATOMIC_MOVE,
                java.nio.file.StandardCopyOption.REPLACE_EXISTING,
            )
        } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
            Files.move(temp, target.toPath(), java.nio.file.StandardCopyOption.REPLACE_EXISTING)
        }
        return target
    } catch (e: Exception) {
        Files.deleteIfExists(temp)
        throw e
    }
}

private fun readImportText(context: Context, uri: Uri): String {
    val resolver = context.contentResolver
    val declaredSize = resolver.query(
        uri, arrayOf(OpenableColumns.SIZE), null, null, null
    )?.use { cursor ->
        val index = cursor.getColumnIndex(OpenableColumns.SIZE)
        if (cursor.moveToFirst() && index >= 0 && !cursor.isNull(index)) cursor.getLong(index) else null
    }
    if (declaredSize != null && declaredSize > MaxImportBytes) {
        throw IOException("文件超过允许上限（10240 KB）")
    }

    val input = resolver.openInputStream(uri) ?: throw IOException("无法打开所选文件")
    input.use {
        val output = ByteArrayOutputStream()
        val buffer = ByteArray(8192)
        var total = 0L
        while (true) {
            val count = input.read(buffer)
            if (count < 0) break
            total += count.toLong()
            if (total > MaxImportBytes) throw IOException("文件超过允许上限（10240 KB）")
            output.write(buffer, 0, count)
        }
        return String(output.toByteArray(), Charsets.UTF_8)
    }
}
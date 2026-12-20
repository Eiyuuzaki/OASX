package com.oas.oasx.mobile.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowForward
import androidx.compose.material.icons.filled.Inbox
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material.icons.filled.Task
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.oas.oasx.mobile.data.AccountContext
import com.oas.oasx.mobile.data.I18n
import com.oas.oasx.mobile.data.SchedulerSocket
import com.oas.oasx.mobile.net.Api
import com.oas.oasx.mobile.ui.components.OasBody
import com.oas.oasx.mobile.ui.components.OasCaption
import com.oas.oasx.mobile.ui.components.OasCard
import com.oas.oasx.mobile.ui.components.OasCardTone
import com.oas.oasx.mobile.ui.components.OasPageHeader
import com.oas.oasx.mobile.ui.components.OasSectionTitle
import com.oas.oasx.mobile.ui.components.OasStateBlock
import com.oas.oasx.mobile.ui.components.contentColorFor
import com.oas.oasx.mobile.ui.theme.Spacing
import kotlinx.coroutines.launch

/// 任务页：分组 + 启停（确认）+ 运行高亮 + 参数编辑入口。
@Composable
fun TasksPage(backend: String) {
    val acct by AccountContext.state.collectAsStateWithLifecycle()
    val account = acct.current
    val script = account?.config
    val i18nMap by I18n.map.collectAsState()
    val t: (String) -> String = { key -> i18nMap[key] ?: key }

    var menu by remember(script) { mutableStateOf<Map<String, List<String>>?>(null) }
    var menuLoading by remember(script) { mutableStateOf(false) }
    var status by remember(script) { mutableStateOf("") }
    val scope = rememberCoroutineScope()
    var opBusy by remember(script) { mutableStateOf(false) }
    var confirmStop by remember(script) { mutableStateOf(false) }
    var argsTask by remember(script) { mutableStateOf<String?>(null) }
    var runningTask by remember(script) { mutableStateOf<String?>(null) }

    // i18n 加载失败（首次启动时后端未配置等）会静默回退英文；
    // 账号/配置就绪后再试一次
    LaunchedEffect(script) { I18n.ensureLoaded() }

    LaunchedEffect(script, backend) {
        if (script == null) return@LaunchedEffect
        try {
            SchedulerSocket().connect(script, backend).collect { snap ->
                runningTask = snap.schedule?.running?.name
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            // connect 内 pathSegment 对非法脚本名抛 IAE，捕获为
            // 状态提示而非崩溃。
            status = "状态连接失败：${e.message?.take(60)}"
        }
    }

    LaunchedEffect(script) {
        if (script == null) return@LaunchedEffect
        menuLoading = true
        try {
            menu = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                Api.getJsonOrThrow<Map<String, List<String>>>("/script_menu")
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            status = "任务菜单加载失败：${e.message?.take(60)}"
        }
        menuLoading = false
    }

    if (argsTask != null && script != null) {
        ArgsEditor(script = script, task = argsTask ?: "", onBack = { argsTask = null })
        return
    }

    LazyColumn(
        Modifier.fillMaxSize(),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(Spacing.md),
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        item {
            OasPageHeader(
                title = "任务",
                subtitle = "调度器 ${script ?: "—"} · 点任务名编辑参数",
                icon = Icons.Filled.Task,
            )
        }

        // 当前执行卡：有任务时用 primary 突出
        if (runningTask != null) {
            item {
                OasCard(tone = OasCardTone.Primary) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(
                            Icons.Filled.PlayArrow,
                            contentDescription = null,
                            tint = contentColorFor(OasCardTone.Primary),
                            modifier = Modifier.size(20.dp),
                        )
                        Spacer(Modifier.size(Spacing.sm))
                        Column(Modifier.weight(1f)) {
                            Text(
                                "正在执行",
                                style = MaterialTheme.typography.labelMedium,
                                color = contentColorFor(OasCardTone.Primary),
                            )
                            Text(
                                t(runningTask ?: ""),
                                style = MaterialTheme.typography.titleMedium,
                                color = contentColorFor(OasCardTone.Primary),
                            )
                        }
                    }
                }
            }
        }

        item {
            Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Button(
                    onClick = {
                        if (script == null) return@Button
                        opBusy = true
                        scope.launch {
                            try {
                                // 写请求已发出后页面离开也不中断（NonCancellable）。
                                kotlinx.coroutines.withContext(
                                    kotlinx.coroutines.NonCancellable +
                                        kotlinx.coroutines.Dispatchers.IO
                                ) {
                                    Api.post("/${Api.pathSegment(script)}/start")
                                }
                                status = "已发送启动"
                            } catch (e: kotlinx.coroutines.CancellationException) {
                                throw e
                            } catch (e: Exception) {
                                status = "启动失败：${e.message?.take(60)}"
                            } finally {
                                opBusy = false
                            }
                        }
                    },
                    modifier = Modifier.weight(1f),
                    enabled = script != null && !opBusy,
                ) {
                    Icon(Icons.Filled.PlayArrow, null, Modifier.size(18.dp))
                    Spacer(Modifier.size(Spacing.xs))
                    Text("启动")
                }
                OutlinedButton(
                    onClick = { confirmStop = true },
                    modifier = Modifier.weight(1f),
                    enabled = script != null && !opBusy,
                ) {
                    Icon(Icons.Filled.Stop, null, Modifier.size(18.dp))
                    Spacer(Modifier.size(Spacing.xs))
                    Text("停止")
                }
            }
            if (status.isNotEmpty()) {
                OasCaption(status, Modifier.padding(top = Spacing.xs))
            }
        }

        when {
            script == null -> item {
                OasStateBlock(
                    loading = false, error = null,
                    emptyText = "先在首页选择账号",
                    emptyIcon = Icons.Filled.Inbox,
                )
            }
            menuLoading -> item { OasStateBlock(loading = true, error = null) }
            menu == null -> item {
                OasStateBlock(
                    loading = false, error = null,
                    emptyText = "任务菜单加载失败",
                    emptyIcon = Icons.Filled.Inbox,
                )
            }
            else -> {
                (menu ?: emptyMap()).forEach { (group, tasks) ->
                    item {
                        OasSectionTitle(
                            t(group),
                            Modifier.padding(top = Spacing.sm, bottom = Spacing.xs),
                        )
                    }
                    items(tasks) { task ->
                        val isRunning = runningTask == task
                        OasCard(
                            tone = if (isRunning) OasCardTone.Primary
                                   else OasCardTone.Neutral,
                            modifier = Modifier.clickable { argsTask = task },
                        ) {
                            // 卡片内留足呼吸感：md 内距 + 最小高度
                            Row(
                                Modifier.fillMaxWidth()
                                    .padding(vertical = Spacing.sm)
                                    .heightIn(min = 44.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(
                                    t(task),
                                    style = MaterialTheme.typography.bodyLarge,
                                    color = if (isRunning) contentColorFor(OasCardTone.Primary)
                                            else MaterialTheme.colorScheme.onSurface,
                                    modifier = Modifier.weight(1f),
                                )
                                if (isRunning) {
                                    Text(
                                        "运行中",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = contentColorFor(OasCardTone.Primary),
                                    )
                                    Spacer(Modifier.size(Spacing.sm))
                                }
                                Icon(
                                    Icons.AutoMirrored.Filled.ArrowForward,
                                    contentDescription = null,
                                    tint = if (isRunning) contentColorFor(OasCardTone.Primary)
                                            else MaterialTheme.colorScheme.onSurfaceVariant,
                                    modifier = Modifier.size(16.dp),
                                )
                            }
                        }
                    }
                }
            }
        }
    }

    if (confirmStop && script != null) {
        AlertDialog(
            onDismissRequest = { confirmStop = false },
            title = { Text("停止脚本") },
            text = { Text("确认停止 $script 的脚本执行？") },
            confirmButton = {
                TextButton(onClick = {
                    confirmStop = false
                    opBusy = true
                    scope.launch {
                        try {
                            // 写请求已发出后页面离开也不中断（NonCancellable）。
                            kotlinx.coroutines.withContext(
                                kotlinx.coroutines.NonCancellable +
                                    kotlinx.coroutines.Dispatchers.IO
                            ) {
                                Api.post("/${Api.pathSegment(script)}/stop")
                            }
                            status = "已发送停止"
                        } catch (e: kotlinx.coroutines.CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            status = "停止失败：${e.message?.take(60)}"
                        } finally {
                            opBusy = false
                        }
                    }
                }) { Text("确认停止") }
            },
            dismissButton = {
                TextButton(onClick = { confirmStop = false }) { Text("取消") }
            },
        )
    }
}
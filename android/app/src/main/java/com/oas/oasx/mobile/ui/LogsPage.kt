package com.oas.oasx.mobile.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.oas.oasx.mobile.data.AccountContext
import com.oas.oasx.mobile.data.LogStream
import com.oas.oasx.mobile.ui.components.OasCaption
import com.oas.oasx.mobile.ui.components.OasCard
import com.oas.oasx.mobile.ui.components.OasPageTitle
import com.oas.oasx.mobile.ui.components.OasStateBlock
import com.oas.oasx.mobile.ui.theme.Spacing

/// 实时日志：SSE 订阅（自动滚动、保留最近 400 行）。
@Composable
fun LogsPage(backend: String, onBack: () -> Unit = {}) {
    val acct by AccountContext.state.collectAsStateWithLifecycle()
    val account = acct.current
    val script = account?.config

    val lines = remember(script) { mutableStateListOf<String>() }
    var status by remember(script) {
        mutableStateOf(if (script == null) "未选择账号" else "连接中…")
    }
    val listState = rememberLazyListState()

    LaunchedEffect(script, backend) {
        if (script == null) {
            status = "未选择账号"
            return@LaunchedEffect
        }
        lines.clear()
        try {
            LogStream().connect(script, backend).collect { event ->
                when (event) {
                    is LogStream.Event.Ready -> status = "已连接"
                    is LogStream.Event.Lines -> {
                        lines.addAll(event.lines)
                        if (lines.size > 400) {
                            lines.subList(0, lines.size - 400).clear()
                        }
                    }
                    is LogStream.Event.RepairNeeded -> status = "凭据身份不一致，请在设置中重新配对"
                    is LogStream.Event.Closed -> status = "脚本已停止"
                }
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            // buildStreamUrl 对非法脚本名抛 IAE，捕获为状态提示。
            status = "日志连接失败：${e.message?.take(60)}"
        }
    }

    LaunchedEffect(lines.size) {
        if (lines.isNotEmpty()) listState.animateScrollToItem(lines.size - 1)
    }

    Column(
        Modifier.fillMaxSize().padding(horizontal = Spacing.md, vertical = Spacing.sm),
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        Row(
            verticalAlignment = androidx.compose.ui.Alignment.CenterVertically,
        ) {
            androidx.compose.material3.TextButton(onClick = onBack) {
                Text("返回", style = MaterialTheme.typography.labelLarge)
            }
            OasPageTitle("实时日志", Modifier.weight(1f))
        }
        OasCaption("$script · $status · ${lines.size} 行")

        OasCard(Modifier.fillMaxSize()) {
            if (lines.isEmpty()) {
                OasStateBlock(
                    loading = false,
                    error = null,
                    emptyText = if (script == null) "先在首页选择账号"
                    else "等待日志…（脚本运行时实时滚动）",
                )
            } else {
                LazyColumn(state = listState, modifier = Modifier.fillMaxSize()) {
                    items(lines) { line ->
                        Text(
                            line,
                            style = MaterialTheme.typography.bodySmall,
                            fontFamily = FontFamily.Monospace,
                            color = MaterialTheme.colorScheme.onSurface,
                            modifier = Modifier.fillMaxWidth(),
                        )
                    }
                }
            }
        }
    }
}
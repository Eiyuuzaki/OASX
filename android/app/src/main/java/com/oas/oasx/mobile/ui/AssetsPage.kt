package com.oas.oasx.mobile.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.AccountBalanceWallet
import androidx.compose.material.icons.filled.Inbox
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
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
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.oas.oasx.mobile.data.AccountContext
import com.oas.oasx.mobile.data.CollectApi
import com.oas.oasx.mobile.data.ResourceAggregator
import com.oas.oasx.mobile.net.Api
import com.oas.oasx.mobile.net.LedgerResp
import com.oas.oasx.mobile.net.ResourceDay
import kotlinx.coroutines.launch
import com.oas.oasx.mobile.ui.components.OasBody
import com.oas.oasx.mobile.ui.components.OasCaption
import com.oas.oasx.mobile.ui.components.OasCard
import com.oas.oasx.mobile.ui.components.OasCardTone
import com.oas.oasx.mobile.ui.components.OasError
import com.oas.oasx.mobile.ui.components.OasPageHeader
import com.oas.oasx.mobile.ui.components.OasStateBlock
import com.oas.oasx.mobile.ui.components.captionColorFor
import com.oas.oasx.mobile.ui.components.contentColorFor
import com.oas.oasx.mobile.ui.theme.Spacing
import java.io.InputStream

/// 资产页：账号维度，三视图 + 货币图标 + 采集控制。
@Composable
fun AssetsPage(backend: String) {
    val scope = rememberCoroutineScope()
    val acct by AccountContext.state.collectAsStateWithLifecycle()
    val account = acct.current
    val acctKey = account?.key
    val context = LocalContext.current

    var mode by remember { mutableIntStateOf(0) }
    var rows by remember(acctKey, mode) { mutableStateOf<List<RowModel>?>(null) }
    var header by remember(acctKey, mode) { mutableStateOf("") }
    var error by remember(acctKey, mode) { mutableStateOf<String?>(null) }
    var loading by remember(acctKey, mode) { mutableStateOf(false) }
    var showPicker by remember { mutableStateOf(false) }

    var collecting by remember(acctKey) { mutableStateOf<Boolean?>(null) }
    var collectMsg by remember(acctKey) { mutableStateOf("") }
    var collectBusy by remember(acctKey) { mutableStateOf(false) }
    // 点行看趋势：展开该资源的近 30 天折线（切账号即收起——趋势属于账号）
    var chartFor by remember(acctKey) { mutableStateOf<String?>(null) }

    LaunchedEffect(acctKey, backend) {
        val acc = account ?: return@LaunchedEffect
        try {
            collecting = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                CollectApi.status(acc.config).running
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            collecting = null
        }
    }

    fun runCollect(action: suspend (String) -> Unit, okMsg: String) {
        if (collectBusy) return
        val acc = account ?: return
        collectBusy = true
        collectMsg = "执行中…"
        scope.launch {
            try {
                // 写请求已发出后页面离开也不中断（NonCancellable）。
                kotlinx.coroutines.withContext(
                    kotlinx.coroutines.NonCancellable +
                        kotlinx.coroutines.Dispatchers.IO
                ) {
                    action(acc.config)
                }
                collectMsg = okMsg
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                collectMsg = "失败：${e.message?.take(80)}"
            } finally {
                collectBusy = false
            }
        }
    }

    LaunchedEffect(acctKey, mode, backend) {
        val acc = account ?: return@LaunchedEffect
        loading = true
        error = null
        rows = null
        try {
            val result = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                if (mode == 0) {
                    val d = acc.dates.firstOrNull() ?: ""
                    if (d.isEmpty()) null else loadDay(context, acc.roleKey, d)
                } else {
                    loadLedger(context, acc.roleKey, if (mode == 1) 7 else 30)
                }
            }
            if (result == null) {
                error = "该账号没有采集记录"
            } else {
                rows = result.first
                header = result.second
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            error = e.message?.take(120)
        }
        loading = false
    }

    LazyColumn(
        Modifier.fillMaxSize(),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(Spacing.md),
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        item {
            OasPageHeader(
                title = "资产",
                subtitle = account?.let { "${it.name} Lv${it.level} · ${it.serverName}" }
                    ?: "未选择账号",
                icon = Icons.Filled.AccountBalanceWallet,
                action = if (acct.accounts.isNotEmpty()) {
                    {
                        TextButton(onClick = { showPicker = true }) {
                            Text("切换", style = MaterialTheme.typography.labelLarge)
                        }
                    }
                } else null,
            )
        }

        // 采集控制卡：按状态着色
        if (account != null) {
            item {
                OasCard(
                    tone = if (collecting == true) OasCardTone.Primary
                           else OasCardTone.NeutralHigh,
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(
                            Icons.Filled.Refresh,
                            contentDescription = null,
                            tint = if (collecting == true) contentColorFor(OasCardTone.Primary)
                                   else MaterialTheme.colorScheme.onSurfaceVariant,
                            modifier = Modifier.size(20.dp),
                        )
                        Spacer(Modifier.size(Spacing.sm))
                        Text(
                            when (collecting) {
                                true -> "采集中"
                                false -> "未采集"
                                null -> "状态未知"
                            },
                            style = MaterialTheme.typography.titleSmall,
                            color = if (collecting == true) contentColorFor(OasCardTone.Primary)
                                    else MaterialTheme.colorScheme.onSurface,
                            modifier = Modifier.weight(1f),
                        )
                        TextButton(
                            enabled = !collectBusy,
                            onClick = {
                                runCollect({ c -> CollectApi.collectNow(c) }, "已请求采集")
                            },
                        ) { Text("采集", style = MaterialTheme.typography.labelLarge) }
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                        TextButton(
                            enabled = !collectBusy,
                            onClick = { runCollect({ c -> CollectApi.start(c) }, "已启动") },
                        ) { Text("启动", style = MaterialTheme.typography.labelLarge) }
                        TextButton(
                            enabled = !collectBusy,
                            onClick = { runCollect({ c -> CollectApi.stop(c) }, "已停止") },
                        ) { Text("停止", style = MaterialTheme.typography.labelLarge) }
                    }
                    if (collectMsg.isNotBlank()) {
                        Text(
                            collectMsg,
                            style = MaterialTheme.typography.bodySmall,
                            color = if (collecting == true) captionColorFor(OasCardTone.Primary)
                                    else MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            }
        }

        item {
            Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                listOf("单日" to 0, "近7天" to 1, "近30天" to 2).forEach { (label, index) ->
                    FilterChip(
                        selected = mode == index,
                        onClick = { mode = index },
                        label = { Text(label) },
                    )
                }
            }
        }

        when {
            account == null -> item {
                OasStateBlock(
                    loading = acct.loading,
                    error = acct.error,
                    emptyText = if (acct.loaded) "没有可用账号" else null,
                    emptyIcon = Icons.Filled.Inbox,
                    onRetry = if (acct.loading) null else {
                        { AccountContext.refreshInBackground(scope) }
                    },
                )
            }
            loading -> item {
                OasStateBlock(loading = true, error = null)
            }
            error != null -> item {
                OasCard(tone = OasCardTone.Error) { OasError(error ?: "") }
            }
            rows.isNullOrEmpty() -> item {
                OasStateBlock(
                    loading = false, error = null,
                    emptyText = "该区间没有资源数据",
                    emptyIcon = Icons.Filled.Inbox,
                )
            }
            else -> {
                if (header.isNotBlank()) {
                    item { OasCaption(header) }
                }
                items(rows ?: emptyList()) { row ->
                    // 关键资源（有增量的）用 primary 容器突出；点击展开趋势折线
                    val highlight = mode != 0 && row.delta != 0L
                    val expanded = chartFor == row.name
                    OasCard(
                        tone = if (highlight) OasCardTone.NeutralHigh
                               else OasCardTone.Neutral,
                        modifier = Modifier.clickable {
                            chartFor = if (expanded) null else row.name
                        },
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            CurrencyIcon(row.icon, modifier = Modifier.size(32.dp))
                            Spacer(Modifier.size(Spacing.sm))
                            Column(Modifier.weight(1f)) {
                                OasBody(row.name)
                                if (mode != 0) {
                                    OasCaption("起 ${fmt(row.base)}")
                                }
                            }
                            Column(horizontalAlignment = Alignment.End) {
                                Text(
                                    fmt(row.count),
                                    style = MaterialTheme.typography.titleMedium,
                                    color = MaterialTheme.colorScheme.onSurface,
                                )
                                if (mode != 0) {
                                    Text(
                                        if (row.delta == 0L) "持平"
                                        else (if (row.delta > 0L) "+" else "") + fmt(row.delta),
                                        style = MaterialTheme.typography.labelMedium,
                                        color = if (row.delta > 0L)
                                            MaterialTheme.colorScheme.primary
                                        else if (row.delta < 0L)
                                            MaterialTheme.colorScheme.error
                                        else MaterialTheme.colorScheme.onSurfaceVariant,
                                    )
                                }
                            }
                        }
                    }
                    // 展开的资源：拉取近 30 天历史画折线
                    if (expanded) {
                        var hist by remember(row.name, acctKey) {
                            mutableStateOf<com.oas.oasx.mobile.net.HistoryResp?>(null)
                        }
                        var histErr by remember(row.name, acctKey) { mutableStateOf<String?>(null) }
                        LaunchedEffect(row.name, acctKey) {
                            val acc = account ?: return@LaunchedEffect
                            histErr = null
                            try {
                                hist = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                                    Api.getJsonOrThrow<com.oas.oasx.mobile.net.HistoryResp>(
                                        "/resource/role/" + Api.pathSegment(acc.roleKey) +
                                            "/history?item_name=" + Api.queryValue(row.name) +
                                            "&days=30"
                                    )
                                }
                            } catch (e: kotlinx.coroutines.CancellationException) {
                                throw e
                            } catch (e: Exception) {
                                histErr = e.message?.take(80)
                            }
                        }
                        when {
                            histErr != null -> OasCaption("趋势加载失败：$histErr")
                            hist == null -> OasCaption("加载趋势中…")
                            hist!!.points.size < 2 -> OasCaption("采样不足 2 天，暂无趋势")
                            else -> {
                                com.oas.oasx.mobile.ui.components.OasLineChart(
                                    values = hist!!.points.map { it.count },
                                    modifier = Modifier.padding(top = Spacing.xs),
                                )
                                OasCaption(
                                    hist!!.points.first().date + " → " +
                                        hist!!.points.last().date + " · " +
                                        fmt(hist!!.points.first().count) + " → " +
                                        fmt(hist!!.points.last().count)
                                )
                            }
                        }
                    }
                }
            }
        }
    }

    if (showPicker) {
        AccountSwitcherDialog(
            accounts = acct.accounts,
            current = account,
            loading = acct.loading,
            error = acct.error,
            onSelect = { acc ->
                AccountContext.select(acc)
                showPicker = false
            },
            onRefresh = {
                showPicker = false
                AccountContext.refreshInBackground(scope)
            },
            onDismiss = { showPicker = false },
        )
    }
}

data class RowModel(
    val name: String,
    val count: Long,
    val delta: Long,
    val base: Long,
    val icon: String?,
)

/// 资产属于角色而非调度器：按 roleKey 走 /resource/role/* 聚合端点，
/// 游戏跑哪个调度器都能读到该角色完整的日期与历史。
private fun loadDay(
    context: android.content.Context,
    roleKey: String,
    date: String,
): Pair<List<RowModel>, String> {
    val day = Api.getJsonOrThrow<ResourceDay>(
        "/resource/role/" + Api.pathSegment(roleKey) + "?date=" + Api.queryValue(date))
    val cards = ResourceAggregator.aggregate(
        context = context,
        raw = day.items.map { Triple(it.id, it.name, it.count) },
        deltas = day.items.associate { it.name to (it.delta ?: 0L) },
        icons = day.items.associate { it.name to it.icon },
    )
    return cards.map { RowModel(it.name, it.count, 0, 0, it.icon) } to
        "${day.date} · 采集于 ${day.updatedAt.ifBlank { "—" }}"
}

private fun loadLedger(
    context: android.content.Context,
    roleKey: String,
    days: Int,
): Pair<List<RowModel>, String> {
    val ledger = Api.getJsonOrThrow<LedgerResp>(
        "/resource/role/" + Api.pathSegment(roleKey) + "/ledger?days=$days")
    val cards = ResourceAggregator.aggregate(
        context = context,
        raw = ledger.items.map { Triple(it.id, it.name, it.count) },
        deltas = ledger.items.associate { it.name to (it.delta ?: 0L) },
        icons = ledger.items.associate { it.name to it.icon },
    )
    return cards.map {
        RowModel(it.name, it.count, it.delta, it.count - it.delta, it.icon)
    } to "近 $days 天 · 基线 ${ledger.baseDate.ifBlank { "缺失" }} → ${ledger.lastDate}"
}

/// 从 assets/currency/{name}.png 读取；缺失显示首字占位。
@Composable
fun CurrencyIcon(base: String?, modifier: Modifier = Modifier) {
    val baseName = base ?: ""
    val context = LocalContext.current
    var bitmap by remember(baseName) { mutableStateOf<android.graphics.Bitmap?>(null) }
    if (baseName.isNotBlank() && bitmap == null) {
        LaunchedEffect(baseName, context) {
            bitmap = try {
                val name = if (baseName.endsWith(".png"))
                    baseName.substring(0, baseName.length - 4) else baseName
                val stream: InputStream = context.assets.open("currency/$name.png")
                val bm = android.graphics.BitmapFactory.decodeStream(stream)
                stream.close()
                bm
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                null
            }
        }
    }
    val bm = bitmap
    if (bm != null) {
        Image(bitmap = bm.asImageBitmap(), contentDescription = null, modifier = modifier)
    } else {
        Column(
            modifier,
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.Center,
        ) {
            Text(
                baseName.firstOrNull()?.toString() ?: "?",
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}
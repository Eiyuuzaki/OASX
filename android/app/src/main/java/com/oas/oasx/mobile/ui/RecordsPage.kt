package com.oas.oasx.mobile.ui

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
import androidx.compose.material.icons.filled.Assessment
import androidx.compose.material.icons.filled.Inbox
import androidx.compose.material.icons.filled.Timer
import androidx.compose.material3.FilterChip
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.oas.oasx.mobile.data.AccountContext
import com.oas.oasx.mobile.net.Api
import com.oas.oasx.mobile.data.StatsResponse
import com.oas.oasx.mobile.ui.components.OasBody
import com.oas.oasx.mobile.ui.components.OasCaption
import com.oas.oasx.mobile.ui.components.OasCard
import com.oas.oasx.mobile.ui.components.OasCardTone
import com.oas.oasx.mobile.ui.components.OasError
import com.oas.oasx.mobile.ui.components.OasPageHeader
import com.oas.oasx.mobile.ui.components.OasSectionTitle
import com.oas.oasx.mobile.ui.components.OasStatCard
import com.oas.oasx.mobile.ui.components.OasStateBlock
import com.oas.oasx.mobile.ui.theme.Spacing

/// 记录页：统计 / 日志 / 错误 / 绘卷。
@Composable
fun RecordsPage(backend: String) {
    var subTab by remember { mutableIntStateOf(0) }

    Column(Modifier.fillMaxSize()) {
        Column(Modifier.padding(horizontal = Spacing.md, vertical = Spacing.sm)) {
            OasPageHeader(
                title = "记录",
                subtitle = "运行统计与日志",
                icon = Icons.Filled.Assessment,
            )
            Row(
                Modifier.fillMaxWidth().padding(top = Spacing.sm),
                horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
            ) {
                listOf("统计", "日志", "错误", "绘卷").forEachIndexed { idx, label ->
                    FilterChip(
                        selected = subTab == idx,
                        onClick = { subTab = idx },
                        label = { Text(label) },
                    )
                }
            }
        }
        when (subTab) {
            1 -> LogsPage(backend)
            2 -> ErrorsPage(onBack = { subTab = 0 })
            3 -> HuijuanPage(onBack = { subTab = 0 })
            else -> StatsView(backend)
        }
    }
}

/// 统计视图：日期切换 + 三色指标卡 + 各任务明细。
@Composable
fun StatsView(backend: String) {
    val acct by AccountContext.state.collectAsStateWithLifecycle()
    val account = acct.current
    var dates by remember(account?.config) { mutableStateOf<List<String>>(emptyList()) }
    var selected by remember(account?.config) { mutableStateOf<String?>(null) }
    var stats by remember(account?.config) { mutableStateOf<StatsResponse?>(null) }
    var error by remember(account?.config) { mutableStateOf<String?>(null) }
    var datesLoading by remember(account?.config) { mutableStateOf(false) }
    var statsLoading by remember(account?.config) { mutableStateOf(false) }
    var datesLoaded by remember(account?.config) { mutableStateOf(false) }

    LaunchedEffect(account?.config, backend) {
        val acc = account ?: return@LaunchedEffect
        datesLoading = true
        datesLoaded = false
        error = null
        try {
            val resp: List<String> = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                // 跨调度器取日期并集（旧路径按单调度器会漏掉其它目录的日期）
                val scripts: List<String> = acc.realSchedulers.distinctBy { s: String -> s.substringBefore('_') }
                val responses: List<com.oas.oasx.mobile.data.StatsDatesResponse> = scripts.map { script ->
                    Api.getJsonOrThrow<com.oas.oasx.mobile.data.StatsDatesResponse>(
                        "/stats/${Api.pathSegment(script)}/dates")
                }
                responses.flatMap { it.dates }.distinct().sortedDescending()
            }
            dates = resp
            selected = resp.firstOrNull()
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            error = e.message?.take(100)
        }
        datesLoading = false
        datesLoaded = true
    }

    LaunchedEffect(account?.config, selected) {
        val acc = account ?: return@LaunchedEffect
        val date = selected ?: run {
            stats = null
            return@LaunchedEffect
        }
        statsLoading = true
        try {
            stats = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                // 按账号聚合：全部真实调度器去重后并行请求再合并
                // （跑御灵 8 次 + oas1 38 次 = 今日 46，单查 canonical 得子集）
                val scripts = acc.realSchedulers.distinctBy { s: String -> s.substringBefore('_') }
                val parts = scripts.map { script ->
                    Api.getJsonOrThrow<StatsResponse>("/stats/${Api.pathSegment(script)}?date=${Api.queryValue(date)}")
                }
                com.oas.oasx.mobile.data.mergeStats(parts)
            }
            error = null
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            stats = null
            error = e.message?.take(100)
        }
        statsLoading = false
    }

    Column(
        Modifier.fillMaxSize().padding(horizontal = Spacing.md),
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        if (dates.isNotEmpty()) {
            Row(
                Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                OasCaption("日期 ${selected ?: "—"}（共 ${dates.size} 天）", Modifier.weight(1f))
                TextButton(onClick = {
                    val idx = dates.indexOf(selected)
                    selected = if (idx >= 0 && idx < dates.size - 1) dates[idx + 1]
                    else dates.firstOrNull()
                }) { Text("切换", style = MaterialTheme.typography.labelLarge) }
            }
        }

        error?.let { OasError(it) }

        val s = stats
        when {
            account == null -> OasStateBlock(
                loading = false, error = null,
                emptyText = "先在首页选择账号", emptyIcon = Icons.Filled.Inbox,
            )
            datesLoading || statsLoading -> OasStateBlock(loading = true, error = null)
            datesLoaded && dates.isEmpty() -> OasStateBlock(
                loading = false, error = null,
                emptyText = "该账号暂无统计数据（脚本跑过一次后才会有）",
                emptyIcon = Icons.Filled.Inbox,
            )
            s == null -> OasStateBlock(
                loading = false, error = null,
                emptyText = "无数据", emptyIcon = Icons.Filled.Inbox,
            )
            else -> {
                // 三色指标卡
                OasStatCard(
                    label = "总运行时长",
                    value = formatDuration(s.totalRuntimeSeconds),
                    icon = Icons.Filled.Timer,
                    tone = OasCardTone.Primary,
                )
                Row(
                    Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
                ) {
                    OasStatCard(
                        label = "任务次数",
                        value = "${s.totalTaskRunCount}",
                        tone = OasCardTone.Secondary,
                        modifier = Modifier.weight(1f),
                    )
                    OasStatCard(
                        label = "战斗场次",
                        value = "${s.totalBattleCount}",
                        tone = OasCardTone.Tertiary,
                        modifier = Modifier.weight(1f),
                    )
                }

                OasSectionTitle("各任务", Modifier.padding(top = Spacing.sm))
                LazyColumn(
                    Modifier.fillMaxSize(),
                    verticalArrangement = Arrangement.spacedBy(Spacing.sm),
                ) {
                    items(s.tasks.entries.toList()) { (name, t) ->
                        OasCard {
                            OasBody(name)
                            OasCaption("执行 ${t.runCount} 次 · 共 " +
                                formatDuration(t.totalDurationSeconds))
                            t.runs.takeLast(3).reversed().forEach { run ->
                                OasCaption("  ${run.startTime.takeLast(8)} · " +
                                    formatDuration(run.durationSeconds))
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
fun StatTile(label: String, value: String, modifier: Modifier = Modifier) {
    OasStatCard(label = label, value = value, tone = OasCardTone.Primary, modifier = modifier)
}

fun formatDuration(seconds: Double): String {
    val total = seconds.toInt()
    val h = total / 3600
    val m = (total % 3600) / 60
    return when {
        h > 0 -> "${h}小时${m}分"
        m > 0 -> "${m}分${total % 60}秒"
        else -> "${total}秒"
    }
}
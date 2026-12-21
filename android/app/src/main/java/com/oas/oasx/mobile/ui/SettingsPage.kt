package com.oas.oasx.mobile.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Devices
import androidx.compose.material.icons.filled.Info
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.Palette
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material.icons.filled.Wifi
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.unit.dp
import com.oas.oasx.mobile.data.AuthStore
import com.oas.oasx.mobile.data.Prefs
import com.oas.oasx.mobile.net.Api
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import com.oas.oasx.mobile.ui.components.OasBody
import com.oas.oasx.mobile.ui.components.OasCaption
import com.oas.oasx.mobile.ui.components.OasCard
import com.oas.oasx.mobile.ui.components.OasCardTone
import com.oas.oasx.mobile.ui.components.OasIconBadge
import com.oas.oasx.mobile.ui.components.OasPageHeader
import com.oas.oasx.mobile.ui.components.OasSectionTitle
import com.oas.oasx.mobile.ui.components.contentColorFor
import com.oas.oasx.mobile.ui.theme.Spacing
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/// 设置页：后端 / 外观 / 功能 / 关于，全部使用 M3 彩色容器。
@Composable
fun SettingsPage(
    currentBackend: String,
    onThemeChanged: (String) -> Unit,
    onDynamicColorChanged: (Boolean) -> Unit,
    onBackendSaved: (String) -> Unit,
) {
    // 外部后端变化（保存成功回流）时输入框跟随，不显示旧地址。
    var url by remember(currentBackend) { mutableStateOf(currentBackend) }
    var status by remember { mutableStateOf("") }
    var backendTestRunning by remember { mutableStateOf(false) }
    val backendTestScope = rememberCoroutineScope()
    var theme by remember { mutableStateOf(Prefs.themeMode) }
    var dynamicColor by remember { mutableStateOf(Prefs.dynamicColor) }
    var allowInsecureBackend by remember { mutableStateOf(Prefs.allowInsecureFor(currentBackend)) }
    var lastInsecureOrigin by remember { mutableStateOf(Prefs.originOf(currentBackend)) }
    var showNotify by remember { mutableStateOf(false) }
    var showDevice by remember { mutableStateOf(false) }
    var showTransfer by remember { mutableStateOf(false) }
    // remember 非 rememberSaveable：Activity 重建（旋转/进程重建）时
    // 对话框丢失属可接受——清除只在确认点击时执行，重建后重新点开
    // 即可，无状态后果，故不做保存。
    var showClearLocalConfirm by remember { mutableStateOf(false) }
    var pairCode by remember { mutableStateOf("") }
    var paired by remember { mutableStateOf(false) }
    var needsRepair by remember { mutableStateOf(false) }
    val context = LocalContext.current

    // 明文许可按 origin 记录：输入地址的 origin 一变，开关刷新为该
    // origin 的已存许可，旧主机的许可不自动延续到新主机。
    LaunchedEffect(url) {
        val origin = normalizeBackendInput(url)?.let { Prefs.originOf(it) }
        if (origin != lastInsecureOrigin) {
            lastInsecureOrigin = origin
            allowInsecureBackend = origin?.let { Prefs.allowInsecureFor(it) } ?: false
        }
    }

    LaunchedEffect(currentBackend) {
        pairCode = ""
        // 轮换身份不一致终态：有 token 也不算已配对，展示重新配对入口。
        val (hasToken, repair) = withContext(Dispatchers.IO) {
            AuthStore.hasToken(currentBackend) to AuthStore.needsRepair(currentBackend)
        }
        needsRepair = repair
        paired = hasToken && !repair
    }

    if (showNotify) { NotifyPage(onBack = { showNotify = false }); return }
    if (showDevice) { DevicePage(onBack = { showDevice = false }); return }
    if (showTransfer) {
        TransferPage(onBack = { showTransfer = false }, context = context)
        return
    }

    Column(
        Modifier.fillMaxSize()
            .padding(horizontal = Spacing.md)
            .verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        OasPageHeader(
            title = "设置",
            subtitle = "连接、外观与功能",
            icon = Icons.Filled.Settings,
            modifier = Modifier.padding(top = Spacing.md),
        )

        // ── 后端连接 ──
        OasSectionTitle("后端连接")
        OasCard(tone = OasCardTone.NeutralHigh) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    Icons.Filled.Wifi,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(20.dp),
                )
                Spacer(Modifier.size(Spacing.sm))
                Text(
                    "OAS 后端地址",
                    style = MaterialTheme.typography.titleSmall,
                    color = MaterialTheme.colorScheme.onSurface,
                )
            }
            OutlinedTextField(
                value = url,
                onValueChange = { url = it },
                modifier = Modifier.fillMaxWidth().padding(top = Spacing.sm),
                label = { Text("地址") },
                placeholder = { Text("http://192.168.x.x:22288") },
                singleLine = true,
            )
            Row(
                modifier = Modifier.fillMaxWidth().padding(top = Spacing.xs),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Column(Modifier.weight(1f)) {
                    Text("允许不安全的 HTTP", style = MaterialTheme.typography.bodyMedium)
                    OasCaption("按后端地址分别记录；换地址需重新允许。优先使用 HTTPS。")
                }
                Switch(
                    checked = allowInsecureBackend,
                    onCheckedChange = { allowInsecureBackend = it },
                )
            }
            TextButton(
                enabled = !backendTestRunning,
                onClick = {
                    if (backendTestRunning) return@TextButton
                    val base = normalizeBackendInput(url)
                    if (base == null) {
                        status = "地址无效：请输入有效的 HTTP/HTTPS 地址"
                        return@TextButton
                    }
                    val allowInsecure = allowInsecureBackend
                    backendTestRunning = true
                    url = base
                    status = "测试中…"
                    backendTestScope.launch {
                        try {
                            val list = withContext(Dispatchers.IO) {
                                Api.testBackend(base, allowInsecure)
                            }
                            // 轮换在途时 updateBackend 的 tryLock 失败：
                            // 不落盘、不回流，提示稍后重试（主线程不等 HTTP）。
                            val applied = Api.updateBackend(base, allowInsecure)
                            if (!applied) {
                                status = "凭据操作进行中，请稍后重试"
                                return@launch
                            }
                            Prefs.saveBackend(base, allowInsecure)
                            onBackendSaved(base)
                            status = "连接成功：$list"
                        } catch (e: CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            status = "连接失败：${e.message?.take(80)}"
                        } finally {
                            backendTestRunning = false
                        }
                    }
                },
            ) { Text("保存并测试", style = MaterialTheme.typography.labelLarge) }
            if (!paired) {
                if (needsRepair) {
                    OasCaption("凭据身份不一致：请输入新配对码重新配对。")
                    OasCaption("也可仅清除本地配对（不联系服务端）：服务端凭据可能仍有效，恢复连接后请在服务端撤销或重新配对。")
                    TextButton(
                        enabled = !backendTestRunning,
                        onClick = { showClearLocalConfirm = true },
                    ) { Text("仅清除本地配对", style = MaterialTheme.typography.labelLarge) }
                    if (showClearLocalConfirm) {
                        AlertDialog(
                            onDismissRequest = { showClearLocalConfirm = false },
                            title = { Text("仅清除本地配对？") },
                            text = {
                                Text(
                                    "只删除本机保存的配对凭据，不联系服务端；服务端凭据可能仍有效，恢复连接后请在服务端撤销或重新配对。",
                                )
                            },
                            confirmButton = {
                                TextButton(
                                    enabled = !backendTestRunning,
                                    onClick = {
                                        showClearLocalConfirm = false
                                        if (backendTestRunning) return@TextButton
                                        backendTestRunning = true
                                        backendTestScope.launch {
                                            try {
                                                withContext(Dispatchers.IO) {
                                                    Api.withCredentialGate {
                                                        AuthStore.clearToken(Api.baseUrl)
                                                    }
                                                }
                                                needsRepair = false
                                                paired = false
                                                pairCode = ""
                                                status = "已清除本地配对（服务端凭据可能仍有效），请重新配对"
                                            } catch (e: CancellationException) {
                                                throw e
                                            } catch (e: Exception) {
                                                status = "清除本地配对失败：${e.message?.take(80)}"
                                            } finally {
                                                backendTestRunning = false
                                            }
                                        }
                                    },
                                ) { Text("仅清除本地") }
                            },
                            dismissButton = {
                                TextButton(onClick = { showClearLocalConfirm = false }) { Text("取消") }
                            },
                        )
                    }
                }
                OutlinedTextField(
                    value = pairCode,
                    onValueChange = { pairCode = it.filter(Char::isDigit).take(8) },
                    modifier = Modifier.fillMaxWidth().padding(top = Spacing.sm),
                    label = { Text("8位配对码") },
                    singleLine = true,
                    enabled = !backendTestRunning,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                )
                OasCaption("请先在电脑后端生成配对码；手机不会调用仅限回环的 pair/start。")
                TextButton(
                    enabled = !backendTestRunning && pairCode.length == 8,
                    onClick = {
                        val base = normalizeBackendInput(url)
                        if (base == null) {
                            status = "地址无效：请输入有效的 HTTP/HTTPS 地址"
                            return@TextButton
                        }
                        val allowInsecure = allowInsecureBackend
                        val code = pairCode
                        backendTestRunning = true
                        status = "配对中…"
                        backendTestScope.launch {
                            try {
                                withContext(Dispatchers.IO) {
                                    val clientId = AuthStore.clientId()
                                    val issued = Api.pairBackend(base, allowInsecure, code, clientId)
                                    check(issued.clientId == clientId) { "服务端返回的客户端身份不一致" }
                                    // 保存凭据与切换后端在凭据门内完成，
                                    // 不与在途轮换/撤销交叉。
                                    Api.withCredentialGate {
                                        AuthStore.saveToken(base, issued.token)
                                        // 门内 tryLock 由持锁线程调用必然成功，
                                        // 仍检查返回值防锁语义日后变化。
                                        val applied = Api.updateBackend(base, allowInsecure)
                                        check(applied) { "凭据操作进行中" }
                                    }
                                }
                                Prefs.saveBackend(base, allowInsecure)
                                paired = true
                                needsRepair = false
                                pairCode = ""
                                onBackendSaved(base)
                                status = "配对成功"
                            } catch (e: CancellationException) {
                                throw e
                            } catch (e: Exception) {
                                status = "配对失败：${e.message?.take(80)}"
                            } finally {
                                backendTestRunning = false
                            }
                        }
                    },
                ) { Text("提交配对", style = MaterialTheme.typography.labelLarge) }
            } else {
                OasCaption("当前后端已配对，token 由 AndroidKeyStore 加密保护。")
                Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    TextButton(
                        enabled = !backendTestRunning,
                        onClick = {
                            val base = Api.baseUrl
                            backendTestRunning = true
                            status = "轮换中…"
                            backendTestScope.launch {
                                try {
                                    val done = withContext(Dispatchers.IO) { Api.performRotation(base) }
                                    status = when (done) {
                                        Api.RotationOutcome.Committed -> "令牌已轮换"
                                        Api.RotationOutcome.Recovered -> "上次轮换已生效，凭据已恢复"
                                        Api.RotationOutcome.Pending -> "轮换结果待核验：可稍后重试轮换核验，或撤销配对后重新配对"
                                        Api.RotationOutcome.Busy -> "凭据正在更新，请稍候"
                                    }
                                } catch (e: CancellationException) {
                                    throw e
                                } catch (e: Api.RotationIdentityMismatchException) {
                                    // 身份不一致终态：切到重新配对入口，不再重试轮换。
                                    needsRepair = true
                                    paired = false
                                    status = "轮换失败：${e.message?.take(80)}"
                                } catch (e: Exception) {
                                    status = "轮换失败：${e.message?.take(80)}"
                                } finally {
                                    backendTestRunning = false
                                }
                            }
                        },
                    ) { Text("轮换令牌", style = MaterialTheme.typography.labelLarge) }
                    TextButton(
                        enabled = !backendTestRunning,
                        onClick = {
                            val base = Api.baseUrl
                            backendTestRunning = true
                            status = "撤销中…"
                            var localOnlyClear = false
                            var guardCleared = false
                            backendTestScope.launch {
                                try {
                                    withContext(Dispatchers.IO) {
                                        // 撤销与清除在同一凭据门内完成，
                                        // 不与在途轮换交叉覆盖。服务端凭据
                                        // 已失效（401）或修复态守卫拒绝时
                                        // 允许仅本地清除，否则双 401 死局下
                                        // 本地 token 永不清、无重新配对逃生舱；
                                        // 网络失败不本地清除（见下方 catch）。
                                        Api.withCredentialGate {
                                            try {
                                                check(Api.revokeToken()) { "服务端拒绝撤销" }
                                            } catch (e: Api.HttpStatusException) {
                                                if (e.code != 401) throw e
                                                localOnlyClear = true
                                            } catch (e: Api.RepairGuardException) {
                                                // revoke 路径在 authInterceptor 经 isAuthRecoveryPath 豁免，正常不可达；
                                                // 保留作路径派生变化时的兜底。
                                                // 修复态守卫拒绝走类型判定；
                                                // 本地凭据已死，远程撤销无意义，
                                                // 直接本地清除。
                                                localOnlyClear = true
                                                guardCleared = true
                                            } catch (e: java.io.IOException) {
                                                // 网络失败不本地清除，避免服务端
                                                // 留孤儿有效凭据；外层 catch
                                                // Exception 显示撤销失败。
                                                throw e
                                            }
                                            AuthStore.clearToken(base)
                                        }
                                    }
                                    paired = false
                                    needsRepair = false
                                    pairCode = ""
                                    status = when {
                                        guardCleared -> "凭据身份不一致，已清除本地配对，请重新配对"
                                        localOnlyClear -> "服务端未接受凭据，已清除本地配对，请重新配对"
                                        else -> "已撤销配对，请重新配对"
                                    }
                                } catch (e: CancellationException) {
                                    throw e
                                } catch (e: Exception) {
                                    status = "撤销失败：${e.message?.take(80)}"
                                } finally {
                                    backendTestRunning = false
                                }
                            }
                        },
                    ) { Text("撤销配对", style = MaterialTheme.typography.labelLarge) }
                }
            }
            if (status.isNotEmpty()) {
                Text(
                    status,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }

        // ── 外观 ──
        OasSectionTitle("外观")
        OasCard(tone = OasCardTone.Secondary) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    Icons.Filled.Palette,
                    contentDescription = null,
                    tint = contentColorFor(OasCardTone.Secondary),
                    modifier = Modifier.size(20.dp),
                )
                Spacer(Modifier.size(Spacing.sm))
                Text(
                    "主题",
                    style = MaterialTheme.typography.titleSmall,
                    color = contentColorFor(OasCardTone.Secondary),
                )
            }
            listOf("system" to "跟随系统", "light" to "浅色", "dark" to "深色")
                .forEach { (mode, label) ->
                    Row(
                        Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RadioButton(
                            selected = theme == mode,
                            onClick = {
                                theme = mode
                                Prefs.themeMode = mode
                                onThemeChanged(mode)
                            },
                        )
                        Text(
                            label,
                            style = MaterialTheme.typography.bodyMedium,
                            color = contentColorFor(OasCardTone.Secondary),
                        )
                    }
                }
            Row(
                Modifier.fillMaxWidth().padding(top = Spacing.sm),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(Modifier.weight(1f)) {
                    Text(
                        "动态取色",
                        style = MaterialTheme.typography.bodyMedium,
                        color = contentColorFor(OasCardTone.Secondary),
                    )
                    Text(
                        "Android 12+ 从壁纸取色（M3 核心特性）",
                        style = MaterialTheme.typography.bodySmall,
                        color = contentColorFor(OasCardTone.Secondary).copy(alpha = 0.75f),
                    )
                }
                Switch(
                    checked = dynamicColor,
                    onCheckedChange = {
                        dynamicColor = it
                        Prefs.dynamicColor = it
                        onDynamicColorChanged(it)
                    },
                )
            }
        }

        // ── 功能入口 ──
        OasSectionTitle("功能")
        listOf(
            Triple("导出 / 导入配置", "备份到手机文件，或从文件导入",
                Icons.Filled.SwapHoriz to 0),
            Triple("设备与实例", "切换当前调度器使用的模拟器",
                Icons.Filled.Devices to 1),
            Triple("通知推送", "结界寄养成熟提醒（onepush 渠道）",
                Icons.Filled.Notifications to 2),
        ).forEach { (title, sub, iconAndIdx) ->
            val (icon, which) = iconAndIdx
            OasCard(
                tone = OasCardTone.Neutral,
                modifier = Modifier.clickable {
                    when (which) {
                        0 -> showTransfer = true
                        1 -> showDevice = true
                        else -> showNotify = true
                    }
                },
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    OasIconBadge(icon, tone = OasCardTone.Tertiary, size = 36.dp)
                    Spacer(Modifier.size(Spacing.sm))
                    Column(Modifier.weight(1f)) {
                        OasBody(title)
                        OasCaption(sub)
                    }
                    Text(
                        "›",
                        style = MaterialTheme.typography.titleMedium,
                        color = MaterialTheme.colorScheme.primary,
                    )
                }
            }
        }

        // ── 关于 ──
        OasSectionTitle("关于")
        OasCard(tone = OasCardTone.NeutralHigh) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                OasIconBadge(Icons.Filled.Info, tone = OasCardTone.Primary, size = 36.dp)
                Spacer(Modifier.size(Spacing.sm))
                Column(Modifier.weight(1f)) {
                    OasBody("OASX Android v0.1.0")
                    OasCaption("OAS 自动化脚本管理客户端")
                    OasCaption("github.com/Eiyuuzaki/OASX")
                }
            }
        }

        Spacer(Modifier.size(Spacing.md))
    }
}

private fun normalizeBackendInput(raw: String): String? {
    val cleaned = raw.trim()
        .replace("\u00A0", " ")
        .replace("\u200B", "")
        .replace("\u3000", "")
        .replace(" ", "")
        .trimEnd('/')
    val base = if (cleaned.startsWith("http://") || cleaned.startsWith("https://")) {
        cleaned
    } else {
        "http://" + cleaned
    }
    val parsed = base.toHttpUrlOrNull() ?: return null
    return if (parsed.username.isEmpty() && parsed.password.isEmpty()) base else null
}
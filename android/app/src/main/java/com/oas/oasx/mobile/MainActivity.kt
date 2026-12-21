package com.oas.oasx.mobile

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.AccountBalanceWallet
import androidx.compose.material.icons.filled.Description
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Task
import androidx.compose.material3.Icon
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat
import androidx.lifecycle.lifecycleScope
import android.content.Context
import androidx.compose.runtime.saveable.rememberSaveable
import com.oas.oasx.mobile.data.AccountContext
import com.oas.oasx.mobile.data.Prefs
import com.oas.oasx.mobile.net.Api
import com.oas.oasx.mobile.ui.AssetsPage
import com.oas.oasx.mobile.ui.DevicePage
import com.oas.oasx.mobile.ui.ErrorsPage
import com.oas.oasx.mobile.ui.HomePage
import com.oas.oasx.mobile.ui.HuijuanPage
import com.oas.oasx.mobile.ui.LogsPage
import com.oas.oasx.mobile.ui.MorePage
import com.oas.oasx.mobile.ui.NotifyPage
import com.oas.oasx.mobile.ui.OasSnackbar
import com.oas.oasx.mobile.ui.RecordsPage
import com.oas.oasx.mobile.ui.SettingsPage
import com.oas.oasx.mobile.ui.TasksPage
import com.oas.oasx.mobile.ui.ToolPage
import com.oas.oasx.mobile.ui.TransferPage
import com.oas.oasx.mobile.ui.theme.OasxTheme
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        Prefs.init(this)
        // 启动路径无并发凭据操作，updateBackend 失败意味着 Api
        // 配置未应用（后续请求会因后端未配置报错）。原 check 崩溃
        // 改为警告：启动无并发，失败可经设置页恢复，崩溃会砖化入口；
        // 每次启动失败都会提示直至用户修复。
        val applied = Api.updateBackend(Prefs.backend, Prefs.allowInsecureFor(Prefs.backend))
        val startupWarning = if (applied) {
            null
        } else {
            android.util.Log.e("Oasx", "启动时应用已保存后端失败")
            "启动时应用已保存后端失败：请到「设置」检查后端地址并重新保存（HTTP 后端需先允许不安全连接）"
        }

        setContent {
            var themeMode by remember { mutableStateOf(Prefs.themeMode) }
            var dynamicColor by remember { mutableStateOf(Prefs.dynamicColor) }
            var backend by remember { mutableStateOf(Prefs.backend) }
            val dark = when (themeMode) {
                "light" -> false
                "dark" -> true
                else -> isSystemInDarkTheme()
            }
            OasxTheme(darkTheme = dark, dynamicColor = dynamicColor) {
                // 状态栏图标明暗跟随主题
                val view = LocalView.current
                SideEffect {
                    val window = (view.context as? ComponentActivity)?.window ?: return@SideEffect
                    WindowCompat.getInsetsController(window, view).apply {
                        isAppearanceLightStatusBars = !dark
                        isAppearanceLightNavigationBars = !dark
                    }
                }
                Surface(
                    Modifier.fillMaxSize(),
                    color = androidx.compose.material3.MaterialTheme.colorScheme.surface,
                ) {
                    OasxApp(
                        backend = backend,
                        onThemeChanged = { themeMode = it },
                        onDynamicColorChanged = { dynamicColor = it },
                        startupWarning = startupWarning,
                    ) { newBackend ->
                        backend = newBackend
                        // 设置页已先行应用同一后端，此处为状态同步；
                        // 凭据操作在途时返回 false 可安全忽略
                        // （Api 配置已是目标值）。
                        Api.updateBackend(newBackend, Prefs.allowInsecureFor(newBackend))
                        lifecycleScope.launch { AccountContext.ensureLoaded(force = true) }
                    }
                    androidx.compose.runtime.LaunchedEffect(Unit) {
                        if (backend.isNotEmpty()) AccountContext.ensureLoaded()
                    }
                }
            }
        }
    }
}

@Composable
fun OasxApp(
    backend: String,
    onThemeChanged: (String) -> Unit,
    onDynamicColorChanged: (Boolean) -> Unit,
    startupWarning: String? = null,
    onBackendSaved: (String) -> Unit,
) {
    val tabs = listOf(
        Triple("首页", Icons.Filled.Home, 0),
        Triple("资产", Icons.Filled.AccountBalanceWallet, 1),
        Triple("任务", Icons.Filled.Task, 2),
        Triple("记录", Icons.Filled.Description, 3),
        Triple("设置", Icons.Filled.Settings, 4),
    )
    var tab by remember { mutableIntStateOf(0) }
    // 二级页栈：MorePage 的工具页。BackKey 优先退二级页。
    var tool by rememberSaveable { mutableStateOf<ToolPage?>(null) }
    // 工具网格（MorePage）是否打开；工具页返回时回到网格。
    var showMore by rememberSaveable { mutableStateOf(false) }
    BackHandler(enabled = tool != null || showMore) {
        if (tool != null) tool = null else showMore = false
    }
    val effectiveTab = if (Prefs.backend.isBlank()) 4 else tab
    val snackbar = remember { SnackbarHostState() }

    // 全局轻提示：任何页面 OasSnackbar.show(...) 即可在底部弹出
    androidx.compose.runtime.LaunchedEffect(Unit) {
        OasSnackbar.host.collect { msg -> snackbar.showSnackbar(msg, withDismissAction = true) }
    }
    // 启动期警告（如已保存后端应用失败）直接走 snackbar 状态展示，
    // 不经 OasSnackbar 流（流的收集器此时可能尚未挂载）。
    // 以警告值为 key，值不变时重组不重复弹出。
    androidx.compose.runtime.LaunchedEffect(startupWarning) {
        startupWarning?.let { snackbar.showSnackbar(it, withDismissAction = true) }
    }

    Scaffold(
        snackbarHost = { SnackbarHost(snackbar) },
        bottomBar = {
            NavigationBar {
                tabs.forEach { (label, icon, index) ->
                    NavigationBarItem(
                        selected = effectiveTab == index && tool == null && !showMore,
                        onClick = {
                            tool = null
                            showMore = false
                            tab = index
                        },
                        icon = { Icon(icon, contentDescription = label) },
                        label = { Text(label) },
                    )
                }
            }
        },
    ) { pad ->
        androidx.compose.foundation.layout.Box(Modifier.fillMaxSize().padding(pad)) {
            val context = androidx.compose.ui.platform.LocalContext.current
            when (val t = tool) {
                ToolPage.Huijuan -> HuijuanPage(onBack = { tool = null })
                ToolPage.Errors -> ErrorsPage(onBack = { tool = null })
                ToolPage.Logs -> LogsPage(backend = Prefs.backend, onBack = { tool = null })
                ToolPage.Device -> DevicePage(onBack = { tool = null })
                ToolPage.Notify -> NotifyPage(onBack = { tool = null })
                ToolPage.Transfer -> TransferPage(
                    onBack = { tool = null },
                    context = context,
                )
                null -> if (showMore) MorePage(
                    backend = Prefs.backend,
                    onOpen = { tool = it },
                ) else when (effectiveTab) {
                    0 -> HomePage(
                        backend = Prefs.backend,
                        onOpenTools = { showMore = true },
                        onOpenMore = { showMore = true },
                    )
                    1 -> AssetsPage(Prefs.backend)
                    2 -> TasksPage(Prefs.backend)
                    3 -> RecordsPage(Prefs.backend)
                    else -> SettingsPage(
                        currentBackend = backend,
                        onThemeChanged = onThemeChanged,
                        onDynamicColorChanged = onDynamicColorChanged,
                        onBackendSaved = onBackendSaved,
                    )
                }
            }
        }
    }
}
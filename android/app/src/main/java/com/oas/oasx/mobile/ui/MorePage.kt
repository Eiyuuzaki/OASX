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
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Description
import androidx.compose.material.icons.filled.Devices
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.Palette
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material.icons.filled.ViewKanban
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.unit.dp
import com.oas.oasx.mobile.ui.components.OasIconBadge
import com.oas.oasx.mobile.ui.components.OasCardTone
import com.oas.oasx.mobile.ui.components.OasCaption
import com.oas.oasx.mobile.ui.components.OasPageTitle
import com.oas.oasx.mobile.ui.theme.Spacing
import kotlinx.coroutines.flow.asSharedFlow

/// 二级工具页入口：绘卷 / 错误 / 日志 / 设备 / 通知 / 传输。
/// 首页头部「工具」进入；全部带返回。
enum class ToolPage {
    Huijuan, Errors, Logs, Device, Notify, Transfer,
}

/// 全局轻提示通道：MainActivity 收集并经 SnackbarHost 弹出。
/// 页面里一行 OasSnackbar.show("已清理 12 条") 即可，不依赖页面局部状态。
object OasSnackbar {
    private val _messages = kotlinx.coroutines.flow.MutableSharedFlow<String>(
        extraBufferCapacity = 8,
    )
    val host = _messages.asSharedFlow()

    fun show(message: String) {
        _messages.tryEmit(message)
    }
}

/// 工具网格：2 列卡片，M3 容器色区分。
@Composable
fun MorePage(
    backend: String,
    onOpen: (ToolPage) -> Unit,
) {
    data class Tool(
        val page: ToolPage,
        val icon: ImageVector,
        val title: String,
        val desc: String,
        val tone: OasCardTone,
    )
    val tools = listOf(
        Tool(ToolPage.Huijuan, Icons.Filled.ViewKanban, "绘卷进度", "本期五卷进度与我的贡献", OasCardTone.Primary),
        Tool(ToolPage.Errors, Icons.Filled.Delete, "错误记录", "脚本异常详情与截图", OasCardTone.Error),
        Tool(ToolPage.Logs, Icons.Filled.Description, "运行日志", "调度器实时输出", OasCardTone.NeutralHigh),
        Tool(ToolPage.Device, Icons.Filled.Devices, "设备管理", "模拟器连接与截图方式", OasCardTone.Secondary),
        Tool(ToolPage.Notify, Icons.Filled.Notifications, "通知推送", "任务完成 / 异常提醒", OasCardTone.Tertiary),
        Tool(ToolPage.Transfer, Icons.Filled.SwapHoriz, "配置传输", "导出 / 导入调度配置", OasCardTone.Primary),
    )

    Column(Modifier.fillMaxSize()) {
        Row(
            Modifier.fillMaxWidth().padding(Spacing.md),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            OasPageTitle("工具", Modifier.weight(1f))
        }
        Spacer(Modifier.size(Spacing.xs))
        LazyVerticalGrid(
            columns = GridCells.Fixed(2),
            contentPadding = androidx.compose.foundation.layout.PaddingValues(Spacing.md),
            horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
            verticalArrangement = Arrangement.spacedBy(Spacing.sm),
            modifier = Modifier.fillMaxSize(),
        ) {
            items(tools) { tool ->
                androidx.compose.material3.Card(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable { onOpen(tool.page) },
                ) {
                    Column(Modifier.padding(Spacing.md)) {
                        OasIconBadge(tool.icon, tone = tool.tone, size = 40.dp)
                        Spacer(Modifier.size(Spacing.sm))
                        Text(tool.title, style = MaterialTheme.typography.titleSmall)
                        OasCaption(tool.desc)
                    }
                }
            }
        }
    }
}

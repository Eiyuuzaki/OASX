package com.oas.oasx.mobile.ui.components

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.unit.dp

/// 折线图：无三方依赖，Canvas 手绘（数据点少的资产序列足够）。
/// 只画趋势线 + 首末值标注位置；坐标轴刻度交给外层文字说明。
@Composable
fun OasLineChart(
    values: List<Long>,
    modifier: Modifier = Modifier,
) {
    if (values.size < 2) return
    val lineColor = MaterialTheme.colorScheme.primary
    val gridColor = MaterialTheme.colorScheme.outlineVariant
    val maxV = values.max()
    val minV = values.min()
    val range = (maxV - minV).coerceAtLeast(1L)

    Canvas(
        modifier = modifier.fillMaxWidth().height(96.dp),
    ) {
        val w = size.width
        val h = size.height
        val padY = h * 0.12f
        val usableH = h - padY * 2

        // 三条水平参考线（顶/中/底）
        listOf(0f, 0.5f, 1f).forEach { f ->
            val y = padY + usableH * f
            drawLine(gridColor, Offset(0f, y), Offset(w, y), strokeWidth = 1f)
        }

        fun yPos(v: Long): Float =
            padY + usableH * (1f - (v - minV).toFloat() / range.toFloat())

        val stepX = w / (values.size - 1)
        val path = Path()
        values.forEachIndexed { i, v ->
            val x = stepX * i
            val y = yPos(v)
            if (i == 0) path.moveTo(x, y) else path.lineTo(x, y)
        }
        drawPath(path, lineColor, style = Stroke(width = 5f, cap = StrokeCap.Round))

        // 首末点圆点：起点/终点一眼可辨
        listOf(0 to values.first(), values.size - 1 to values.last()).forEach { (i, v) ->
            drawCircle(
                lineColor,
                radius = 7f,
                center = Offset(stepX * i, yPos(v)),
            )
        }
    }
}

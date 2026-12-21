package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable

/// 错误记录（后端 log/error 目录归档）。
///
/// GET /logs/errors           → 列表（支持 date / script 过滤、cursor 分页）
/// GET /logs/errors/{id}      → 详情（log.txt 全文 + PNG 截图元信息）
/// GET /logs/errors/{id}/images/{name} → 单张截图字节
object ErrorsApi {
    @Serializable
    data class Item(
        val id: String = "",
        val directory: String = "",
        @SerialName("script_name") val scriptName: String? = null,
        @SerialName("timestamp_ms") val timestampMs: Long = 0,
        val time: String = "",
        val legacy: Boolean = false,
        @SerialName("log_size") val logSize: Long = 0,
        @SerialName("image_count") val imageCount: Int = 0,
    )

    @Serializable
    data class ListResp(
        val date: String? = null,
        @SerialName("script_name") val scriptName: String? = null,
        val items: List<Item> = emptyList(),
        @SerialName("next_cursor") val nextCursor: String? = null,
        @SerialName("has_more") val hasMore: Boolean = false,
    )

    @Serializable
    data class LogText(
        @SerialName("file_name") val fileName: String = "",
        val content: String = "",
    )

    @Serializable
    data class ImageInfo(
        val name: String = "",
        val size: Long = 0,
        @SerialName("modified_time") val modifiedTime: String = "",
        val url: String = "",
        val width: Int = 0,
        val height: Int = 0,
    )

    @Serializable
    data class Detail(
        val id: String = "",
        val directory: String = "",
        @SerialName("script_name") val scriptName: String? = null,
        @SerialName("timestamp_ms") val timestampMs: Long = 0,
        val time: String = "",
        val legacy: Boolean = false,
        val log: LogText? = null,
        val images: List<ImageInfo> = emptyList(),
    )

    suspend fun list(
        date: String? = null,
        scriptName: String? = null,
        limit: Int = 30,
    ): ListResp {
        val q = buildString {
            append("?limit=").append(limit)
            date?.takeIf { it.isNotBlank() }?.let { append("&date=").append(Api.queryValue(it)) }
            scriptName?.takeIf { it.isNotBlank() }?.let {
                append("&script_name=").append(Api.queryValue(it))
            }
        }
        return Api.getJsonOrThrow("/logs/errors$q")
    }

    suspend fun detail(id: String): Detail =
        Api.getJsonOrThrow("/logs/errors/" + Api.pathSegment(id))

    @Serializable
    data class DeleteResult(
        val deleted: Int = 0,
        val ids: List<String> = emptyList(),
        val truncated: Boolean = false,
    )

    /// 删除单条错误记录。
    suspend fun delete(id: String): DeleteResult =
        Api.deleteJsonOrThrow("/logs/errors/" + Api.pathSegment(id))

    /// 按条件批量删除；无过滤条件时须 confirmAll=true（后端强制）。
    suspend fun deleteMany(
        date: String? = null,
        scriptName: String? = null,
        olderThanDays: Int? = null,
        confirmAll: Boolean = false,
    ): DeleteResult {
        val parts = buildList {
            date?.takeIf { it.isNotBlank() }?.let { add("date=" + Api.queryValue(it)) }
            scriptName?.takeIf { it.isNotBlank() }?.let { add("script_name=" + Api.queryValue(it)) }
            olderThanDays?.let { add("older_than_days=$it") }
            if (confirmAll) add("confirm_all=true")
        }
        val path = if (parts.isEmpty()) "/logs/errors" else "/logs/errors?" + parts.joinToString("&")
        return Api.deleteJsonOrThrow(path)
    }

    /// 截图相对路径（必须经 Api 请求，才能带上凭据并受大小上限约束）。
    fun imagePath(id: String, name: String): String =
        "/logs/errors/" + Api.pathSegment(id) + "/images/" + Api.pathSegment(name)

    /// 下载单张截图字节（阻塞调用，须在 IO 线程执行）。
    fun imageBytes(id: String, name: String): ByteArray = Api.getBytes(imagePath(id, name))

    /// 把截图下载异常翻译成用户可读的原因（鉴权失败与网络错误分开）。
    /// HTTP 状态走类型化异常判定，不再从消息串正则解析（消息格式
    /// 变化时子串判定会静默失效）；修复态守卫拒绝也走类型判定。
    fun describeImageError(e: Throwable): String {
        return when (e) {
            is Api.HttpStatusException -> when (e.code) {
                401 -> "需要重新配对（401）"
                403 -> "无权访问截图（403）"
                else -> "后端返回 HTTP ${e.code}"
            }
            is Api.RepairGuardException -> "凭据身份不一致，请在设置中重新配对"
            is java.io.IOException -> "网络错误：${e.message.orEmpty()}"
            else -> "加载失败：${e.message.orEmpty()}"
        }
    }
}

/// 资源采集控制（后端 ResourceCollector 的启停与状态）。
///
/// GET  /resource/{config}/status  → {config_name, running}
/// POST /resource/{config}/collect → 立即采集一次
/// POST /resource/{config}/start   → 启动周期采集
/// POST /resource/{config}/stop    → 停止周期采集
object CollectApi {
    @Serializable
    data class Status(
        @SerialName("config_name") val configName: String = "",
        val running: Boolean = false,
    )

    @Serializable
    data class Simple(
        val success: Boolean = false,
        val error: String? = null,
        val message: String? = null,
        @SerialName("config_name") val configName: String? = null,
        val running: Boolean? = null,
    )

    suspend fun status(config: String): Status =
        Api.getJsonOrThrow("/resource/" + Api.pathSegment(config) + "/status")

    suspend fun collectNow(config: String): Simple =
        Api.postJsonOrThrow("/resource/" + Api.pathSegment(config) + "/collect")

    suspend fun start(config: String): Status =
        Api.postJsonOrThrow("/resource/" + Api.pathSegment(config) + "/start")

    suspend fun stop(config: String): Status =
        Api.postJsonOrThrow("/resource/" + Api.pathSegment(config) + "/stop")
}

package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/// 配置导入导出（对齐 WPF OasTransferApi）。
///
/// 后端约定（实测）：
///   GET  /config/transfer/capabilities
///   GET  /config/export?name=&mode=
///   GET  /config/task/export?config_name=&task_name=&mode=
///   POST /config/import           → {name, task_name, payload}
///   POST /config/task/import      → {config_name, task_name, payload}
object TransferApi {
    @Serializable
    data class Capabilities(
        val version: Int = 0,
        val modes: List<String> = emptyList(),
        @SerialName("config_import") val configImport: Boolean = false,
        @SerialName("task_import") val taskImport: Boolean = false,
        @SerialName("max_bytes") val maxBytes: Long = 0,
    )

    @Serializable
    data class ImportResult(
        val name: String? = null,
        val warnings: List<String> = emptyList(),
        val detail: String? = null,
    )

    suspend fun capabilities(): Capabilities =
        Api.getJsonOrThrow("/config/transfer/capabilities")

    /// 导出整份配置 → 原始 JSON 文本（可直接写文件）。
    suspend fun exportConfig(name: String, mode: String = "backup"): String =
        Api.get("/config/export?name=" + enc(name) + "&mode=" + enc(mode))

    /// 导出单任务参数。
    suspend fun exportTask(config: String, task: String, mode: String = "backup"): String =
        Api.get(
            "/config/task/export?config_name=" + enc(config) +
                "&task_name=" + enc(task) + "&mode=" + enc(mode),
        )

    /// 导入整份配置（payload 为原始 JSON 文本；只新建不覆盖）。
    suspend fun importConfig(rawJson: String, newName: String = ""): ImportResult =
        Api.postJsonWithBodyOrThrow(
            "/config/import",
            buildImportBody(name = newName, taskName = "", raw = rawJson),
        )

    /// 导入单任务参数到现有配置。
    suspend fun importTask(config: String, taskName: String, rawJson: String): ImportResult =
        Api.postJsonWithBodyOrThrow(
            "/config/task/import",
            buildImportBody(configName = config, name = "", taskName = taskName, raw = rawJson),
        )

    /// 先解析完整 JSON，文件内容只能成为 payload，不能改写外层目标字段。
    internal fun buildImportBody(
        configName: String? = null,
        name: String = "",
        taskName: String = "",
        raw: String,
    ): String {
        validateJsonTokens(raw)
        val payload = Api.json.parseToJsonElement(raw)
        return buildJsonObject {
            if (configName != null) {
                put("config_name", configName)
            } else {
                put("name", name)
            }
            put("task_name", taskName)
            put("payload", payload)
        }.toString()
    }

    private val jsonNumber = Regex("-?(0|[1-9][0-9]*)(\\.[0-9]+)?([eE][+-]?[0-9]+)?")

    private fun validateJsonTokens(raw: String) {
        // 树解析器接受裸词、非 JSON 数字和原始控制字符，解析前补齐词法边界。
        var index = 0
        while (index < raw.length) {
            when (raw[index]) {
                ' ', '\t', '\r', '\n', '{', '}', '[', ']', ':', ',' -> index++
                '"' -> index = skipJsonString(raw, index + 1)
                else -> {
                    val start = index
                    while (index < raw.length && raw[index] !in " \t\r\n{}[]:,") index++
                    val token = raw.substring(start, index)
                    require(token in setOf("true", "false", "null") || jsonNumber.matches(token)) {
                        "JSON 含非法字面量"
                    }
                }
            }
        }
    }

    private fun skipJsonString(raw: String, start: Int): Int {
        var index = start
        while (index < raw.length) {
            val ch = raw[index++]
            require(ch >= ' ') { "JSON 字符串含未转义的控制字符" }
            if (ch == '"') return index
            if (ch == '\\') {
                require(index < raw.length && raw[index] in "\"\\/bfnrtu") { "JSON 含非法转义" }
                index++
            }
        }
        throw IllegalArgumentException("JSON 字符串未结束")
    }

    private fun enc(s: String): String = java.net.URLEncoder.encode(s, "UTF-8")
}

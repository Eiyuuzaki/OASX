package com.oas.oasx.mobile.net

import com.oas.oasx.mobile.data.AuthStore
import java.util.concurrent.TimeUnit
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.Interceptor
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response

/// 后端 HTTP 客户端：baseUrl 来自设置页（SharedPreferences 持久化）。
/// 后端监听 0.0.0.0:22288，手机与 PC 需在同一局域网。
object Api {
    private data class BackendConfig(
        val baseUrl: String,
        val allowInsecureBackend: Boolean,
    )

    private val backendLock = Any()

    @Volatile
    private var backendConfig = BackendConfig("", false)

    var baseUrl: String
        get() = backendConfig.baseUrl
        set(value) {
            synchronized(backendLock) {
                backendConfig = backendConfig.copy(baseUrl = value)
            }
        }

    var allowInsecureBackend: Boolean
        get() = backendConfig.allowInsecureBackend
        set(value) {
            synchronized(backendLock) {
                backendConfig = backendConfig.copy(allowInsecureBackend = value)
            }
        }

    fun updateBackend(baseUrl: String, allowInsecureBackend: Boolean) {
        synchronized(backendLock) {
            backendConfig = BackendConfig(baseUrl, allowInsecureBackend)
        }
    }

    val json = Json { ignoreUnknownKeys = true }

    @Serializable
    data class AuthToken(
        val token: String,
        @SerialName("client_id") val clientId: String,
    )

    @Serializable
    data class RevokeResult(val success: Boolean)

    @Volatile
    var tokenProvider: (String) -> String? = { AuthStore.tokenFor(it) }

    /// OkHttp 在 Request.Builder.url() 阶段就把 ws/wss 规范成 http/https，
    /// 按 scheme 判断 WebSocket 永远不成立；升级请求用 Upgrade 头识别。
    private fun isWebSocket(request: Request): Boolean =
        request.header("Upgrade")?.equals("websocket", ignoreCase = true) == true

    private fun backendPolicy(config: () -> BackendConfig) = Interceptor { chain ->
        val backend = config()
        val configured = backend.baseUrl.toHttpUrlOrNull()
            ?: throw java.io.IOException("请先设置有效的 OAS 后端地址")
        if (configured.scheme !in setOf("http", "https")) {
            throw java.io.IOException("后端地址仅支持 HTTP 或 HTTPS")
        }
        val requestUrl = chain.request().url
        val requestTransportIsSecure = requestUrl.scheme == "https"
        val configuredTransportIsSecure = configured.scheme == "https"
        if (configured.username.isNotEmpty() || configured.password.isNotEmpty() ||
            configured.host != requestUrl.host || configured.port != requestUrl.port ||
            requestTransportIsSecure != configuredTransportIsSecure ||
            requestUrl.scheme !in setOf("http", "https")
        ) {
            throw java.io.IOException("请求地址必须与已配置的 OAS 后端一致")
        }
        if (!requestTransportIsSecure && !backend.allowInsecureBackend) {
            throw java.io.IOException("HTTP 未启用：请在设置中明确允许不安全连接")
        }
        chain.proceed(chain.request())
    }

    private fun authInterceptor(config: () -> BackendConfig) = Interceptor { chain ->
        val request = chain.request()
        val token = tokenProvider(config().baseUrl)?.takeIf { it.isNotBlank() }
        if (token == null || isWebSocket(request) ||
            request.url.encodedPath.endsWith("/auth/pair")) {
            // WS 凭据走 Sec-WebSocket-Protocol（SchedulerSocket 负责），
            // 不再叠加 Bearer——避免令牌同时出现在两个头里。
            chain.proceed(request)
        } else {
            chain.proceed(
                request.newBuilder().header("Authorization", "Bearer $token").build()
            )
        }
    }

    private fun newClient(config: () -> BackendConfig): OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(6, TimeUnit.SECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        // WS 握手与长连接不能经过系统代理：凭据在子协议头里，代理会看到并记录。
        .proxy(java.net.Proxy.NO_PROXY)
        .addNetworkInterceptor(backendPolicy(config))
        .addNetworkInterceptor(authInterceptor(config))
        .build()

    private fun newRestClient(config: () -> BackendConfig): OkHttpClient = newClient(config).newBuilder()
        .callTimeout(30, TimeUnit.SECONDS)
        .build()

    // WS、SSE 和流式下载保持无整体超时；普通 REST 使用 restClient。
    val client = newClient { backendConfig }
    private val restClient = newRestClient { backendConfig }

    private val jsonType = "application/json; charset=utf-8".toMediaType()
    private const val MaxResponseBytes = 16L * 1024 * 1024

    private fun url(baseUrl: String, path: String): String = baseUrl.trimEnd('/') + path
    private fun url(path: String): String = url(baseUrl, path)

    private fun readBoundedBody(response: Response): String {
        val body = response.body ?: return ""
        if (body.contentLength() > MaxResponseBytes) {
            throw java.io.IOException("响应超过 16 MiB 上限")
        }
        body.source().use { source ->
            source.request(MaxResponseBytes + 1)
            if (source.buffer.size > MaxResponseBytes) {
                throw java.io.IOException("响应超过 16 MiB 上限")
            }
            return source.buffer.readString(Charsets.UTF_8)
        }
    }

    private fun fail(method: String, path: String, code: Int, body: String): Nothing =
        throw RuntimeException("$method $path -> HTTP $code: ${body.take(160)}")

    /// GET 二进制内容（走带凭据的客户端，16 MiB 上限）。非 2xx 抛异常，消息里带状态码。
    fun getBytes(path: String): ByteArray {
        val req = Request.Builder().url(url(baseUrl, path)).build()
        restClient.newCall(req).execute().use { resp ->
            if (!resp.isSuccessful) fail("GET", path, resp.code, readBoundedBody(resp))
            val body = resp.body ?: return ByteArray(0)
            if (body.contentLength() > MaxResponseBytes) {
                throw java.io.IOException("响应超过 16 MiB 上限")
            }
            body.source().use { source ->
                source.request(MaxResponseBytes + 1)
                if (source.buffer.size > MaxResponseBytes) {
                    throw java.io.IOException("响应超过 16 MiB 上限")
                }
                return source.buffer.readByteArray()
            }
        }
    }

    /// GET 原始文本（失败抛异常，由页面捕获显示）。
    fun get(path: String): String = get(restClient, baseUrl, path)

    private fun get(http: OkHttpClient, baseUrl: String, path: String): String {
        val req = Request.Builder().url(url(baseUrl, path)).build()
        http.newCall(req).execute().use { resp ->
            val body = readBoundedBody(resp)
            if (!resp.isSuccessful) fail("GET", path, resp.code, body)
            return body
        }
    }

    /// 候选地址使用独立客户端和固定策略，测试期间不修改当前后端。
    fun testBackend(baseUrl: String, allowInsecureBackend: Boolean): List<String> {
        val candidate = BackendConfig(baseUrl, allowInsecureBackend)
        val candidateClient = newRestClient { candidate }
        return json.decodeFromString(
            get(candidateClient, candidate.baseUrl, "/config_list")
        )
    }

    /// POST 空体（foster/refresh、notify/test 等端点）。
    fun post(path: String): String = postWithBody(path, "")

    /// POST 带 JSON 体。
    fun postWithBody(path: String, jsonBody: String): String =
        postWithBody(restClient, baseUrl, path, jsonBody)

    private fun postWithBody(http: OkHttpClient, baseUrl: String, path: String, jsonBody: String): String {
        val req = Request.Builder()
            .url(url(baseUrl, path))
            .post(jsonBody.toRequestBody(jsonType))
            .build()
        http.newCall(req).execute().use { resp ->
            val body = readBoundedBody(resp)
            if (!resp.isSuccessful) fail("POST", path, resp.code, body)
            return body
        }
    }

    fun pairBackend(
        baseUrl: String,
        allowInsecureBackend: Boolean,
        code: String,
        clientId: String,
    ): AuthToken {
        require(code.length == 8 && code.all { it.isDigit() }) { "配对码必须为8位数字" }
        require(clientId.isNotBlank()) { "client_id 不能为空" }
        val candidate = BackendConfig(baseUrl, allowInsecureBackend)
        val body = buildJsonObject {
            put("code", code)
            put("client_id", clientId)
        }.toString()
        return json.decodeFromString(
            postWithBody(newRestClient { candidate }, candidate.baseUrl, "/auth/pair", body)
        )
    }

    /// 轮换提交：本地生成候选 token，先 stagePending 落盘，再把其 SHA-256
    /// 提交给后端（用当前 token 鉴权）。与响应丢失可恢复的 commit 流程对齐
    /// （服务端在 commit 成功后立即作废旧 token，单次 POST /auth/rotate
    /// 若响应丢失客户端就会被锁在外面）。
    fun rotateCommit(candidate: String): String {
        val digest = java.security.MessageDigest.getInstance("SHA-256")
            .digest(candidate.toByteArray(Charsets.US_ASCII))
            .joinToString("") { "%02x".format(it) }
        val body = buildJsonObject { put("next_hash", digest) }.toString()
        @Serializable
        data class CommitResult(val success: Boolean, @SerialName("client_id") val clientId: String? = null)
        val result = json.decodeFromString<CommitResult>(postWithBody("/auth/rotate/commit", body))
        if (!result.success) throw IllegalStateException("服务端未确认轮换提交")
        return result.clientId.orEmpty()
    }

    /// 用已配置的凭据请求 /auth/status；返回 authenticated 的 client_id，
    /// 凭据无效时抛出 HTTP 401。用于核验候选凭据是否已在服务端生效。
    fun verifyToken(): String {
        @Serializable
        data class StatusResult(
            @SerialName("auth_required") val authRequired: Boolean = false,
            val paired: Boolean = false,
            val authenticated: Boolean = false,
            @SerialName("client_id") val clientId: String? = null,
        )
        val status = json.decodeFromString<StatusResult>(get("/auth/status"))
        if (!status.authenticated) throw IllegalStateException("凭据未被服务端确认")
        return status.clientId.orEmpty()
    }

    fun revokeToken(): Boolean = json.decodeFromString<RevokeResult>(post("/auth/revoke")).success

    /// fail() 抛 RuntimeException（消息含 "HTTP 401"），按消息判断而非异常类型。
    private fun isUnauthorized(e: Exception): Boolean = "HTTP 401" in (e.message ?: "")

    /// 轮换编排：恢复未完成的 pending → 否则 stage + commit + 转正。
    /// 401（commit 已生效但旧 token 已失效，或核验失败）保留 pending，
    /// 不丢弃候选——服务端可能仍在处理。
    enum class RotationOutcome { Committed, Recovered, Pending }

    /// 候选凭据存取 abstraction：默认走 AuthStore（KeyStore 加密），
    /// probe/JVM 测试注入内存实现。
    interface RotationStore {
        fun pendingToken(baseUrl: String): String?
        fun stagePending(baseUrl: String, token: String)
        fun commitPending(baseUrl: String, expected: String)
        fun clearPending(baseUrl: String)
        fun currentToken(baseUrl: String): String?
        fun replaceToken(baseUrl: String, token: String)
        fun clientId(): String
    }

    val defaultRotationStore: RotationStore = object : RotationStore {
        private val store get() = com.oas.oasx.mobile.data.AuthStore
        override fun pendingToken(baseUrl: String) = store.pendingToken(baseUrl)
        override fun stagePending(baseUrl: String, token: String) = store.stagePending(baseUrl, token)
        override fun commitPending(baseUrl: String, expected: String) = store.commitPending(baseUrl, expected)
        override fun clearPending(baseUrl: String) = store.clearPending(baseUrl)
        override fun currentToken(baseUrl: String) = store.tokenFor(baseUrl)
        override fun replaceToken(baseUrl: String, token: String) = store.saveToken(baseUrl, token)
        override fun clientId() = store.clientId()
    }

    @Volatile
    var rotationStore: RotationStore = defaultRotationStore

    fun performRotation(baseUrl: String): RotationOutcome {
        val store = rotationStore
        val pending = store.pendingToken(baseUrl)
        if (pending != null) {
            // 上次 commit 的结果未确认：临时改用候选凭据核验，成功即转正。
            val previous = store.currentToken(baseUrl)
            if (previous != null) {
                store.replaceToken(baseUrl, pending)
                try {
                    verifyToken()
                    store.commitPending(baseUrl, pending)
                    return RotationOutcome.Recovered
                } catch (e: Exception) {
                    store.replaceToken(baseUrl, previous)
                    if (isUnauthorized(e)) {
                        return RotationOutcome.Pending
                    }
                    throw e
                }
            }
            // 当前凭据已丢失（KeyStore 损坏等）：直接用候选核验。
            store.replaceToken(baseUrl, pending)
            verifyToken()
            store.commitPending(baseUrl, pending)
            return RotationOutcome.Recovered
        }
        val candidate = generateCandidateToken()
        store.stagePending(baseUrl, candidate)
        try {
            val clientId = rotateCommit(candidate)
            val expected = store.clientId()
            if (clientId.isNotEmpty() && clientId != expected) {
                store.clearPending(baseUrl)
                throw IllegalStateException("服务端返回的客户端身份不一致")
            }
        } catch (e: Exception) {
            // 401 = commit 可能已生效（旧 token 已作废）而响应丢失：保留 pending 待核验。
            if (isUnauthorized(e)) {
                return RotationOutcome.Pending
            }
            store.clearPending(baseUrl)
            throw e
        }
        store.commitPending(baseUrl, candidate)
        return RotationOutcome.Committed
    }

    /// 候选凭据：64 位 base64url（无填充），与 Windows 端一致。
    private fun generateCandidateToken(): String {
        val bytes = ByteArray(48)
        java.security.SecureRandom().nextBytes(bytes)
        return java.util.Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    }

    fun killServer(): String = post("/home/kill_server")

    fun executeUpdate(): String = post("/home/execute_update")

    /// DELETE（错误记录清理等）。
    fun delete(path: String): String {
        val req = Request.Builder()
            .url(url(path))
            .delete()
            .build()
        restClient.newCall(req).execute().use { resp ->
            val body = readBoundedBody(resp)
            if (!resp.isSuccessful) fail("DELETE", path, resp.code, body)
            return body
        }
    }

    /// PUT 带 JSON 体（配置写入端点）。
    fun put(path: String, jsonBody: String): String {
        val req = Request.Builder()
            .url(url(path))
            .put(jsonBody.toRequestBody(jsonType))
            .build()
        restClient.newCall(req).execute().use { resp ->
            val body = readBoundedBody(resp)
            if (!resp.isSuccessful) fail("PUT", path, resp.code, body)
            return body
        }
    }

    /// 网络错误（超时/HTTP 非 2xx）原样抛出；仅解析失败标记为"响应解析失败"。
    inline fun <reified T> getJsonOrThrow(path: String): T = try {
        json.decodeFromString(get(path))
    } catch (e: kotlinx.serialization.SerializationException) {
        throw RuntimeException("响应解析失败：$path ${e.message?.take(140)}")
    }

    /// POST 空体 + 解析。
    inline fun <reified T> postJsonOrThrow(path: String): T = try {
        json.decodeFromString(post(path))
    } catch (e: kotlinx.serialization.SerializationException) {
        throw RuntimeException("响应解析失败：$path ${e.message?.take(140)}")
    }

    /// POST 带 JSON 体 + 解析（导入等写操作）。
    inline fun <reified T> postJsonWithBodyOrThrow(path: String, jsonBody: String): T = try {
        json.decodeFromString(postWithBody(path, jsonBody))
    } catch (e: kotlinx.serialization.SerializationException) {
        throw RuntimeException("响应解析失败：$path ${e.message?.take(140)}")
    }

    /// PUT + 解析。
    inline fun <reified T> putJsonOrThrow(path: String, jsonBody: String): T = try {
        json.decodeFromString(put(path, jsonBody))
    } catch (e: kotlinx.serialization.SerializationException) {
        throw RuntimeException("响应解析失败：$path ${e.message?.take(140)}")
    }

    /// DELETE + 解析。
    inline fun <reified T> deleteJsonOrThrow(path: String): T = try {
        json.decodeFromString(delete(path))
    } catch (e: kotlinx.serialization.SerializationException) {
        throw RuntimeException("响应解析失败：$path ${e.message?.take(140)}")
    }

    /// GET /config_list → 配置名数组。
    fun configList(): List<String> = json.decodeFromString(get("/config_list"))
}
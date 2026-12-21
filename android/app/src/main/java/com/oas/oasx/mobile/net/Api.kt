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
    /// internal 仅供 JVM 单测直调拦截器验证接线；生产仍经 newClient 装配。
    internal data class BackendConfig(
        val baseUrl: String,
        val allowInsecureBackend: Boolean,
    )

    private val backendLock = Any()

    @Volatile
    private var backendConfig = BackendConfig("", false)

    // 后端配置只经 updateBackend 写入：曾有公开 setter 在主线程被
    // 调用时 check(tryLock) 抛 IllegalStateException 的崩溃隐患，
    // 且 updateBackend 已是唯一正路，setter 收口为只读。
    val baseUrl: String
        get() = backendConfig.baseUrl

    val allowInsecureBackend: Boolean
        get() = backendConfig.allowInsecureBackend

    /// 设置页保存使用 tryLock：主线程不得等待轮换 HTTP，失败即报「凭据操作进行中」；
    /// 轮换在途时拒绝切换，避免轮换的候选提交到错误后端。
    fun updateBackend(baseUrl: String, allowInsecureBackend: Boolean): Boolean {
        if (!rotationLock.tryLock()) return false
        try {
            synchronized(backendLock) {
                backendConfig = BackendConfig(baseUrl, allowInsecureBackend)
            }
            return true
        } finally {
            rotationLock.unlock()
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

    /// 修复态守卫豁免的恢复路径：pair 是重新配对入口，revoke 是
    /// 清理路径——修复态死凭据会被服务端 401，调用方据此走本地
    /// 清除；拦下 revoke 会让用户困在修复态无法解除配对。按配置
    /// 后端路径精确匹配（basePath 为已配置 baseUrl 的路径部分）：
    /// 后缀匹配会让 /x/auth/revoke 类伪装路径也豁免守卫，精确
    /// 匹配只认后端自身路径下的 pair/revoke。
    internal fun isAuthRecoveryPath(encodedPath: String, basePath: String): Boolean {
        val prefix = basePath.trimEnd('/')
        return encodedPath == "$prefix/auth/pair" || encodedPath == "$prefix/auth/revoke"
    }

    /// 显式凭据核验路径：verifyToken 用自带 Authorization 请求
    /// /auth/status 核验候选凭据，这是全仓唯一的显式头通道。
    /// 修复态下显式头只在此路径放行（见 authInterceptor）：
    /// 通用放行会让任意业务路径凭自带头绕过修复守卫。按后端
    /// 路径精确匹配，后缀伪装（/x/auth/status）不放行。
    internal fun isCredentialVerificationPath(encodedPath: String, basePath: String): Boolean =
        encodedPath == "${basePath.trimEnd('/')}/auth/status"

    /// 修复态守卫判定：身份不一致终态下普通请求被拦截；pair/revoke
    /// 恢复路径与 WS（SchedulerSocket 自行守卫）豁免。抽为独立判定
    /// 供 JVM 单测直接覆盖守卫行为（拦截器本身需 OkHttp 链难单测）。
    internal fun repairGuardBlocks(
        repairNeeded: Boolean,
        encodedPath: String,
        basePath: String,
        isWebSocketRequest: Boolean,
    ): Boolean =
        repairNeeded && !isAuthRecoveryPath(encodedPath, basePath) && !isWebSocketRequest

    private val AllowedSchemes = setOf("http", "https")

    private fun backendPolicy(config: () -> BackendConfig) = Interceptor { chain ->
        val backend = config()
        val configured = backend.baseUrl.toHttpUrlOrNull()
            ?: throw java.io.IOException("请先设置有效的 OAS 后端地址")
        if (configured.scheme !in AllowedSchemes) {
            throw java.io.IOException("后端地址仅支持 HTTP 或 HTTPS")
        }
        val requestUrl = chain.request().url
        val requestTransportIsSecure = requestUrl.scheme == "https"
        val configuredTransportIsSecure = configured.scheme == "https"
        if (configured.username.isNotEmpty() || configured.password.isNotEmpty() ||
            configured.host != requestUrl.host || configured.port != requestUrl.port ||
            requestTransportIsSecure != configuredTransportIsSecure ||
            requestUrl.scheme !in AllowedSchemes
        ) {
            throw java.io.IOException("请求地址必须与已配置的 OAS 后端一致")
        }
        if (!requestTransportIsSecure && !backend.allowInsecureBackend) {
            throw java.io.IOException("HTTP 未启用：请在设置中明确允许不安全连接")
        }
        chain.proceed(chain.request())
    }

    /// internal 仅供 JVM 单测直调验证守卫接线（参数顺序、显式头放行、
    /// pair 不带凭据）；生产仍经 newClient 装配。
    internal fun authInterceptor(config: () -> BackendConfig) = Interceptor { chain ->
        val request = chain.request()
        val backend = config()
        val basePath = backend.baseUrl.toHttpUrlOrNull()?.encodedPath ?: ""
        val isPairRequest = request.url.encodedPath == basePath.trimEnd('/') + "/auth/pair"
        val isWebSocketRequest = isWebSocket(request)
        val hasExplicitAuthorization = request.header("Authorization") != null
        // 修复态守卫集中在拦截器：身份不一致终态下普通请求不带
        // 死凭据出门（各页面直调 Api 的路径一并拦下），直接给出
        // 重新配对提示。显式 Authorization 只在核验端点
        // /auth/status 放行（候选核验须在修复态也能探活，见
        // isCredentialVerificationPath）；pair/revoke 是恢复路径
        // 本身，WS 由 SchedulerSocket 自行守卫，均不在此拦截。
        // pair 判定同样按后端路径精确匹配，避免后缀伪装路径被
        // 误判为配对请求而免带凭据。
        val guardBlocks = repairGuardBlocks(
            repairFlagReader(backend.baseUrl),
            request.url.encodedPath,
            basePath,
            isWebSocketRequest,
        )
        val explicitVerification = hasExplicitAuthorization &&
            isCredentialVerificationPath(request.url.encodedPath, basePath)
        if (guardBlocks && !explicitVerification) {
            throw RepairGuardException("凭据身份不一致，请在设置中重新配对")
        }
        if (hasExplicitAuthorization) {
            // 请求已自带 Authorization（显式凭据核验）时原样放行，
            // 不用当前凭据覆盖——核验候选时覆盖会把候选核验变成
            // 旧凭据核验。
            chain.proceed(request)
        } else {
            val token = tokenProvider(backend.baseUrl)?.takeIf { it.isNotBlank() }
            if (token == null || isWebSocketRequest || isPairRequest) {
                // WS 凭据走 Sec-WebSocket-Protocol（SchedulerSocket 负责），
                // 不再叠加 Bearer——避免令牌同时出现在两个头里。
                chain.proceed(request)
            } else {
                chain.proceed(
                    request.newBuilder().header("Authorization", "Bearer $token").build()
                )
            }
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

    /// RFC 3986 路径段百分号编码。URLEncoder 是表单编码（空格变 +、
    /// 点段不编码），用在路径段会错路由，故路径段一律走这里：
    /// 未保留字符原样保留，其余按 UTF-8 字节 %XX。恰为 "." / ".."
    /// 的段直接拒绝：OkHttp 对 %2e 同样做点段折叠，编码绕不过去，
    /// 折叠后会静默错路由到父路径，宁可抛错暴露调用方 bug。
    fun pathSegment(segment: String): String {
        require(segment.isNotEmpty()) { "路径段不能为空" }
        require(segment != "." && segment != "..") { "路径段不能是 . 或 .." }
        val bytes = segment.toByteArray(Charsets.UTF_8)
        return buildString(bytes.size) {
            for (byte in bytes) {
                val value = byte.toInt() and 0xff
                if (value in 'A'.code..'Z'.code ||
                    value in 'a'.code..'z'.code ||
                    value in '0'.code..'9'.code ||
                    value == '-'.code || value == '.'.code ||
                    value == '_'.code || value == '~'.code
                ) {
                    append(value.toChar())
                } else {
                    append('%')
                    append("0123456789ABCDEF"[value ushr 4])
                    append("0123456789ABCDEF"[value and 0x0f])
                }
            }
        }
    }

    /// 查询串值编码：表单编码（URLEncoder）对查询串是正确的，保留。
    fun queryValue(value: String): String =
        java.net.URLEncoder.encode(value, "UTF-8")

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

    /// HTTP 非 2xx 的类型化异常：调用方按 code 判定语义（如 401），
    /// 不再依赖消息子串（消息格式变化时子串判定会静默失效）。
    class HttpStatusException(val code: Int, message: String) : RuntimeException(message)

    /// 修复态守卫的类型化拒绝：身份不一致终态下拦截器拒绝普通请求。
    /// 调用方按类型区分守卫拒绝与网络 IOException，不再依赖消息子串
    /// 或 needsRepair 标志二次判断（消息格式变化时子串判定会静默失效）。
    class RepairGuardException(message: String) : java.io.IOException(message)

    private fun fail(method: String, path: String, code: Int, body: String): Nothing =
        throw HttpStatusException(code, "$method $path -> HTTP $code: ${body.take(160)}")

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
        if (!result.success) throw RotationRejectedException("服务端未确认轮换提交")
        return result.clientId.orEmpty()
    }

    /// 服务端明确拒绝轮换提交（success=false）：commit 未生效，候选可安全丢弃。
    /// 与不确定失败（超时/5xx/响应丢失）区分——后者服务端可能已 commit。
    internal class RotationRejectedException(message: String) : IllegalStateException(message)

    /// 用显式凭据请求 /auth/status；返回 authenticated 的 client_id，
    /// 凭据无效时抛出 HTTP 401。核验候选时显式传候选 token，不再
    /// 临时把 AuthStore 当前凭据换成候选——换凭据有崩溃窗口（进程
    /// 被杀后 current=pending、旧 token 丢失）与并发窗口（其他请求
    /// 读到候选凭据）。
    fun verifyToken(token: String): String {
        @Serializable
        data class StatusResult(
            @SerialName("auth_required") val authRequired: Boolean = false,
            val paired: Boolean = false,
            val authenticated: Boolean = false,
            @SerialName("client_id") val clientId: String? = null,
        )
        val req = Request.Builder()
            .url(url(baseUrl, "/auth/status"))
            .header("Authorization", "Bearer $token")
            .build()
        val body = restClient.newCall(req).execute().use { resp ->
            val text = readBoundedBody(resp)
            if (!resp.isSuccessful) fail("GET", "/auth/status", resp.code, text)
            text
        }
        val status = json.decodeFromString<StatusResult>(body)
        if (!status.authenticated) throw IllegalStateException("凭据未被服务端确认")
        return status.clientId.orEmpty()
    }

    /// 凭据操作串行门（对齐 Windows CredentialGate）：轮换、撤销、
    /// 配对保存与后端切换互斥，防止并发调用互相覆盖 pending/当前凭据。
    private val rotationLock = java.util.concurrent.locks.ReentrantLock()

    /// 轮换在途标志：连点时第二次调用立即返回 Busy，不排队再轮换一次
    /// （对齐 Windows CredentialGate.Wait(0) 的立即失败口径）。
    private val rotationBusy = java.util.concurrent.atomic.AtomicBoolean(false)

    /// 轮换 HTTP 接缝：默认走真实 verifyToken/rotateCommit，
    /// JVM 单元测试注入假实现覆盖各失败分支。
    interface RotationHttp {
        fun verify(token: String): String
        fun commit(candidate: String): String
    }

    @Volatile
    var rotationHttp: RotationHttp = object : RotationHttp {
        override fun verify(token: String) = verifyToken(token)
        override fun commit(candidate: String) = rotateCommit(candidate)
    }

    /// 「需重新配对」终态的写入接缝：只置 true（不提供写 false 入口，
    /// 理由见 AuthStore.markNeedsRepair）；默认落 AuthStore 持久化，
    /// JVM 测试注入内存实现（AuthStore 依赖 AndroidKeyStore）。
    @Volatile
    var markRepairFlag: (String) -> Unit =
        { base -> AuthStore.markNeedsRepair(base) }

    /// 「需重新配对」标志的读取接缝：默认读取 AuthStore 持久化标志，
    /// JVM 测试注入内存实现。
    @Volatile
    var repairFlagReader: (String) -> Boolean = { base -> AuthStore.needsRepair(base) }

    /// 在凭据门内执行配对保存/撤销清除等凭据写操作（阻塞式，
    /// 调用方须在 IO 线程；ReentrantLock 可重入，门内 updateBackend
    /// 的 tryLock 由持锁线程调用必然成功）。
    fun <T> withCredentialGate(block: () -> T): T {
        rotationLock.lock()
        try {
            return block()
        } finally {
            rotationLock.unlock()
        }
    }

    fun revokeToken(): Boolean {
        rotationLock.lock()
        try {
            return json.decodeFromString<RevokeResult>(post("/auth/revoke")).success
        } finally {
            rotationLock.unlock()
        }
    }

    private fun isUnauthorized(e: Exception): Boolean =
        e is HttpStatusException && e.code == 401

    /// commit 的明确拒绝状态码：请求被拒、commit 未生效，可丢弃候选；
    /// 401/408/409/429/5xx 均属不确定形态（服务端可能已 commit）。
    private val DefiniteRejectCodes = setOf(400, 403, 404, 405, 410, 422)

    /// 服务端确认的客户端身份与本机不一致：配对身份已损坏，继续保留
    /// 候选只会每次重试同错。终态处置：清候选 + 置需重新配对标志。
    class RotationIdentityMismatchException :
        IllegalStateException("服务端返回的客户端身份不一致，请撤销后重新配对")

    /// 轮换编排：恢复未完成的 pending → 否则 stage + commit + 转正。
    /// 与 Windows RotateAsync 同口径：已有 pending 时复用同一候选
    /// （核验失败且旧凭据仍可用时重提交同一 next_hash），永不生成
    /// 新候选覆盖——延迟 commit 落地时本地仍持有服务端生效的候选。
    /// commit 阶段任何不确定失败（超时/响应丢失/5xx/401）都保留
    /// pending 返回 Pending，仅明确拒绝才清除候选。
    enum class RotationOutcome { Committed, Recovered, Pending, Busy }

    /// 候选凭据存取 abstraction：默认走 AuthStore（KeyStore 加密），
    /// probe/JVM 测试注入内存实现。
    interface RotationStore {
        fun pendingToken(baseUrl: String): String?
        fun stagePending(baseUrl: String, token: String)
        fun commitPending(baseUrl: String, expected: String)
        fun clearPending(baseUrl: String)
        fun currentToken(baseUrl: String): String?
        fun clientId(): String
    }

    val defaultRotationStore: RotationStore = object : RotationStore {
        private val store get() = com.oas.oasx.mobile.data.AuthStore
        override fun pendingToken(baseUrl: String) = store.pendingToken(baseUrl)
        override fun stagePending(baseUrl: String, token: String) = store.stagePending(baseUrl, token)
        override fun commitPending(baseUrl: String, expected: String) = store.commitPending(baseUrl, expected)
        override fun clearPending(baseUrl: String) = store.clearPending(baseUrl)
        override fun currentToken(baseUrl: String) = store.tokenFor(baseUrl)
        override fun clientId() = store.clientId()
    }

    @Volatile
    var rotationStore: RotationStore = defaultRotationStore

    /// 轮换的 HTTP 调用走当前配置后端，store 键却按 baseUrl 取；
    /// 两者不一致时会把 A 后端的候选提交到 B 后端，必须先拦下。
    /// 当前全部后端写入路径（updateBackend、withCredentialGate 经
    /// lock()）在轮换持锁期间都无法改动后端，
    /// 复查为纵深防御（防未来新增门外写入路径）；入口复查另防
    /// 「点击时捕获的 baseUrl 与执行时配置不一致」。
    private fun checkBackendUnchanged(baseUrl: String) {
        // 比较口径与凭据槽位键一致（canonicalBase）：scheme/host
        // 大小写差异是同一后端，不误判为轮换期间切换。
        if (AuthStore.canonicalBase(baseUrl) != AuthStore.canonicalBase(this.baseUrl)) {
            throw IllegalStateException("轮换期间后端已变更")
        }
    }

    fun performRotation(baseUrl: String): RotationOutcome {
        if (!rotationBusy.compareAndSet(false, true)) return RotationOutcome.Busy
        try {
            // 凭据门被配对/撤销等操作占用时立即返回 Busy，不阻塞
            // 排队再轮换（对齐 Windows CredentialGate.Wait(0) 口径）。
            if (!rotationLock.tryLock()) return RotationOutcome.Busy
            try {
                checkBackendUnchanged(baseUrl)
                // 身份不一致终态在编排层拦截：标志置位后拒绝轮换，
                // 不能只靠 UI 隐藏按钮（其他入口仍会带死凭据重试）。
                if (repairFlagReader(baseUrl)) {
                    throw RotationIdentityMismatchException()
                }
                val store = rotationStore
                val pending = store.pendingToken(baseUrl)
                return if (pending != null) {
                    recoverPending(baseUrl, store, pending)
                } else {
                    // 无当前凭据时 commit 无鉴权凭据可用，stage 只会
                    // 留下孤儿 pending，直接报未配对。
                    if (store.currentToken(baseUrl) == null) {
                        throw IllegalStateException("尚未配对，请先配对后再轮换")
                    }
                    val candidate = generateCandidateToken()
                    store.stagePending(baseUrl, candidate)
                    commitCandidate(baseUrl, store, candidate)
                }
            } finally {
                rotationLock.unlock()
            }
        } finally {
            rotationBusy.set(false)
        }
    }

    /// 已有 pending：先核验候选本身。候选 401 时探旧凭据——旧凭据
    /// 仍可用说明服务端未 commit 该候选（commit 成功即作废旧
    /// token），可重提交同一候选；旧凭据也失效则保留候选待下轮
    /// 核验（commit 可能刚落地，核验与探活之间存在竞态窗口）。
    private fun recoverPending(
        baseUrl: String,
        store: RotationStore,
        pending: String,
    ): RotationOutcome {
        checkBackendUnchanged(baseUrl)
        val clientId = try {
            rotationHttp.verify(pending)
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            if (!isUnauthorized(e)) return RotationOutcome.Pending
            val current = store.currentToken(baseUrl) ?: return RotationOutcome.Pending
            checkBackendUnchanged(baseUrl)
            try {
                rotationHttp.verify(current)
            } catch (probe: kotlinx.coroutines.CancellationException) {
                throw probe
            } catch (_: Exception) {
                return RotationOutcome.Pending
            }
            return commitCandidate(baseUrl, store, pending)
        }
        if (clientId.isNotEmpty() && clientId != store.clientId()) {
            identityMismatch(baseUrl, store)
        }
        store.commitPending(baseUrl, pending)
        return RotationOutcome.Recovered
    }

    /// 提交候选并按结果分类处置。调用方须已持有 rotationLock。
    private fun commitCandidate(
        baseUrl: String,
        store: RotationStore,
        candidate: String,
    ): RotationOutcome {
        checkBackendUnchanged(baseUrl)
        val clientId = try {
            rotationHttp.commit(candidate)
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: RotationRejectedException) {
            store.clearPending(baseUrl)
            throw e
        } catch (e: HttpStatusException) {
            if (e.code in DefiniteRejectCodes) {
                store.clearPending(baseUrl)
                throw e
            }
            return RotationOutcome.Pending
        } catch (_: Exception) {
            // 超时/响应丢失（IOException）、解析异常等：服务端可能已
            // commit 并作废旧 token，丢弃候选即锁死，只能保留待核验。
            return RotationOutcome.Pending
        }
        if (clientId.isNotEmpty() && clientId != store.clientId()) {
            identityMismatch(baseUrl, store)
        }
        store.commitPending(baseUrl, candidate)
        return RotationOutcome.Committed
    }

    /// 身份不一致终态：置需重新配对标志、清候选并抛出，不再循环重试。
    /// 顺序不可换：先置标志再清候选，进程被杀也不会出现
    /// 「pending 已清而标志未置」的无出口状态。
    private fun identityMismatch(baseUrl: String, store: RotationStore): Nothing {
        markRepairFlag(baseUrl)
        store.clearPending(baseUrl)
        throw RotationIdentityMismatchException()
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
package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.CancellationException
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable

/// 全局账号上下文（与 WPF GlobalAccountContext 同口径）。
///
/// 账号 = (调度器 config, 角色 roleKey) 二元组；账号列表来自
/// `/resource/{config}/roles`（读存档，离线可用）。
///
/// ★ 唯一账号来源：所有页面都从这里取，页面不再各自拉角色列表——
///   否则多份加载互相覆盖状态，界面会卡在"读取中"。
object AccountContext {
    @Serializable
    data class Account(
        val config: String,
        val roleKey: String,
        val name: String,
        val level: Int = 0,
        val serverName: String = "",
        val lastUpdated: String = "",
        val dates: List<String> = emptyList(),
        /// 该角色数据出现过的全部目录（含采集器的 "device"）。
        val schedulers: List<String> = emptyList(),
    ) {
        val displayName: String get() = "$name Lv$level · $serverName"
        /// 稳定身份键：切号判断、数据缓存键都用它。
        val key: String get() = "$config|$roleKey"
        /// 全部真实调度器（排除 "device" 采集目录）——统计等按调度器
        /// 集合聚合的场景用。
        val realSchedulers: List<String> get() =
            (if (schedulers.isEmpty()) listOf(config) else schedulers)
                .filter { it != "device" }
                .ifEmpty { listOf(config) }
    }

    data class State(
        val accounts: List<Account> = emptyList(),
        val current: Account? = null,
        val error: String? = null,
        val loading: Boolean = false,
        /// 至少成功加载过一次（用于区分"还没加载"和"加载后为空"）
        val loaded: Boolean = false,
    )

    private val _state = MutableStateFlow(State())
    val state: StateFlow<State> get() = _state

    fun select(account: Account) {
        Prefs.currentConfig = account.key
        _state.value = _state.value.copy(current = account)
    }

    /// 幂等加载：已加载过就不再重复拉取（除非 force）。
    /// 失败时写 error 并保留 loaded=false，供 UI 显示"重试"。
    suspend fun ensureLoaded(force: Boolean = false) {
        val st = _state.value
        if (st.loading) return
        if (st.loaded && !force) return
        refresh()
    }

    /// 刷新随发起它的页面一起取消。
    fun refreshInBackground(scope: CoroutineScope) {
        scope.launch { ensureLoaded(force = true) }
    }

    private suspend fun refresh() {
        // 守卫读 AuthStore（同步读 SharedPreferences），移入 IO
        // 上下文避免主线程同步读盘。
        val repair = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            Api.repairFlagReader(Api.baseUrl)
        }
        // 身份不一致终态：不带死凭据请求后端，直接给出重新配对提示
        // （各页面账号来源统一走这里，守卫一处即覆盖全部页面）。
        // 旧账号数据在修复态不可用，一并清空——否则页面仍拿着旧
        // 账号发起启停等动作。重新配对成功后经 onBackendSaved
        // 触发 ensureLoaded(force=true) 重新加载。
        if (repair) {
            _state.value = State(
                accounts = emptyList(),
                current = null,
                error = "凭据身份不一致，请在设置中重新配对",
                loading = false,
                loaded = false,
            )
            return
        }
        _state.value = _state.value.copy(loading = true, error = null)
        try {
            // ★ 必须切到 IO：Api 的 OkHttp 调用是同步阻塞的，
            //   在 LaunchedEffect（主线程）里直接调会卡死 UI。
            // 账号枚举优先走聚合端点（含采集器的 device 目录）：采集按设备
            // 挂载后采样可能落在非 config 目录，按调度器枚举会漏掉今天的
            // 数据。聚合端点不可用（旧后端 404）时回退逐调度器枚举。
            val aggregated = kotlinx.coroutines.withContext(
                kotlinx.coroutines.Dispatchers.IO,
            ) {
                try {
                    Api.getJsonOrThrow<List<AggregatedAccount>>("/resource/accounts")
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    null
                }
            }
            if (aggregated != null) {
                val accounts = aggregated.map { a ->
                    Account(
                        config = a.configName,
                        roleKey = a.roleKey,
                        name = a.role.name,
                        level = a.role.level,
                        serverName = a.role.serverName,
                        lastUpdated = a.lastUpdated,
                        dates = a.dates,
                        schedulers = a.configs,
                    )
                }
                val saved = Prefs.currentConfig
                val current = accounts.firstOrNull { it.key == saved } ?: accounts.firstOrNull()
                if (current != null) Prefs.currentConfig = current.key
                _state.value = State(
                    accounts = accounts,
                    current = current,
                    error = null,
                    loading = false,
                    loaded = true,
                )
                return
            }
            val configs = kotlinx.coroutines.withContext(
                kotlinx.coroutines.Dispatchers.IO,
            ) { Api.configList() }
            val results = coroutineScope {
                configs.map { config ->
                    async(Dispatchers.IO) {
                        try {
                            val resp = Api.getJsonOrThrow<RolesResponse>(
                                "/resource/${Api.pathSegment(config)}/roles",
                            )
                            Result.success(resp.roles.map { r ->
                                Account(
                                    config = config,
                                    roleKey = r.roleKey,
                                    name = r.name,
                                    level = r.level,
                                    serverName = r.serverName,
                                    lastUpdated = r.lastUpdated,
                                    dates = r.dates,
                                )
                            })
                        } catch (e: Exception) {
                            if (e is CancellationException) throw e
                            Result.failure(e)
                        }
                    }
                }
            }.awaitAll()
            val successful = results.filter { it.isSuccess }
            if (results.isNotEmpty() && successful.isEmpty()) {
                val message = results.firstNotNullOfOrNull { it.exceptionOrNull()?.message }
                    ?.take(120) ?: "账号加载失败"
                _state.value = _state.value.copy(
                    loading = false,
                    loaded = false,
                    error = message,
                )
                return
            }
            val pairs = successful.flatMap { it.getOrThrow() }

            // Dates 合并为该角色跨 config 的并集（资产属于角色而非调度器）：
            // 游戏跑御灵时今天的采样在御灵下，canonical 条目只看自己的 Dates
            // 会误判"今天没采样"。按身份（shortId@server，role_key 跨 config
            // 格式可能不同）分组合并；lastUpdated 取组内最新以保留 canonical 判定。
            val merged = pairs
                .groupBy { it.serverName + "@" + it.name }
                .flatMap { (_, group) ->
                    val dates = group.flatMap { it.dates }.distinct().sortedDescending()
                    val latest = group.maxByOrNull { it.lastUpdated }
                    group.map { it.copy(dates = dates, lastUpdated = latest?.lastUpdated ?: it.lastUpdated) }
                }

            val saved = Prefs.currentConfig
            val current = merged.firstOrNull { it.key == saved } ?: merged.firstOrNull()
            if (current != null) Prefs.currentConfig = current.key
            _state.value = State(
                accounts = merged,
                current = current,
                error = null,
                loading = false,
                loaded = true,
            )
        } catch (e: CancellationException) {
            _state.value = _state.value.copy(loading = false)
            throw e
        } catch (e: Exception) {
            _state.value = _state.value.copy(
                loading = false,
                loaded = false,
                error = e.message?.take(120) ?: "账号加载失败",
            )
        }
    }
}

@Serializable
data class RolesResponse(
    @SerialName("config_name") val configName: String = "",
    val roles: List<RoleEntry> = emptyList(),
)

/// GET /resource/accounts 的元素：跨目录聚合的角色（后端返回裸数组）。
@Serializable
data class AggregatedAccount(
    @SerialName("config_name") val configName: String = "",
    @SerialName("role_key") val roleKey: String = "",
    val role: RoleEntry = RoleEntry(),
    val dates: List<String> = emptyList(),
    val configs: List<String> = emptyList(),
    @SerialName("last_updated") val lastUpdated: String = "",
)

@Serializable
data class RoleEntry(
    @SerialName("role_key") val roleKey: String = "",
    val name: String = "",
    val level: Int = 0,
    @SerialName("server_name") val serverName: String = "",
    @SerialName("short_id") val shortId: String = "",
    @SerialName("avatar_id") val avatarId: String = "",
    @SerialName("last_updated") val lastUpdated: String = "",
    val dates: List<String> = emptyList(),
)
package com.oas.oasx.mobile.data

import android.content.Context
import android.content.SharedPreferences
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/// 轻量偏好：后端地址、主题模式、当前账号。
/// v1 使用 SharedPreferences（键值都是字符串）；引入 DataStore 待后续增量。
object Prefs {
    private const val LegacyInsecureKey = "allowInsecureBackend"
    private const val InsecureOriginsKey = "allowInsecureOrigins"

    private lateinit var prefs: SharedPreferences

    fun init(context: Context) {
        if (!::prefs.isInitialized) {
            prefs = context.getSharedPreferences("oasx", Context.MODE_PRIVATE)
            migrateLegacyInsecureFlag()
        }
    }

    /// 旧版全局明文许可迁移为按 origin 记录：许可只延续到迁移时
    /// 已配置的那个后端，换主机不再自动继承。迁移后删除旧键（只跑一次）。
    private fun migrateLegacyInsecureFlag() {
        if (!prefs.contains(LegacyInsecureKey)) return
        val editor = prefs.edit()
        if (prefs.getBoolean(LegacyInsecureKey, false)) {
            originOf(backend)?.let { origin ->
                editor.putStringSet(InsecureOriginsKey, insecureOrigins() + origin)
            }
        }
        editor.remove(LegacyInsecureKey).apply()
    }

    private fun insecureOrigins(): Set<String> =
        prefs.getStringSet(InsecureOriginsKey, emptySet()).orEmpty()

    /// 规范化 origin（scheme://host:port，默认端口由 HttpUrl 补齐）；
    /// 地址无法解析时返回 null（视为未授权）。
    fun originOf(baseUrl: String): String? =
        baseUrl.toHttpUrlOrNull()?.let { "${it.scheme}://${it.host}:${it.port}" }

    fun allowInsecureFor(baseUrl: String): Boolean {
        val origin = originOf(baseUrl) ?: return false
        return origin in insecureOrigins()
    }

    fun setAllowInsecureFor(baseUrl: String, allowed: Boolean) {
        val origin = originOf(baseUrl) ?: return
        val origins = insecureOrigins().toMutableSet()
        if (allowed) origins.add(origin) else origins.remove(origin)
        prefs.edit().putStringSet(InsecureOriginsKey, origins).apply()
    }

    /// 保存后端地址与该 origin 的明文许可：单次 edit 一次落盘，
    /// 不出现「地址已存、许可未存」的中间态。
    fun saveBackend(baseUrl: String, allowed: Boolean) {
        val editor = prefs.edit().putString("backend", baseUrl)
        originOf(baseUrl)?.let { origin ->
            val origins = insecureOrigins().toMutableSet()
            if (allowed) origins.add(origin) else origins.remove(origin)
            editor.putStringSet(InsecureOriginsKey, origins)
        }
        editor.apply()
    }

    /// init 之后可随时取用（MainActivity onCreate 先 init）。
    fun get(): SharedPreferences = prefs

    /// JVM 单元测试未 init 时供守卫判断（无 Android Context 场景）。
    fun isInitialized(): Boolean = ::prefs.isInitialized

    var backend: String
        get() = prefs.getString("backend", "") ?: ""
        set(value) = prefs.edit().putString("backend", value).apply()

    var themeMode: String
        get() = prefs.getString("themeMode", "system") ?: "system"
        set(value) = prefs.edit().putString("themeMode", value).apply()

    /// 是否启用 M3 动态取色（Android 12+）。
    var dynamicColor: Boolean
        get() = prefs.getBoolean("dynamicColor", true)
        set(value) = prefs.edit().putBoolean("dynamicColor", value).apply()

    /// 当前账号（config 名 + role_key），跨启动记忆。
    var currentConfig: String?
        get() = prefs.getString("currentConfig", null)
        set(value) = prefs.edit().putString("currentConfig", value).apply()
}
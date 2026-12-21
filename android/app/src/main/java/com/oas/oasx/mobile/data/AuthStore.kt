package com.oas.oasx.mobile.data

import java.security.KeyStore
import java.security.MessageDigest
import java.util.UUID
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import android.content.SharedPreferences
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties

object AuthStore {
    private const val KeyAlias = "oasx.auth.master"
    private const val ClientIdKey = "auth.client_id"
    private const val TokenPrefix = "auth.token."
    private const val PendingPrefix = "auth.rotation."
    private const val RepairPrefix = "auth.repair."
    private const val TokenTombstonePrefix = "auth.tombstone.token."
    private const val PendingTombstonePrefix = "auth.tombstone.rotation."
    private const val RepairTombstonePrefix = "auth.tombstone.repair."
    private const val TokenMigratedPrefix = "auth.migrated.token."
    private const val PendingMigratedPrefix = "auth.migrated.rotation."
    private const val RepairMigratedPrefix = "auth.migrated.repair."

    // tombstone 是已清除态守卫：阻止旧键回退，下次写入时移除。
    // migrated 表示新格式已确认在用：该槽位及 canonical 的旧键回退永久关闭。
    // migrated 不随 clearToken/clearPending 移除，因此 clear→重配对→新键损坏，
    // 也不能复活其他拼写的旧密文。
    // migrated 为永久标记、无回收路径（设计取舍：旧键回退关闭后标记本身
    // 即是状态，删除标记会重新打开复活通道）；标记写入用 commit 与凭据
    // 同事务，读取路径惰性补标记也用 commit 同步落盘：apply 异步写盘时
    // 进程被杀会丢标记，留下「新键损坏+其他拼写旧键」的复活窗口；
    // commit 返回后崩溃则没有待落盘标记可丢。
    private val lock = Any()

    /// 测试注入点：JVM 单元测试无 Android Context，经此注入假
    /// SharedPreferences；生产路径为 null，走 Prefs（MainActivity
    /// onCreate 先 Prefs.init，未 init 时 prefs() 大声抛错，
    /// 不再静默按未置标志处理）。
    internal var prefsOverride: SharedPreferences? = null

    /// 测试注入点：JVM 无 AndroidKeyStore，迁移测试经此注入软件
    /// AES 密钥；生产路径为 null，走 KeyStore 主密钥。
    internal var masterKeyOverride: (() -> SecretKey)? = null

    private fun prefs(): SharedPreferences = prefsOverride ?: Prefs.get()

    fun clientId(): String = synchronized(lock) {
        val prefs = prefs()
        prefs.getString(ClientIdKey, null)?.takeIf { it.isNotBlank() }?.let { return@synchronized it }
        val created = UUID.randomUUID().toString()
        // commit() 同步落盘：client_id 是服务端授权身份，apply() 异步写盘
        // 时进程被杀会换新 ID，后端残留孤儿授权。
        check(prefs.edit().putString(ClientIdKey, created).commit()) { "客户端身份保存失败" }
        created
    }

    /// 只有能成功解密的凭据才算已配对；解密失败已在 tokenFor 中降级为未配对。
    fun hasToken(baseUrl: String): Boolean = tokenFor(baseUrl) != null

    /// 解密失败（KeyStore 密钥丢失/失效、密文损坏）时删除坏凭据并返回 null，按未配对处理，不向请求链抛异常。
    fun tokenFor(baseUrl: String): String? = synchronized(lock) {
        readEncrypted(baseUrl, TokenPrefix)
    }

    /// 加密槽位读取（含旧键迁移）：先读新键；新键未命中且旧键
    /// 不同时，仅在 migrated 未置位且未命中 tombstone 时回退旧键
    /// ——旧密文以旧规范化串为 AAD 解密，成功后以新 AAD 重加密写入
    /// 新键并删除旧键（删除而非保留：留着旧键会在新键被清除后
    /// 复活已撤销的凭据）。新键首次成功读取或写入后置 migrated，
    /// 永久关闭该 canonical 的旧键回退。迁移写失败不抛错、旧键
    /// 保留，下次读取重试；旧密文解密失败按坏凭据删除。
    private fun readEncrypted(baseUrl: String, prefix: String): String? {
        val canonical = canonicalBase(baseUrl)
        val prefs = prefs()
        val newKey = prefix + sha256(canonical)
        val migratedMarker = migratedKey(prefix, canonical)
        prefs.getString(newKey, null)?.let { encoded ->
            try {
                val plaintext = AuthCrypto.decrypt(masterKey(), encoded, canonical)
                if (!prefs.contains(migratedMarker)) {
                    commitMarker(prefs, migratedMarker)
                }
                return plaintext
            } catch (e: java.security.GeneralSecurityException) {
                prefs.edit().remove(newKey).apply()
                // 新键损坏后仍须检查 migrated 与 tombstone，决定是否允许回退旧键。
            } catch (e: java.security.ProviderException) {
                prefs.edit().remove(newKey).apply()
                // 新键损坏后仍须检查 migrated 与 tombstone，决定是否允许回退旧键。
            }
        }
        val legacyCanonical = legacyCanonicalBase(baseUrl)
        val oldKey = prefix + sha256(legacyCanonical)
        // migrated 置位后旧键回退永久关闭：新键损坏或缺失也不回退，
        // 顺带清扫本拼写旧键，防其他拼写遗留密文复活。
        if (prefs.contains(migratedMarker)) {
            if (oldKey != newKey) prefs.edit().remove(oldKey).apply()
            return null
        }
        // 清除后写入的 tombstone 阻止其他旧拼写遗留键复活；重新配对或写入会清除标记。
        if (prefs.contains(tombstoneKey(prefix, canonical))) {
            if (oldKey != newKey) prefs.edit().remove(oldKey).apply()
            return null
        }
        if (oldKey == newKey) return null
        val oldEncoded = prefs.getString(oldKey, null) ?: return null
        val plaintext = try {
            AuthCrypto.decrypt(masterKey(), oldEncoded, legacyCanonical)
        } catch (e: java.security.GeneralSecurityException) {
            prefs.edit().remove(oldKey).apply()
            return null
        } catch (e: java.security.ProviderException) {
            prefs.edit().remove(oldKey).apply()
            return null
        }
        try {
            val reEncrypted = AuthCrypto.encrypt(masterKey(), plaintext, canonical)
            // 迁移写检查返回值：commit 失败重试一次新编辑器；仍失败
            // 则降级为「本次返回明文、迁移未落盘」——真实
            // SharedPreferences 失败时内存已应用、重启后旧键仍在，
            // 下次读取重试迁移；不得静默当作已迁移。
            val committed = prefs.edit().putString(newKey, reEncrypted)
                .putBoolean(migratedMarker, true).remove(oldKey).commit()
            if (!committed) {
                prefs.edit().putString(newKey, reEncrypted)
                    .putBoolean(migratedMarker, true).remove(oldKey).commit()
            }
        } catch (e: java.security.GeneralSecurityException) {
            // 重加密失败保留旧键与明文返回，下次读取再试迁移。
        } catch (e: java.security.ProviderException) {
            // 同上。
        }
        return plaintext
    }

    fun saveToken(baseUrl: String, token: String) = synchronized(lock) {
        require(token.isNotBlank()) { "token must not be blank" }
        val canonical = canonicalBase(baseUrl)
        val encoded = AuthCrypto.encrypt(masterKey(), token, canonical)
        // 重新配对成功即解除「需重新配对」终态标志，并清掉旧候选，
        // 避免孤儿 pending 被后续轮换误恢复；旧键一并删除防复活。
        // 重新写入同时清除 tombstone，避免新凭据被旧的清除标记遮蔽。
        // 配对成功断言三槽位进入新格式体制（token 写入、pending 与 repair 清除），
        // 旧键回退永久关闭。删除先于写入：规范化前后同键（小写/IP 地址）时
        // put 须后于 remove，否则同编辑器内后发的 remove 会删掉刚写的 token。
        check(
            prefs().edit()
                .remove(repairKey(canonical)).remove(pendingKey(canonical))
                .remove(legacyTokenKey(baseUrl)).remove(legacyPendingKey(baseUrl))
                .remove(legacyRepairKey(baseUrl))
                .remove(tombstoneKey(TokenPrefix, canonical))
                .remove(tombstoneKey(PendingPrefix, canonical))
                .remove(tombstoneKey(RepairPrefix, canonical))
                .putString(tokenKey(canonical), encoded)
                .putBoolean(migratedKey(TokenPrefix, canonical), true)
                .putBoolean(migratedKey(PendingPrefix, canonical), true)
                .putBoolean(migratedKey(RepairPrefix, canonical), true).commit()
        ) { "配对凭据保存失败" }
    }

    /// 轮换身份不一致的终态标志：置位后 UI 按未配对展示并提示重新
    /// 配对，避免拿着已损坏的身份反复重试轮换。
    fun needsRepair(baseUrl: String): Boolean = synchronized(lock) {
        val prefs = prefs()
        val canonical = canonicalBase(baseUrl)
        val newKey = repairKey(baseUrl)
        if (prefs.contains(newKey)) {
            // 新键命中即确认新格式在用；同步补 migrated 标记（与
            // readEncrypted 同口径），避免进程被杀丢标记后其他拼写
            // 旧 repair 键复活。标记缺失时才 commit，常规读不写盘。
            if (!prefs.contains(migratedKey(RepairPrefix, canonical))) {
                commitMarker(prefs, migratedKey(RepairPrefix, canonical))
            }
            return@synchronized prefs.getBoolean(newKey, false)
        }
        val oldKey = legacyRepairKey(baseUrl)
        // migrated 置位后旧 repair 键永不再读：新键缺失也直接判 false，
        // 顺带清扫本拼写旧键。
        if (prefs.contains(migratedKey(RepairPrefix, canonical))) {
            if (oldKey != newKey) prefs.edit().remove(oldKey).apply()
            return@synchronized false
        }
        // 旧键迁移：新键不存在而旧键存在时搬运并删旧键（防旧值
        // 在后续写入/清除后重新生效）；迁移写失败仍返回旧值。
        if (prefs.contains(tombstoneKey(RepairPrefix, canonical))) {
            if (oldKey != newKey) prefs.edit().remove(oldKey).apply()
            return@synchronized false
        }
        if (oldKey == newKey || !prefs.contains(oldKey)) return@synchronized false
        val value = prefs.getBoolean(oldKey, false)
        // 迁移写检查返回值：失败重试一次；仍失败降级为本次返回旧
        // 值、迁移未落盘，下次读取重试（真实实现失败时内存已应
        // 用、重启后旧键仍在，不静默当作已迁移）。
        val committed = prefs.edit().putBoolean(newKey, value)
            .putBoolean(migratedKey(RepairPrefix, canonical), true)
            .remove(oldKey).commit()
        if (!committed) {
            prefs.edit().putBoolean(newKey, value)
                .putBoolean(migratedKey(RepairPrefix, canonical), true)
                .remove(oldKey).commit()
        }
        value
    }

    // 不提供写 false 入口：写 false 会覆盖遗留 true 并置 migrated 使
    // 旧键永久失效，调用顺序不当（先写 false 再读）即吞掉身份不一致
    // 终态。解除终态统一走 saveToken（重配对成功删 repair 键并置
    // migrated）与 clearToken（删键+tombstone）；needsRepair() 读取
    // 迁移时原样搬运旧值。
    fun markNeedsRepair(baseUrl: String) = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        // 删除先于写入：规范化前后同键时 put 须后于 remove，防自删（见 saveToken）。
        check(
            prefs().edit()
                .remove(legacyRepairKey(baseUrl))
                .remove(tombstoneKey(RepairPrefix, canonical))
                .putBoolean(repairKey(canonical), true)
                .putBoolean(migratedKey(RepairPrefix, canonical), true).commit()
        ) {
            "重新配对标志保存失败"
        }
    }

    /// 轮换候选凭据：commit 请求发出前先落盘，响应丢失时重启后可凭它核验转正。
    fun pendingToken(baseUrl: String): String? = synchronized(lock) {
        readEncrypted(baseUrl, PendingPrefix)
    }

    fun stagePending(baseUrl: String, token: String) = synchronized(lock) {
        require(token.isNotBlank()) { "pending token must not be blank" }
        val canonical = canonicalBase(baseUrl)
        val encoded = AuthCrypto.encrypt(masterKey(), token, canonical)
        // 删除先于写入：规范化前后同键时 put 须后于 remove，防自删（见 saveToken）。
        check(
            prefs().edit()
                .remove(legacyPendingKey(baseUrl))
                .remove(tombstoneKey(PendingPrefix, canonical))
                .putString(pendingKey(canonical), encoded)
                .putBoolean(migratedKey(PendingPrefix, canonical), true).commit()
        ) { "候选凭据保存失败" }
    }

    /// 候选转正：pending 与预期一致才覆盖当前凭据并清空 pending，
    /// 防止并发轮换时旧候选覆盖新凭据。
    fun commitPending(baseUrl: String, expected: String) = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        // 传原始 baseUrl 而非 canonical：pendingToken 内部规范化，
        // 且旧键迁移只对原始地址触发（对 canonical 调用时新旧键
        // 恒等、迁移分支永不执行，入口顺序变化会漏迁）。
        check(pendingToken(baseUrl) == expected) { "候选凭据已变更" }
        // 两个槽位使用同一后端地址作关联数据，直接原子移动已核验的密文。
        val prefs = prefs()
        val pending = pendingKey(canonical)
        val encoded = checkNotNull(prefs.getString(pending, null))
        // 删除先于写入：规范化前后同键时 put 须后于 remove，防自删（见 saveToken）。
        check(
            prefs.edit().remove(pending)
                .remove(legacyTokenKey(baseUrl)).remove(legacyPendingKey(baseUrl))
                .remove(tombstoneKey(TokenPrefix, canonical))
                .remove(tombstoneKey(PendingPrefix, canonical))
                .putString(tokenKey(canonical), encoded)
                .putBoolean(migratedKey(TokenPrefix, canonical), true)
                .putBoolean(migratedKey(PendingPrefix, canonical), true).commit()
        ) {
            "轮换凭据保存失败"
        }
    }

    fun clearPending(baseUrl: String) = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        // migrated 跨清除保留，防止后续新键损坏时回退读取旧键。
        check(
            prefs().edit().putBoolean(tombstoneKey(PendingPrefix, canonical), true)
                .remove(pendingKey(canonical))
                .remove(legacyPendingKey(baseUrl)).commit()
        ) { "候选凭据清除失败" }
    }

    fun clearToken(baseUrl: String) = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        // 新旧键全删：只删新键时旧键回退读取会复活已撤销凭据。
        // tombstone 使其他旧拼写遗留键也不能复活；重新配对/写入会清除标记。
        // migrated 跨清除保留，防止 clear→重配对后新键损坏时旧密文复活。
        check(
            prefs().edit()
                .putBoolean(tombstoneKey(TokenPrefix, canonical), true)
                .putBoolean(tombstoneKey(PendingPrefix, canonical), true)
                .putBoolean(tombstoneKey(RepairPrefix, canonical), true)
                .remove(tokenKey(canonical)).remove(pendingKey(canonical))
                .remove(repairKey(canonical))
                .remove(legacyTokenKey(baseUrl)).remove(legacyPendingKey(baseUrl))
                .remove(legacyRepairKey(baseUrl)).commit()
        ) {
            "配对凭据清除失败"
        }
    }

    /// migrated 标记同步落盘：commit 失败重试一次新编辑器；仍失败
    /// 则放弃本次补标记（标记保持缺失，下次读取重试），不静默当作
    /// 已落盘——标记缺失时旧键回退仍受 tombstone 与新键存在性约束，
    /// 且下次成功读取会再次补标记。调用方均在 synchronized(lock) 内。
    /// 返回值供测试与未来调用方观察；现有两调用方有意忽略——失败
    /// 降级语义即上文「放弃本次、下次重试」，忽略不改变行为。
    private fun commitMarker(prefs: SharedPreferences, key: String): Boolean {
        if (prefs.edit().putBoolean(key, true).commit()) return true
        return prefs.edit().putBoolean(key, true).commit()
    }

    private fun tombstoneKey(prefix: String, canonical: String): String =
        when (prefix) {
            TokenPrefix -> TokenTombstonePrefix + sha256(canonical)
            PendingPrefix -> PendingTombstonePrefix + sha256(canonical)
            RepairPrefix -> RepairTombstonePrefix + sha256(canonical)
            else -> throw IllegalArgumentException("未知凭据前缀")
        }

    private fun migratedKey(prefix: String, canonical: String): String =
        when (prefix) {
            TokenPrefix -> TokenMigratedPrefix + sha256(canonical)
            PendingPrefix -> PendingMigratedPrefix + sha256(canonical)
            RepairPrefix -> RepairMigratedPrefix + sha256(canonical)
            else -> throw IllegalArgumentException("未知凭据前缀")
        }

    private fun repairKey(baseUrl: String): String = RepairPrefix + sha256(canonicalBase(baseUrl))

    private fun pendingKey(baseUrl: String): String = PendingPrefix + sha256(canonicalBase(baseUrl))

    /// 凭据槽位键由规范化地址哈希派生：scheme/host 大小写与尾斜杠
    /// 写法不同也命中同一槽位（读写两侧都经 repairKey/pendingKey/
    /// tokenKey 内部规范化，不依赖调用方先规范化）。路径部分保留
    /// 大小写；后端地址不含用户信息，authority 整体小写不影响端口。
    internal fun canonicalBase(baseUrl: String): String {
        val trimmed = baseUrl.trim().trimEnd('/')
        val schemeEnd = trimmed.indexOf("://")
        if (schemeEnd < 0) return trimmed
        val authorityStart = schemeEnd + 3
        val authorityEnd = trimmed.indexOf('/', authorityStart)
            .let { if (it < 0) trimmed.length else it }
        return trimmed.substring(0, schemeEnd).lowercase() + "://" +
            trimmed.substring(authorityStart, authorityEnd).lowercase() +
            trimmed.substring(authorityEnd)
    }
    private fun tokenKey(baseUrl: String): String = TokenPrefix + sha256(canonicalBase(baseUrl))

    /// 旧版规范化（scheme/host 小写化之前）：旧槽位键与旧密文 AAD
    /// 都以此串派生，仅迁移回退读取（migrated 置位前）可调用；
    /// migrated 置位后旧键永不再读。新写入一律走 canonicalBase。
    /// internal 可见性仅供迁移与 canonical 对照测试，生产新写入不得调用。
    internal fun legacyCanonicalBase(baseUrl: String): String =
        baseUrl.trim().trimEnd('/')

    private fun legacyTokenKey(baseUrl: String): String =
        TokenPrefix + sha256(legacyCanonicalBase(baseUrl))

    private fun legacyPendingKey(baseUrl: String): String =
        PendingPrefix + sha256(legacyCanonicalBase(baseUrl))

    private fun legacyRepairKey(baseUrl: String): String =
        RepairPrefix + sha256(legacyCanonicalBase(baseUrl))

    private fun sha256(value: String): String = MessageDigest.getInstance("SHA-256")
        .digest(value.toByteArray(Charsets.UTF_8))
        .joinToString("") { "%02x".format(it) }

    private fun masterKey(): SecretKey {
        masterKeyOverride?.let { return it() }
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(KeyAlias, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        generator.init(
            KeyGenParameterSpec.Builder(
                KeyAlias,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build()
        )
        return generator.generateKey()
    }
}

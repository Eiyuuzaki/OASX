package com.oas.oasx.mobile.data

import org.junit.Assert.assertEquals
import org.junit.Test

/// canonicalBase 规范化（SF-4）：凭据槽位键按规范化地址哈希，
/// scheme/host 大小写与尾斜杠写法不同必须命中同一槽位。
/// 对照表锁定新旧规范化差异，防止迁移键漂移。
class AuthStoreCanonicalTest {
    @Test
    fun canonicalBaseNormalizesSchemeHostAndTrailingSlash() {
        assertEquals(
            AuthStore.canonicalBase("http://h:1"),
            AuthStore.canonicalBase("http://h:1/"),
        )
        assertEquals(
            AuthStore.canonicalBase("http://h:1"),
            AuthStore.canonicalBase("HTTP://H:1/"),
        )
        assertEquals(
            "https://example.com:8443",
            AuthStore.canonicalBase("https://Example.COM:8443/"),
        )
        // 路径大小写保留（后端路径区分大小写）。
        assertEquals("http://h:1/Api", AuthStore.canonicalBase("http://h:1/Api"))
        assertEquals("http://h:1", AuthStore.canonicalBase("  http://h:1/  "))
    }

    @Test
    fun canonicalVsLegacyTable() {
        val cases = listOf(
            // 新版仅将 scheme/host 小写化，旧版保留原大小写。
            Triple("HTTP://MyHost:1/", "http://myhost:1", "HTTP://MyHost:1"),
            // 默认端口保留，不做剥离。
            Triple("http://h:80/", "http://h:80", "http://h:80"),
            // 路径大小写保留。
            Triple("https://Example.COM:8443/Api/", "https://example.com:8443/Api", "https://Example.COM:8443/Api"),
            // 两侧空白均先 trim。
            Triple("  http://h:1/  ", "http://h:1", "http://h:1"),
            // 无 scheme 时原样返回 trim 后的输入。
            Triple("h:1", "h:1", "h:1"),
            // trimEnd 去除全部尾斜杠。
            Triple("http://h:1//", "http://h:1", "http://h:1"),
        )

        for ((input, canonical, legacy) in cases) {
            assertEquals("canonical: $input", canonical, AuthStore.canonicalBase(input))
            assertEquals("legacy: $input", legacy, AuthStore.legacyCanonicalBase(input))
        }
    }
}

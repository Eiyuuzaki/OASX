package com.oas.oasx.mobile.data

import org.junit.Assert.assertEquals
import org.junit.Test

/// canonicalBase 规范化（SF-4）：凭据槽位键按规范化地址哈希，
/// scheme/host 大小写与尾斜杠写法不同必须命中同一槽位。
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
}

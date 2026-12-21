package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import org.junit.Assert.assertEquals
import org.junit.Test

/// describeImageError 类型化判定：HTTP 状态必须来自 HttpStatusException
/// 的 code（全部抛出点走 fail()），401/403 与网络错误不得混报。
class ErrorsApiTest {
    @Test
    fun describesImageErrors() {
        assertEquals(
            "需要重新配对（401）",
            ErrorsApi.describeImageError(Api.HttpStatusException(401, "x")),
        )
        assertEquals(
            "无权访问截图（403）",
            ErrorsApi.describeImageError(Api.HttpStatusException(403, "x")),
        )
        assertEquals(
            "后端返回 HTTP 500",
            ErrorsApi.describeImageError(Api.HttpStatusException(500, "x")),
        )
        assertEquals(
            "网络错误：boom",
            ErrorsApi.describeImageError(java.io.IOException("boom")),
        )
        assertEquals(
            "加载失败：bad",
            ErrorsApi.describeImageError(RuntimeException("bad")),
        )
    }
}

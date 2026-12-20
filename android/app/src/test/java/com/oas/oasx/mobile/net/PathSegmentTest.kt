package com.oas.oasx.mobile.net

import org.junit.Assert.assertEquals
import org.junit.Assert.fail
import org.junit.Test

class PathSegmentTest {
    @Test
    fun encodesPathSegments() {
        val cases = mapOf(
            "a b" to "a%20b",
            "100%" to "100%25",
            "a/b" to "a%2Fb",
            "中文" to "%E4%B8%AD%E6%96%87",
            "😀" to "%F0%9F%98%80",
            "a.b" to "a.b",
            "~ok-1_2" to "~ok-1_2",
            "a+b" to "a%2Bb",
        )

        cases.forEach { (input, expected) ->
            assertEquals(input, expected, Api.pathSegment(input))
        }
    }

    @Test
    fun rejectsInvalidPathSegments() {
        listOf(".", "..", "").forEach { input ->
            try {
                Api.pathSegment(input)
                fail("Expected IllegalArgumentException for '$input'")
            } catch (_: IllegalArgumentException) {
                // Expected.
            }
        }
    }
}

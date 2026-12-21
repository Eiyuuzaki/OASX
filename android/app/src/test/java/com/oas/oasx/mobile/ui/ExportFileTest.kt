package com.oas.oasx.mobile.ui

import java.io.File
import java.nio.file.Files
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/// writeExportFile 临时文件龄过滤：只删超龄 1 小时的导出临时文件
/// （并发导出正在写的不得误删），目标文件原子写入内容正确。
class ExportFileTest {
    private val base = Files.createTempDirectory("oasx-export-test").toFile()

    @After
    fun tearDown() {
        base.deleteRecursively()
    }

    @Test
    fun deletesOldExportTemporaryFile() {
        val old = File(base, ".oasx-export-old.tmp")
        assertTrue(old.createNewFile())
        assertTrue(old.setLastModified(System.currentTimeMillis() - 2 * 60 * 60 * 1000L))

        writeExportFile(base, "out.json", "内容")

        assertFalse(old.exists())
    }

    @Test
    fun keepsFreshExportTemporaryFile() {
        val fresh = File(base, ".oasx-export-fresh.tmp")
        assertTrue(fresh.createNewFile())
        assertTrue(fresh.setLastModified(System.currentTimeMillis()))

        writeExportFile(base, "out.json", "内容")

        assertTrue(fresh.exists())
    }

    @Test
    fun writesExportFileContents() {
        val output = writeExportFile(base, "out.json", "内容")

        assertTrue(output.exists())
        assertEquals("内容", output.readText())
    }

    @Test
    fun keepsNonExportFileEvenWhenOld() {
        val keep = File(base, "keep.txt")
        assertTrue(keep.createNewFile())
        assertTrue(keep.setLastModified(System.currentTimeMillis() - 2 * 60 * 60 * 1000L))

        writeExportFile(base, "out.json", "内容")

        assertTrue(keep.exists())
    }
}

import com.oas.oasx.mobile.ui.TransferPageKt;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Comparator;
import java.util.stream.Stream;

public final class ExportPathProbe {
    public static void main(String[] args) throws Exception {
        String unicode = TransferPageKt.safeExportFileName("配置/中 文", "任务\\名", "backup");
        check(unicode.codePoints().boxed().toList().equals(java.util.List.of(
                37197, 32622, 20013, 32, 25991, 45, 20219, 21153, 21517, 45,
                98, 97, 99, 107, 117, 112, 46, 106, 115, 111, 110)),
            "readable Unicode was changed");
        check(!unicode.chars().anyMatch(ch -> ch == '/' || ch == '\\' || ch == ':'),
            "path separator survived in Unicode name");
        check(TransferPageKt.safeExportFileName("阴阳師🙂", null, "share")
            .equals("阴阳師🙂-share.json"), "emoji was not preserved");

        String control = TransferPageKt.safeExportFileName("a\u0001b\u001fc", null, "backup");
        check(control.equals("abc-backup.json"), "control character survived");

        String absolute = TransferPageKt.safeExportFileName("C:\\..\\evil", null, "backup");
        check(!absolute.contains(":") && !absolute.contains("\\") && !absolute.contains("/"),
            "absolute path remained in component");
        String traversal = TransferPageKt.safeExportFileName("../../etc/passwd", null, "backup");
        check(!traversal.contains("/") && !traversal.contains(".."),
            "traversal sequence survived");

        expectRejected(() -> TransferPageKt.safeExportFileName("..", null, "backup"), "dot-only name");
        expectRejected(() -> TransferPageKt.safeExportFileName(" . ", null, "backup"), "blank name");
        expectRejected(() -> TransferPageKt.safeExportFileName("ok", " .. ", "backup"), "dot-only task");

        Path root = Files.createTempDirectory("oasx-export");
        try {
            Path exportDir = root.resolve("OASX");
            Files.createDirectories(exportDir);
            Path canonicalDir = exportDir.toRealPath();
            java.io.File target = TransferPageKt.exportTargetFile(exportDir.toFile(), "中文 配置.json");
            check(Files.isSameFile(target.toPath().getParent(), canonicalDir) &&
                target.getName().equals("中文 配置.json"), "normal target left OASX directory");
            for (String invalid : new String[] {".", "..", "x:y.json", "x\u0001.json"}) {
                expectIo(() -> TransferPageKt.exportTargetFile(exportDir.toFile(), invalid),
                    "unsafe export name");
            }

            Path sibling = root.resolve("outside.json");
            Files.writeString(sibling, "sentinel", StandardCharsets.UTF_8);
            var exported = TransferPageKt.writeExportFile(exportDir.toFile(), "中文 配置.json", "内容");
            check(Files.readString(exported.toPath()).equals("内容"), "export content mismatch");
            String traversalName = ".." + java.io.File.separator + "outside.json";
            expectIo(() -> TransferPageKt.exportTargetFile(exportDir.toFile(), traversalName),
                "parent traversal");
            check(Files.readString(sibling).equals("sentinel"), "outside sentinel was modified");

            expectIo(() -> TransferPageKt.exportTargetFile(exportDir.toFile(),
                "nested" + java.io.File.separator + "outside.json"), "nested path");
            String absoluteName = java.io.File.separator + "outside.json";
            expectIo(() -> TransferPageKt.exportTargetFile(exportDir.toFile(), absoluteName),
                "absolute path");
            Files.createDirectories(exportDir.resolve("directory"));
            expectIo(() -> TransferPageKt.exportTargetFile(exportDir.toFile(), "directory"),
                "directory target");
        } finally {
            try (Stream<Path> paths = Files.walk(root)) {
                paths.sorted(Comparator.reverseOrder()).forEach(path -> {
                    try {
                        Files.deleteIfExists(path);
                    } catch (IOException ignored) {
                        // Temporary cleanup must not mask the real assertions.
                    }
                });
            }
        }
        System.out.println("PASS: export names preserve Unicode and reject traversal outside OASX");
    }

    private static void expectRejected(ThrowingRunnable action, String label) {
        try {
            action.run();
            throw new AssertionError(label + " unexpectedly succeeded");
        } catch (RuntimeException expected) {
            // Expected explicit filename rejection.
        }
    }

    private static void expectIo(IoAction action, String label) {
        try {
            action.run();
            throw new AssertionError(label + " unexpectedly succeeded");
        } catch (IOException expected) {
            // Expected explicit path-boundary rejection.
        }
    }

    private static void check(boolean condition, String message) {
        if (!condition) throw new AssertionError(message);
    }

    private interface ThrowingRunnable {
        void run();
    }

    private interface IoAction {
        void run() throws IOException;
    }
}

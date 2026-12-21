import com.oas.oasx.mobile.net.Api;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import java.io.IOException;
import java.lang.reflect.Field;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicReference;
import okhttp3.OkHttpClient;

public final class BackendProbe {
    private static final String OLD_BASE = "http://127.0.0.1:1/old";

    public static void main(String[] args) throws Exception {
        var previousRepairFlagReader = Api.INSTANCE.getRepairFlagReader();
        Api.INSTANCE.setRepairFlagReader(base -> false);
        HttpServer candidate = server();
        HttpServer redirectTarget = server();
        try {
            String root = "http://127.0.0.1:" + candidate.getAddress().getPort();
            String target = "http://127.0.0.1:" + redirectTarget.getAddress().getPort();
            AtomicReference<String> currentToken = new AtomicReference<>("candidate-token");
            AtomicBoolean wrongTargetCalled = new AtomicBoolean(false);
            Api.INSTANCE.setTokenProvider(base -> {
                if (base.equals(OLD_BASE)) return "old-token";
                if (base.equals(root) || base.startsWith(root + "/")) return currentToken.get();
                return null;
            });
            candidate.createContext("/ok/config_list", exchange -> {
                if (!"Bearer candidate-token".equals(
                    exchange.getRequestHeaders().getFirst("Authorization"))) {
                    text(exchange, 401, "unauthorized");
                    return;
                }
                json(exchange, "[\"candidate\"]");
            });
            candidate.createContext("/bad/config_list", exchange -> text(exchange, 500, "failure"));
            candidate.createContext("/same/config_list", exchange -> redirect(exchange, root + "/ok/config_list"));
            candidate.createContext("/cross/config_list", exchange -> redirect(exchange, target + "/config_list"));
            candidate.createContext("/auth/pair", exchange -> {
                String body = new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8);
                if (!"POST".equals(exchange.getRequestMethod()) ||
                    exchange.getRequestHeaders().containsKey("Authorization") ||
                    !body.equals("{\"code\":\"12345678\",\"client_id\":\"stable-client-id\"}")) {
                    text(exchange, 400, "bad pair");
                    return;
                }
                json(exchange, "{\"token\":\"issued-token\",\"client_id\":\"stable-client-id\"}");
            });
            candidate.createContext("/ok/auth/rotate/commit", exchange -> {
                // commit 流程：当前 token 鉴权 + JSON 只允许 next_hash（64 位 hex）；
                // 合法 commit 后旧 token 立即作废（currentToken 切换为 retired 哨兵）。
                String body = new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8);
                String auth = exchange.getRequestHeaders().getFirst("Authorization");
                if (!"POST".equals(exchange.getRequestMethod()) ||
                    !("Bearer " + currentToken.get()).equals(auth) ||
                    !body.matches("\\{\"next_hash\":\"[0-9a-f]{64}\"\\}")) {
                    text(exchange, 400, "bad commit");
                    return;
                }
                currentToken.set("retired:" + body);
                json(exchange, "{\"success\":true,\"client_id\":\"stable-client-id\"}");
            });
            candidate.createContext("/ok/auth/status", exchange -> {
                // commit 已发生后旧 token 一律 401，任何其它凭据视为生效的新 token
                //（probe 无法从 next_hash 还原客户端随机生成的候选值）。
                String auth = exchange.getRequestHeaders().getFirst("Authorization");
                boolean oldRetired = currentToken.get().startsWith("retired:");
                if (!oldRetired || ("Bearer candidate-token".equals(auth))) {
                    text(exchange, 401, "unauthorized");
                    return;
                }
                json(exchange, "{\"auth_required\":true,\"paired\":true,\"authenticated\":true," +
                    "\"client_id\":\"stable-client-id\"}");
            });
            candidate.createContext("/ok/auth/revoke", exchange -> {
                if (!authorizedEmptyPost(exchange, "rotated-token")) {
                    text(exchange, 401, "unauthorized");
                    return;
                }
                json(exchange, "{\"success\":true}");
            });
            candidate.createContext("/ok/home/kill_server", exchange -> {
                if (!authorizedEmptyPost(exchange, "rotated-token")) {
                    text(exchange, 401, "unauthorized");
                    return;
                }
                // 与真实后端和 Windows 端的纯文本响应形状对齐。
                text(exchange, 200, "success");
            });
            candidate.createContext("/ok/home/execute_update", exchange -> {
                if (!authorizedEmptyPost(exchange, "rotated-token")) {
                    text(exchange, 401, "unauthorized");
                    return;
                }
                // 与真实后端和 Windows 端的纯文本响应形状对齐。
                text(exchange, 200, "success");
            });
            candidate.createContext("/large/config_list", exchange -> {
                byte[] bytes = new byte[16 * 1024 * 1024 + 1];
                Arrays.fill(bytes, (byte) ' ');
                exchange.sendResponseHeaders(200, 0);
                exchange.getResponseBody().write(bytes);
                exchange.close();
            });
            redirectTarget.createContext("/config_list", exchange -> {
                wrongTargetCalled.set(true);
                json(exchange, "[\"wrong-target\"]");
            });
            candidate.start();
            redirectTarget.start();

            Api.INSTANCE.updateBackend(OLD_BASE, false);
            Field restField = Api.class.getDeclaredField("restClient");
            restField.setAccessible(true);
            OkHttpClient restClient = (OkHttpClient) restField.get(Api.INSTANCE);
            check(restClient.callTimeoutMillis() > 0, "REST client has no overall timeout");
            check(Api.INSTANCE.getClient().callTimeoutMillis() == 0,
                "WS/SSE client must not have an overall timeout");

            expectFailure("HTTP without opt-in", IOException.class, "HTTP 未启用",
                () -> Api.INSTANCE.testBackend(root + "/ok", false));
            assertCurrent(OLD_BASE, false);

            List<String> list = Api.INSTANCE.testBackend(root + "/ok", true);
            check(list.equals(List.of("candidate")), "candidate response was not decoded");
            assertCurrent(OLD_BASE, false);

            check(Api.INSTANCE.testBackend(root + "/same", true).equals(List.of("candidate")),
                "same-origin redirect should remain valid");
            assertCurrent(OLD_BASE, false);

            expectFailure("HTTP 500", RuntimeException.class, "HTTP 500",
                () -> Api.INSTANCE.testBackend(root + "/bad", true));
            assertCurrent(OLD_BASE, false);
            expectFailure("cross-port redirect", IOException.class, "必须与已配置的 OAS 后端一致",
                () -> Api.INSTANCE.testBackend(root + "/cross", true));
            check(!wrongTargetCalled.get(), "redirect target must not receive the request or token");
            assertCurrent(OLD_BASE, false);

            Api.AuthToken issued = Api.INSTANCE.pairBackend(
                root, true, "12345678", "stable-client-id");
            check(issued.getToken().equals("issued-token") &&
                issued.getClientId().equals("stable-client-id"), "pair response mismatch");
            assertCurrent(OLD_BASE, false);

            expectFailure("oversized chunked response", IOException.class, "超过 16 MiB 上限",
                () -> Api.INSTANCE.testBackend(root + "/large", true));
            assertCurrent(OLD_BASE, false);

            Api.INSTANCE.updateBackend(root + "/ok", true);
            assertCurrent(root + "/ok", true);
            // commit 流程（真实编排 + 内存存储）：注入 RotationStore 后
            // performRotation 内部生成候选、提交 next_hash、用候选核验
            // /auth/status（probe 在 commit 后作废旧 token）再转正。
            // tokenProvider 跟随内存 store，模拟 AuthStore 的真实行为。
            java.util.Map<String, String> tokens = new java.util.concurrent.ConcurrentHashMap<>();
            java.util.Map<String, String> pending = new java.util.concurrent.ConcurrentHashMap<>();
            tokens.put(root + "/ok", "candidate-token");
            AtomicReference<String> lastCandidate = new AtomicReference<>(null);
            Api.RotationStore memStore = new Api.RotationStore() {
                @Override public String pendingToken(String base) { return pending.get(base); }
                @Override public void stagePending(String base, String token) {
                    pending.put(base, token);
                    lastCandidate.set(token);
                }
                @Override public void commitPending(String base, String expected) {
                    if (expected.equals(pending.get(base))) {
                        tokens.put(base, expected);
                        pending.remove(base);
                    }
                }
                @Override public void clearPending(String base) { pending.remove(base); }
                @Override public String currentToken(String base) { return tokens.get(base); }
                @Override public String clientId() { return "stable-client-id"; }
            };
            // provider 按 origin 精确返回；跨源请求拿不到 token 才是被测语义。
            Api.INSTANCE.setTokenProvider(base -> tokens.get(base));
            Api.INSTANCE.setRotationStore(memStore);

            Api.RotationOutcome outcome = Api.INSTANCE.performRotation(root + "/ok");
            check(outcome == Api.RotationOutcome.Committed, "rotation did not commit: " + outcome);
            check(lastCandidate.get() != null && lastCandidate.get().equals(tokens.get(root + "/ok")),
                "candidate was staged but not promoted");
            check(pending.isEmpty(), "pending slot was not cleared after commit");

            // Pending 分支：把 /auth/status 保持在"commit 未生效"状态不可行
            //（probe 已作废旧 token），改为验证恢复分支——预置 pending 后
            // 直接核验转正（Recovered）。
            pending.put(root + "/ok", "staged-candidate");
            Api.RotationOutcome recovered = Api.INSTANCE.performRotation(root + "/ok");
            check(recovered == Api.RotationOutcome.Recovered, "pending was not recovered: " + recovered);
            check("staged-candidate".equals(tokens.get(root + "/ok")), "recovery promoted the wrong token");

            Api.INSTANCE.setTokenProvider(base ->
                base.equals(root + "/ok") ? "rotated-token" :
                    (base.equals(OLD_BASE) ? "old-token" : null));
            Api.INSTANCE.setRotationStore(Api.INSTANCE.getDefaultRotationStore());            check(Api.INSTANCE.revokeToken(), "revoke was not accepted");
            Api.INSTANCE.killServer();
            Api.INSTANCE.executeUpdate();
            System.out.println("PASS: real Api auth, pair/rotate/revoke, POST, redirects, and bounds");
        } finally {
            candidate.stop(0);
            redirectTarget.stop(0);
            Api.INSTANCE.setRepairFlagReader(previousRepairFlagReader);
        }
    }

    private static HttpServer server() throws IOException {
        return HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
    }

    private static void json(HttpExchange exchange, String body) throws IOException {
        exchange.getResponseHeaders().add("Content-Type", "application/json");
        text(exchange, 200, body);
    }

    private static void text(HttpExchange exchange, int status, String body) throws IOException {
        byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
        exchange.sendResponseHeaders(status, bytes.length);
        exchange.getResponseBody().write(bytes);
        exchange.close();
    }

    private static void redirect(HttpExchange exchange, String location) throws IOException {
        exchange.getResponseHeaders().add("Location", location);
        exchange.sendResponseHeaders(307, -1);
        exchange.close();
    }

    private static boolean authorizedEmptyPost(HttpExchange exchange, String token) throws IOException {
        return "POST".equals(exchange.getRequestMethod()) &&
            ("Bearer " + token).equals(exchange.getRequestHeaders().getFirst("Authorization")) &&
            exchange.getRequestBody().readAllBytes().length == 0;
    }

    private static void assertCurrent(String base, boolean insecure) {
        check(Api.INSTANCE.getBaseUrl().equals(base) &&
            Api.INSTANCE.getAllowInsecureBackend() == insecure,
            "candidate test changed the active backend");
    }

    private static void expectFailure(
        String label, Class<? extends Throwable> type, String messagePart, ThrowingRunnable action
    ) throws Exception {
        try {
            action.run();
            throw new AssertionError(label + " unexpectedly succeeded");
        } catch (Exception e) {
            if (!type.isInstance(e) || e.getMessage() == null || !e.getMessage().contains(messagePart)) {
                throw new AssertionError(label + " failed for an unexpected reason: " +
                    e.getClass().getName() + ": " + e.getMessage(), e);
            }
        }
    }

    private static void check(boolean condition, String message) {
        if (!condition) throw new AssertionError(message);
    }

    private interface ThrowingRunnable {
        void run() throws Exception;
    }
}

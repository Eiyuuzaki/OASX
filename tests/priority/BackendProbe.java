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
            candidate.createContext("/ok/auth/rotate", exchange -> {
                if (!authorizedEmptyPost(exchange, "candidate-token")) {
                    text(exchange, 401, "unauthorized");
                    return;
                }
                json(exchange, "{\"token\":\"rotated-token\",\"client_id\":\"stable-client-id\"}");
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
                json(exchange, "\"success\"");
            });
            candidate.createContext("/ok/home/execute_update", exchange -> {
                if (!authorizedEmptyPost(exchange, "rotated-token")) {
                    text(exchange, 401, "unauthorized");
                    return;
                }
                json(exchange, "\"success\"");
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

            expectFailure("HTTP without opt-in", () -> Api.INSTANCE.testBackend(root + "/ok", false));
            assertCurrent(OLD_BASE, false);

            List<String> list = Api.INSTANCE.testBackend(root + "/ok", true);
            check(list.equals(List.of("candidate")), "candidate response was not decoded");
            assertCurrent(OLD_BASE, false);

            check(Api.INSTANCE.testBackend(root + "/same", true).equals(List.of("candidate")),
                "same-origin redirect should remain valid");
            assertCurrent(OLD_BASE, false);

            expectFailure("HTTP 500", () -> Api.INSTANCE.testBackend(root + "/bad", true));
            assertCurrent(OLD_BASE, false);
            expectFailure("cross-port redirect", () -> Api.INSTANCE.testBackend(root + "/cross", true));
            check(!wrongTargetCalled.get(), "redirect target must not receive the request or token");
            assertCurrent(OLD_BASE, false);

            Api.AuthToken issued = Api.INSTANCE.pairBackend(
                root, true, "12345678", "stable-client-id");
            check(issued.getToken().equals("issued-token") &&
                issued.getClientId().equals("stable-client-id"), "pair response mismatch");
            assertCurrent(OLD_BASE, false);

            expectFailure("oversized chunked response", () -> Api.INSTANCE.testBackend(root + "/large", true));
            assertCurrent(OLD_BASE, false);

            Api.INSTANCE.updateBackend(root + "/ok", true);
            assertCurrent(root + "/ok", true);
            Api.AuthToken rotated = Api.INSTANCE.rotateToken();
            check(rotated.getToken().equals("rotated-token") &&
                rotated.getClientId().equals("stable-client-id"), "rotate response mismatch");
            currentToken.set("rotated-token");
            check(Api.INSTANCE.revokeToken(), "revoke was not accepted");
            Api.INSTANCE.killServer();
            Api.INSTANCE.executeUpdate();
            System.out.println("PASS: real Api auth, pair/rotate/revoke, POST, redirects, and bounds");
        } finally {
            candidate.stop(0);
            redirectTarget.stop(0);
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

    private static void expectFailure(String label, ThrowingRunnable action) throws Exception {
        try {
            action.run();
            throw new AssertionError(label + " unexpectedly succeeded");
        } catch (IOException | RuntimeException expected) {
            // Expected rejection from the real production client or endpoint.
        }
    }

    private static void check(boolean condition, String message) {
        if (!condition) throw new AssertionError(message);
    }

    private interface ThrowingRunnable {
        void run() throws Exception;
    }
}

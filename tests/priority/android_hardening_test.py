"""源级核验 WSS、WS 背压和 SAF 导入边界；生产编译由 assembleDebug 覆盖。"""
import pathlib


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    mobile = root / "android/app/src/main/java/com/oas/oasx/mobile"
    api = (mobile / "net/Api.kt").read_text(encoding="utf-8")
    socket = (mobile / "data/SchedulerSocket.kt").read_text(encoding="utf-8")
    transfer = (mobile / "ui/TransferPage.kt").read_text(encoding="utf-8")

    assert '!requestTransportIsSecure && !backend.allowInsecureBackend' in api
    # ws/wss scheme 判断是死代码（OkHttp 已规范成 http/https），必须用 Upgrade 头识别。
    # 请求侧的 ws/wss scheme 判断是死代码（OkHttp 已规范成 http/https），
    # 配置侧对 scheme 的白名单校验（configured.scheme）仍需保留。
    assert 'requestUrl.scheme !in setOf("http", "https", "ws", "wss")' not in api
    assert 'isWebSocket(request)' in api
    assert 'request.url.scheme in setOf("ws", "wss")' not in api
    assert 'header("Upgrade")?.equals("websocket", ignoreCase = true)' in api
    # WS 凭据在子协议头：不叠加 Bearer，且握手必须直连、服务端须回显子协议。
    assert 'java.net.Proxy.NO_PROXY' in api
    assert 'subprotocol not confirmed' in socket
    assert 'expectedProtocol' in socket
    assert '.callTimeout(30, TimeUnit.SECONDS)' in api
    assert 'val client = newClient { backendConfig }' in api
    assert 'private val restClient = newRestClient { backendConfig }' in api
    assert 'fun get(path: String): String = get(restClient, baseUrl, path)' in api
    assert 'source.request(MaxResponseBytes + 1)' in api
    assert 'resp.body?.string()' not in api

    for token in [
        'private const val MaxMessageBytes = 1024 * 1024',
        'exceedsMessageLimit(text)',
        'webSocket.close(1009, "message exceeds 1 MiB")',
        'bytes.size > MaxMessageBytes',
        '}.buffer(Channel.CONFLATED)',
        'OkHttp 回调前已聚合完整消息',
    ]:
        assert token in socket, token
    assert '.conflate()' not in socket
    assert socket.index('exceedsMessageLimit(text)') < socket.index('json.parseToJsonElement(text)')

    for token in [
        'private const val MaxImportBytes = 10L * 1024 * 1024',
        'rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument())',
        'importLauncher.launch(arrayOf("application/json", "text/plain"))',
        'OpenableColumns.SIZE',
        'declaredSize != null && declaredSize > MaxImportBytes',
        'total > MaxImportBytes',
        'input.read(buffer)',
        'resolver.openInputStream(uri)',
    ]:
        assert token in transfer, token
    for forbidden in ['pickJsonFile', '.readText()', 'maxByOrNull { it.lastModified() }']:
        assert forbidden not in transfer, forbidden
    assert transfer.index('declaredSize != null && declaredSize > MaxImportBytes') < \
        transfer.index('resolver.openInputStream(uri)')
    assert transfer.index('resolver.openInputStream(uri)') < transfer.index('total > MaxImportBytes')
    print('PASS: WSS policy, WS size/conflated-buffer, and SAF pre-read/streaming 10 MiB checks')


if __name__ == "__main__":
    main()

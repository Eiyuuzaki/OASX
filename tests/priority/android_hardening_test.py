"""源级核验 WSS、WS 背压和 SAF 导入边界；生产编译由 assembleDebug 覆盖。"""
import pathlib


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    mobile = root / "android/app/src/main/java/com/oas/oasx/mobile"
    api = (mobile / "net/Api.kt").read_text(encoding="utf-8")
    socket = (mobile / "data/SchedulerSocket.kt").read_text(encoding="utf-8")
    transfer = (mobile / "ui/TransferPage.kt").read_text(encoding="utf-8")

    assert 'requestUrl.scheme !in setOf("https", "wss") && !backend.allowInsecureBackend' in api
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
        '}.conflate()',
        'OkHttp 回调前已聚合完整消息',
    ]:
        assert token in socket, token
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
    print('PASS: WSS policy, WS size/conflate, and SAF pre-read/streaming 10 MiB checks')


if __name__ == "__main__":
    main()

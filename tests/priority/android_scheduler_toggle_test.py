"""源级核验：首页调度器启停绑定页面作用域、失败可见、状态未知不可点、等 WS 确认再解锁。"""
import pathlib


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    home = (root / "android/app/src/main/java/com/oas/oasx/mobile/ui/HomePage.kt").read_text(encoding="utf-8")
    start = home.index('fun toggleScheduler()')
    body = home[start:home.index('LaunchedEffect(acctKey, backend)', start)]

    for token in [
        'val schedScope = androidx.compose.runtime.rememberCoroutineScope()',
        'val schedKnown = schedLinkState(wsState) == SchedLinkState.Known',
        'internal enum class SchedLinkState { Unknown, Connecting, Disconnected, Failed, Known }',
        'wsState.startsWith("连接失败") -> SchedLinkState.Failed',
        'else if (snap.schedule == null)',
    ]:
        assert token in home, token
    for token in [
        'if (schedBusy || !schedKnown) return',
        'schedScope.launch {',
        'kotlinx.coroutines.NonCancellable +',
        'kotlinx.coroutines.NonCancellable +\n                        kotlinx.coroutines.Dispatchers.IO',
        'kotlinx.coroutines.withTimeoutOrNull(10_000)',
        'while (wsState == schedBusyFrom)',
        'catch (e: kotlinx.coroutines.CancellationException) {\n                throw e',
        'OasSnackbar.show(',
        'finally {\n                schedBusy = false',
    ]:
        assert token in body, token
    for forbidden in ['CoroutineScope(kotlinx.coroutines.Dispatchers.IO)', 'withContext(kotlinx.coroutines.Dispatchers.IO)', 'catch (_: Exception) { }', 'delay(1500)']:
        assert forbidden not in body, forbidden
    assert 'enabled = !schedBusy && schedKnown && account != null' in home
    print('PASS: scheduler toggle is page-scoped, reports failures, blocks unknown state, waits for WS confirmation')


if __name__ == "__main__":
    main()

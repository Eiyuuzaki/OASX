"""源级核验：首页工具入口打开 MorePage 网格，返回键逐级退出，底部 Tab 清空二级页。"""
import pathlib
import re


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    main_kt = (root / "android/app/src/main/java/com/oas/oasx/mobile/MainActivity.kt").read_text(encoding="utf-8")

    for token in [
        'import androidx.activity.compose.BackHandler',
        'var showMore by rememberSaveable { mutableStateOf(false) }',
        'BackHandler(enabled = tool != null || showMore)',
        'if (tool != null) tool = null else showMore = false',
        'selected = effectiveTab == index && tool == null && !showMore',
        'showMore = false',
        'null -> if (showMore) MorePage(',
        'onOpen = { tool = it }',
        'onOpenTools = { showMore = true }',
        'onOpenMore = { showMore = true }',
        'startupWarning = startupWarning',
        'startupWarning?.let { snackbar.showSnackbar(it',
        'startupWarning: String?',
    ]:
        assert token in main_kt, token

    assert "LaunchedEffect(startupWarning)" in main_kt, (
        "startupWarning 应作为 LaunchedEffect 的 key，避免重组重复弹出"
    )
    effect_start = main_kt.index("LaunchedEffect(startupWarning)")
    effect_window = main_kt[effect_start:effect_start + 400]
    assert re.search(r"snackbar\.showSnackbar\s*\(", effect_window), (
        "snackbar.showSnackbar 调用应位于 LaunchedEffect(startupWarning) 块内"
    )

    for forbidden in ['onOpenTools = { tool = ToolPage.Huijuan }', 'onOpenMore = { tool = null }']:
        assert forbidden not in main_kt, forbidden
    print('PASS: MorePage reachable from home, back key unwinds tool -> grid, tabs reset secondary pages; startupWarning propagation and keyed rendering locked')


if __name__ == "__main__":
    main()

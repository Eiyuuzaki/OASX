"""源级核验：错误截图经带凭据、有上限的 Api.getBytes 下载，失败原因可区分。"""
import pathlib


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    mobile = root / "android/app/src/main/java/com/oas/oasx/mobile"
    api = (mobile / "net/Api.kt").read_text(encoding="utf-8")
    errors = (mobile / "data/ErrorsApi.kt").read_text(encoding="utf-8")
    page = (mobile / "ui/ErrorsPage.kt").read_text(encoding="utf-8")

    for token in [
        'fun getBytes(path: String): ByteArray',
        'restClient.newCall(req).execute()',
        'source.request(MaxResponseBytes + 1)',
    ]:
        assert token in api, token

    for token in [
        'fun imagePath(id: String, name: String): String',
        'Api.getBytes(imagePath(id, name))',
        'fun describeImageError(e: Throwable): String',
        '401 -> "需要重新配对（401）"',
        '403 -> "无权访问截图（403）"',
        'is Api.RepairGuardException -> "凭据身份不一致，请在设置中重新配对"',
    ]:
        assert token in errors, token
    assert 'fun imageUrl' not in errors
    assert 'Api.baseUrl.trimEnd' not in errors

    for token in [
        'ErrorsApi.imageBytes(id, name)',
        'ErrorsApi.describeImageError(e)',
        'catch (e: kotlinx.coroutines.CancellationException)',
    ]:
        assert token in page, token
    for forbidden in ['ErrorsApi.imageUrl', 'Api.client.newCall', 'resp.body?.bytes()']:
        assert forbidden not in page, forbidden
    print('PASS: error screenshots use authenticated bounded getBytes with distinct failure reasons')


if __name__ == "__main__":
    main()

"""源级核验：Android 凭据解密失败时删除坏凭据并降级为未配对，不向请求链抛异常。"""
import pathlib


def main():
    root = pathlib.Path(__file__).resolve().parents[2]
    store = (root / "android/app/src/main/java/com/oas/oasx/mobile/data/AuthStore.kt").read_text(encoding="utf-8")
    start = store.index('fun tokenFor(baseUrl: String)')
    body = store[start:store.index('fun saveToken', start)]

    assert 'fun hasToken(baseUrl: String): Boolean = tokenFor(baseUrl) != null' in store
    assert 'Prefs.get().contains(tokenKey(baseUrl))' not in store
    for token in [
        'AuthCrypto.decrypt(masterKey(), encoded, canonical)',
        'catch (e: java.security.GeneralSecurityException)',
        'catch (e: java.security.ProviderException)',
        'Prefs.get().edit().remove(tokenKey(canonical)).apply()',
    ]:
        assert token in body, token
    assert body.count('remove(tokenKey(canonical))') == 2
    assert body.index('try {') < body.index('AuthCrypto.decrypt(')
    print('PASS: undecryptable token is removed and treated as unpaired; hasToken reflects decryptability')


if __name__ == "__main__":
    main()

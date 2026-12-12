import com.oas.oasx.mobile.data.AuthCrypto;
import java.security.GeneralSecurityException;
import javax.crypto.SecretKey;
import javax.crypto.spec.SecretKeySpec;

public final class AuthCryptoProbe {
    public static void main(String[] args) {
        byte[] keyBytes = new byte[32];
        for (int i = 0; i < keyBytes.length; i++) keyBytes[i] = (byte) (i + 1);
        SecretKey key = new SecretKeySpec(keyBytes, "AES");
        String backendA = "http://127.0.0.1:22288";
        String backendB = "http://127.0.0.1:22289";
        String plaintext = "probe-token-value";

        String first = AuthCrypto.encrypt(key, plaintext, backendA);
        String second = AuthCrypto.encrypt(key, plaintext, backendA);
        check(!first.equals(second), "AES/GCM IV must be random per token write");
        check(!first.contains(plaintext), "ciphertext must not contain plaintext");
        check(AuthCrypto.decrypt(key, first, backendA).equals(plaintext), "roundtrip failed");

        expectFailure(() -> AuthCrypto.decrypt(key, first, backendB), "backend AAD isolation failed");
        char[] chars = first.toCharArray();
        chars[chars.length - 1] = chars[chars.length - 1] == 'A' ? 'B' : 'A';
        expectFailure(() -> AuthCrypto.decrypt(key, new String(chars), backendA), "tamper was accepted");
        System.out.println("PASS: real AuthCrypto roundtrip, random IV, backend AAD, and tamper rejection");
    }

    private static void expectFailure(ThrowingRunnable action, String message) {
        try {
            action.run();
            throw new AssertionError(message);
        } catch (GeneralSecurityException | IllegalArgumentException expected) {
            // Expected authentication failure.
        }
    }

    private static void check(boolean condition, String message) {
        if (!condition) throw new AssertionError(message);
    }

    private interface ThrowingRunnable {
        void run() throws GeneralSecurityException;
    }
}

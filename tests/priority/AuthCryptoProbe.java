import com.oas.oasx.mobile.data.AuthCrypto;
import java.security.GeneralSecurityException;
import java.util.Base64;
import javax.crypto.AEADBadTagException;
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
        byte[] packed = Base64.getDecoder().decode(first);
        packed[packed.length - 1] ^= 1;
        String changedTag = Base64.getEncoder().encodeToString(packed);
        expectFailure(() -> AuthCrypto.decrypt(key, changedTag, backendA), "tamper was accepted");
        packed = Base64.getDecoder().decode(first);
        packed[1] ^= 1;
        String changedIv = Base64.getEncoder().encodeToString(packed);
        expectFailure(() -> AuthCrypto.decrypt(key, changedIv, backendA), "IV tamper was accepted");
        System.out.println("PASS: real AuthCrypto roundtrip, random IV, backend AAD, and tamper rejection");
    }

    private static void expectFailure(ThrowingRunnable action, String message) {
        try {
            action.run();
            throw new AssertionError(message);
        } catch (GeneralSecurityException | IllegalArgumentException e) {
            Class<?> type = e.getClass();
            if (type != AEADBadTagException.class &&
                type != GeneralSecurityException.class &&
                type != IllegalArgumentException.class) {
                throw new AssertionError(message + ": unexpected exception " +
                    type.getName() + ": " + e.getMessage(), e);
            }
            if (e.getMessage() != null && e.getMessage().isEmpty()) {
                throw new AssertionError(message + ": exception message was empty", e);
            }
        }
    }

    private static void check(boolean condition, String message) {
        if (!condition) throw new AssertionError(message);
    }

    private interface ThrowingRunnable {
        void run() throws GeneralSecurityException;
    }
}

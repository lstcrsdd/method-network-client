package network.method.client;

import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/** Формат 1.0.0 — MTHD1 и Base64 от IV, шифротекста и тега. */
final class Secrets {
    private static final String PROVIDER = "AndroidKeyStore";
    private static final String ALIAS = "method-store-v1";
    private static final String MAGIC = "MTHD1";
    private static final String TRANSFORM = "AES/GCM/NoPadding";
    private static final int IV_BYTES = 12;
    private static final int TAG_BITS = 128;

    private Secrets() {}

    private static synchronized SecretKey key(boolean create) throws Exception {
        KeyStore store = KeyStore.getInstance(PROVIDER);
        store.load(null);
        SecretKey existing = (SecretKey) store.getKey(ALIAS, null);
        if (existing != null) return existing;
        if (!create) throw new IllegalStateException("ключ хранилища недоступен");
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, PROVIDER);
        generator.init(new KeyGenParameterSpec.Builder(ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256).build());
        return generator.generateKey();
    }

    static boolean isSealed(String value) {
        return value != null && value.startsWith(MAGIC);
    }

    static String seal(String plain) throws Exception {
        Cipher cipher = Cipher.getInstance(TRANSFORM);
        cipher.init(Cipher.ENCRYPT_MODE, key(true));
        byte[] iv = cipher.getIV();
        if (iv.length != IV_BYTES) throw new IllegalStateException("неверная длина IV");
        byte[] encrypted = cipher.doFinal(plain.getBytes(StandardCharsets.UTF_8));
        byte[] data = new byte[IV_BYTES + encrypted.length];
        System.arraycopy(iv, 0, data, 0, IV_BYTES);
        System.arraycopy(encrypted, 0, data, IV_BYTES, encrypted.length);
        return MAGIC + Base64.encodeToString(data, Base64.NO_WRAP);
    }

    static String open(String stored) throws Exception {
        if (!isSealed(stored)) return stored; // перенос открытых записей ранних сборок
        byte[] data = Base64.decode(stored.substring(MAGIC.length()), Base64.NO_WRAP);
        if (data.length < IV_BYTES + TAG_BITS / 8) throw new IllegalArgumentException("неполная запись");
        Cipher cipher = Cipher.getInstance(TRANSFORM);
        cipher.init(Cipher.DECRYPT_MODE, key(false), new GCMParameterSpec(TAG_BITS, data, 0, IV_BYTES));
        return new String(cipher.doFinal(data, IV_BYTES, data.length - IV_BYTES), StandardCharsets.UTF_8);
    }
}

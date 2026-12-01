package com.mrpet.voice;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

public final class VoiceKeyStore {
    private static final String ALIAS = "mrpet.voice.deepseek";
    private static final String STORED_KEY = "encrypted_key";
    private static final String IV = "iv";

    private VoiceKeyStore() {}

    public static String read(Context context) throws Exception {
        SharedPreferences settings = settings(context);
        String key = settings.getString(STORED_KEY, null);
        String iv = settings.getString(IV, null);
        if (key == null || iv == null) return "";
        KeyStore store = load();
        SecretKey secret = (SecretKey) store.getKey(ALIAS, null);
        if (secret == null) return "";
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, secret,
            new GCMParameterSpec(128, Base64.decode(iv, Base64.NO_WRAP)));
        return new String(cipher.doFinal(Base64.decode(key, Base64.NO_WRAP)), StandardCharsets.UTF_8);
    }

    public static boolean save(Context context, String value) throws Exception {
        KeyStore store = load();
        SecretKey secret = (SecretKey) store.getKey(ALIAS, null);
        if (secret == null) {
            KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
            generator.init(new KeyGenParameterSpec.Builder(ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .build());
            secret = generator.generateKey();
        }
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, secret);
        byte[] encrypted = cipher.doFinal(value.getBytes(StandardCharsets.UTF_8));
        return settings(context).edit()
            .putString(STORED_KEY, Base64.encodeToString(encrypted, Base64.NO_WRAP))
            .putString(IV, Base64.encodeToString(cipher.getIV(), Base64.NO_WRAP)).commit();
    }

    public static boolean clear(Context context) {
        return settings(context).edit().remove(STORED_KEY).remove(IV).commit();
    }

    private static KeyStore load() throws Exception {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        return store;
    }

    private static SharedPreferences settings(Context context) {
        return context.getSharedPreferences("mrpet_voice", Context.MODE_PRIVATE);
    }
}

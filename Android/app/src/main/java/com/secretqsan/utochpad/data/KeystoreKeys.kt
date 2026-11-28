package com.secretqsan.utochpad.data

import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyStore
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey

object KeystoreKeys {
    private const val PROVIDER = "AndroidKeyStore"
    private const val STORAGE_ALIAS = "utochpad-storage-key"
    private const val PASSWORD_ALIAS = "utochpad-password-key"

    fun storageKey(): SecretKey = loadOrCreate(STORAGE_ALIAS)

    fun passwordKey(): SecretKey = loadOrCreate(PASSWORD_ALIAS) {
        setUserAuthenticationRequired(true)
        setInvalidatedByBiometricEnrollment(true)
        setRandomizedEncryptionRequired(true)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            setUserAuthenticationParameters(0, KeyProperties.AUTH_BIOMETRIC_STRONG)
        } else {
            @Suppress("DEPRECATION")
            setUserAuthenticationValidityDurationSeconds(-1)
        }
    }

    private fun loadOrCreate(
        alias: String,
        configure: KeyGenParameterSpec.Builder.() -> Unit = {},
    ): SecretKey {
        val keyStore = load()
        (keyStore.getKey(alias, null) as? SecretKey)?.let { return it }

        val builder = KeyGenParameterSpec.Builder(
            alias,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
        )
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .apply(configure)

        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, PROVIDER)
        generator.init(builder.build())
        return generator.generateKey()
    }

    fun deletePasswordKey() {
        try {
            val keyStore = load()
            if (keyStore.containsAlias(PASSWORD_ALIAS)) {
                keyStore.deleteEntry(PASSWORD_ALIAS)
            }
        } catch (_: Exception) {
        }
    }

    private fun load(): KeyStore =
        KeyStore.getInstance(PROVIDER).apply { load(null) }
}

package com.secretqsan.utochpad.data

import android.content.Context
import android.content.SharedPreferences
import android.os.Build
import androidx.core.content.edit
import com.secretqsan.utochpad.net.Crypto
import com.secretqsan.utochpad.net.PairingData
import java.util.UUID
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec

enum class AppTheme { Light, Dark }

class Storage(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    val deviceId: String
        get() {
            prefs.getString(KEY_DEVICE_ID, null)?.let { return it }
            val value = UUID.randomUUID().toString()
            prefs.edit { putString(KEY_DEVICE_ID, value) }
            return value
        }

    val deviceName: String
        get() = "${Build.MANUFACTURER} ${Build.MODEL}".trim()

    fun isPaired(): Boolean =
        prefs.contains(KEY_DEVICE_TOKEN) && prefs.contains(KEY_SERVER_CERT)

    fun loadPairing(): PairingData? {
        if (!isPaired()) return null

        return try {
            val host = prefs.getString(KEY_HOST, null) ?: return null
            val deviceToken = String(
                decrypt(prefs.getString(KEY_DEVICE_TOKEN, null) ?: return null),
                Charsets.UTF_8,
            )
            val certSha256 = Crypto.unb64(
                prefs.getString(KEY_SERVER_CERT, null) ?: return null,
            )

            PairingData(
                host = host,
                port = prefs.getInt(KEY_PORT, 0),
                deviceId = deviceId,
                deviceToken = deviceToken,
                serverCertSha256 = certSha256,
                serviceName = prefs.getString(KEY_SERVICE_NAME, "Windows PC") ?: "Windows PC",
            )
        } catch (_: Exception) {
            null
        }
    }

    fun savePairing(data: PairingData) {
        prefs.edit {
            putString(KEY_HOST, data.host)
            putInt(KEY_PORT, data.port)
            putString(KEY_DEVICE_ID, data.deviceId)
            putString(
                KEY_DEVICE_TOKEN,
                encrypt(data.deviceToken.toByteArray(Charsets.UTF_8)),
            )
            putString(KEY_SERVER_CERT, Crypto.b64(data.serverCertSha256))
            putString(KEY_SERVICE_NAME, data.serviceName)
            removeLegacyPairingKeys()
        }
    }

    fun loadTheme(): AppTheme =
        if (prefs.getString(KEY_THEME, null) == "light") AppTheme.Light else AppTheme.Dark

    fun saveTheme(theme: AppTheme) {
        prefs.edit { putString(KEY_THEME, theme.name.lowercase()) }
    }

    fun clearPairing() {
        prefs.edit {
            removeLegacyPairingKeys()
            remove(KEY_HOST)
            remove(KEY_PORT)
            remove(KEY_DEVICE_TOKEN)
            remove(KEY_SERVER_CERT)
            remove(KEY_SERVICE_NAME)
        }
    }

    fun hasPassword(): Boolean =
        prefs.contains(KEY_WRAPPED_PDK) && prefs.contains(KEY_PASSWORD_BLOB)

    fun loadWrappedPdk(): ByteArray? =
        prefs.getString(KEY_WRAPPED_PDK, null)?.let(Crypto::unb64)

    fun saveWrappedPdk(blob: ByteArray) {
        prefs.edit { putString(KEY_WRAPPED_PDK, Crypto.b64(blob)) }
    }

    fun loadPasswordBlob(): ByteArray? =
        prefs.getString(KEY_PASSWORD_BLOB, null)?.let(Crypto::unb64)

    fun savePasswordBlob(blob: ByteArray) {
        prefs.edit { putString(KEY_PASSWORD_BLOB, Crypto.b64(blob)) }
    }

    fun clearPassword() {
        prefs.edit {
            remove(KEY_WRAPPED_PDK)
            remove(KEY_PASSWORD_BLOB)
        }
        KeystoreKeys.deletePasswordKey()
    }

    private fun encrypt(plaintext: ByteArray): String {
        val key = KeystoreKeys.storageKey()
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key)
        val ciphertext = cipher.doFinal(plaintext)
        return Crypto.b64(cipher.iv + ciphertext)
    }

    private fun decrypt(value: String): ByteArray {
        val blob = Crypto.unb64(value)
        val iv = blob.copyOfRange(0, Crypto.NONCE_SIZE)
        val ciphertext = blob.copyOfRange(Crypto.NONCE_SIZE, blob.size)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(
            Cipher.DECRYPT_MODE,
            KeystoreKeys.storageKey(),
            GCMParameterSpec(128, iv),
        )
        return cipher.doFinal(ciphertext)
    }

    private fun SharedPreferences.Editor.removeLegacyPairingKeys() {
        remove(KEY_PAIRED)
        remove(KEY_PAIR_KEY)
        remove(KEY_HOSTS)
        remove(KEY_PHONE_PRIVATE)
    }

    companion object {
        private const val PREFS = "utochpad"
        private const val KEY_PAIRED = "paired"
        private const val KEY_PAIR_KEY = "pair_key"
        private const val KEY_HOSTS = "hosts"
        private const val KEY_PHONE_PRIVATE = "phone_private"

        private const val KEY_HOST = "host"
        private const val KEY_PORT = "port"
        private const val KEY_DEVICE_ID = "device_id"
        private const val KEY_DEVICE_TOKEN = "device_token"
        private const val KEY_SERVER_CERT = "server_cert_sha256"
        private const val KEY_SERVICE_NAME = "service_name"
        private const val KEY_WRAPPED_PDK = "wrapped_pdk"
        private const val KEY_PASSWORD_BLOB = "password_blob"
        private const val KEY_THEME = "theme"
    }
}

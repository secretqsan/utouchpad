package com.secretqsan.utochpad.net

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

/**
 * Typed wire messages. The JSON discriminator is the same "t" field the PC uses.
 * Binary PTP/Radial frames are not part of this model.
 */
@Serializable
sealed class ClientMessage

@Serializable
@SerialName("hello")
data class Hello(
    val deviceId: String,
    val passwordSet: Boolean,
) : ClientMessage()

@Serializable
@SerialName("unlockResponse")
data class UnlockResponse(
    val id: String,
    val ok: Boolean,
    val passwordB64: String? = null,
    val error: String? = null,
) : ClientMessage()

@Serializable
@SerialName("setPasswordResult")
data class SetPasswordResult(
    val ok: Boolean,
    val error: String? = null,
) : ClientMessage()

@Serializable
@SerialName("startInput")
data object StartInput : ClientMessage()

@Serializable
sealed class ServerMessage

@Serializable
@SerialName("ready")
data object Ready : ServerMessage()

@Serializable
@SerialName("error")
data class ServerError(
    val code: String? = null,
    val message: String? = null,
) : ServerMessage()

@Serializable
@SerialName("unlockRequest")
data class UnlockRequest(
    val id: String,
    val username: String = "",
    val domain: String = "",
) : ServerMessage()

@Serializable
@SerialName("cancelUnlock")
data class CancelUnlock(val id: String) : ServerMessage()

@Serializable
@SerialName("setPassword")
data class SetPassword(val passwordB64: String) : ServerMessage()

@Serializable
@SerialName("inputReady")
data object InputReady : ServerMessage()

@Serializable
@SerialName("inputError")
data class InputError(val message: String? = null) : ServerMessage()

@Serializable
data class PairQrPayload(
    val name: String = "Windows PC",
    val host: String,
    val port: Int,
    val certSha256: String,
    val token: String,
) {
    companion object {
        fun parse(raw: String): PairQrPayload {
            val trimmed = raw.trim()
            val payload = try {
                val json = if (trimmed.startsWith("{")) {
                    trimmed
                } else {
                    String(Crypto.unb64Url(trimmed), Charsets.UTF_8)
                }
                WireJson.decodeFromString<PairQrPayload>(json)
            } catch (_: Exception) {
                throw IllegalArgumentException("二维码无效，请重新在电脑上生成。")
            }

            require(payload.host.isNotBlank() && payload.host != "127.0.0.1") {
                "二维码无效，请重新在电脑上生成。"
            }
            require(payload.port in 1..65535) { "二维码无效，请重新在电脑上生成。" }
            require(payload.token.isNotBlank()) { "二维码无效，请重新在电脑上生成。" }

            val cert = try {
                Crypto.unb64(payload.certSha256)
            } catch (_: Exception) {
                throw IllegalArgumentException("二维码无效，请重新在电脑上生成。")
            }
            require(cert.size == 32) { "二维码无效，请重新在电脑上生成。" }

            return payload
        }
    }
}

@Serializable
data class PairRequest(
    val token: String,
    val deviceId: String,
    val deviceName: String,
)

@Serializable
data class PairResponse(val deviceToken: String)

@Serializable
data class ApiError(val error: String = "")

internal val WireJson = Json {
    classDiscriminator = "t"
    ignoreUnknownKeys = true
    explicitNulls = false
}

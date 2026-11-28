package com.secretqsan.utochpad.net

import java.nio.ByteBuffer
import java.nio.ByteOrder

object Protocol {
    const val TYPE_PTP = 1
    const val TYPE_RADIAL = 2

    const val MAX_CONTACTS = 5

    private const val PTP_WIRE_SIZE = 32
    private const val RADIAL_WIRE_SIZE = 3
    private const val FLAG_CONFIDENCE = 0x01
    private const val FLAG_TIP = 0x02

    fun buildPtpFrame(contacts: List<Contact>): ByteArray {
        val buffer = ByteBuffer.allocate(PTP_WIRE_SIZE).order(ByteOrder.LITTLE_ENDIAN)
        val count = contacts.size.coerceAtMost(MAX_CONTACTS)

        buffer.put(count.toByte())
        buffer.put(0)

        for (slot in 0 until MAX_CONTACTS) {
            val contact = if (slot < count) contacts[slot] else null
            if (contact == null) {
                repeat(6) { buffer.put(0) }
            } else {
                // Wire order matches the Go device: id(1) flags(1) x(2) y(2).
                buffer.put((contact.id and 0xFF).toByte())
                var flags = 0
                if (contact.confidence) flags = flags or FLAG_CONFIDENCE
                if (contact.tip) flags = flags or FLAG_TIP
                buffer.put(flags.toByte())
                buffer.putShort(contact.x.coerceIn(0, 4095).toShort())
                buffer.putShort(contact.y.coerceIn(0, 4095).toShort())
            }
        }

        return buffer.array()
    }

    fun buildRadialFrame(dialTenths: Int, buttons: Int): ByteArray {
        val buffer = ByteBuffer.allocate(RADIAL_WIRE_SIZE).order(ByteOrder.LITTLE_ENDIAN)
        buffer.putShort(dialTenths.coerceIn(-3600, 3600).toShort())
        buffer.put((buttons and 0x01).toByte())
        return buffer.array()
    }

    fun radialNeutralFrame(): ByteArray = ByteArray(RADIAL_WIRE_SIZE)
}

/**
 * One PTP contact. [tip] is false for the single frame that reports a finger
 * leaving: Windows needs that transition to turn the lift into a tap.
 */
data class Contact(
    val id: Int,
    val x: Int,
    val y: Int,
    val tip: Boolean = true,
    val confidence: Boolean = true,
)

data class PairingData(
    val host: String,
    val port: Int,
    val deviceId: String,
    val deviceToken: String,
    val serverCertSha256: ByteArray,
    val serviceName: String,
)

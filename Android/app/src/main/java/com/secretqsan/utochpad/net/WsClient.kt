package com.secretqsan.utochpad.net

import android.util.Log
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.SocketFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

sealed interface ConnState {
    data object Connecting : ConnState
    data object Connected : ConnState
    data class Disconnected(val reason: String) : ConnState
}

interface WsListener {
    fun onState(source: WsClient, state: ConnState)
    fun onFatalError(source: WsClient, message: String)
    fun onUnlockRequest(source: WsClient, id: String, username: String, domain: String)
    fun onCancelUnlock(source: WsClient, id: String)
    fun onSetPassword(source: WsClient, password: String)
    fun onInputReady(source: WsClient)
    fun onInputError(source: WsClient, message: String)
}

// OkHttp does not enable TCP_NODELAY, and Nagle holds small pointer frames back
// on Wi-Fi. This factory is the only hook before a plain socket connects.
private object NoDelaySocketFactory : SocketFactory() {
    override fun createSocket(): Socket = Socket().apply { tcpNoDelay = true }

    override fun createSocket(host: String, port: Int): Socket =
        createSocket().apply { connect(InetSocketAddress(host, port)) }

    override fun createSocket(host: String, port: Int, localHost: InetAddress, localPort: Int): Socket =
        createSocket().apply {
            bind(InetSocketAddress(localHost, localPort))
            connect(InetSocketAddress(host, port))
        }

    override fun createSocket(host: InetAddress, port: Int): Socket =
        createSocket().apply { connect(InetSocketAddress(host, port)) }

    override fun createSocket(
        address: InetAddress,
        port: Int,
        localAddress: InetAddress,
        localPort: Int,
    ): Socket = createSocket().apply {
        bind(InetSocketAddress(localAddress, localPort))
        connect(InetSocketAddress(address, port))
    }
}

/** Pins the self-signed PC certificate by its SHA-256 instead of a CA chain. */
private class CertificatePinningTrustManager(
    private val expectedSha256: ByteArray,
) : X509TrustManager {
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        val certificate = chain?.firstOrNull()
            ?: throw CertificateException("电脑没有提供 TLS 证书")
        certificate.checkValidity()
        val actual = MessageDigest.getInstance("SHA-256").digest(certificate.encoded)
        if (!MessageDigest.isEqual(expectedSha256, actual)) {
            throw CertificateException("电脑的 TLS 证书与配对时不一致")
        }
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
}

private class NoDelaySslSocketFactory(
    private val delegate: SSLSocketFactory,
) : SSLSocketFactory() {
    override fun getDefaultCipherSuites(): Array<String> = delegate.defaultCipherSuites

    override fun getSupportedCipherSuites(): Array<String> = delegate.supportedCipherSuites

    override fun createSocket(s: Socket, host: String, port: Int, autoClose: Boolean): Socket =
        delegate.createSocket(s, host, port, autoClose).apply { tcpNoDelay = true }

    override fun createSocket(host: String, port: Int): Socket =
        delegate.createSocket(host, port).apply { tcpNoDelay = true }

    override fun createSocket(
        host: String,
        port: Int,
        localHost: InetAddress,
        localPort: Int,
    ): Socket = delegate.createSocket(host, port, localHost, localPort).apply { tcpNoDelay = true }

    override fun createSocket(host: InetAddress, port: Int): Socket =
        delegate.createSocket(host, port).apply { tcpNoDelay = true }

    override fun createSocket(
        address: InetAddress,
        port: Int,
        localAddress: InetAddress,
        localPort: Int,
    ): Socket = delegate.createSocket(address, port, localAddress, localPort).apply {
        tcpNoDelay = true
    }
}

object Http {
    fun pinnedClient(serverCertSha256: ByteArray): OkHttpClient {
        val trustManager = CertificatePinningTrustManager(serverCertSha256)
        val sslContext = SSLContext.getInstance("TLS").apply {
            init(null, arrayOf<TrustManager>(trustManager), SecureRandom())
        }
        val sslSocketFactory = NoDelaySslSocketFactory(sslContext.socketFactory)

        return OkHttpClient.Builder()
            .socketFactory(NoDelaySocketFactory)
            .sslSocketFactory(sslSocketFactory, trustManager)
            // The certificate is pinned by SHA-256 in checkServerTrusted.
            // Hostname checks would fail for changing LAN IPs.
            .hostnameVerifier { _, _ -> true }
            .connectTimeout(6, TimeUnit.SECONDS)
            .readTimeout(0, TimeUnit.MILLISECONDS)
            .pingInterval(15, TimeUnit.SECONDS)
            .retryOnConnectionFailure(true)
            .build()
    }
}

private const val TAG = "UtochpadWs"

class WsClient(
    private val pairing: PairingData,
    private val passwordSet: () -> Boolean,
    private val listener: WsListener,
) {
    private val ready = CompletableDeferred<Result<Unit>>()
    private val closedSignal = CompletableDeferred<Unit>()
    private val closed = AtomicBoolean(false)

    // Frames leave through one thread so the WebSocket send order is stable.
    private val sendExecutor = Executors.newSingleThreadExecutor { runnable ->
        Thread(runnable, "utochpad-ws-send").apply { isDaemon = true }
    }

    // Position-only frames may be superseded by a newer snapshot; a frame that
    // changes the contact set may not, because Windows sees a tap in exactly
    // one Tip transition frame.
    private val ptpLock = Any()
    private val ptpQueue = ArrayDeque<PtpFrame>()
    private val ptpDrainScheduled = AtomicBoolean(false)

    @Volatile
    private var connected = false

    @Volatile
    private var socket: WebSocket? = null

    val isReady: Boolean
        get() = connected && !closed.get()

    fun connect() {
        listener.onState(this@WsClient, ConnState.Connecting)

        val request = Request.Builder()
            .url("wss://${pairing.host}:${pairing.port}/ws")
            .header("Authorization", "Bearer ${pairing.deviceToken}")
            .build()

        socket = Http.pinnedClient(pairing.serverCertSha256)
            .newWebSocket(request, socketListener)
    }

    suspend fun awaitReady(): Result<Unit> = ready.await()

    suspend fun awaitClosed() = closedSignal.await()

    fun close(reason: String = "closed") {
        if (closed.compareAndSet(false, true)) {
            // The close is routed through the send thread so frames queued
            // before it — an unlock denial sent just before backgrounding, for
            // one — reach OkHttp first; OkHttp then sends its close frame after
            // everything already enqueued.
            try {
                sendExecutor.execute { closeSocket(reason) }
            } catch (_: RejectedExecutionException) {
                closeSocket(reason)
            }
        }
        sendExecutor.shutdown()
        if (!ready.isCompleted) {
            ready.complete(Result.failure(Exception(reason)))
        }
        closedSignal.complete(Unit)
    }

    private fun closeSocket(reason: String) {
        try {
            socket?.close(1000, reason)
        } catch (_: Exception) {
            socket?.cancel()
        }
    }

    fun sendUnlockResponse(id: String, ok: Boolean, passwordB64: String?, error: String?) {
        send(UnlockResponse(id, ok, passwordB64, error))
    }

    fun sendSetPasswordResult(ok: Boolean, error: String?) {
        send(SetPasswordResult(ok, error))
    }

    fun sendStartInput() {
        send(StartInput)
    }

    fun sendPtpFrame(frame: ByteArray) {
        synchronized(ptpLock) {
            val last = ptpQueue.lastOrNull()
            if (last != null && samePtpLayout(last.bytes, frame)) {
                ptpQueue[ptpQueue.size - 1] = PtpFrame(frame)
            } else {
                ptpQueue.addLast(PtpFrame(frame))
                while (ptpQueue.size > MaxPtpQueue) ptpQueue.removeFirst()
            }
        }
        schedulePtpDrain()
    }

    fun sendRadialFrame(frame: ByteArray) = sendInputFrame(Protocol.TYPE_RADIAL, frame)

    private val socketListener = object : WebSocketListener() {
        override fun onOpen(webSocket: WebSocket, response: Response) {
            webSocket.send(
                WireJson.encodeToString<ClientMessage>(
                    Hello(pairing.deviceId, passwordSet()),
                ),
            )
        }

        override fun onMessage(webSocket: WebSocket, text: String) {
            try {
                handleText(text)
            } catch (_: Exception) {
                failAndClose("与电脑的连接出现异常，请重试。")
            }
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
            connected = false
            Log.w(TAG, "failure", t)

            val unauthorized = response?.code == 401
            val message = if (unauthorized) "配对信息已失效，请重新配对。" else "无法连接电脑"
            if (!closed.get()) {
                if (unauthorized) listener.onFatalError(this@WsClient, message)
                else listener.onState(this@WsClient, ConnState.Disconnected(message))
            }
            if (!ready.isCompleted) {
                ready.complete(Result.failure(Exception(message)))
            }
            closedSignal.complete(Unit)
        }

        override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
            connected = false
            Log.w(TAG, "closed code=$code reason=$reason")
            if (!ready.isCompleted) {
                ready.complete(Result.failure(Exception("连接已断开")))
            }
            if (!closed.getAndSet(true)) {
                listener.onState(this@WsClient, ConnState.Disconnected("连接已断开"))
            }
            closedSignal.complete(Unit)
        }
    }

    private fun handleText(text: String) {
        val message = WireJson.decodeFromString<ServerMessage>(text)

        when (message) {
            Ready -> {
                if (!closed.get()) {
                    connected = true
                    if (!ready.isCompleted) ready.complete(Result.success(Unit))
                    listener.onState(this@WsClient, ConnState.Connected)
                }
            }

            is ServerError -> {
                val messageText = message.message ?: "电脑拒绝连接"
                val code = message.code.orEmpty()
                Log.w(TAG, "server error code=$code message=$messageText")
                if (code == "not_paired" || code == "auth" || code == "device") {
                    if (!closed.get()) listener.onFatalError(this@WsClient, messageText)
                }
                failAndClose(messageText)
            }

            is UnlockRequest -> listener.onUnlockRequest(
                this@WsClient,
                message.id,
                message.username,
                message.domain,
            )

            is CancelUnlock -> listener.onCancelUnlock(this@WsClient, message.id)

            is SetPassword -> {
                val password = try {
                    String(Crypto.unb64(message.passwordB64), Charsets.UTF_8)
                } catch (_: Exception) {
                    ""
                }
                listener.onSetPassword(this@WsClient, password)
            }

            InputReady -> listener.onInputReady(this@WsClient)

            is InputError -> listener.onInputError(
                this@WsClient,
                message.message ?: "输入设备启动失败",
            )
        }
    }

    private fun schedulePtpDrain() {
        if (!ptpDrainScheduled.compareAndSet(false, true)) return

        enqueue {
            try {
                if (!closed.get()) {
                    val next = synchronized(ptpLock) { ptpQueue.removeFirstOrNull() }
                    if (next != null) writeInputFrame(Protocol.TYPE_PTP, next.bytes)
                }
            } finally {
                ptpDrainScheduled.set(false)
                if (hasPendingPtp()) schedulePtpDrain()
            }
        }
    }

    private fun hasPendingPtp(): Boolean = synchronized(ptpLock) { ptpQueue.isNotEmpty() }

    private fun samePtpLayout(first: ByteArray, second: ByteArray): Boolean {
        if (first[0] != second[0] || first[1] != second[1]) return false
        for (slot in 0 until Protocol.MAX_CONTACTS) {
            val offset = 2 + slot * 6
            if (first[offset] != second[offset] || first[offset + 1] != second[offset + 1]) {
                return false
            }
        }
        return true
    }

    private class PtpFrame(val bytes: ByteArray)

    private companion object {
        const val MaxPtpQueue = 16
    }

    private fun sendInputFrame(type: Int, body: ByteArray) {
        enqueue { writeInputFrame(type, body) }
    }

    private fun writeInputFrame(type: Int, body: ByteArray) {
        val frame = ByteArray(1 + body.size)
        frame[0] = type.toByte()
        body.copyInto(frame, 1)
        socket?.send(ByteString.of(*frame))
    }

    private fun send(message: ClientMessage) {
        val text = WireJson.encodeToString<ClientMessage>(message)
        enqueue { socket?.send(text) }
    }

    private fun enqueue(block: () -> Unit) {
        if (closed.get() || sendExecutor.isShutdown) return
        try {
            sendExecutor.execute(block)
        } catch (_: RejectedExecutionException) {
        }
    }

    private fun failAndClose(message: String) {
        connected = false
        Log.w(TAG, "failAndClose: $message")
        if (!ready.isCompleted) {
            ready.complete(Result.failure(Exception(message)))
        }
        if (!closed.get()) {
            listener.onState(this@WsClient, ConnState.Disconnected(message))
        }
        close(message)
    }
}

object PairClient {
    private val JsonMediaType = "application/json; charset=utf-8".toMediaType()

    suspend fun pair(
        payload: PairQrPayload,
        deviceId: String,
        deviceName: String,
    ): Result<String> = withContext(Dispatchers.IO) {
        val client = Http.pinnedClient(Crypto.unb64(payload.certSha256))
            .newBuilder()
            .callTimeout(PairTimeoutMillis, TimeUnit.MILLISECONDS)
            .build()

        val body = WireJson.encodeToString<PairRequest>(
            PairRequest(payload.token, deviceId, deviceName),
        ).toRequestBody(JsonMediaType)

        val request = Request.Builder()
            .url("https://${payload.host}:${payload.port}/pair")
            .post(body)
            .build()

        try {
            client.newCall(request).execute().use { response ->
                val text = response.body?.string().orEmpty()

                if (response.isSuccessful) {
                    val parsed = runCatching {
                        WireJson.decodeFromString<PairResponse>(text)
                    }.getOrNull()
                    val token = parsed?.deviceToken.orEmpty()
                    if (token.isNotBlank()) {
                        Result.success(token)
                    } else {
                        Result.failure(Exception("电脑返回了无效的配对信息"))
                    }
                } else {
                    val error = runCatching {
                        WireJson.decodeFromString<ApiError>(text).error
                    }.getOrDefault("")
                    Result.failure(
                        Exception(error.ifBlank { "配对失败，请重试。" }),
                    )
                }
            }
        } catch (ex: CancellationException) {
            throw ex
        } catch (ex: Exception) {
            Result.failure(ex)
        }
    }

    /** A server that accepts the socket but never answers must not hang the UI. */
    private const val PairTimeoutMillis = 10_000L
}

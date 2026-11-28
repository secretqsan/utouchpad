package com.secretqsan.utochpad

import android.app.Application
import android.net.wifi.WifiManager
import android.os.Build
import androidx.fragment.app.FragmentActivity
import com.secretqsan.utochpad.data.AppTheme
import com.secretqsan.utochpad.data.PasswordVault
import com.secretqsan.utochpad.data.Storage
import com.secretqsan.utochpad.data.VaultResult
import com.secretqsan.utochpad.net.ConnState
import com.secretqsan.utochpad.net.Contact
import com.secretqsan.utochpad.net.Crypto
import com.secretqsan.utochpad.net.PairClient
import com.secretqsan.utochpad.net.PairQrPayload
import com.secretqsan.utochpad.net.PairingData
import com.secretqsan.utochpad.net.Protocol
import com.secretqsan.utochpad.net.WsClient
import com.secretqsan.utochpad.net.WsListener
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.coroutines.coroutineContext

data class AppUiState(
    val paired: Boolean = false,
    val serviceName: String = "Windows PC",
    val connection: ConnState = ConnState.Disconnected("未连接"),
    val inputReady: Boolean = false,
    val inputBusy: Boolean = false,
    val inputError: String? = null,
    val passwordSet: Boolean = false,
    val authBusy: Boolean = false,
    val notice: String? = null,
    val theme: AppTheme = AppTheme.Dark,
)

class UtochpadController(app: Application) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val storage = Storage(app)
    private val vault = PasswordVault(storage)

    private var currentActivity: FragmentActivity? = null

    @Suppress("DEPRECATION")
    private val wifiLock: WifiManager.WifiLock? = run {
        val wifi = app.applicationContext.getSystemService(WifiManager::class.java)
            ?: return@run null
        val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            WifiManager.WIFI_MODE_FULL_LOW_LATENCY
        } else {
            WifiManager.WIFI_MODE_FULL_HIGH_PERF
        }
        wifi.createWifiLock(mode, "utochpad-input").apply { setReferenceCounted(false) }
    }
    private var wifiLockHeld = false

    private val _state = MutableStateFlow(
        AppUiState(
            paired = storage.isPaired(),
            serviceName = storage.loadPairing()?.serviceName ?: "Windows PC",
            passwordSet = storage.hasPassword(),
            theme = storage.loadTheme(),
        ),
    )
    val state: StateFlow<AppUiState> = _state.asStateFlow()

    fun setTheme(theme: AppTheme) {
        storage.saveTheme(theme)
        update { it.copy(theme = theme) }
    }

    private var client: WsClient? = null
    private var connectJob: Job? = null
    private var active = false
    private var fatal = false
    private var pendingUnlockId: String? = null
    private var authJob: Job? = null

    private fun setWifiLowLatency(enabled: Boolean) {
        val lock = wifiLock ?: return
        try {
            if (enabled && !wifiLockHeld) {
                lock.acquire()
                wifiLockHeld = true
            } else if (!enabled && wifiLockHeld) {
                lock.release()
                wifiLockHeld = false
            }
        } catch (_: RuntimeException) {
        }
    }

    fun attachActivity(activity: FragmentActivity) {
        currentActivity = activity
    }

    fun detachActivity(activity: FragmentActivity) {
        if (currentActivity === activity) currentActivity = null
    }

    private fun cancelAuthentication() {
        authJob?.cancel()
        authJob = null
        vault.cancelActivePrompt()
    }

    fun onStart() {
        active = true
        setWifiLowLatency(true)
        val current = _state.value
        if (current.paired && !fatal) {
            startConnecting()
        }
    }

    fun onStop() {
        active = false
        setWifiLowLatency(false)
        connectJob?.cancel()
        connectJob = null
        cancelAuthentication()

        // Detach first so no further frames are queued. The close flushes the
        // send queue before the socket goes away, so a queued denial still
        // reaches the PC.
        val closing = client
        client = null
        pendingUnlockId?.let { id ->
            closing?.sendUnlockResponse(id, false, null, "手机 App 已切到后台")
        }
        pendingUnlockId = null
        closing?.close("app background")

        update {
            it.copy(
                connection = ConnState.Disconnected("已暂停"),
                inputReady = false,
                inputBusy = false,
                authBusy = false,
            )
        }
    }

    suspend fun pairWithCode(raw: String): Result<Unit> {
        return try {
            val payload = PairQrPayload.parse(raw)
            val deviceId = storage.deviceId
            val deviceName = storage.deviceName

            val deviceToken = PairClient.pair(
                payload = payload,
                deviceId = deviceId,
                deviceName = deviceName,
            ).getOrThrow()

            completePairing(
                PairingData(
                    host = payload.host,
                    port = payload.port,
                    deviceId = deviceId,
                    deviceToken = deviceToken,
                    serverCertSha256 = Crypto.unb64(payload.certSha256),
                    serviceName = payload.name,
                ),
            )
            Result.success(Unit)
        } catch (ex: CancellationException) {
            throw ex
        } catch (ex: Exception) {
            Result.failure(ex)
        }
    }

    private fun completePairing(data: PairingData) {
        storage.savePairing(data)
        // A password saved for a previous PC must never be sent to a new one.
        // Re-pairing is rare and the panel already guides the user to send the
        // password again, so start from a clean state.
        if (storage.hasPassword()) storage.clearPassword()
        fatal = false
        update {
            it.copy(
                paired = true,
                serviceName = data.serviceName,
                passwordSet = false,
                notice = null,
                connection = ConnState.Disconnected("未连接"),
            )
        }
        if (active) startConnecting()
    }

    fun unpair() {
        connectJob?.cancel()
        connectJob = null
        client?.close("unpaired")
        client = null
        cancelAuthentication()
        storage.clearPairing()
        storage.clearPassword()
        fatal = false
        update {
            it.copy(
                paired = false,
                serviceName = "Windows PC",
                passwordSet = false,
                connection = ConnState.Disconnected("未配对"),
                inputReady = false,
                inputBusy = false,
                inputError = null,
                authBusy = false,
                notice = null,
            )
        }
    }

    fun retry() {
        fatal = false
        if (active && _state.value.paired) startConnecting()
    }

    fun sendTouchFrame(contacts: List<Contact>) {
        if (_state.value.inputReady) {
            client?.sendPtpFrame(Protocol.buildPtpFrame(contacts))
        }
    }

    fun sendRadialFrame(frame: ByteArray) {
        if (_state.value.inputReady) {
            client?.sendRadialFrame(frame)
        }
    }

    fun retryInput() {
        val current = client
        if (current != null && current.isReady) {
            update { it.copy(inputBusy = true, inputReady = false, inputError = null) }
            current.sendStartInput()
        }
    }

    fun clearNotice() {
        update { it.copy(notice = null) }
    }

    private fun startConnecting() {
        connectJob?.cancel()
        val previous = client
        client = null
        previous?.close("reconnect")
        cancelAuthentication()
        pendingUnlockId = null
        update {
            it.copy(
                inputReady = false,
                inputBusy = false,
                authBusy = false,
            )
        }

        connectJob = scope.launch {
            val pairing = storage.loadPairing()
            if (pairing == null) {
                update { it.copy(paired = false, connection = ConnState.Disconnected("未配对")) }
                return@launch
            }

            update { it.copy(connection = ConnState.Connecting, serviceName = pairing.serviceName) }

            val connectedClient = connectTo(pairing)
            if (connectedClient == null) {
                if (!active) return@launch
                update {
                    it.copy(
                        connection = ConnState.Disconnected("无法连接电脑"),
                        inputReady = false,
                        inputBusy = false,
                    )
                }
                return@launch
            }

            try {
                if (!active) return@launch

                update { it.copy(connection = ConnState.Connected) }
                startInput(connectedClient)

                connectedClient.awaitClosed()
                if (!active || client !== connectedClient) return@launch

                update {
                    it.copy(
                        inputReady = false,
                        inputBusy = false,
                        authBusy = false,
                        connection = ConnState.Disconnected("连接已断开"),
                    )
                }
            } finally {
                connectedClient.close("connection ended")
                if (client === connectedClient) {
                    cancelAuthentication()
                    pendingUnlockId = null
                    client = null
                }
            }
        }
    }

    private suspend fun connectTo(pairing: PairingData): WsClient? {
        if (!active) return null

        val candidate = WsClient(
            pairing = pairing,
            passwordSet = { storage.hasPassword() },
            listener = listener,
        )
        client = candidate

        return try {
            candidate.connect()

            val result = withTimeoutOrNull(8000) { candidate.awaitReady() }
            if (result?.isSuccess == true && candidate.isReady) {
                candidate
            } else {
                candidate.close("connect failed")
                null
            }
        } catch (ex: CancellationException) {
            candidate.close("connect cancelled")
            throw ex
        } finally {
            if (client === candidate && !candidate.isReady) client = null
        }
    }

    private fun startInput(ws: WsClient) {
        update { it.copy(inputBusy = true, inputReady = false, inputError = null) }
        ws.sendStartInput()
    }

    private val listener = object : WsListener {
        override fun onState(source: WsClient, state: ConnState) {
            scope.launch {
                if (client === source) {
                    update { it.copy(connection = state) }
                }
            }
        }

        override fun onFatalError(source: WsClient, message: String) {
            scope.launch {
                if (client !== source) return@launch

                fatal = true
                connectJob?.cancel()
                connectJob = null
                client = null
                source.close("fatal")
                cancelAuthentication()
                storage.clearPairing()
                storage.clearPassword()
                pendingUnlockId = null
                val reason = message.trim().trimEnd('。').ifBlank { "配对信息已失效" }
                update {
                    it.copy(
                        paired = false,
                        passwordSet = false,
                        connection = ConnState.Disconnected(reason),
                        inputReady = false,
                        inputBusy = false,
                        authBusy = false,
                        notice = "$reason。请重新配对。",
                    )
                }
            }
        }

        override fun onUnlockRequest(source: WsClient, id: String, username: String, domain: String) {
            scope.launch {
                if (client === source) {
                    handleUnlockRequest(source, id, username, domain)
                }
            }
        }

        override fun onCancelUnlock(source: WsClient, id: String) {
            scope.launch {
                if (client === source && pendingUnlockId == id) {
                    cancelAuthentication()
                }
            }
        }

        override fun onSetPassword(source: WsClient, password: String) {
            scope.launch {
                if (client === source) {
                    handleSetPassword(source, password)
                }
            }
        }

        override fun onInputReady(source: WsClient) {
            scope.launch {
                if (client !== source) return@launch

                update {
                    it.copy(inputReady = true, inputBusy = false, inputError = null)
                }
                source.sendPtpFrame(Protocol.buildPtpFrame(emptyList()))
                source.sendRadialFrame(Protocol.radialNeutralFrame())
            }
        }

        override fun onInputError(source: WsClient, message: String) {
            scope.launch {
                if (client !== source) return@launch

                update {
                    it.copy(
                        inputReady = false,
                        inputBusy = false,
                        inputError = message.ifBlank { "无法启动输入设备，请重试。" },
                    )
                }
            }
        }
    }

    private suspend fun handleUnlockRequest(
        source: WsClient,
        id: String,
        username: String,
        domain: String,
    ) {
        val account = if (domain.isBlank()) username else "$domain\\$username"
        if (!active) {
            source.sendUnlockResponse(id, false, null, "手机 App 不在前台")
            return
        }

        if (pendingUnlockId != null || _state.value.authBusy) {
            source.sendUnlockResponse(id, false, null, "手机正在处理另一个验证")
            return
        }

        if (!storage.hasPassword()) {
            source.sendUnlockResponse(id, false, null, "手机尚未保存 Windows 密码")
            update { it.copy(notice = "电脑请求解锁，但手机尚未保存密码") }
            return
        }

        val activity = currentActivity
        if (activity == null) {
            source.sendUnlockResponse(id, false, null, "手机 App 不在前台")
            return
        }

        pendingUnlockId = id
        authJob = coroutineContext[Job]
        update {
            it.copy(
                authBusy = true,
                notice = "电脑请求解锁：$account",
            )
        }

        try {
            when (val result = vault.decryptPassword(activity)) {
                is VaultResult.Success -> {
                    val passwordB64 = Crypto.b64(result.value.toByteArray(Charsets.UTF_8))
                    source.sendUnlockResponse(id, true, passwordB64, null)
                }

                is VaultResult.Failure -> {
                    source.sendUnlockResponse(id, false, null, result.message)
                    update { it.copy(notice = result.message) }
                }

                VaultResult.Cancelled -> {
                    source.sendUnlockResponse(id, false, null, "指纹验证已取消")
                }
            }
        } finally {
            if (authJob === coroutineContext[Job]) authJob = null
            if (pendingUnlockId == id) {
                pendingUnlockId = null
                update { it.copy(authBusy = false) }
            }
        }
    }

    private suspend fun handleSetPassword(source: WsClient, password: String) {
        if (password.isEmpty()) {
            source.sendSetPasswordResult(false, "密码为空")
            return
        }

        if (_state.value.authBusy) {
            source.sendSetPasswordResult(false, "手机正在处理另一个验证")
            return
        }

        val activity = currentActivity
        if (activity == null) {
            source.sendSetPasswordResult(false, "手机 App 不在前台")
            return
        }

        authJob = coroutineContext[Job]
        update { it.copy(authBusy = true, notice = "请在手机上验证指纹以保存密码") }

        try {
            when (val result = vault.storePassword(activity, password)) {
                is VaultResult.Success -> {
                    source.sendSetPasswordResult(true, null)
                    update {
                        it.copy(
                            passwordSet = true,
                            notice = "Windows 密码已保存到手机",
                        )
                    }
                }

                is VaultResult.Failure -> {
                    source.sendSetPasswordResult(false, result.message)
                    update { it.copy(notice = result.message) }
                }

                VaultResult.Cancelled -> {
                    source.sendSetPasswordResult(false, "指纹验证已取消")
                }
            }
        } finally {
            if (authJob === coroutineContext[Job]) authJob = null
            if (client === source) {
                update { it.copy(authBusy = false) }
            }
        }
    }

    private fun update(block: (AppUiState) -> AppUiState) {
        _state.value = block(_state.value)
    }
}

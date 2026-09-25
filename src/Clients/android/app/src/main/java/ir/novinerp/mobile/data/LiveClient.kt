package ir.novinerp.mobile.data

import com.microsoft.signalr.HubConnection
import com.microsoft.signalr.HubConnectionBuilder
import com.microsoft.signalr.HubConnectionState
import io.reactivex.rxjava3.core.Single
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

/**
 * اتصال بلادرنگ SignalR به هاب /hubs/live با اتصال مجدد خودکار؛
 * رویدادها به صورت Flow در اختیار صفحات قرار می‌گیرد.
 */
class LiveClient(private val session: Session) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var hub: HubConnection? = null

    private val _telemetry = MutableSharedFlow<List<Telemetry>>(extraBufferCapacity = 64)
    val telemetry: SharedFlow<List<Telemetry>> = _telemetry
    private val _alarms = MutableSharedFlow<Alarm>(extraBufferCapacity = 32)
    val alarms: SharedFlow<Alarm> = _alarms
    private val _machineState = MutableSharedFlow<MachineStateChanged>(extraBufferCapacity = 32)
    val machineState: SharedFlow<MachineStateChanged> = _machineState
    private val _connected = MutableStateFlow(false)
    val connected: StateFlow<Boolean> = _connected

    fun start() {
        if (hub != null) return
        val connection = HubConnectionBuilder.create(session.serverUrl + "/hubs/live")
            .withAccessTokenProvider(Single.defer { Single.just(session.token ?: "") })
            .build()
        connection.on("telemetry", { values: Array<Telemetry> -> _telemetry.tryEmit(values.toList()) }, Array<Telemetry>::class.java)
        connection.on("alarmRaised", { a: Alarm -> _alarms.tryEmit(a) }, Alarm::class.java)
        connection.on("machineState", { s: MachineStateChanged -> _machineState.tryEmit(s) }, MachineStateChanged::class.java)
        connection.onClosed { if (hub === connection) { _connected.value = false; scheduleReconnect() } }
        hub = connection
        connect()
    }

    private fun connect() {
        val connection = hub ?: return
        scope.launch {
            runCatching {
                connection.start().blockingAwait()
                connection.send("SubscribeAllTelemetry")
                _connected.value = true
            }.onFailure {
                _connected.value = false
                scheduleReconnect()
            }
        }
    }

    private fun scheduleReconnect() {
        scope.launch {
            delay(5_000)
            if (hub?.connectionState == HubConnectionState.DISCONNECTED && session.isLoggedIn) connect()
        }
    }

    fun stop() {
        val connection = hub
        hub = null
        _connected.value = false
        // قطع اتصال در پس‌زمینه تا رشته UI مسدود نشود
        if (connection != null) scope.launch { runCatching { connection.stop().blockingAwait() } }
    }
}

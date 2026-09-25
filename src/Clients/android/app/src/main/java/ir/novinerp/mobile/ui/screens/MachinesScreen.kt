package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.PauseCircle
import androidx.compose.material.icons.filled.PlayCircle
import androidx.compose.material.icons.filled.TouchApp
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.AppJson
import ir.novinerp.mobile.data.DowntimeReason
import ir.novinerp.mobile.data.DowntimeRequest
import ir.novinerp.mobile.data.ExecuteCommandRequest
import ir.novinerp.mobile.data.MachineStatus
import ir.novinerp.mobile.data.Perm
import ir.novinerp.mobile.data.RemoteCommand
import ir.novinerp.mobile.data.TagHistoryPoint
import ir.novinerp.mobile.data.TagValue
import ir.novinerp.mobile.ui.components.Gauge
import ir.novinerp.mobile.ui.components.LineChart
import ir.novinerp.mobile.ui.components.Loading
import ir.novinerp.mobile.ui.components.MachineRow
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.RemoteCommandsPanel
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.components.StateBadge
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Jalali
import ir.novinerp.mobile.util.fmt
import kotlinx.coroutines.launch
import java.time.Instant
import java.time.temporal.ChronoUnit

// ======================= فهرست ماشین‌ها =======================

class MachinesViewModel(app: NovinApp) : BaseViewModel(app) {
    var machines by mutableStateOf<List<MachineStatus>>(emptyList())
        private set
    var filter by mutableStateOf<String?>(null)

    init {
        load()
        every(30_000) { machines = api.machines() }
        viewModelScope.launch {
            app.live.telemetry.collect { batch -> machines = machines.withTelemetry(batch.associate { it.tagId to it.value }) }
        }
        viewModelScope.launch {
            app.live.machineState.collect { s ->
                machines = machines.map { if (it.id == s.machineId) it.copy(state = s.state, stateTitle = s.stateTitle, totalCount = s.totalCount) else it }
            }
        }
    }

    fun load() = launchSafe { machines = api.machines() }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MachinesScreen(onMachine: (String) -> Unit) {
    val app = NovinApp.of(LocalContext.current)
    val vm: MachinesViewModel = viewModel { MachinesViewModel(app) }
    val states = listOf(null to "همه", "Running" to "در حال کار", "Idle" to "بیکار", "Down" to "خراب", "Setup" to "راه‌اندازی", "Maintenance" to "تعمیرات")
    val list = vm.machines.filter { vm.filter == null || it.state == vm.filter || (vm.filter == "Down" && it.state == "Alarm") }

    PullToRefreshBox(isRefreshing = vm.busy && vm.machines.isNotEmpty(), onRefresh = { vm.load() }, modifier = Modifier.fillMaxSize()) {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp)) {
            item {
                LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(states) { (key, title) ->
                        val count = if (key == null) vm.machines.size else vm.machines.count { it.state == key || (key == "Down" && it.state == "Alarm") }
                        FilterChip(selected = vm.filter == key, onClick = { vm.filter = key }, label = { Text("$title (${count.toDouble().fmt(0)})") })
                    }
                }
                MessageBar(vm.error, true)
                if (vm.busy && vm.machines.isEmpty()) Loading()
            }
            items(list, key = { it.id }) { m -> MachineRow(m) { onMachine(m.id) } }
        }
    }
}

// ======================= جزئیات ماشین =======================

class MachineDetailViewModel(app: NovinApp, private val id: String) : BaseViewModel(app) {
    var machine by mutableStateOf<MachineStatus?>(null)
        private set
    var commands by mutableStateOf<List<RemoteCommand>>(emptyList())
        private set
    var reasons by mutableStateOf<List<DowntimeReason>>(emptyList())
        private set
    var history by mutableStateOf<List<TagHistoryPoint>>(emptyList())
        private set
    var historyTag by mutableStateOf<TagValue?>(null)
        private set

    fun canRun(c: RemoteCommand) = session.canRun(c.kind)
    val canReport get() = session.can(Perm.ProductionReport)

    init {
        load()
        every(15_000) { machine = api.machine(id) }
        viewModelScope.launch {
            app.live.telemetry.collect { batch ->
                val m = machine ?: return@collect
                machine = listOf(m).withTelemetry(batch.filter { it.machineId == id }.associate { it.tagId to it.value }).first()
            }
        }
        viewModelScope.launch {
            app.live.machineState.collect { s ->
                if (s.machineId == id) machine = machine?.copy(state = s.state, stateTitle = s.stateTitle, totalCount = s.totalCount)
            }
        }
    }

    fun load() = launchSafe {
        machine = api.machine(id)
        if (session.can(Perm.RemoteView)) commands = runCatching { api.remoteCommands(id) }.getOrDefault(emptyList())
        if (reasons.isEmpty()) reasons = runCatching { api.downtimeReasons() }.getOrDefault(emptyList())
    }

    fun showHistory(tag: TagValue) = launchSafe {
        historyTag = tag
        history = api.tagHistory(tag.tagId, Instant.now().minus(2, ChronoUnit.HOURS).toString())
    }

    fun closeHistory() { historyTag = null; history = emptyList() }

    fun execute(cmd: RemoteCommand, value: String?, reason: String?) = launchSafe {
        val result = api.execute(ExecuteCommandRequest(cmd.id, value = value, reason = reason))
        info = "${cmd.name}: ${result.statusTitle}" + (result.result?.let { " — $it" } ?: "")
        machine = api.machine(id)
    }

    fun startDowntime(reason: DowntimeReason?, remarks: String?) = launchSafe {
        val request = DowntimeRequest(id, reason?.id, remarks = remarks)
        val queued = AppJson.encodeToString(DowntimeRequest.serializer(), request.copy(startTime = java.time.Instant.now().toString()))
        if (send("اعلام توقف ${machine?.name ?: ""}", "api/v1/production/downtime", queued) { key -> api.downtime(request, key) })
            machine = api.machine(id)
    }

    fun endDowntime() = launchSafe {
        val at = java.time.Instant.now().toString()
        if (send("پایان توقف ${machine?.name ?: ""}", "api/v1/production/downtime/$id/end?at=$at", "{}") { key -> api.endDowntime(id, key = key) })
            machine = api.machine(id)
    }
}

@Composable
fun MachineDetailScreen(id: String, onTerminal: (String) -> Unit, onMaintenance: (String) -> Unit) {
    val app = NovinApp.of(LocalContext.current)
    val vm: MachineDetailViewModel = viewModel(key = "machine-$id") { MachineDetailViewModel(app, id) }
    var downtimeDialog by remember { mutableStateOf(false) }
    val m = vm.machine

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        item {
            MessageBar(vm.error, true)
            MessageBar(vm.info, false)
        }
        if (m == null) {
            item { Loading() }
            return@LazyColumn
        }
        item {
            SectionCard {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(m.name, style = MaterialTheme.typography.titleLarge)
                        Text("${m.code} · ${m.workCenter ?: ""}", color = AppColors.Muted, style = MaterialTheme.typography.labelMedium)
                        Spacer(Modifier.height(6.dp))
                        StateBadge(m.state, m.stateTitle)
                        m.stateSince?.let { Text("از " + Jalali.dateTime(it), style = MaterialTheme.typography.labelSmall, color = AppColors.Muted) }
                        Text("شمارنده: " + m.totalCount.toDouble().fmt(0), style = MaterialTheme.typography.labelMedium, modifier = Modifier.padding(top = 4.dp))
                    }
                    Gauge(m.oee, "OEE امروز")
                }
                Row(Modifier.fillMaxWidth().padding(top = 8.dp), horizontalArrangement = Arrangement.SpaceAround) {
                    Text("دسترسی ${m.availability.fmt(1)}٪", style = MaterialTheme.typography.labelMedium)
                    Text("عملکرد ${m.performance.fmt(1)}٪", style = MaterialTheme.typography.labelMedium)
                    Text("کیفیت ${m.quality.fmt(1)}٪", style = MaterialTheme.typography.labelMedium)
                }
            }
        }
        item {
            SectionCard(title = "دستور کار جاری") {
                Text(m.currentWorkOrder?.let { "$it — ${m.currentItem}" } ?: "بدون دستور کار فعال")
                m.currentProgress?.let {
                    LinearProgressIndicator(progress = { (it / 100).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth().padding(top = 8.dp))
                    Text(it.fmt(1) + "٪ پیشرفت", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
                }
                Row(Modifier.fillMaxWidth().padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { onTerminal(m.id) }, modifier = Modifier.weight(1f)) {
                        Icon(Icons.Filled.TouchApp, null); Text(" ترمینال")
                    }
                    OutlinedButton(onClick = { onMaintenance(m.id) }, modifier = Modifier.weight(1f)) {
                        Icon(Icons.Filled.Build, null); Text(" درخواست تعمیر")
                    }
                }
                if (vm.canReport) Row(Modifier.fillMaxWidth().padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { downtimeDialog = true }, modifier = Modifier.weight(1f)) {
                        Icon(Icons.Filled.PauseCircle, null, tint = AppColors.Danger); Text(" ثبت توقف")
                    }
                    OutlinedButton(onClick = { vm.endDowntime() }, modifier = Modifier.weight(1f)) {
                        Icon(Icons.Filled.PlayCircle, null, tint = AppColors.Success); Text(" پایان توقف")
                    }
                }
            }
        }
        if (m.tags.isNotEmpty()) item {
            SectionCard(title = "داده‌های لحظه‌ای سنسورها") {
                m.tags.chunked(2).forEach { pair ->
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(vertical = 4.dp)) {
                        pair.forEach { TagTile(it, Modifier.weight(1f)) { vm.showHistory(it) } }
                        if (pair.size == 1) Spacer(Modifier.weight(1f))
                    }
                }
                Text("برای مشاهده نمودار روی هر تگ بزنید.", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
            }
        }
        if (m.hasDevice && vm.commands.isNotEmpty()) item {
            SectionCard(title = "کنترل از راه دور") {
                RemoteCommandsPanel(vm.commands, enabled = !vm.busy, canRun = vm::canRun) { c, v, r -> vm.execute(c, v, r) }
            }
        }
    }

    vm.historyTag?.let { tag ->
        AlertDialog(
            onDismissRequest = { vm.closeHistory() },
            title = { Text((tag.displayName ?: tag.name) + " — ۲ ساعت اخیر") },
            text = { if (vm.busy) Loading() else LineChart(vm.history.map { it.value }, color = AppColors.Brand) },
            confirmButton = { TextButton(onClick = { vm.closeHistory() }) { Text("بستن") } }
        )
    }

    if (downtimeDialog) DowntimeDialog(vm.reasons, onDismiss = { downtimeDialog = false }) { r, remarks ->
        downtimeDialog = false
        vm.startDowntime(r, remarks)
    }
}

@Composable
fun TagTile(t: TagValue, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val range = if (t.min != null && t.max != null && t.max > t.min) ((t.value ?: 0.0) - t.min) / (t.max - t.min) else null
    Card(
        modifier = modifier.clickable(onClick = onClick),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.5f))
    ) {
        Column(Modifier.padding(10.dp)) {
            Text(t.displayName ?: t.name, style = MaterialTheme.typography.labelSmall, color = AppColors.Muted, maxLines = 1)
            Row(verticalAlignment = Alignment.Bottom) {
                Text(t.stringValue ?: (t.value ?: 0.0).fmt(2), fontWeight = FontWeight.Bold, style = MaterialTheme.typography.titleMedium,
                    color = if (t.qualityGood) MaterialTheme.colorScheme.onSurface else AppColors.Danger)
                Spacer(Modifier.width(4.dp))
                Text(t.unit ?: "", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
            }
            range?.let {
                LinearProgressIndicator(
                    progress = { it.toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth().padding(top = 4.dp),
                    color = if (it > 0.9) AppColors.Danger else if (it > 0.75) AppColors.Warning else AppColors.Success
                )
            }
        }
    }
}

@Composable
fun DowntimeDialog(reasons: List<DowntimeReason>, onDismiss: () -> Unit, onConfirm: (DowntimeReason?, String?) -> Unit) {
    var selected by remember { mutableStateOf<DowntimeReason?>(null) }
    var remarks by remember { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("ثبت توقف ماشین") },
        text = {
            LazyColumn(Modifier.height(360.dp)) {
                items(reasons) { r ->
                    FilterChip(
                        selected = selected?.id == r.id, onClick = { selected = r },
                        label = { Text("${r.name} · ${r.category}" + if (r.isPlanned) " (برنامه‌ریزی‌شده)" else "") },
                        modifier = Modifier.fillMaxWidth()
                    )
                }
                item {
                    OutlinedTextField(remarks, { remarks = it }, label = { Text("توضیحات") }, modifier = Modifier.fillMaxWidth())
                }
            }
        },
        confirmButton = { TextButton(onClick = { onConfirm(selected, remarks.ifBlank { null }) }, enabled = selected != null) { Text("ثبت") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("انصراف") } }
    )
}

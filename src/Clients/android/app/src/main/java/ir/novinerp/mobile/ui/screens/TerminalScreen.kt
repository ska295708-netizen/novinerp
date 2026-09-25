package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.AddTask
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExposedDropdownMenuBox
import androidx.compose.material3.ExposedDropdownMenuDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.MenuAnchorType
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.AppJson
import java.io.IOException
import java.time.Instant
import ir.novinerp.mobile.data.DowntimeReason
import ir.novinerp.mobile.data.DowntimeRequest
import ir.novinerp.mobile.data.MachineStatus
import ir.novinerp.mobile.data.OperationActionRequest
import ir.novinerp.mobile.data.ProductionReportRequest
import ir.novinerp.mobile.data.QueueEntry
import ir.novinerp.mobile.ui.components.Loading
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.components.StateBadge
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.fmt
import kotlinx.coroutines.launch

/** ترمینال اپراتور (MES): صف کار ماشین، شروع/توقف عملیات، ثبت تولید و توقفات — با پشتیبانی کامل از قطعی شبکه. */
class TerminalViewModel(app: NovinApp, initialMachine: String?) : BaseViewModel(app) {
    var machines by mutableStateOf<List<MachineStatus>>(emptyList())
        private set
    var machineId by mutableStateOf(initialMachine ?: app.session.terminalMachineId)
        private set
    var queue by mutableStateOf<List<QueueEntry>>(emptyList())
        private set
    var selected by mutableStateOf<QueueEntry?>(null)
    var reasons by mutableStateOf<List<DowntimeReason>>(emptyList())
        private set
    /** true وقتی داده‌ها از حافظه دستگاه (آخرین دریافت) نمایش داده می‌شوند. */
    var offline by mutableStateOf(false)
        private set

    val machine: MachineStatus? get() = machines.firstOrNull { it.id == machineId }
    private val cache get() = app.cache

    init {
        launchSafe {
            loadMachines()
            if (machineId == null || machine == null) machineId = machines.firstOrNull()?.id
            reasons = try {
                api.downtimeReasons().also { cache.saveReasons(it) }
            } catch (e: IOException) {
                cache.reasons() ?: emptyList()
            }
            loadQueue()
        }
        every(20_000) { loadMachines(); loadQueue() }
        viewModelScope.launch {
            app.live.machineState.collect { s ->
                machines = machines.map { if (it.id == s.machineId) it.copy(state = s.state, stateTitle = s.stateTitle, totalCount = s.totalCount) else it }
            }
        }
    }

    private suspend fun loadMachines() {
        machines = try {
            api.machines().also { cache.saveMachines(it); offline = false }
        } catch (e: IOException) {
            offline = true
            if (machines.isNotEmpty()) machines else cache.machines() ?: throw e
        }
    }

    private suspend fun loadQueue() {
        val id = machineId ?: return
        queue = try {
            api.machineQueue(id).also { cache.saveQueue(id, it) }
        } catch (e: IOException) {
            offline = true
            if (queue.isNotEmpty()) queue else cache.queue(id) ?: emptyList()
        }
        selected = queue.firstOrNull { it.id == selected?.id } ?: queue.firstOrNull { it.isCurrent } ?: queue.firstOrNull()
    }

    fun selectMachine(id: String) {
        machineId = id
        session.terminalMachineId = id
        selected = null
        launchSafe { loadQueue() }
    }

    fun refresh() = launchSafe { loadMachines(); loadQueue() }

    /** به‌روزرسانی محلی وضعیت (برای حالت آفلاین تا پاسخ سرور برسد). */
    private fun applyLocal(op: QueueEntry, status: String? = null, statusTitle: String? = null, good: Double = 0.0, scrap: Double = 0.0) {
        val updated = op.copy(
            status = status ?: op.status, statusTitle = statusTitle ?: op.statusTitle,
            goodQty = op.goodQty + good, scrapQty = op.scrapQty + scrap, isCurrent = status == "Running" || op.isCurrent
        )
        queue = queue.map { if (it.id == op.id) updated else it }.filter { it.status != "Completed" }
        selected = queue.firstOrNull { it.id == op.id } ?: queue.firstOrNull()
        machineId?.let { cache.saveQueue(it, queue) }
    }

    fun action(action: String) {
        val op = selected ?: return
        val title = when (action) { "setup" -> "راه‌اندازی"; "start" -> "شروع"; "pause" -> "توقف موقت"; "resume" -> "ادامه"; else -> "تکمیل" } + " — ${op.workOrder}"
        val request = OperationActionRequest(op.id, action, machineId)
        launchSafe {
            val queued = AppJson.encodeToString(OperationActionRequest.serializer(), request.copy(at = Instant.now().toString()))
            if (send(title, "api/v1/production/operation-action", queued) { key -> api.operationAction(request, key) }) {
                loadMachines(); loadQueue()
            } else {
                val (status, statusTitle) = when (action) {
                    "setup" -> "Setup" to "راه‌اندازی"; "pause" -> "Paused" to "متوقف"; "complete" -> "Completed" to "تکمیل"
                    else -> "Running" to "در حال اجرا"
                }
                applyLocal(op, status, statusTitle)
            }
        }
    }

    fun report(good: Double, scrap: Double, complete: Boolean) {
        val op = selected ?: return
        val request = ProductionReportRequest(op.workOrderId, op.id, good, scrap, machineId = machineId, completeOperation = complete, source = "Terminal")
        launchSafe {
            val queued = AppJson.encodeToString(ProductionReportRequest.serializer(), request.copy(endTime = Instant.now().toString()))
            if (send("ثبت تولید ${good.fmt(0)} عدد — ${op.workOrder}", "api/v1/production/report", queued) { key -> api.reportProduction(request, key) }) loadQueue()
            else applyLocal(op, if (complete) "Completed" else null, if (complete) "تکمیل" else null, good, scrap)
        }
    }

    fun downtime(reason: DowntimeReason?, remarks: String?) {
        val id = machineId ?: return
        val request = DowntimeRequest(id, reason?.id, remarks = remarks)
        launchSafe {
            val queued = AppJson.encodeToString(DowntimeRequest.serializer(), request.copy(startTime = Instant.now().toString()))
            if (send("اعلام توقف ${machine?.name ?: ""}", "api/v1/production/downtime", queued) { key -> api.downtime(request, key) }) loadMachines()
            else machines = machines.map { if (it.id == id) it.copy(state = "Down", stateTitle = "خراب") else it }
        }
    }

    fun endDowntime() {
        val id = machineId ?: return
        launchSafe {
            val at = Instant.now().toString()
            if (send("پایان توقف ${machine?.name ?: ""}", "api/v1/production/downtime/$id/end?at=$at", "{}") { key -> api.endDowntime(id, key = key) }) loadMachines()
            else machines = machines.map { if (it.id == id) it.copy(state = "Idle", stateTitle = "بیکار") else it }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TerminalScreen(initialMachine: String?, onMaintenance: (String) -> Unit) {
    val app = NovinApp.of(LocalContext.current)
    val vm: TerminalViewModel = viewModel(key = "terminal-${initialMachine ?: ""}") { TerminalViewModel(app, initialMachine) }
    var menu by remember { mutableStateOf(false) }
    var reportDialog by remember { mutableStateOf(false) }
    var downtimeDialog by remember { mutableStateOf(false) }
    val m = vm.machine
    val op = vm.selected

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        item {
            ExposedDropdownMenuBox(expanded = menu, onExpandedChange = { menu = it }) {
                OutlinedTextField(
                    value = m?.let { "${it.code} — ${it.name}" } ?: "انتخاب ماشین", onValueChange = {}, readOnly = true,
                    label = { Text("ماشین / ایستگاه کاری") },
                    trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(menu) },
                    modifier = Modifier.fillMaxWidth().menuAnchor(MenuAnchorType.PrimaryNotEditable)
                )
                ExposedDropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                    vm.machines.forEach { mc ->
                        DropdownMenuItem(text = { Text("${mc.code} — ${mc.name} (${mc.stateTitle})") }, onClick = { menu = false; vm.selectMachine(mc.id) })
                    }
                }
            }
            if (vm.offline) MessageBar("حالت آفلاین: آخرین اطلاعات ذخیره‌شده نمایش داده می‌شود؛ ثبت‌ها پس از اتصال ارسال می‌شوند.", true)
            MessageBar(vm.error, true)
            MessageBar(vm.info, false)
        }
        if (m == null) {
            item { if (vm.busy) Loading() }
            return@LazyColumn
        }
        item {
            SectionCard {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(m.name, style = MaterialTheme.typography.titleLarge)
                        Text("شمارنده: ${m.totalCount.toDouble().fmt(0)} · OEE ${m.oee.fmt(1)}٪", style = MaterialTheme.typography.labelMedium, color = AppColors.Muted)
                    }
                    StateBadge(m.state, m.stateTitle)
                }
            }
        }
        item {
            SectionCard(title = "عملیات انتخاب‌شده") {
                if (op == null) Text("کاری در صف این ماشین وجود ندارد.", color = AppColors.Muted)
                else {
                    Text("${op.workOrder} — ${op.item}", fontWeight = FontWeight.Bold, fontSize = 18.sp)
                    Text("${op.sequence.toDouble().fmt(0)}. ${op.name} · ${op.statusTitle}", color = AppColors.Muted)
                    val done = op.goodQty + op.scrapQty
                    LinearProgressIndicator(progress = { (op.goodQty / op.plannedQty.coerceAtLeast(1.0)).toFloat().coerceIn(0f, 1f) },
                        modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp).height(8.dp))
                    Text("سالم ${op.goodQty.fmt(0)} · ضایعات ${op.scrapQty.fmt(0)} · برنامه ${op.plannedQty.fmt(0)} (${done.fmt(0)} ثبت‌شده)", style = MaterialTheme.typography.labelMedium)
                    op.workInstructions?.takeIf { it.isNotBlank() }?.let {
                        Text("دستورالعمل: $it", style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(top = 6.dp))
                    }
                    Row(Modifier.fillMaxWidth().padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        when (op.status) {
                            "Pending", "Ready" -> {
                                BigButton("راه‌اندازی", Icons.Filled.Settings, AppColors.Info, Modifier.weight(1f), !vm.busy) { vm.action("setup") }
                                BigButton("شروع", Icons.Filled.PlayArrow, AppColors.Success, Modifier.weight(1f), !vm.busy) { vm.action("start") }
                            }
                            "Setup" -> BigButton("شروع تولید", Icons.Filled.PlayArrow, AppColors.Success, Modifier.weight(1f), !vm.busy) { vm.action("start") }
                            "Running" -> {
                                BigButton("توقف موقت", Icons.Filled.Pause, AppColors.Warning, Modifier.weight(1f), !vm.busy) { vm.action("pause") }
                                BigButton("تکمیل", Icons.Filled.CheckCircle, AppColors.Purple, Modifier.weight(1f), !vm.busy) { vm.action("complete") }
                            }
                            "Paused" -> BigButton("ادامه", Icons.Filled.PlayArrow, AppColors.Success, Modifier.weight(1f), !vm.busy) { vm.action("resume") }
                        }
                    }
                    Row(Modifier.fillMaxWidth().padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        BigButton("ثبت تولید", Icons.Filled.AddTask, AppColors.Brand, Modifier.weight(1f), !vm.busy) { reportDialog = true }
                    }
                }
                Row(Modifier.fillMaxWidth().padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (m.state == "Down" || m.state == "Alarm")
                        BigButton("پایان توقف", Icons.Filled.PlayArrow, AppColors.Success, Modifier.weight(1f), !vm.busy) { vm.endDowntime() }
                    else
                        BigButton("اعلام توقف", Icons.Filled.Warning, AppColors.Danger, Modifier.weight(1f), !vm.busy) { downtimeDialog = true }
                    BigButton("درخواست تعمیر", Icons.Filled.Build, AppColors.Muted, Modifier.weight(1f), true) { onMaintenance(m.id) }
                }
            }
        }
        item { Text("صف کار (${vm.queue.size.toDouble().fmt(0)})", style = MaterialTheme.typography.titleMedium) }
        items(vm.queue, key = { it.id }) { q ->
            val isSelected = q.id == op?.id
            Card(
                onClick = { vm.selected = q },
                shape = RoundedCornerShape(12.dp),
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
                modifier = if (isSelected) Modifier.border(2.dp, AppColors.Brand, RoundedCornerShape(12.dp)) else Modifier
            ) {
                Row(Modifier.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("${q.workOrder} · ${q.name}", fontWeight = FontWeight.Bold)
                        Text(q.item, style = MaterialTheme.typography.labelMedium, color = AppColors.Muted)
                    }
                    Column(horizontalAlignment = Alignment.End) {
                        Text(q.statusTitle, style = MaterialTheme.typography.labelMedium, color = if (q.isCurrent) AppColors.Success else AppColors.Muted)
                        Text("${q.goodQty.fmt(0)} / ${q.plannedQty.fmt(0)}", style = MaterialTheme.typography.labelSmall)
                    }
                }
            }
        }
    }

    if (reportDialog && op != null) ReportDialog("ثبت تولید — ${op.workOrder}", onDismiss = { reportDialog = false }) { g, s, c ->
        reportDialog = false
        vm.report(g, s, c)
    }
    if (downtimeDialog) DowntimeDialog(vm.reasons, onDismiss = { downtimeDialog = false }) { r, remarks ->
        downtimeDialog = false
        vm.downtime(r, remarks)
    }
}

@Composable
fun BigButton(text: String, icon: ImageVector, color: Color, modifier: Modifier = Modifier, enabled: Boolean = true, onClick: () -> Unit) {
    Button(
        onClick = onClick, enabled = enabled, modifier = modifier.height(56.dp), shape = RoundedCornerShape(14.dp),
        colors = ButtonDefaults.buttonColors(containerColor = color)
    ) {
        Icon(icon, null)
        Text(" $text", fontSize = 15.sp)
    }
}

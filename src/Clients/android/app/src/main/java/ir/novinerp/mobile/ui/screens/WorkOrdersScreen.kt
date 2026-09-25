package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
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
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.AppJson
import ir.novinerp.mobile.data.Perm
import ir.novinerp.mobile.data.ProductionReportRequest
import ir.novinerp.mobile.data.WorkOrder
import ir.novinerp.mobile.data.WorkOrderDetail
import ir.novinerp.mobile.data.WorkOrderOperation
import ir.novinerp.mobile.ui.components.Loading
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Jalali
import ir.novinerp.mobile.util.fmt
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay

fun woStatusColor(status: String) = when (status) {
    "InProgress" -> AppColors.Success
    "Released" -> AppColors.Info
    "OnHold" -> AppColors.Warning
    "Completed", "Closed" -> AppColors.Purple
    "Cancelled" -> AppColors.Danger
    else -> AppColors.Muted
}

// ======================= فهرست دستورهای کار =======================

class WorkOrdersViewModel(app: NovinApp) : BaseViewModel(app) {
    var items by mutableStateOf<List<WorkOrder>>(emptyList())
        private set
    var total by mutableStateOf(0)
        private set
    var status by mutableStateOf<String?>("active")
    var search by mutableStateOf("")
    private var searchJob: Job? = null

    init { load() }

    fun load() {
        searchJob?.cancel()
        searchJob = launchSafe {
            val res = api.workOrders(status, search.ifBlank { null })
            items = res.items
            total = res.total
        }
    }

    fun onSearch(text: String) {
        search = text
        searchJob?.cancel()
        searchJob = launchSafe(showBusy = false) {
            delay(400)
            val res = api.workOrders(status, text.ifBlank { null })
            items = res.items
            total = res.total
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun WorkOrdersScreen(onOpen: (String) -> Unit) {
    val app = NovinApp.of(LocalContext.current)
    val vm: WorkOrdersViewModel = viewModel { WorkOrdersViewModel(app) }
    val filters = listOf("active" to "فعال", null to "همه", "Planned" to "برنامه‌ریزی‌شده", "Released" to "آزادشده", "InProgress" to "در حال تولید",
        "OnHold" to "متوقف", "Completed" to "تکمیل‌شده")

    PullToRefreshBox(isRefreshing = vm.busy && vm.items.isNotEmpty(), onRefresh = { vm.load() }, modifier = Modifier.fillMaxSize()) {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item {
                OutlinedTextField(
                    vm.search, { vm.onSearch(it) }, leadingIcon = { Icon(Icons.Filled.Search, null) },
                    placeholder = { Text("جستجوی شماره یا کالا...") }, singleLine = true, modifier = Modifier.fillMaxWidth()
                )
                LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.padding(top = 8.dp)) {
                    items(filters) { (key, title) -> FilterChip(selected = vm.status == key, onClick = { vm.status = key; vm.load() }, label = { Text(title) }) }
                }
                MessageBar(vm.error, true)
                if (vm.busy && vm.items.isEmpty()) Loading()
                if (!vm.busy && vm.items.isEmpty()) Text("موردی یافت نشد.", color = AppColors.Muted, modifier = Modifier.padding(16.dp))
            }
            items(vm.items, key = { it.id }) { WorkOrderCard(it) { onOpen(it.id) } }
        }
    }
}

@Composable
fun WorkOrderCard(w: WorkOrder, onClick: () -> Unit) {
    Card(onClick = onClick, shape = RoundedCornerShape(14.dp), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)) {
        Column(Modifier.padding(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(w.number, style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
                Text(w.statusTitle, color = woStatusColor(w.status), fontWeight = FontWeight.Bold, style = MaterialTheme.typography.labelLarge)
            }
            Text("${w.itemCode} — ${w.itemName}", style = MaterialTheme.typography.bodyMedium)
            LinearProgressIndicator(
                progress = { (w.progressPercent / 100).toFloat().coerceIn(0f, 1f) },
                modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp), color = woStatusColor(w.status)
            )
            Row {
                Text("${w.goodQty.fmt(0)} از ${w.plannedQty.fmt(0)} (${w.progressPercent.fmt(0)}٪)", style = MaterialTheme.typography.labelMedium, modifier = Modifier.weight(1f))
                Text("سررسید: " + Jalali.dateTime(w.dueDate ?: w.plannedEnd).take(10), style = MaterialTheme.typography.labelMedium,
                    color = if (w.isLate) AppColors.Danger else AppColors.Muted)
            }
        }
    }
}

// ======================= جزئیات دستور کار =======================

class WorkOrderDetailViewModel(app: NovinApp, private val id: String) : BaseViewModel(app) {
    var detail by mutableStateOf<WorkOrderDetail?>(null)
        private set

    val canRelease get() = session.can(Perm.ProductionRelease)
    val canReport get() = session.can(Perm.ProductionReport)
    val canClose get() = session.can(Perm.ProductionClose)

    init { load() }

    fun load() = launchSafe { detail = api.workOrder(id) }

    fun action(action: String) = launchSafe {
        info = api.workOrderAction(id, action).message
        detail = api.workOrder(id)
    }

    fun report(op: WorkOrderOperation?, good: Double, scrap: Double, complete: Boolean) = launchSafe {
        val request = ProductionReportRequest(id, op?.id, good, scrap, machineId = op?.machineId, completeOperation = complete)
        val queued = AppJson.encodeToString(ProductionReportRequest.serializer(), request.copy(endTime = java.time.Instant.now().toString()))
        if (send("ثبت تولید ${good.fmt(0)} عدد — ${detail?.header?.number ?: ""}", "api/v1/production/report", queued) { key -> api.reportProduction(request, key) })
            detail = api.workOrder(id)
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun WorkOrderDetailScreen(id: String) {
    val app = NovinApp.of(LocalContext.current)
    val vm: WorkOrderDetailViewModel = viewModel(key = "wo-$id") { WorkOrderDetailViewModel(app, id) }
    var reportFor by remember { mutableStateOf<WorkOrderOperation?>(null) }
    var confirm by remember { mutableStateOf<Pair<String, String>?>(null) }
    val d = vm.detail

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        item { MessageBar(vm.error, true); MessageBar(vm.info, false) }
        if (d == null) {
            item { Loading() }
            return@LazyColumn
        }
        val h = d.header
        item {
            SectionCard {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(h.number, style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
                    Text(h.statusTitle, color = woStatusColor(h.status), fontWeight = FontWeight.Bold)
                }
                Text("${h.itemCode} — ${h.itemName}")
                h.salesOrderNumber?.let { Text("سفارش فروش: $it", style = MaterialTheme.typography.labelMedium, color = AppColors.Muted) }
                LinearProgressIndicator(progress = { (h.progressPercent / 100).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp))
                InfoRow("مقدار برنامه", h.plannedQty.fmt(0)); InfoRow("سالم", h.goodQty.fmt(0)); InfoRow("ضایعات", h.scrapQty.fmt(0))
                InfoRow("شروع برنامه", Jalali.dateTime(h.plannedStart)); InfoRow("پایان برنامه", Jalali.dateTime(h.plannedEnd))
                h.actualStart?.let { InfoRow("شروع واقعی", Jalali.dateTime(it)) }
                if (h.isLate) Text("⚠ این دستور کار تأخیر دارد.", color = AppColors.Danger, style = MaterialTheme.typography.labelMedium)

                val actions = buildList {
                    if (vm.canRelease && h.status in setOf("Draft", "Planned")) add("release" to "آزادسازی")
                    if (vm.canReport && h.status == "Released") add("start" to "شروع تولید")
                    if (vm.canReport && h.status == "InProgress") add("hold" to "توقف موقت")
                    if (vm.canReport && h.status == "OnHold") add("resume" to "ادامه")
                    if (vm.canReport && h.status == "InProgress") add("complete" to "تکمیل")
                    if (vm.canClose && h.status == "Completed") add("close" to "بستن")
                }
                if (actions.isNotEmpty()) FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 8.dp)) {
                    actions.forEach { (key, title) -> OutlinedButton(onClick = { confirm = key to title }, enabled = !vm.busy) { Text(title) } }
                }
            }
        }
        item {
            SectionCard(title = "عملیات (مسیر تولید)") {
                d.operations.forEachIndexed { i, op ->
                    if (i > 0) HorizontalDivider(Modifier.padding(vertical = 6.dp))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text("${op.sequence.toDouble().fmt(0)}. ${op.name}", fontWeight = FontWeight.Bold)
                            Text("${op.workCenter}${op.machine?.let { " / $it" } ?: ""} · ${op.statusTitle}", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
                            Text("سالم ${op.goodQty.fmt(0)} · ضایعات ${op.scrapQty.fmt(0)}", style = MaterialTheme.typography.labelSmall)
                        }
                        if (vm.canReport && h.status in setOf("Released", "InProgress") && op.status != "Completed")
                            TextButton(onClick = { reportFor = op }) { Text("ثبت تولید") }
                    }
                }
            }
        }
        if (d.materials.isNotEmpty()) item {
            SectionCard(title = "مواد مورد نیاز") {
                d.materials.forEach { m ->
                    Row(Modifier.padding(vertical = 3.dp)) {
                        Text("${m.itemCode} ${m.itemName}", Modifier.weight(1f), style = MaterialTheme.typography.bodySmall, maxLines = 1)
                        Text("${m.issuedQty.fmt(1)} / ${m.requiredQty.fmt(1)} ${m.uom ?: ""}", style = MaterialTheme.typography.labelMedium,
                            color = if (m.availableQty + m.issuedQty < m.requiredQty) AppColors.Danger else MaterialTheme.colorScheme.onSurface)
                    }
                }
            }
        }
        item {
            SectionCard(title = "بهای تمام‌شده") {
                InfoRow("مواد", d.cost.material.fmt(0)); InfoRow("دستمزد", d.cost.labor.fmt(0)); InfoRow("ماشین", d.cost.machine.fmt(0))
                InfoRow("سربار", d.cost.overhead.fmt(0)); InfoRow("جمع کل", d.cost.total.fmt(0)); InfoRow("بهای واحد", d.cost.unitCost.fmt(0))
            }
            Spacer(Modifier.height(16.dp))
        }
    }

    confirm?.let { (key, title) ->
        AlertDialog(
            onDismissRequest = { confirm = null },
            title = { Text(title) },
            text = { Text("آیا از «$title» دستور کار ${d?.header?.number ?: ""} اطمینان دارید؟") },
            confirmButton = { Button(onClick = { confirm = null; vm.action(key) }) { Text("تأیید") } },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("انصراف") } }
        )
    }
    reportFor?.let { op ->
        ReportDialog(title = "ثبت تولید — ${op.name}", onDismiss = { reportFor = null }) { good, scrap, complete ->
            reportFor = null
            vm.report(op, good, scrap, complete)
        }
    }
}

@Composable
fun InfoRow(label: String, value: String) {
    Row(Modifier.fillMaxWidth().padding(vertical = 2.dp)) {
        Text(label, Modifier.weight(1f), color = AppColors.Muted, style = MaterialTheme.typography.bodySmall)
        Text(value, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
    }
}

/** دیالوگ ثبت تولید سالم/ضایعات (مشترک بین جزئیات دستور کار و ترمینال). */
@Composable
fun ReportDialog(title: String, onDismiss: () -> Unit, onConfirm: (Double, Double, Boolean) -> Unit) {
    var good by remember { mutableStateOf("") }
    var scrap by remember { mutableStateOf("") }
    var complete by remember { mutableStateOf(false) }
    val g = good.toDoubleOrNull() ?: 0.0
    val s = scrap.toDoubleOrNull() ?: 0.0
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(title) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(good, { good = it }, label = { Text("تعداد سالم") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal), modifier = Modifier.fillMaxWidth())
                OutlinedTextField(scrap, { scrap = it }, label = { Text("تعداد ضایعات") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal), modifier = Modifier.fillMaxWidth())
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(complete, { complete = it }); Text("تکمیل عملیات")
                }
            }
        },
        confirmButton = { Button(onClick = { onConfirm(g, s, complete) }, enabled = g > 0 || s > 0 || complete) { Text("ثبت") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("انصراف") } }
    )
}

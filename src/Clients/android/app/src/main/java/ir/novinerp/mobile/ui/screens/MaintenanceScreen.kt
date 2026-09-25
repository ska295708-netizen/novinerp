package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.FilterChip
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.AppJson
import ir.novinerp.mobile.data.LookupItem
import ir.novinerp.mobile.data.MaintenanceRequest
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.SectionCard

/** ثبت درخواست تعمیر (اصلاحی/اضطراری) از کف کارگاه؛ دستور کار تعمیرات در سرور ایجاد می‌شود. */
class MaintenanceViewModel(app: NovinApp, machineId: String?) : BaseViewModel(app) {
    var machines by mutableStateOf<List<LookupItem>>(emptyList())
        private set
    var machine by mutableStateOf<LookupItem?>(null)
    var title by mutableStateOf("")
    var description by mutableStateOf("")
    var type by mutableStateOf("Corrective")
    var priority by mutableStateOf("High")
    var stopped by mutableStateOf(false)

    init {
        launchSafe {
            machines = api.machines().map { LookupItem(it.id, "${it.code} — ${it.name}") }
            machine = machines.firstOrNull { it.id == machineId }
        }
    }

    fun submit(onDone: () -> Unit) {
        val m = machine ?: run { error = "ماشین را انتخاب کنید."; return }
        if (title.isBlank()) { error = "شرح کوتاه خرابی را وارد کنید."; return }
        launchSafe {
            val request = MaintenanceRequest(m.id, title.trim(), description.ifBlank { null }, type, priority, stopped)
            send("درخواست تعمیر ${m.text}", "api/v1/maintenance/requests", AppJson.encodeToString(MaintenanceRequest.serializer(), request)) { key ->
                api.maintenanceRequest(request, key)
            }
            title = ""; description = ""; stopped = false
            onDone()
        }
    }
}

@Composable
fun MaintenanceScreen(machineId: String?) {
    val app = NovinApp.of(LocalContext.current)
    val vm: MaintenanceViewModel = viewModel(key = "mnt-${machineId ?: ""}") { MaintenanceViewModel(app, machineId) }
    val types = listOf("Corrective" to "اصلاحی", "Emergency" to "اضطراری", "Inspection" to "بازرسی", "Predictive" to "پیش‌بینانه")
    val priorities = listOf("Normal" to "عادی", "High" to "بالا", "Urgent" to "فوری", "Critical" to "بحرانی")

    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(12.dp)) {
        MessageBar(vm.error, true)
        MessageBar(vm.info, false)
        SectionCard(title = "درخواست تعمیر") {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                LookupDropdown("ماشین / تجهیز", vm.machines, vm.machine) { vm.machine = it }
                OutlinedTextField(vm.title, { vm.title = it }, label = { Text("شرح کوتاه خرابی") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(vm.description, { vm.description = it }, label = { Text("توضیحات") }, minLines = 3, modifier = Modifier.fillMaxWidth())
                Text("نوع", style = MaterialTheme.typography.labelLarge)
                LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(types) { (k, t) -> FilterChip(vm.type == k, { vm.type = k }, label = { Text(t) }) }
                }
                Text("اولویت", style = MaterialTheme.typography.labelLarge)
                LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(priorities) { (k, t) -> FilterChip(vm.priority == k, { vm.priority = k }, label = { Text(t) }) }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("ماشین متوقف است (ثبت خودکار توقف)", Modifier.weight(1f))
                    Switch(vm.stopped, { vm.stopped = it })
                }
                Button(onClick = { vm.submit {} }, enabled = !vm.busy, modifier = Modifier.fillMaxWidth()) { Text("ثبت درخواست") }
            }
        }
    }
}

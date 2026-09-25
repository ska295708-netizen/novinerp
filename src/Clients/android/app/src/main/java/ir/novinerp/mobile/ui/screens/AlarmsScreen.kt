package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.DoneAll
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.Alarm
import ir.novinerp.mobile.data.Perm
import ir.novinerp.mobile.ui.components.Loading
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Jalali
import ir.novinerp.mobile.util.fmt
import kotlinx.coroutines.launch

class AlarmsViewModel(app: NovinApp) : BaseViewModel(app) {
    var alarms by mutableStateOf<List<Alarm>>(emptyList())
        private set
    var activeOnly by mutableStateOf(true)
    val canAck get() = session.can(Perm.AckAlarms)

    init {
        load()
        every(30_000) { alarms = api.alarms(activeOnly) }
        viewModelScope.launch {
            app.live.alarms.collect { a -> alarms = listOf(a) + alarms.filter { it.id != a.id } }
        }
    }

    fun load() = launchSafe { alarms = api.alarms(activeOnly) }

    fun ack(a: Alarm) = launchSafe {
        api.ackAlarm(a.id)
        alarms = api.alarms(activeOnly)
    }

    fun ackAll() = launchSafe {
        info = api.ackAll().message
        alarms = api.alarms(activeOnly)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AlarmsScreen() {
    val app = NovinApp.of(LocalContext.current)
    val vm: AlarmsViewModel = viewModel { AlarmsViewModel(app) }

    PullToRefreshBox(isRefreshing = vm.busy && vm.alarms.isNotEmpty(), onRefresh = { vm.load() }, modifier = Modifier.fillMaxSize()) {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    FilterChip(vm.activeOnly, { vm.activeOnly = true; vm.load() }, label = { Text("فعال") })
                    FilterChip(!vm.activeOnly, { vm.activeOnly = false; vm.load() }, label = { Text("تاریخچه") })
                    Box(Modifier.weight(1f))
                    if (vm.canAck && vm.alarms.any { it.acknowledgedAt == null })
                        OutlinedButton(onClick = { vm.ackAll() }) { Icon(Icons.Filled.DoneAll, null); Text(" تأیید همه") }
                }
                MessageBar(vm.error, true)
                MessageBar(vm.info, false)
                if (vm.busy && vm.alarms.isEmpty()) Loading()
                if (!vm.busy && vm.alarms.isEmpty()) Text("✓ آلارم فعالی وجود ندارد.", color = AppColors.Success, modifier = Modifier.padding(16.dp))
            }
            items(vm.alarms, key = { it.id }) { a -> AlarmCard(a, vm.canAck && a.acknowledgedAt == null) { vm.ack(a) } }
        }
    }
}

@Composable
private fun AlarmCard(a: Alarm, canAck: Boolean, onAck: () -> Unit) {
    val color = AppColors.severity(a.severity)
    Card(shape = RoundedCornerShape(12.dp), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)) {
        Row(Modifier.height(androidx.compose.foundation.layout.IntrinsicSize.Min)) {
            Box(Modifier.width(6.dp).fillMaxHeight().background(color))
            Column(Modifier.padding(12.dp).weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(a.severityTitle, color = color, fontWeight = FontWeight.Bold, style = MaterialTheme.typography.labelLarge)
                    Text(" · ${a.machine ?: "سیستم"}", style = MaterialTheme.typography.labelLarge, modifier = Modifier.weight(1f))
                    Text(Jalali.dateTime(a.raisedAt), style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
                }
                Text(a.message, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(vertical = 4.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    val status = when {
                        a.clearedAt != null -> "رفع‌شده " + Jalali.time(a.clearedAt)
                        a.acknowledgedAt != null -> "تأییدشده توسط ${a.acknowledgedBy ?: ""}"
                        else -> "تأییدنشده"
                    }
                    Text(
                        (a.tag?.let { "$it = ${a.value?.fmt(2) ?: "-"} · " } ?: "") + status,
                        style = MaterialTheme.typography.labelSmall, color = AppColors.Muted, modifier = Modifier.weight(1f)
                    )
                    if (canAck) TextButton(onClick = onAck) { Text("تأیید") }
                }
            }
        }
    }
}

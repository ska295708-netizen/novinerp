package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.Dashboard
import ir.novinerp.mobile.data.MachineStatus
import ir.novinerp.mobile.ui.components.BarChart
import ir.novinerp.mobile.ui.components.Dot
import ir.novinerp.mobile.ui.components.Gauge
import ir.novinerp.mobile.ui.components.KpiCard
import ir.novinerp.mobile.ui.components.Loading
import ir.novinerp.mobile.ui.components.MachineRow
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Jalali
import ir.novinerp.mobile.util.fmt
import kotlinx.coroutines.launch

/** اعمال مقادیر لحظه‌ای تله‌متری روی وضعیت ماشین‌ها. */
fun List<MachineStatus>.withTelemetry(values: Map<String, Double?>): List<MachineStatus> = map { m ->
    if (m.tags.none { it.tagId in values }) m
    else m.copy(tags = m.tags.map { t -> if (t.tagId in values) t.copy(value = values[t.tagId]) else t })
}

class DashboardViewModel(app: NovinApp) : BaseViewModel(app) {
    var data by mutableStateOf<Dashboard?>(null)
        private set

    init {
        load()
        every(20_000) { data = api.dashboard() }
        viewModelScope.launch {
            app.live.telemetry.collect { batch ->
                val current = data ?: return@collect
                data = current.copy(machines = current.machines.withTelemetry(batch.associate { it.tagId to it.value }))
            }
        }
        viewModelScope.launch {
            app.live.machineState.collect { s ->
                val current = data ?: return@collect
                data = current.copy(machines = current.machines.map {
                    if (it.id == s.machineId) it.copy(state = s.state, stateTitle = s.stateTitle, totalCount = s.totalCount) else it
                })
            }
        }
    }

    fun load() = launchSafe { data = api.dashboard() }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DashboardScreen(onMachine: (String) -> Unit, onAlarms: () -> Unit) {
    val app = NovinApp.of(LocalContext.current)
    val vm: DashboardViewModel = viewModel { DashboardViewModel(app) }
    val d = vm.data

    PullToRefreshBox(isRefreshing = vm.busy && d != null, onRefresh = { vm.load() }, modifier = Modifier.fillMaxSize()) {
        LazyColumn(Modifier.fillMaxSize().padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            item {
                Spacer(Modifier.height(4.dp))
                Text(Jalali.today(), style = MaterialTheme.typography.labelMedium, color = AppColors.Muted)
                MessageBar(vm.error, true)
            }
            if (d == null) {
                if (vm.busy) item { Loading() }
                return@LazyColumn
            }
            // شاخص‌های کلیدی در دو ستون
            items(d.kpis.chunked(2)) { pair ->
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    pair.forEach { KpiCard(it, Modifier.weight(1f)) }
                    if (pair.size == 1) Spacer(Modifier.weight(1f))
                }
            }
            item {
                SectionCard(title = "OEE کارخانه (امروز)") {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Gauge(d.plantOee.oee, "OEE")
                        Spacer(Modifier.width(12.dp))
                        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            Factor("دسترس‌پذیری", d.plantOee.availability, AppColors.Info)
                            Factor("عملکرد", d.plantOee.performance, AppColors.Purple)
                            Factor("کیفیت", d.plantOee.quality, AppColors.Success)
                        }
                    }
                }
            }
            if (d.activeAlarms.isNotEmpty()) item {
                SectionCard(title = "آلارم‌های فعال (${d.activeAlarms.size.toDouble().fmt(0)})") {
                    d.activeAlarms.take(4).forEach { a ->
                        Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                            Dot(AppColors.severity(a.severity))
                            Spacer(Modifier.width(8.dp))
                            Text("${a.machine ?: ""} — ${a.message}", Modifier.weight(1f), style = MaterialTheme.typography.bodySmall, maxLines = 2)
                        }
                    }
                    androidx.compose.material3.TextButton(onClick = onAlarms) { Text("مشاهده همه آلارم‌ها") }
                }
            }
            item {
                SectionCard(title = "روند تولید ۱۴ روز اخیر") {
                    BarChart(d.productionTrend.map { it.label }, d.productionTrend.map { it.value }, d.productionTrend.map { it.value2 ?: 0.0 })
                    Row(horizontalArrangement = Arrangement.spacedBy(16.dp), modifier = Modifier.padding(top = 6.dp)) {
                        Legend("سالم", AppColors.Success); Legend("ضایعات", AppColors.Danger)
                    }
                }
            }
            if (d.downtimePareto.isNotEmpty()) item {
                SectionCard(title = "پارتو علل توقف (دقیقه)") {
                    val max = d.downtimePareto.maxOf { it.value }.coerceAtLeast(1.0)
                    d.downtimePareto.take(6).forEach { p ->
                        Column(Modifier.padding(vertical = 4.dp)) {
                            Row { Text(p.label, Modifier.weight(1f), style = MaterialTheme.typography.bodySmall); Text(p.value.fmt(0), fontWeight = FontWeight.Bold) }
                            LinearProgressIndicator(progress = { (p.value / max).toFloat() }, modifier = Modifier.fillMaxWidth(), color = AppColors.Warning)
                        }
                    }
                }
            }
            item { Text("وضعیت ماشین‌آلات", style = MaterialTheme.typography.titleMedium, modifier = Modifier.padding(top = 4.dp)) }
            items(d.machines, key = { it.id }) { m -> MachineRow(m) { onMachine(m.id) } }
            item { Spacer(Modifier.height(16.dp)) }
        }
    }
}

@Composable
private fun Factor(title: String, value: Double, color: Color) {
    Column {
        Row { Text(title, Modifier.weight(1f), style = MaterialTheme.typography.bodySmall); Text(value.fmt(1) + "٪", fontWeight = FontWeight.Bold, color = color) }
        LinearProgressIndicator(progress = { (value / 100).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth(), color = color)
    }
}

@Composable
fun Legend(title: String, color: Color) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Dot(color); Spacer(Modifier.size(4.dp)); Text(title, style = MaterialTheme.typography.labelSmall)
    }
}

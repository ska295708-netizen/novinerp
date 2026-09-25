package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material.icons.filled.Assessment
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.LookupItem
import ir.novinerp.mobile.data.ReportColumn
import ir.novinerp.mobile.data.ReportDefinition
import ir.novinerp.mobile.data.ReportResult
import ir.novinerp.mobile.data.ReportRunRequest
import ir.novinerp.mobile.ui.components.Loading
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Jalali
import ir.novinerp.mobile.util.fmt
import ir.novinerp.mobile.util.toLatinDigits
import ir.novinerp.mobile.util.toPersianDigits
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.doubleOrNull

// ======================= فهرست گزارش‌ها =======================

class ReportsViewModel(app: NovinApp) : BaseViewModel(app) {
    var reports by mutableStateOf<List<ReportDefinition>>(emptyList())
        private set

    init { launchSafe { reports = api.reports() } }
}

@Composable
fun ReportsScreen(onOpen: (String) -> Unit) {
    val app = NovinApp.of(LocalContext.current)
    val vm: ReportsViewModel = viewModel { ReportsViewModel(app) }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        item { MessageBar(vm.error, true); if (vm.busy) Loading() }
        vm.reports.groupBy { it.category }.forEach { (category, list) ->
            item { Text(category, style = MaterialTheme.typography.titleMedium, modifier = Modifier.padding(top = 8.dp)) }
            items(list, key = { it.key }) { r ->
                Card(onClick = { onOpen(r.key) }, shape = RoundedCornerShape(12.dp), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)) {
                    Row(Modifier.padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Filled.Assessment, null, tint = AppColors.Brand)
                        Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                            Text(r.title, fontWeight = FontWeight.Bold)
                            r.description?.let { Text(it, style = MaterialTheme.typography.labelSmall, color = AppColors.Muted, maxLines = 2) }
                        }
                        Icon(Icons.AutoMirrored.Filled.KeyboardArrowRight, null, tint = AppColors.Muted)
                    }
                }
            }
        }
    }
}

// ======================= اجرای گزارش =======================

class ReportRunViewModel(app: NovinApp, private val key: String) : BaseViewModel(app) {
    var definition by mutableStateOf<ReportDefinition?>(null)
        private set
    var result by mutableStateOf<ReportResult?>(null)
        private set
    val values = mutableStateMapOf<String, String>()
    val lookups = mutableStateMapOf<String, List<LookupItem>>()

    init {
        launchSafe {
            val def = api.reports().first { it.key == key }
            definition = def
            val today = Jalali.todayLocal()
            def.parameters.forEach { p ->
                values[p.name] = p.defaultValue ?: when (p.name) {
                    "from" -> Jalali.isoShamsi(today.minusDays(30))
                    "to" -> Jalali.isoShamsi(today)
                    else -> ""
                }
                if (p.type.startsWith("lookup:")) lookups[p.name] = runCatching { api.lookup(p.type.removePrefix("lookup:")) }.getOrDefault(emptyList())
            }
            execute()
        }
    }

    fun execute() = launchSafe {
        result = api.runReport(ReportRunRequest(key, values.mapValues { it.value.toLatinDigits().ifBlank { null } }))
    }
}

@Composable
fun ReportRunScreen(key: String) {
    val app = NovinApp.of(LocalContext.current)
    val vm: ReportRunViewModel = viewModel(key = "report-$key") { ReportRunViewModel(app, key) }
    val def = vm.definition
    val res = vm.result

    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        MessageBar(vm.error, true)
        if (def == null) { Loading(); return@Column }
        if (def.parameters.isNotEmpty()) SectionCard(title = "پارامترها") {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                def.parameters.forEach { p ->
                    if (p.type.startsWith("lookup:")) {
                        val options = listOf(LookupItem("", "همه")) + (vm.lookups[p.name] ?: emptyList())
                        LookupDropdown(p.title, options, options.firstOrNull { it.id == vm.values[p.name] } ?: options.first()) { vm.values[p.name] = it.id }
                    } else {
                        OutlinedTextField(
                            value = vm.values[p.name] ?: "", onValueChange = { vm.values[p.name] = it }, singleLine = true,
                            label = { Text(p.title) }, placeholder = { if (p.type == "date") Text("1405/01/01") },
                            modifier = Modifier.fillMaxWidth()
                        )
                    }
                }
                Button(onClick = { vm.execute() }, enabled = !vm.busy, modifier = Modifier.fillMaxWidth()) { Text("اجرای گزارش") }
            }
        }
        if (vm.busy) Loading()
        res?.let { r ->
            r.summary?.takeIf { it.isNotEmpty() }?.let { s ->
                SectionCard(title = "خلاصه") { s.forEach { (k, v) -> InfoRow(k, v.toPersianDigits()) } }
            }
            SectionCard(title = "${r.title} (${r.rows.size.toDouble().fmt(0)} ردیف)") {
                ReportTable(r.columns, r.rows.take(500))
                if (r.rows.size > 500) Text("۵۰۰ ردیف اول نمایش داده شده است؛ برای مشاهده کامل از خروجی Excel نسخه وب استفاده کنید.",
                    style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
            }
        }
    }
}

@Composable
private fun ReportTable(columns: List<ReportColumn>, rows: List<Map<String, JsonElement>>) {
    val widths = columns.map { c -> if (c.type in setOf("number", "percent", "money", "bool")) 96.dp else 140.dp }
    Column(Modifier.horizontalScroll(rememberScrollState())) {
        Row(Modifier.border(1.dp, MaterialTheme.colorScheme.surfaceVariant)) {
            columns.forEachIndexed { i, c ->
                Text(c.title, Modifier.width(widths[i]).padding(6.dp), fontWeight = FontWeight.Bold, style = MaterialTheme.typography.labelMedium)
            }
        }
        rows.forEach { row ->
            Row(Modifier.border(0.5.dp, MaterialTheme.colorScheme.surfaceVariant)) {
                columns.forEachIndexed { i, c ->
                    Text(cell(row[c.key], c), Modifier.width(widths[i]).padding(6.dp), style = MaterialTheme.typography.bodySmall,
                        maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
        }
        val sums = columns.map { c -> if (c.sum) rows.sumOf { (it[c.key] as? JsonPrimitive)?.doubleOrNull ?: 0.0 } else null }
        if (sums.any { it != null }) Row {
            columns.forEachIndexed { i, _ ->
                Text(sums[i]?.fmt(2) ?: if (i == 0) "جمع" else "", Modifier.width(widths[i]).padding(6.dp), fontWeight = FontWeight.Bold,
                    style = MaterialTheme.typography.labelMedium)
            }
        }
    }
}

private fun cell(v: JsonElement?, c: ReportColumn): String {
    if (v == null || v is JsonNull) return ""
    val p = v as? JsonPrimitive ?: return v.toString()
    if (!p.isString) {
        p.booleanOrNull?.let { return if (it) "✓" else "✗" }
        p.doubleOrNull?.let { d -> return if (c.type == "percent") d.fmt(1) + "٪" else d.fmt(if (c.type == "money") 0 else 2) }
    }
    val s = p.content
    // تاریخ‌های ISO سرور به شمسی تبدیل می‌شوند
    return when {
        Regex("""^\d{4}-\d{2}-\d{2}T""").containsMatchIn(s) -> Jalali.dateTime(s)
        Regex("""^\d{4}-\d{2}-\d{2}$""").matches(s) -> runCatching { Jalali.date(java.time.LocalDate.parse(s)) }.getOrDefault(s)
        else -> s.toPersianDigits()
    }
}

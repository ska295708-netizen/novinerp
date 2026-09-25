package ir.novinerp.mobile.ui.components

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import ir.novinerp.mobile.data.Kpi
import ir.novinerp.mobile.data.MachineStatus
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.fmt

@Composable
fun SectionCard(modifier: Modifier = Modifier, title: String? = null, content: @Composable () -> Unit) {
    Card(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        elevation = CardDefaults.cardElevation(defaultElevation = 1.dp)
    ) {
        Column(Modifier.padding(16.dp)) {
            if (title != null) {
                Text(title, style = MaterialTheme.typography.titleMedium)
                Spacer(Modifier.height(10.dp))
            }
            content()
        }
    }
}

@Composable
fun KpiCard(kpi: Kpi, modifier: Modifier = Modifier) {
    val accent = when (kpi.color) {
        "success" -> AppColors.Success; "error" -> AppColors.Danger; "warning" -> AppColors.Warning
        "info" -> AppColors.Info; "secondary" -> AppColors.Purple; else -> AppColors.Brand
    }
    Card(modifier = modifier, shape = RoundedCornerShape(16.dp), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)) {
        Row {
            Box(Modifier.width(5.dp).height(92.dp).background(accent))
            Column(Modifier.padding(12.dp)) {
                Text(kpi.title, style = MaterialTheme.typography.labelMedium, color = AppColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Row(verticalAlignment = Alignment.Bottom) {
                    Text(kpi.value.fmt(1), fontSize = 24.sp, fontWeight = FontWeight.Bold, color = accent)
                    Spacer(Modifier.width(4.dp))
                    Text(kpi.unit ?: "", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted, modifier = Modifier.padding(bottom = 4.dp))
                }
                val foot = kpi.change?.let { (if (it >= 0) "▲ " else "▼ ") + kotlin.math.abs(it).fmt(1) + " نسبت به دیروز" }
                    ?: kpi.target?.let { "هدف: " + it.fmt(1) } ?: ""
                Text(foot, style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
            }
        }
    }
}

@Composable
fun StateBadge(state: String, title: String) {
    Box(
        Modifier.clip(RoundedCornerShape(12.dp)).background(AppColors.state(state)).padding(horizontal = 10.dp, vertical = 3.dp)
    ) { Text(title, color = Color.White, style = MaterialTheme.typography.labelMedium) }
}

@Composable
fun MachineRow(m: MachineStatus, onClick: (() -> Unit)? = null) {
    Card(
        onClick = { onClick?.invoke() },
        modifier = Modifier.fillMaxWidth().padding(vertical = 5.dp),
        shape = RoundedCornerShape(16.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)
    ) {
        Column {
            Box(Modifier.fillMaxWidth().height(5.dp).background(AppColors.state(m.state)))
            Column(Modifier.padding(14.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(m.name, style = MaterialTheme.typography.titleMedium)
                        Text("${m.code} · ${m.workCenter ?: ""}", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
                    }
                    StateBadge(m.state, m.stateTitle)
                }
                Spacer(Modifier.height(8.dp))
                Text(m.currentWorkOrder?.let { "$it — ${m.currentItem}" } ?: "بدون دستور کار فعال", style = MaterialTheme.typography.bodySmall)
                if (m.currentProgress != null) {
                    LinearProgressIndicator(progress = { (m.currentProgress / 100).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth().padding(top = 6.dp))
                }
                Row(Modifier.fillMaxWidth().padding(top = 10.dp), horizontalArrangement = Arrangement.SpaceBetween) {
                    Metric("OEE", m.oee, AppColors.oee(m.oee))
                    Metric("دسترسی", m.availability)
                    Metric("عملکرد", m.performance)
                    Metric("کیفیت", m.quality)
                }
                val tags = m.tags.filter { it.purpose in setOf("Temperature", "Pressure", "Vibration", "Power") }
                if (tags.isNotEmpty()) {
                    Text(
                        tags.joinToString("   ") { "${it.displayName ?: it.name}: ${(it.value ?: 0.0).fmt(1)} ${it.unit ?: ""}" },
                        style = MaterialTheme.typography.labelSmall, color = AppColors.Muted, modifier = Modifier.padding(top = 8.dp)
                    )
                }
            }
        }
    }
}

@Composable
private fun Metric(title: String, value: Double, color: Color = MaterialTheme.colorScheme.onSurface) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Text(value.fmt(1) + "٪", fontWeight = FontWeight.Bold, color = color)
        Text(title, style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
    }
}

/** نمودار دایره‌ای شاخص (Gauge) رسم‌شده با Canvas. */
@Composable
fun Gauge(value: Double, label: String, modifier: Modifier = Modifier.size(140.dp), color: Color = AppColors.oee(value)) {
    val track = MaterialTheme.colorScheme.surfaceVariant
    Box(modifier, contentAlignment = Alignment.Center) {
        Canvas(Modifier.fillMaxSize().padding(8.dp)) {
            val stroke = Stroke(width = size.minDimension * 0.11f, cap = StrokeCap.Round)
            val arcSize = Size(size.minDimension - stroke.width, size.minDimension - stroke.width)
            val topLeft = Offset((size.width - arcSize.width) / 2, (size.height - arcSize.height) / 2)
            drawArc(track, 135f, 270f, false, topLeft, arcSize, style = stroke)
            drawArc(color, 135f, (270f * (value / 100).coerceIn(0.0, 1.0)).toFloat(), false, topLeft, arcSize, style = stroke)
        }
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(value.fmt(1) + "٪", fontSize = 22.sp, fontWeight = FontWeight.Bold, color = color)
            Text(label, style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
        }
    }
}

/** نمودار ستونی ساده (مثلاً روند تولید) با Canvas. */
@Composable
fun BarChart(labels: List<String>, values: List<Double>, secondary: List<Double>? = null, modifier: Modifier = Modifier.fillMaxWidth().height(180.dp)) {
    val max = (values + (secondary ?: emptyList())).maxOrNull()?.takeIf { it > 0 } ?: 1.0
    Column(modifier) {
        Canvas(Modifier.fillMaxWidth().weight(1f)) {
            val n = values.size.coerceAtLeast(1)
            val slot = size.width / n
            val barW = slot * if (secondary != null) 0.32f else 0.6f
            values.forEachIndexed { i, v ->
                val h = (v / max * size.height).toFloat()
                // محور افقی راست‌به‌چپ: جدیدترین مقدار سمت چپ
                val x = size.width - (i + 1) * slot + slot * 0.15f
                drawRoundRect(AppColors.Success, Offset(x, size.height - h), Size(barW, h), androidx.compose.ui.geometry.CornerRadius(6f, 6f))
                secondary?.getOrNull(i)?.let { s ->
                    val h2 = (s / max * size.height).toFloat()
                    drawRoundRect(AppColors.Danger, Offset(x + barW + 2f, size.height - h2), Size(barW, h2), androidx.compose.ui.geometry.CornerRadius(6f, 6f))
                }
            }
        }
        Row(Modifier.fillMaxWidth()) {
            labels.forEach { Text(it, modifier = Modifier.weight(1f), fontSize = 8.sp, textAlign = TextAlign.Center, color = AppColors.Muted, maxLines = 1) }
        }
    }
}

@Composable
fun Loading() {
    Box(Modifier.fillMaxWidth().padding(32.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
}

@Composable
fun MessageBar(message: String?, isError: Boolean) {
    if (message.isNullOrBlank()) return
    Box(
        Modifier.fillMaxWidth().padding(vertical = 6.dp).clip(RoundedCornerShape(12.dp))
            .background((if (isError) AppColors.Danger else AppColors.Success).copy(alpha = 0.12f)).padding(12.dp)
    ) { Text(message, color = if (isError) AppColors.Danger else AppColors.Success, style = MaterialTheme.typography.bodyMedium) }
}

@Composable
fun Dot(color: Color) = Box(Modifier.size(10.dp).clip(CircleShape).background(color))

/** نمودار خطی ساده برای تاریخچه تگ‌ها. */
@Composable
fun LineChart(values: List<Double>, modifier: Modifier = Modifier.fillMaxWidth().height(160.dp), color: Color = AppColors.Brand, min: Double? = null, max: Double? = null) {
    if (values.size < 2) {
        Box(modifier, contentAlignment = Alignment.Center) { Text("داده‌ای برای نمایش وجود ندارد", color = AppColors.Muted) }
        return
    }
    val lo = min ?: values.min()
    val hi = (max ?: values.max()).let { if (it <= lo) lo + 1 else it }
    val grid = MaterialTheme.colorScheme.surfaceVariant
    Column(modifier) {
        Row {
            Text(hi.fmt(1), style = MaterialTheme.typography.labelSmall, color = AppColors.Muted, modifier = Modifier.weight(1f))
            Text("آخرین: " + values.last().fmt(2), style = MaterialTheme.typography.labelSmall, fontWeight = FontWeight.Bold, color = color)
        }
        Canvas(Modifier.fillMaxWidth().weight(1f).padding(vertical = 4.dp)) {
            for (i in 0..4) {
                val y = size.height * i / 4
                drawLine(grid, Offset(0f, y), Offset(size.width, y), strokeWidth = 1f)
            }
            val path = androidx.compose.ui.graphics.Path()
            values.forEachIndexed { i, v ->
                // زمان از راست به چپ جلو می‌رود (جدیدترین سمت چپ)
                val x = size.width - size.width * i / (values.size - 1)
                val y = (size.height - (v - lo) / (hi - lo) * size.height).toFloat()
                if (i == 0) path.moveTo(x, y) else path.lineTo(x, y)
            }
            drawPath(path, color, style = Stroke(width = 4f, cap = StrokeCap.Round))
        }
        Text(lo.fmt(1), style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
    }
}

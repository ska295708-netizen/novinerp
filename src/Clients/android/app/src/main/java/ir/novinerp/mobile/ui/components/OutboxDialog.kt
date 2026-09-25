package ir.novinerp.mobile.ui.components

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import ir.novinerp.mobile.data.Outbox
import ir.novinerp.mobile.data.OutboxItem
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Jalali
import ir.novinerp.mobile.util.fmt
import kotlinx.coroutines.launch

/** مدیریت صف ارسال آفلاین: وضعیت هر مورد، ارسال فوری، تلاش مجدد و حذف موارد ردشده. */
@Composable
fun OutboxDialog(outbox: Outbox, items: List<OutboxItem>, onDismiss: () -> Unit) {
    val scope = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("صف ارسال (${items.size.toDouble().fmt(0)})") },
        text = {
            Column {
                if (items.isEmpty()) Text("همه رویدادها ارسال شده‌اند.", color = AppColors.Success)
                message?.let { Text(it, style = MaterialTheme.typography.labelMedium, color = AppColors.Info) }
                LazyColumn(Modifier.heightIn(max = 420.dp)) {
                    items(items, key = { it.id }) { item ->
                        Column(Modifier.fillMaxWidth().padding(vertical = 6.dp)) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Dot(if (item.failed) AppColors.Danger else AppColors.Warning)
                                Text("  " + item.title, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
                            }
                            Text(Jalali.dateTime(item.createdAt), style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
                            Text(
                                if (item.failed) "رد شد توسط سرور: ${item.error ?: ""}" else "در انتظار ارسال" + (item.error?.let { " — $it" } ?: ""),
                                style = MaterialTheme.typography.labelSmall, color = if (item.failed) AppColors.Danger else AppColors.Muted
                            )
                            if (item.failed) TextButton(onClick = { scope.launch { outbox.store.remove(item.id) } }) {
                                Text("حذف این مورد", color = AppColors.Danger)
                            }
                            HorizontalDivider(Modifier.padding(top = 6.dp))
                        }
                    }
                }
            }
        },
        confirmButton = {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (items.any { it.failed }) TextButton(onClick = { scope.launch { outbox.store.retryFailed() } }) { Text("تلاش مجدد رد‌شده‌ها") }
                Button(enabled = !busy && items.any { !it.failed }, onClick = {
                    scope.launch {
                        busy = true
                        val sent = runCatching { outbox.flush() }.getOrDefault(0)
                        message = if (sent > 0) "${sent.toDouble().fmt(0)} مورد ارسال شد." else "ارسال ممکن نشد؛ اتصال شبکه را بررسی کنید."
                        busy = false
                    }
                }) { Text("ارسال اکنون") }
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("بستن") } }
    )
}

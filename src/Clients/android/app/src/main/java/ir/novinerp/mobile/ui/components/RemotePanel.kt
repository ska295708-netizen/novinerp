package ir.novinerp.mobile.ui.components

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.FlashOn
import androidx.compose.material.icons.automirrored.filled.List
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Report
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import ir.novinerp.mobile.data.RemoteCommand
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Biometric
import ir.novinerp.mobile.util.fmt
import kotlinx.coroutines.launch

fun commandIcon(kind: String): ImageVector = when (kind) {
    "Start" -> Icons.Filled.PlayArrow
    "Stop" -> Icons.Filled.Stop
    "EmergencyStop" -> Icons.Filled.Report
    "ResetFault" -> Icons.Filled.Refresh
    "LoadRecipe" -> Icons.AutoMirrored.Filled.List
    "Pulse" -> Icons.Filled.FlashOn
    "WriteTag" -> Icons.Filled.Edit
    else -> Icons.Filled.Build
}

fun commandColor(kind: String): Color = when (kind) {
    "Start" -> AppColors.Success
    "Stop" -> AppColors.Warning
    "EmergencyStop" -> AppColors.Danger
    "ResetFault" -> AppColors.Info
    else -> AppColors.Brand
}

/**
 * پنل فرمان‌های کنترل از راه دور: نمایش فرمان‌ها، دریافت مقدار/دلیل،
 * تأیید بیومتریک و ارسال به سرور (با رعایت اینترلاک و محدوده مجاز).
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun RemoteCommandsPanel(commands: List<RemoteCommand>, enabled: Boolean, canRun: (RemoteCommand) -> Boolean, onExecute: (RemoteCommand, String?, String?) -> Unit) {
    var selected by remember { mutableStateOf<RemoteCommand?>(null) }
    if (commands.isEmpty()) {
        Text("فرمانی برای این ماشین تعریف نشده است.", color = AppColors.Muted, style = MaterialTheme.typography.bodySmall)
        return
    }
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        commands.forEach { c ->
            Button(
                onClick = { selected = c },
                enabled = enabled && canRun(c) && (c.interlockOk || c.kind == "EmergencyStop"),
                colors = ButtonDefaults.buttonColors(containerColor = commandColor(c.kind))
            ) {
                Icon(commandIcon(c.kind), null, Modifier.size(18.dp))
                Text(" " + c.name)
            }
        }
    }
    commands.filter { !it.interlockOk && it.interlockMessage != null }.distinctBy { it.interlockMessage }.forEach {
        Text("⛔ " + it.interlockMessage, color = AppColors.Danger, style = MaterialTheme.typography.labelSmall, modifier = Modifier.padding(top = 6.dp))
    }
    selected?.let { cmd -> CommandDialog(cmd, onDismiss = { selected = null }, onConfirm = { v, r -> selected = null; onExecute(cmd, v, r) }) }
}

@Composable
private fun CommandDialog(cmd: RemoteCommand, onDismiss: () -> Unit, onConfirm: (String?, String?) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val needsValue = cmd.kind == "WriteTag"
    var value by remember { mutableStateOf(cmd.defaultValue ?: "") }
    var reason by remember { mutableStateOf("") }
    val numeric = value.toDoubleOrNull()
    val outOfRange = needsValue && (numeric == null || (cmd.minValue != null && numeric < cmd.minValue) || (cmd.maxValue != null && numeric > cmd.maxValue))

    AlertDialog(
        onDismissRequest = onDismiss,
        icon = { Icon(commandIcon(cmd.kind), null, tint = commandColor(cmd.kind)) },
        title = { Text(cmd.name) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("دستگاه: ${cmd.device}" + (cmd.tag?.let { " — تگ: $it" } ?: ""), style = MaterialTheme.typography.bodySmall)
                if (needsValue) {
                    OutlinedTextField(
                        value = value, onValueChange = { value = it }, label = { Text("مقدار جدید") }, singleLine = true,
                        isError = outOfRange,
                        supportingText = {
                            if (cmd.minValue != null || cmd.maxValue != null)
                                Text("محدوده مجاز: ${cmd.minValue?.fmt(1) ?: "-"} تا ${cmd.maxValue?.fmt(1) ?: "-"}")
                        },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                        modifier = Modifier.fillMaxWidth()
                    )
                }
                OutlinedTextField(value = reason, onValueChange = { reason = it }, label = { Text("دلیل / توضیح") }, modifier = Modifier.fillMaxWidth())
                if (cmd.requiresApproval) Text("این فرمان پس از تأیید نفر دوم (Four-Eyes) اجرا می‌شود.", color = AppColors.Warning, style = MaterialTheme.typography.labelSmall)
                if (cmd.kind == "EmergencyStop") Text("هشدار: ماشین فوراً متوقف می‌شود.", color = AppColors.Danger, style = MaterialTheme.typography.labelMedium)
            }
        },
        confirmButton = {
            Button(
                enabled = !outOfRange,
                colors = ButtonDefaults.buttonColors(containerColor = commandColor(cmd.kind)),
                onClick = {
                    scope.launch {
                        val ok = if (cmd.requiresConfirmation || cmd.kind == "EmergencyStop" || needsValue)
                            Biometric.confirm(context, "تأیید فرمان", cmd.name) else true
                        if (ok) onConfirm(if (needsValue) value else cmd.defaultValue, reason.ifBlank { null })
                    }
                }
            ) { Text("اجرا") }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("انصراف") } }
    )
}

package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Tab
import androidx.compose.material3.TabRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.CommandExecution
import ir.novinerp.mobile.data.ExecuteCommandRequest
import ir.novinerp.mobile.data.Perm
import ir.novinerp.mobile.data.RemoteCommand
import ir.novinerp.mobile.ui.components.Loading
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.RemoteCommandsPanel
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.Biometric
import ir.novinerp.mobile.util.Jalali
import kotlinx.coroutines.launch

/** مرکز کنترل از راه دور: فرمان‌ها به تفکیک ماشین، کارتابل تأیید دو‌نفره و گزارش ممیزی فرمان‌ها. */
class RemoteViewModel(app: NovinApp) : BaseViewModel(app) {
    var commands by mutableStateOf<List<RemoteCommand>>(emptyList())
        private set
    var log by mutableStateOf<List<CommandExecution>>(emptyList())
        private set
    fun canRun(c: RemoteCommand) = session.canRun(c.kind)
    val canApprove get() = session.can(Perm.RemoteApprove)
    val me get() = session.user.value?.userName

    init {
        load()
        every(15_000) { log = api.commandLog() }
    }

    fun load() = launchSafe {
        commands = api.remoteCommands()
        log = api.commandLog()
    }

    fun execute(cmd: RemoteCommand, value: String?, reason: String?) = launchSafe {
        val r = api.execute(ExecuteCommandRequest(cmd.id, value = value, reason = reason))
        info = "${cmd.name}: ${r.statusTitle}" + (r.result?.let { " — $it" } ?: "")
        log = api.commandLog()
        commands = api.remoteCommands()
    }

    fun decide(e: CommandExecution, approve: Boolean) = launchSafe {
        val r = if (approve) api.approve(e.id) else api.reject(e.id)
        info = "${r.command ?: r.kind}: ${r.statusTitle}"
        log = api.commandLog()
    }
}

@Composable
fun RemoteScreen() {
    val context = LocalContext.current
    val app = NovinApp.of(context)
    val vm: RemoteViewModel = viewModel { RemoteViewModel(app) }
    var tab by remember { mutableIntStateOf(0) }
    val scope = rememberCoroutineScope()
    val pending = vm.log.filter { it.status == "PendingApproval" }

    Column(Modifier.fillMaxSize()) {
        TabRow(selectedTabIndex = tab) {
            Tab(tab == 0, { tab = 0 }, text = { Text("فرمان‌ها") })
            Tab(tab == 1, { tab = 1 }, text = { Text("در انتظار تأیید (${pending.size})") })
            Tab(tab == 2, { tab = 2 }, text = { Text("گزارش") })
        }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            item {
                MessageBar(vm.error, true)
                MessageBar(vm.info, false)
                if (vm.busy && vm.commands.isEmpty()) Loading()
            }
            when (tab) {
                0 -> items(vm.commands.groupBy { it.machineName ?: it.device }.toList()) { (machine, cmds) ->
                    SectionCard(title = machine) {
                        RemoteCommandsPanel(cmds, enabled = !vm.busy, canRun = vm::canRun) { c, v, r -> vm.execute(c, v, r) }
                    }
                }
                1 -> {
                    if (pending.isEmpty()) item { Text("درخواستی در انتظار تأیید نیست.", color = AppColors.Muted) }
                    items(pending, key = { it.id }) { e ->
                        SectionCard {
                            ExecutionRow(e)
                            val mine = e.requestedBy.equals(vm.me, ignoreCase = true)
                            if (vm.canApprove) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                                TextButton(onClick = { vm.decide(e, false) }) { Text(if (mine) "لغو درخواست" else "رد", color = AppColors.Danger) }
                                // اصل چهار چشم: درخواست‌دهنده نمی‌تواند درخواست خود را تأیید کند
                                if (!mine) TextButton(onClick = {
                                    scope.launch {
                                        if (Biometric.confirm(context, "تأیید اجرای فرمان", e.command ?: e.kind)) vm.decide(e, true)
                                    }
                                }) { Text("تأیید و اجرا") }
                            }
                            if (mine) Text("این درخواست شماست و باید توسط فرد دیگری تأیید شود.", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
                        }
                    }
                }
                else -> item {
                    SectionCard(title = "۲۰۰ فرمان اخیر") {
                        vm.log.forEachIndexed { i, e ->
                            if (i > 0) HorizontalDivider(Modifier.padding(vertical = 6.dp))
                            ExecutionRow(e)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun ExecutionRow(e: CommandExecution) {
    val color = when (e.status) {
        "Succeeded" -> AppColors.Success
        "Failed", "Rejected", "Expired" -> AppColors.Danger
        "PendingApproval" -> AppColors.Warning
        else -> AppColors.Info
    }
    Column {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text((e.command ?: e.kind) + (e.value?.let { " = $it" } ?: ""), fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
            Text(e.statusTitle, color = color, style = MaterialTheme.typography.labelLarge)
        }
        Text("${e.device} · ${e.requestedBy} · ${Jalali.dateTime(e.requestedAt)}", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted)
        e.approvedBy?.let { Text("تأییدکننده: $it", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted) }
        e.reason?.let { Text("دلیل: $it", style = MaterialTheme.typography.labelSmall) }
        e.result?.let { Text(it, style = MaterialTheme.typography.labelSmall, color = color) }
    }
}

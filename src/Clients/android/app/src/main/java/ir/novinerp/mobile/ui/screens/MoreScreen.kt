package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Logout
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.TextButton
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import ir.novinerp.mobile.BuildConfig
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.ui.components.Dot
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.navigation.Dest
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.fmt

/** منوی «بیشتر»: دسترسی به سایر بخش‌ها بر اساس مجوز کاربر، اطلاعات حساب و خروج. */
@Composable
fun MoreScreen(destinations: List<Dest>, onNavigate: (Dest) -> Unit, pendingCount: Int = 0, onLogout: () -> Unit) {
    var confirmLogout by remember { mutableStateOf(false) }
    if (confirmLogout) AlertDialog(
        onDismissRequest = { confirmLogout = false },
        title = { Text("خروج از حساب") },
        text = { Text("${pendingCount.toDouble().fmt(0)} رویداد هنوز به سرور ارسال نشده است. این موارد حذف نمی‌شوند و پس از ورود دوباره همین کاربر ارسال خواهند شد.") },
        confirmButton = { TextButton(onClick = { confirmLogout = false; onLogout() }) { Text("خروج", color = AppColors.Danger) } },
        dismissButton = { TextButton(onClick = { confirmLogout = false }) { Text("انصراف") } }
    )
    val app = NovinApp.of(LocalContext.current)
    val user by app.session.user.collectAsState()
    val connected by app.live.connected.collectAsState()

    LazyVerticalGrid(
        columns = GridCells.Adaptive(150.dp), modifier = Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item(span = { GridItemSpan(maxLineSpan) }) {
            SectionCard {
                Text(user?.fullName ?: "", style = MaterialTheme.typography.titleLarge)
                Text("${user?.userName ?: ""} · ${user?.roles?.joinToString("، ") ?: ""}", color = AppColors.Muted, style = MaterialTheme.typography.labelMedium)
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = 8.dp)) {
                    Dot(if (connected) AppColors.Success else AppColors.Danger)
                    Text(
                        (if (connected) "  اتصال بلادرنگ برقرار است" else "  اتصال بلادرنگ قطع است") + " — " + app.session.serverUrl,
                        style = MaterialTheme.typography.labelSmall
                    )
                }
            }
        }
        items(destinations) { d ->
            Card(onClick = { onNavigate(d) }, shape = RoundedCornerShape(16.dp), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)) {
                Column(Modifier.fillMaxWidth().padding(18.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Icon(d.icon, null, tint = AppColors.Brand, modifier = Modifier.size(34.dp))
                    Spacer(Modifier.height(8.dp))
                    Text(d.title, textAlign = TextAlign.Center)
                }
            }
        }
        item(span = { GridItemSpan(maxLineSpan) }) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                OutlinedButton(onClick = { if (pendingCount > 0) confirmLogout = true else onLogout() }, modifier = Modifier.fillMaxWidth()) {
                    Icon(Icons.AutoMirrored.Filled.Logout, null, tint = AppColors.Danger)
                    Text("  خروج از حساب", color = AppColors.Danger)
                }
                Text("نوین ERP موبایل — نسخه ${BuildConfig.VERSION_NAME}", style = MaterialTheme.typography.labelSmall, color = AppColors.Muted,
                    modifier = Modifier.padding(top = 12.dp))
            }
        }
    }
}

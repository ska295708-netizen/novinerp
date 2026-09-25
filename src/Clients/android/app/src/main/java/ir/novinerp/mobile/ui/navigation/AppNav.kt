package ir.novinerp.mobile.ui.navigation

import android.Manifest
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.Assignment
import androidx.compose.material.icons.filled.Apps
import androidx.compose.material.icons.filled.Assessment
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.CloudUpload
import androidx.compose.material.icons.filled.Dashboard
import androidx.compose.material.icons.filled.NotificationsActive
import androidx.compose.material.icons.filled.PrecisionManufacturing
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.SettingsRemote
import androidx.compose.material.icons.filled.TouchApp
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.CenterAlignedTopAppBar
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.NavHostController
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.Perm
import ir.novinerp.mobile.ui.components.Dot
import ir.novinerp.mobile.ui.components.OutboxDialog
import ir.novinerp.mobile.ui.screens.AlarmsScreen
import ir.novinerp.mobile.ui.screens.DashboardScreen
import ir.novinerp.mobile.ui.screens.MachineDetailScreen
import ir.novinerp.mobile.ui.screens.MachinesScreen
import ir.novinerp.mobile.ui.screens.MaintenanceScreen
import ir.novinerp.mobile.ui.screens.MoreScreen
import ir.novinerp.mobile.ui.screens.RemoteScreen
import ir.novinerp.mobile.ui.screens.ReportRunScreen
import ir.novinerp.mobile.ui.screens.ReportsScreen
import ir.novinerp.mobile.ui.screens.ScannerScreen
import ir.novinerp.mobile.ui.screens.TerminalScreen
import ir.novinerp.mobile.ui.screens.WorkOrderDetailScreen
import ir.novinerp.mobile.ui.screens.WorkOrdersScreen
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.work.AlarmNotifier

/** مقصدهای اصلی برنامه به همراه مجوز لازم برای نمایش. */
enum class Dest(val route: String, val title: String, val icon: ImageVector, val permission: String?, val bottom: Boolean = false) {
    Dashboard("dashboard", "داشبورد", Icons.Filled.Dashboard, Perm.DashboardView, bottom = true),
    Machines("machines", "ماشین‌ها", Icons.Filled.PrecisionManufacturing, Perm.ProductionView, bottom = true),
    Terminal("terminal", "ترمینال", Icons.Filled.TouchApp, Perm.ProductionReport, bottom = true),
    Alarms("alarms", "آلارم‌ها", Icons.Filled.NotificationsActive, Perm.IIoTView, bottom = true),
    WorkOrders("workorders", "دستورهای کار", Icons.AutoMirrored.Filled.Assignment, Perm.ProductionView),
    Scanner("scanner", "اسکن بارکد و انبار", Icons.Filled.QrCodeScanner, Perm.InventoryView),
    Remote("remote", "کنترل از راه دور", Icons.Filled.SettingsRemote, Perm.RemoteView),
    Maintenance("maintenance", "درخواست تعمیر", Icons.Filled.Build, Perm.MaintenanceRequest),
    Reports("reports", "گزارش‌ها", Icons.Filled.Assessment, Perm.ReportsView),
    More("more", "بیشتر", Icons.Filled.Apps, null, bottom = true);

    companion object {
        fun ofRoute(route: String?): Dest? = route?.substringBefore('/')?.substringBefore('?')?.let { r -> entries.firstOrNull { it.route == r } }
    }
}

private fun titleOf(route: String?): String = when {
    route == null -> ""
    route.startsWith("machine/") -> "جزئیات ماشین"
    route.startsWith("workorder/") -> "دستور کار"
    route.startsWith("report/") -> "گزارش"
    else -> Dest.ofRoute(route)?.title ?: ""
}

fun NavHostController.goTop(route: String) = navigate(route) {
    popUpTo(graph.findStartDestination().id) { saveState = true }
    launchSingleTop = true
    restoreState = true
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AppNav(initialRoute: String?, onLogout: () -> Unit) {
    val context = LocalContext.current
    val app = NovinApp.of(context)
    val nav = rememberNavController()
    val user by app.session.user.collectAsState()
    val connected by app.live.connected.collectAsState()
    val outboxItems by app.outbox.items.collectAsState()
    val myOutbox = outboxItems.filter { it.user == user?.userName }
    var showOutbox by remember { mutableStateOf(false) }
    val allowed = Dest.entries.filter { it.permission == null || user?.can(it.permission) == true }
    val bottom = allowed.filter { it.bottom }
    val start = bottom.firstOrNull { it != Dest.More }?.route ?: Dest.More.route
    val entry by nav.currentBackStackEntryAsState()
    val route = entry?.destination?.route
    val isTop = Dest.ofRoute(route)?.bottom == true

    // اعلان آلارم‌ها (اندروید ۱۳ به بعد نیازمند مجوز)
    val notifyPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { }
    LaunchedEffect(Unit) {
        if (Build.VERSION.SDK_INT >= 33) notifyPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
        initialRoute?.let { r -> if (Dest.ofRoute(r) in allowed) nav.goTop(r) }
    }
    // اتصال بلادرنگ و اعلان آلارم‌های جدید در زمان باز بودن برنامه
    DisposableEffect(Unit) {
        app.live.start()
        onDispose { }
    }
    LaunchedEffect(Unit) {
        app.live.alarms.collect { a -> if (a.severity in setOf("Critical", "Major")) AlarmNotifier.notify(context, a) }
    }

    if (showOutbox) OutboxDialog(app.outbox, myOutbox) { showOutbox = false }

    Scaffold(
        topBar = {
            CenterAlignedTopAppBar(
                title = { Text(titleOf(route), style = MaterialTheme.typography.titleMedium) },
                navigationIcon = {
                    if (!isTop && nav.previousBackStackEntry != null)
                        IconButton(onClick = { nav.popBackStack() }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "بازگشت") }
                },
                actions = {
                    if (myOutbox.isNotEmpty()) {
                        IconButton(onClick = { showOutbox = true }) {
                            BadgedBox(badge = {
                                Badge(containerColor = if (myOutbox.any { it.failed }) AppColors.Danger else AppColors.Warning) {
                                    Text(myOutbox.size.toString())
                                }
                            }) { Icon(Icons.Filled.CloudUpload, "صف ارسال آفلاین", tint = Color.White) }
                        }
                    }
                    Row(Modifier.padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                        Dot(if (connected) AppColors.Success else AppColors.Danger)
                    }
                },
                colors = TopAppBarDefaults.centerAlignedTopAppBarColors(
                    containerColor = AppColors.BrandDark, titleContentColor = Color.White, navigationIconContentColor = Color.White
                )
            )
        },
        bottomBar = {
            NavigationBar {
                bottom.forEach { d ->
                    NavigationBarItem(
                        selected = Dest.ofRoute(route) == d,
                        onClick = { nav.goTop(d.route) },
                        icon = { Icon(d.icon, d.title) },
                        label = { Text(d.title, style = MaterialTheme.typography.labelSmall) }
                    )
                }
            }
        }
    ) { padding ->
        NavHost(nav, startDestination = start, modifier = Modifier.padding(padding)) {
            composable(Dest.Dashboard.route) {
                DashboardScreen(onMachine = { nav.navigate("machine/$it") }, onAlarms = { nav.goTop(Dest.Alarms.route) })
            }
            composable(Dest.Machines.route) { MachinesScreen(onMachine = { nav.navigate("machine/$it") }) }
            composable("machine/{id}", arguments = listOf(navArgument("id") { type = NavType.StringType })) { e ->
                MachineDetailScreen(
                    id = e.arguments?.getString("id")!!,
                    onTerminal = { nav.navigate("terminal?machine=$it") },
                    onMaintenance = { nav.navigate("maintenance?machine=$it") }
                )
            }
            composable(
                "terminal?machine={machine}",
                arguments = listOf(navArgument("machine") { type = NavType.StringType; nullable = true; defaultValue = null })
            ) { e ->
                TerminalScreen(e.arguments?.getString("machine"), onMaintenance = { nav.navigate("maintenance?machine=$it") })
            }
            composable(Dest.Alarms.route) { AlarmsScreen() }
            composable(Dest.WorkOrders.route) { WorkOrdersScreen(onOpen = { nav.navigate("workorder/$it") }) }
            composable("workorder/{id}", arguments = listOf(navArgument("id") { type = NavType.StringType })) { e ->
                WorkOrderDetailScreen(e.arguments?.getString("id")!!)
            }
            composable(Dest.Scanner.route) { ScannerScreen() }
            composable(Dest.Remote.route) { RemoteScreen() }
            composable(
                "maintenance?machine={machine}",
                arguments = listOf(navArgument("machine") { type = NavType.StringType; nullable = true; defaultValue = null })
            ) { e -> MaintenanceScreen(e.arguments?.getString("machine")) }
            composable(Dest.Reports.route) { ReportsScreen(onOpen = { nav.navigate("report/$it") }) }
            composable("report/{key}", arguments = listOf(navArgument("key") { type = NavType.StringType })) { e ->
                ReportRunScreen(e.arguments?.getString("key")!!)
            }
            composable(Dest.More.route) {
                MoreScreen(
                    destinations = allowed.filter { !it.bottom },
                    onNavigate = { nav.navigate(it.route) },
                    pendingCount = myOutbox.count { !it.failed },
                    onLogout = {
                        app.live.stop()
                        app.cache.clear()
                        app.session.logout()
                        onLogout()
                    }
                )
            }
        }
    }
}

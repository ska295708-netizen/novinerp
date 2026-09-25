package ir.novinerp.mobile

import android.content.Intent
import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.fragment.app.FragmentActivity
import ir.novinerp.mobile.ui.navigation.AppNav
import ir.novinerp.mobile.ui.screens.LoginScreen
import ir.novinerp.mobile.ui.theme.NovinTheme

/** فعالیت اصلی (FragmentActivity برای پشتیبانی از BiometricPrompt). */
class MainActivity : FragmentActivity() {
    private var pendingRoute by mutableStateOf<String?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        pendingRoute = intent?.getStringExtra(EXTRA_ROUTE)
        val session = NovinApp.of(this).session

        setContent {
            NovinTheme {
                var loggedIn by remember { mutableStateOf(session.isLoggedIn) }
                val user by session.user.collectAsState()
                // اگر تمدید توکن شکست بخورد کاربر null می‌شود و صفحه ورود نمایش داده می‌شود
                if (loggedIn && user != null) {
                    key(user?.id, pendingRoute) {
                        AppNav(initialRoute = pendingRoute, onLogout = { loggedIn = false })
                    }
                } else {
                    LoginScreen(onLoggedIn = { loggedIn = true })
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        intent.getStringExtra(EXTRA_ROUTE)?.let { pendingRoute = it }
    }

    companion object {
        const val EXTRA_ROUTE = "route"
    }
}

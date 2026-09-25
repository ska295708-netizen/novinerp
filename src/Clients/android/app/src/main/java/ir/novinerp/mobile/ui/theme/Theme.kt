package ir.novinerp.mobile.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.sp
import ir.novinerp.mobile.R

val Vazirmatn = FontFamily(
    Font(R.font.vazirmatn_regular, FontWeight.Normal),
    Font(R.font.vazirmatn_medium, FontWeight.Medium),
    Font(R.font.vazirmatn_bold, FontWeight.Bold)
)

object AppColors {
    val Brand = Color(0xFF1D4ED8)
    val BrandDark = Color(0xFF0F172A)
    val Success = Color(0xFF16A34A)
    val Warning = Color(0xFFEA580C)
    val Danger = Color(0xFFDC2626)
    val Info = Color(0xFF0284C7)
    val Purple = Color(0xFF7C3AED)
    val Muted = Color(0xFF64748B)

    fun state(state: String): Color = when (state) {
        "Running" -> Success
        "Idle" -> Color(0xFFF59E0B)
        "Down", "Alarm" -> Danger
        "Setup" -> Info
        "Maintenance" -> Purple
        else -> Color(0xFF94A3B8)
    }

    fun oee(v: Double): Color = if (v >= 85) Success else if (v >= 65) Color(0xFFF59E0B) else Danger

    fun severity(s: String): Color = when (s) {
        "Critical" -> Danger
        "Major" -> Warning
        "Minor" -> Info
        else -> Muted
    }
}

private fun typography(): Typography {
    val base = Typography()
    fun TextStyle.v() = copy(fontFamily = Vazirmatn)
    return Typography(
        displayLarge = base.displayLarge.v(), displayMedium = base.displayMedium.v(), displaySmall = base.displaySmall.v(),
        headlineLarge = base.headlineLarge.v().copy(fontWeight = FontWeight.Bold),
        headlineMedium = base.headlineMedium.v().copy(fontWeight = FontWeight.Bold),
        headlineSmall = base.headlineSmall.v().copy(fontWeight = FontWeight.Bold),
        titleLarge = base.titleLarge.v().copy(fontWeight = FontWeight.Bold),
        titleMedium = base.titleMedium.v().copy(fontWeight = FontWeight.Bold),
        titleSmall = base.titleSmall.v(),
        bodyLarge = base.bodyLarge.v(), bodyMedium = base.bodyMedium.v(), bodySmall = base.bodySmall.v(),
        labelLarge = base.labelLarge.v(), labelMedium = base.labelMedium.v(), labelSmall = base.labelSmall.v().copy(fontSize = 11.sp)
    )
}

@Composable
fun NovinTheme(dark: Boolean = isSystemInDarkTheme(), content: @Composable () -> Unit) {
    val colors = if (dark) darkColorScheme(
        primary = Color(0xFF60A5FA), secondary = Color(0xFFA78BFA), tertiary = Color(0xFF22D3EE),
        background = Color(0xFF0B1220), surface = Color(0xFF111A2E), surfaceVariant = Color(0xFF1E293B), error = Color(0xFFF87171)
    ) else lightColorScheme(
        primary = AppColors.Brand, secondary = AppColors.Purple, tertiary = Color(0xFF0891B2),
        background = Color(0xFFF1F5F9), surface = Color.White, surfaceVariant = Color(0xFFE2E8F0), error = AppColors.Danger
    )
    // رابط کاربری همیشه راست‌به‌چپ
    CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Rtl) {
        MaterialTheme(colorScheme = colors, typography = typography(), content = content)
    }
}

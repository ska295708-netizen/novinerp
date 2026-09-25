package ir.novinerp.mobile.work

import android.Manifest
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.CoroutineWorker
import androidx.work.WorkerParameters
import ir.novinerp.mobile.MainActivity
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.R
import ir.novinerp.mobile.data.Alarm
import ir.novinerp.mobile.data.Perm

/** نمایش اعلان سیستمی برای آلارم‌های تولید (فقط یک‌بار برای هر آلارم). */
object AlarmNotifier {
    const val CHANNEL_ID = "alarms"
    private const val PREFS = "novinerp.alarms"

    fun notify(context: Context, alarm: Alarm) {
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED &&
            android.os.Build.VERSION.SDK_INT >= 33
        ) return
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        if (prefs.getBoolean(alarm.id, false)) return
        prefs.edit().putBoolean(alarm.id, true).apply()

        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
            putExtra(MainActivity.EXTRA_ROUTE, "alarms")
        }
        val pending = PendingIntent.getActivity(context, alarm.id.hashCode(), intent, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val notification = NotificationCompat.Builder(context, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_launcher_foreground)
            .setContentTitle("${alarm.severityTitle} — ${alarm.machine ?: "سیستم"}")
            .setContentText(alarm.message)
            .setStyle(NotificationCompat.BigTextStyle().bigText(alarm.message))
            .setPriority(if (alarm.severity == "Critical") NotificationCompat.PRIORITY_MAX else NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_ALARM)
            .setAutoCancel(true)
            .setContentIntent(pending)
            .build()
        runCatching { NotificationManagerCompat.from(context).notify(alarm.id.hashCode(), notification) }
    }
}

/** کارگر پس‌زمینه: دریافت آلارم‌های فعال تأییدنشده و ارسال اعلان. */
class AlarmPollWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        val session = NovinApp.of(applicationContext).session
        if (!session.isLoggedIn || !session.can(Perm.IIoTView)) return Result.success()
        return runCatching {
            session.api.alarms(activeOnly = true)
                .filter { it.acknowledgedAt == null && it.severity in setOf("Critical", "Major") }
                .forEach { AlarmNotifier.notify(applicationContext, it) }
            Result.success()
        }.getOrElse { Result.retry() }
    }
}

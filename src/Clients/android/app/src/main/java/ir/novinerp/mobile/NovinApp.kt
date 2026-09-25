package ir.novinerp.mobile

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import ir.novinerp.mobile.data.LiveClient
import ir.novinerp.mobile.data.Session
import ir.novinerp.mobile.work.AlarmNotifier
import ir.novinerp.mobile.work.AlarmPollWorker
import java.util.concurrent.TimeUnit

/** نقطه شروع برنامه: نگهداری نشست، اتصال بلادرنگ و زمان‌بندی بررسی آلارم در پس‌زمینه. */
class NovinApp : Application() {
    lateinit var session: Session
        private set
    lateinit var live: LiveClient
        private set

    override fun onCreate() {
        super.onCreate()
        session = Session(this)
        live = LiveClient(session)
        createChannels()
        schedulePolling(this)
    }

    private fun createChannels() {
        val manager = getSystemService(NotificationManager::class.java)
        val channel = NotificationChannel(AlarmNotifier.CHANNEL_ID, getString(R.string.alarm_channel), NotificationManager.IMPORTANCE_HIGH)
            .apply {
                description = getString(R.string.alarm_channel_desc)
                enableVibration(true)
            }
        manager.createNotificationChannel(channel)
    }

    companion object {
        fun of(context: Context): NovinApp = context.applicationContext as NovinApp

        /** بررسی دوره‌ای آلارم‌های فعال حتی وقتی برنامه بسته است (حداقل بازه مجاز اندروید: ۱۵ دقیقه). */
        fun schedulePolling(context: Context) {
            val request = PeriodicWorkRequestBuilder<AlarmPollWorker>(15, TimeUnit.MINUTES)
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .build()
            WorkManager.getInstance(context).enqueueUniquePeriodicWork("alarm-poll", ExistingPeriodicWorkPolicy.KEEP, request)
        }
    }
}

package ir.novinerp.mobile.ui.screens

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.NovinApi
import ir.novinerp.mobile.data.OperationResult
import ir.novinerp.mobile.data.Outbox
import ir.novinerp.mobile.data.Session
import ir.novinerp.mobile.data.toUserMessage
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/** پایه ViewModel ها: وضعیت بارگذاری، پیام خطا/موفقیت و اجرای ایمن درخواست‌ها. */
abstract class BaseViewModel(protected val app: NovinApp) : ViewModel() {
    protected val session: Session get() = app.session
    protected val api: NovinApi get() = app.session.api

    var busy by mutableStateOf(false)
        protected set
    var error by mutableStateOf<String?>(null)
    var info by mutableStateOf<String?>(null)

    protected fun launchSafe(showBusy: Boolean = true, block: suspend () -> Unit): Job = viewModelScope.launch {
        if (showBusy) busy = true
        error = null
        try {
            block()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Throwable) {
            error = e.toUserMessage()
        } finally {
            if (showBusy) busy = false
        }
    }

    /** اجرای دوره‌ای (مثلاً به‌روزرسانی داشبورد) تا زمان از بین رفتن ViewModel. */
    protected fun every(millis: Long, block: suspend () -> Unit) {
        viewModelScope.launch {
            while (isActive) {
                delay(millis)
                runCatching { block() }
            }
        }
    }

    /**
     * ثبت رویداد با پشتیبانی آفلاین: اگر شبکه قطع باشد رویداد در صف ذخیره و بعداً ارسال می‌شود.
     * خروجی true یعنی رویداد همین حالا در سرور ثبت شد.
     */
    protected suspend fun send(title: String, path: String, queuedBody: String, direct: suspend (key: String) -> OperationResult): Boolean =
        when (val r = app.outbox.submit(title, path, queuedBody, direct)) {
            is Outbox.Result.Sent -> { info = r.result.message ?: "ثبت شد."; true }
            Outbox.Result.Queued -> {
                info = "بدون اتصال به سرور: «$title» ذخیره شد و پس از برقراری ارتباط خودکار ارسال می‌شود."
                false
            }
        }

    fun clearMessages() {
        error = null
        info = null
    }
}

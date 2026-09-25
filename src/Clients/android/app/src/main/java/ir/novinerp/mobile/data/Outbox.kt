package ir.novinerp.mobile.data

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.File
import java.io.IOException
import java.time.Instant
import java.util.UUID

/** یک رویداد ثبت‌شده در حالت آفلاین که باید به سرور ارسال شود. */
@Serializable
data class OutboxItem(
    /** کلید یکتا که به عنوان Idempotency-Key ارسال می‌شود تا ارسال مجدد باعث ثبت تکراری نشود. */
    val id: String,
    val title: String,
    val path: String,
    val body: String,
    val createdAt: String,
    /** کاربری که رویداد را ثبت کرده؛ فقط با نشست همان کاربر ارسال می‌شود. */
    val user: String = "",
    val attempts: Int = 0,
    val failed: Boolean = false,
    val error: String? = null
)

/** نتیجه یک تلاش ارسال بر اساس کد پاسخ سرور. */
enum class SendOutcome { Sent, Rejected, RetryLater }

object OutboxPolicy {
    /**
     * ۲xx: ارسال شد (شامل پاسخ تکراری ذخیره‌شده) —
     * ۴۰۸، ۴۰۹ (در حال پردازش)، ۴۲۵، ۴۲۹ و ۵xx: بعداً دوباره تلاش شود —
     * سایر ۴xx (مثلاً عملیات دیگر معتبر نیست): توسط سرور رد شد و باید به کاربر نمایش داده شود.
     */
    fun outcome(httpCode: Int): SendOutcome = when {
        httpCode in 200..299 -> SendOutcome.Sent
        httpCode == 401 || httpCode == 408 || httpCode == 409 || httpCode == 425 || httpCode == 429 || httpCode >= 500 -> SendOutcome.RetryLater
        else -> SendOutcome.Rejected
    }

    /** عنوان خطای ProblemDetails سرور. */
    fun problemTitle(body: String?): String? =
        body?.let { Regex("\"(detail|title)\"\\s*:\\s*\"([^\"]+)\"").find(it)?.groupValues?.get(2) }
}

/** ذخیره پایدار صف روی حافظه دستگاه (فایل JSON). */
class OutboxStore(private val file: File) {
    private val serializer = ListSerializer(OutboxItem.serializer())
    private val mutex = Mutex()
    private val _items = MutableStateFlow(read())
    val items: StateFlow<List<OutboxItem>> = _items

    private fun read(): List<OutboxItem> =
        runCatching { if (file.exists()) AppJson.decodeFromString(serializer, file.readText()) else emptyList() }.getOrDefault(emptyList())

    private fun write(list: List<OutboxItem>) {
        val tmp = File(file.parentFile, file.name + ".tmp")
        tmp.writeText(AppJson.encodeToString(serializer, list))
        if (!tmp.renameTo(file)) { file.delete(); tmp.renameTo(file) }
        _items.value = list
    }

    suspend fun add(item: OutboxItem) = mutex.withLock { write(_items.value + item) }
    suspend fun remove(id: String) = mutex.withLock { write(_items.value.filterNot { it.id == id }) }
    suspend fun update(item: OutboxItem) = mutex.withLock { write(_items.value.map { if (it.id == item.id) item else it }) }
    suspend fun retryFailed() = mutex.withLock { write(_items.value.map { it.copy(failed = false, error = null) }) }
}

/**
 * صف ارسال آفلاین: اگر هنگام ثبت رویداد شبکه در دسترس نباشد، رویداد با کلید یکتای خود ذخیره می‌شود
 * و پس از برقراری ارتباط به ترتیب ثبت ارسال می‌شود.
 */
class Outbox(private val session: Session, val store: OutboxStore) {
    sealed interface Result {
        data class Sent(val result: OperationResult) : Result
        data object Queued : Result
    }

    private val flushLock = Mutex()
    val items: StateFlow<List<OutboxItem>> get() = store.items

    /**
     * ارسال مستقیم؛ در صورت نبود شبکه رویداد در صف قرار می‌گیرد.
     * [queuedBody] بدنه‌ای است که برای ارسال بعدی ذخیره می‌شود (معمولاً همراه با زمان واقعی رویداد).
     */
    suspend fun submit(
        title: String, path: String, queuedBody: String,
        direct: suspend (key: String) -> OperationResult
    ): Result {
        val key = UUID.randomUUID().toString()
        return try {
            Result.Sent(direct(key))
        } catch (e: IOException) {
            store.add(OutboxItem(key, title, path, queuedBody, Instant.now().toString(), user = session.user.value?.userName ?: ""))
            Result.Queued
        }
    }

    /** ارسال موارد در صف به ترتیب. خروجی: تعداد موارد ارسال‌شده. */
    suspend fun flush(): Int = flushLock.withLock {
        val me = session.user.value?.userName ?: return 0
        if (!session.isLoggedIn) return 0
        var sent = 0
        for (item in pendingFor(me)) {
            val response = try {
                session.api.postRaw(item.path, item.body.toRequestBody(JSON), item.id)
            } catch (e: IOException) {
                store.update(item.copy(attempts = item.attempts + 1, error = e.toUserMessage()))
                return sent // هنوز اتصال برقرار نیست
            }
            when (OutboxPolicy.outcome(response.code())) {
                SendOutcome.Sent -> { store.remove(item.id); sent++ }
                SendOutcome.RetryLater -> {
                    store.update(item.copy(attempts = item.attempts + 1, error = "خطای موقت سرور (${response.code()})"))
                    return sent
                }
                SendOutcome.Rejected -> store.update(
                    item.copy(attempts = item.attempts + 1, failed = true,
                        error = OutboxPolicy.problemTitle(response.errorBody()?.string()) ?: "رد شد (${response.code()})")
                )
            }
        }
        sent
    }

    fun pendingFor(user: String?): List<OutboxItem> = store.items.value.filter { !it.failed && it.user == user }

    companion object {
        private val JSON = "application/json".toMediaType()
    }
}

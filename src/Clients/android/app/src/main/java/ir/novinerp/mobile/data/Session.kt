package ir.novinerp.mobile.data

import android.content.Context
import android.os.Build
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import okhttp3.Authenticator
import okhttp3.Interceptor
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.Route
import okhttp3.logging.HttpLoggingInterceptor
import retrofit2.HttpException
import retrofit2.Retrofit
import retrofit2.converter.kotlinx.serialization.asConverterFactory
import java.io.IOException
import java.util.concurrent.TimeUnit

val AppJson = Json {
    ignoreUnknownKeys = true
    coerceInputValues = true
    explicitNulls = false
    encodeDefaults = true
    isLenient = true
}

/**
 * نشست کاربر: نگهداری آدرس سرور و توکن‌ها، ساخت کلاینت Retrofit با افزودن خودکار توکن
 * و تمدید خودکار آن هنگام دریافت خطای ۴۰۱.
 */
class Session(context: Context) {
    private val prefs = context.getSharedPreferences("novinerp.session", Context.MODE_PRIVATE)

    var serverUrl: String
        get() = prefs.getString("server", null) ?: ir.novinerp.mobile.BuildConfig.DEFAULT_SERVER
        set(value) { prefs.edit().putString("server", value.trimEnd('/')).apply(); rebuild() }

    var lastUser: String?
        get() = prefs.getString("user", null)
        set(value) { prefs.edit().putString("user", value).apply() }

    var terminalMachineId: String?
        get() = prefs.getString("terminal_machine", null)
        set(value) { prefs.edit().putString("terminal_machine", value).apply() }

    private var accessToken: String? = prefs.getString("access", null)
    private var refreshToken: String? = prefs.getString("refresh", null)

    private val _user = MutableStateFlow(prefs.getString("user_json", null)?.let { runCatching { AppJson.decodeFromString<UserInfo>(it) }.getOrNull() })
    val user: StateFlow<UserInfo?> = _user

    val token: String? get() = accessToken
    val isLoggedIn: Boolean get() = accessToken != null && _user.value != null

    lateinit var api: NovinApi
        private set

    init { rebuild() }

    private fun rebuild() {
        val client = OkHttpClient.Builder()
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(60, TimeUnit.SECONDS)
            .addInterceptor(Interceptor { chain ->
                val builder = chain.request().newBuilder().header("Accept-Language", "fa-IR")
                accessToken?.let { builder.header("Authorization", "Bearer $it") }
                chain.proceed(builder.build())
            })
            .authenticator(TokenAuthenticator())
            .addInterceptor(HttpLoggingInterceptor().apply { level = HttpLoggingInterceptor.Level.BASIC })
            .build()
        api = Retrofit.Builder()
            .baseUrl(serverUrl.trimEnd('/') + "/")
            .client(client)
            .addConverterFactory(AppJson.asConverterFactory("application/json".toMediaType()))
            .build()
            .create(NovinApi::class.java)
    }

    suspend fun login(userName: String, password: String, twoFactorCode: String? = null): UserInfo {
        val res = try {
            api.login(LoginRequest(userName, password, "${Build.MANUFACTURER} ${Build.MODEL}", twoFactorCode))
        } catch (e: HttpException) {
            val body = runCatching { e.response()?.errorBody()?.string() }.getOrNull()
            if (e.code() == 401 && body?.contains("requiresTwoFactor") == true)
                throw TwoFactorRequired(if (twoFactorCode.isNullOrBlank()) "کد تأیید دومرحله‌ای را وارد کنید." else "کد تأیید دومرحله‌ای نادرست است.")
            throw e
        }
        store(res)
        lastUser = userName
        return res.user
    }

    fun logout() {
        accessToken = null
        refreshToken = null
        _user.value = null
        prefs.edit().remove("access").remove("refresh").remove("user_json").apply()
    }

    private fun store(res: LoginResponse) {
        accessToken = res.accessToken
        refreshToken = res.refreshToken
        _user.value = res.user
        prefs.edit()
            .putString("access", res.accessToken)
            .putString("refresh", res.refreshToken)
            .putString("user_json", AppJson.encodeToString(res.user))
            .apply()
    }

    fun can(permission: String): Boolean = _user.value?.can(permission) == true

    /** توقف اضطراری مجوز مستقل دارد؛ سایر فرمان‌ها نیازمند مجوز اجرا هستند. */
    fun canRun(kind: String): Boolean = can(if (kind == "EmergencyStop") Perm.RemoteEmergencyStop else Perm.RemoteExecute)

    /** تمدید توکن هنگام انقضا؛ در صورت شکست، نشست پایان می‌یابد. */
    private inner class TokenAuthenticator : Authenticator {
        override fun authenticate(route: Route?, response: Response): Request? {
            if (response.request.url.encodedPath.contains("/auth/")) return null
            if (response.priorResponse != null) return null
            val refresh = refreshToken ?: return null
            val renewed = runCatching { runBlocking { api.refresh(RefreshRequest(refresh)) } }.getOrNull()
            if (renewed == null) {
                logout()
                return null
            }
            store(renewed)
            return response.request.newBuilder().header("Authorization", "Bearer ${renewed.accessToken}").build()
        }
    }
}

/** کاربر ورود دومرحله‌ای دارد؛ کد برنامه احراز هویت لازم است. */
class TwoFactorRequired(message: String) : Exception(message)

/** تبدیل خطاهای شبکه/سرور به پیام فارسی قابل نمایش. */
fun Throwable.toUserMessage(): String = when (this) {
    is HttpException -> {
        val body = runCatching { response()?.errorBody()?.string() }.getOrNull()
        val detail = body?.let { Regex("\"(detail|title)\"\\s*:\\s*\"([^\"]+)\"").find(it)?.groupValues?.get(2) }
        detail ?: when (code()) {
            401 -> "نام کاربری یا رمز عبور نادرست است."
            403 -> "مجوز انجام این عملیات را ندارید."
            404 -> "مورد یافت نشد."
            423 -> "حساب کاربری موقتاً قفل شده است."
            else -> "خطای سرور (${code()})"
        }
    }
    is IOException -> "ارتباط با سرور برقرار نشد. شبکه و آدرس سرور را بررسی کنید."
    else -> message ?: "خطای ناشناخته"
}

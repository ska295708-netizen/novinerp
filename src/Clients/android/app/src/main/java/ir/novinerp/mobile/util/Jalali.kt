package ir.novinerp.mobile.util

import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

/** تبدیل تاریخ میلادی به شمسی (الگوریتم جلالی) و قالب‌بندی اعداد فارسی. */
object Jalali {
    private val tehran: ZoneId = ZoneId.of("Asia/Tehran")
    private val months = arrayOf("فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند")

    fun fromGregorian(gy: Int, gm: Int, gd: Int): Triple<Int, Int, Int> {
        val gdm = intArrayOf(0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334)
        val gy2 = if (gm > 2) gy + 1 else gy
        var days = 355666 + 365 * gy + (gy2 + 3) / 4 - (gy2 + 99) / 100 + (gy2 + 399) / 400 + gd + gdm[gm - 1]
        var jy = -1595 + 33 * (days / 12053)
        days %= 12053
        jy += 4 * (days / 1461)
        days %= 1461
        if (days > 365) {
            jy += (days - 1) / 365
            days = (days - 1) % 365
        }
        val jm = if (days < 186) 1 + days / 31 else 7 + (days - 186) / 30
        val jd = 1 + if (days < 186) days % 31 else (days - 186) % 30
        return Triple(jy, jm, jd)
    }

    fun date(d: LocalDate): String {
        val (y, m, day) = fromGregorian(d.year, d.monthValue, d.dayOfMonth)
        return String.format(Locale.US, "%04d/%02d/%02d", y, m, day).toPersianDigits()
    }

    /** تاریخ شمسی با ارقام لاتین برای ارسال به سرور (مثلاً 1405/07/03). */
    fun isoShamsi(d: LocalDate): String {
        val (y, m, day) = fromGregorian(d.year, d.monthValue, d.dayOfMonth)
        return String.format(Locale.US, "%04d/%02d/%02d", y, m, day)
    }

    fun todayLocal(): LocalDate = LocalDate.now(tehran)

    fun longDate(d: LocalDate): String {
        val (y, m, day) = fromGregorian(d.year, d.monthValue, d.dayOfMonth)
        return "$day ${months[m - 1]} $y".toPersianDigits()
    }

    /** رشته ISO سرور (UTC) → «۱۴۰۵/۰۷/۰۳ ۱۴:۳۰» به وقت تهران */
    fun dateTime(iso: String?): String {
        if (iso.isNullOrBlank()) return ""
        return runCatching {
            val zdt = Instant.parse(if (iso.endsWith("Z") || iso.contains('+')) iso else iso + "Z").atZone(tehran)
            date(zdt.toLocalDate()) + " " + zdt.format(DateTimeFormatter.ofPattern("HH:mm")).toPersianDigits()
        }.getOrDefault(iso)
    }

    fun time(iso: String?): String = runCatching {
        Instant.parse(if (iso!!.endsWith("Z") || iso.contains('+')) iso else iso + "Z").atZone(tehran).format(DateTimeFormatter.ofPattern("HH:mm:ss")).toPersianDigits()
    }.getOrDefault("")

    fun today(): String = longDate(LocalDate.now(tehran))
}

fun String.toLatinDigits(): String = buildString(length) {
    for (c in this@toLatinDigits) append(
        when (c) {
            in '۰'..'۹' -> '0' + (c - '۰')
            in '٠'..'٩' -> '0' + (c - '٠')
            else -> c
        }
    )
}

fun String.toPersianDigits(): String = buildString(length) {
    for (c in this@toPersianDigits) append(if (c in '0'..'9') '۰' + (c - '0') else c)
}

fun Double.fmt(digits: Int = 1): String {
    var s = String.format(Locale.US, "%,.${digits}f", this)
    if (digits > 0 && s.contains('.')) s = s.trimEnd('0').trimEnd('.')
    return s.toPersianDigits()
}

package ir.novinerp.mobile

import ir.novinerp.mobile.data.OutboxItem
import ir.novinerp.mobile.data.OutboxPolicy
import ir.novinerp.mobile.data.OutboxStore
import ir.novinerp.mobile.data.SendOutcome
import ir.novinerp.mobile.data.UserInfo
import ir.novinerp.mobile.util.Jalali
import ir.novinerp.mobile.util.fmt
import ir.novinerp.mobile.util.toLatinDigits
import ir.novinerp.mobile.util.toPersianDigits
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.time.LocalDate

class JalaliTest {
    @Test
    fun convertsKnownDates() {
        assertEquals(Triple(1403, 1, 1), Jalali.fromGregorian(2024, 3, 20)) // نوروز ۱۴۰۳
        assertEquals(Triple(1405, 7, 3), Jalali.fromGregorian(2026, 9, 25))
        assertEquals(Triple(1399, 12, 30), Jalali.fromGregorian(2021, 3, 20)) // سال کبیسه
        assertEquals("1405/07/03", Jalali.isoShamsi(LocalDate.of(2026, 9, 25)))
        assertEquals("۱۴۰۵/۰۷/۰۳", Jalali.date(LocalDate.of(2026, 9, 25)))
    }

    @Test
    fun formatsNumbers() {
        assertEquals("۱۲٫۵".replace('٫', '.'), 12.5.fmt(1))
        assertEquals("۱,۲۵۰", 1250.0.fmt(0))
        assertEquals("1405/01/15", "۱۴۰۵/۰۱/۱۵".toLatinDigits())
        assertEquals("۳۰", "30".toPersianDigits())
    }
}

class PermissionTest {
    private fun user(vararg p: String) = UserInfo("1", "u", "U", permissions = p.toList())

    @Test
    fun wildcardsMatch() {
        assertTrue(user("*").can("Production.Report"))
        assertTrue(user("Production.*").can("Production.Report"))
        assertFalse(user("Production.*").can("Inventory.Post"))
        assertFalse(user("Production.View").can("Production.Report"))
    }
}

class OutboxTest {
    @Test
    fun classifiesServerResponses() {
        assertEquals(SendOutcome.Sent, OutboxPolicy.outcome(200))
        assertEquals(SendOutcome.RetryLater, OutboxPolicy.outcome(409)) // درخواست قبلی در حال پردازش
        assertEquals(SendOutcome.RetryLater, OutboxPolicy.outcome(503))
        assertEquals(SendOutcome.RetryLater, OutboxPolicy.outcome(401)) // تمدید توکن
        assertEquals(SendOutcome.Rejected, OutboxPolicy.outcome(400))
        assertEquals(SendOutcome.Rejected, OutboxPolicy.outcome(422))
        assertEquals("دستور کار بسته شده است.", OutboxPolicy.problemTitle("""{"title":"دستور کار بسته شده است.","status":400}"""))
    }

    @Test
    fun queueSurvivesRestart() = runTest {
        val file = File.createTempFile("outbox", ".json").apply { delete() }
        val store = OutboxStore(file)
        store.add(OutboxItem("k1", "ثبت تولید", "api/v1/production/report", "{}", "2026-09-25T10:00:00Z", user = "operator"))
        store.add(OutboxItem("k2", "اعلام توقف", "api/v1/production/downtime", "{}", "2026-09-25T10:01:00Z", user = "operator"))
        store.update(store.items.value[1].copy(failed = true, error = "رد شد"))

        val reopened = OutboxStore(file) // شبیه‌سازی بسته‌شدن و بازشدن برنامه
        assertEquals(listOf("k1", "k2"), reopened.items.value.map { it.id })
        assertTrue(reopened.items.value[1].failed)

        reopened.remove("k1")
        reopened.retryFailed()
        assertEquals(1, OutboxStore(file).items.value.size)
        assertFalse(OutboxStore(file).items.value[0].failed)
        file.delete()
    }
}

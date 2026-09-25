package ir.novinerp.mobile.data

import kotlinx.serialization.KSerializer
import kotlinx.serialization.builtins.ListSerializer
import java.io.File

/** نگهداری آخرین داده‌های دریافتی ترمینال برای کار در زمان قطعی شبکه. */
class OfflineCache(private val dir: File) {
    init { dir.mkdirs() }

    private fun <T> save(name: String, serializer: KSerializer<T>, value: T) {
        runCatching { File(dir, "$name.json").writeText(AppJson.encodeToString(serializer, value)) }
    }

    private fun <T> load(name: String, serializer: KSerializer<T>): T? =
        runCatching { File(dir, "$name.json").takeIf { it.exists() }?.readText()?.let { AppJson.decodeFromString(serializer, it) } }.getOrNull()

    fun saveMachines(list: List<MachineStatus>) = save("machines", ListSerializer(MachineStatus.serializer()), list)
    fun machines(): List<MachineStatus>? = load("machines", ListSerializer(MachineStatus.serializer()))

    fun saveQueue(machineId: String, list: List<QueueEntry>) = save("queue-$machineId", ListSerializer(QueueEntry.serializer()), list)
    fun queue(machineId: String): List<QueueEntry>? = load("queue-$machineId", ListSerializer(QueueEntry.serializer()))

    fun saveReasons(list: List<DowntimeReason>) = save("reasons", ListSerializer(DowntimeReason.serializer()), list)
    fun reasons(): List<DowntimeReason>? = load("reasons", ListSerializer(DowntimeReason.serializer()))

    fun clear() { dir.listFiles()?.forEach { it.delete() } }
}

package ir.novinerp.mobile.data

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonElement

// قراردادهای API (هم‌نام با NovinERP.Contracts در سرور؛ JSON به صورت camelCase)

@Serializable
data class LoginRequest(val userName: String, val password: String, val deviceName: String? = null, val twoFactorCode: String? = null)

@Serializable
data class RefreshRequest(val refreshToken: String)

@Serializable
data class UserInfo(
    val id: String,
    val userName: String,
    val fullName: String,
    val email: String? = null,
    val roles: List<String> = emptyList(),
    val permissions: List<String> = emptyList(),
    val siteId: String? = null
) {
    fun can(permission: String): Boolean = permissions.any { granted ->
        granted == "*" || granted == permission ||
            (granted.endsWith(".*") && permission.startsWith(granted.dropLast(1)))
    }
}

@Serializable
data class LoginResponse(val accessToken: String, val expiresAt: String, val refreshToken: String, val user: UserInfo)

@Serializable
data class OperationResult(val success: Boolean, val message: String? = null, val id: String? = null)

@Serializable
data class PagedResult<T>(val items: List<T>, val total: Int, val page: Int, val pageSize: Int)

@Serializable
data class LookupItem(val id: String, val text: String)

@Serializable
data class Kpi(
    val key: String, val title: String, val value: Double, val unit: String? = null, val target: Double? = null,
    val change: Double? = null, val icon: String? = null, val color: String? = null
)

@Serializable
data class TrendPoint(val time: String, val label: String, val value: Double, val value2: Double? = null, val target: Double? = null)

@Serializable
data class ParetoItem(val label: String, val value: Double, val cumulativePercent: Double, val color: String? = null)

@Serializable
data class Oee(
    val machineId: String? = null, val name: String, val availability: Double, val performance: Double, val quality: Double, val oee: Double,
    val plannedMinutes: Double = 0.0, val runMinutes: Double = 0.0, val downtimeMinutes: Double = 0.0
)

@Serializable
data class TagValue(
    val tagId: String, val name: String, val displayName: String? = null, val value: Double? = null, val stringValue: String? = null,
    val unit: String? = null, val timestamp: String? = null, val qualityGood: Boolean = true, val purpose: String = "",
    val min: Double? = null, val max: Double? = null, val writable: Boolean = false
)

@Serializable
data class MachineStatus(
    val id: String, val code: String, val name: String, val workCenter: String? = null, val state: String, val stateTitle: String,
    val stateSince: String? = null, val oee: Double = 0.0, val availability: Double = 0.0, val performance: Double = 0.0, val quality: Double = 0.0,
    val currentWorkOrder: String? = null, val currentItem: String? = null, val currentProgress: Double? = null, val totalCount: Long = 0,
    val tags: List<TagValue> = emptyList(), val activeAlarms: Int = 0, val hasDevice: Boolean = false, val canRemoteControl: Boolean = false
)

@Serializable
data class WorkOrder(
    val id: String, val number: String, val itemId: String, val itemCode: String, val itemName: String,
    val plannedQty: Double, val goodQty: Double, val scrapQty: Double, val status: String, val statusTitle: String,
    val priority: String, val plannedStart: String, val plannedEnd: String, val dueDate: String? = null,
    val actualStart: String? = null, val actualEnd: String? = null, val progressPercent: Double, val isLate: Boolean, val salesOrderNumber: String? = null
)

@Serializable
data class WorkOrderOperation(
    val id: String, val sequence: Int, val name: String, val workCenterId: String, val workCenter: String, val machineId: String? = null,
    val machine: String? = null, val status: String, val statusTitle: String, val goodQty: Double, val scrapQty: Double,
    val plannedMinutes: Double = 0.0, val actualRunMinutes: Double = 0.0, val workInstructions: String? = null, val requiresInspection: Boolean = false
)

@Serializable
data class WorkOrderMaterial(
    val id: String, val itemId: String, val itemCode: String, val itemName: String, val uom: String? = null,
    val requiredQty: Double, val issuedQty: Double, val availableQty: Double, val backflush: Boolean = false, val operationSeq: Int? = null
)

@Serializable
data class CostBreakdown(val material: Double, val labor: Double, val machine: Double, val overhead: Double, val total: Double, val unitCost: Double)

@Serializable
data class WorkOrderDetail(
    val header: WorkOrder, val operations: List<WorkOrderOperation>, val materials: List<WorkOrderMaterial>, val cost: CostBreakdown, val notes: String? = null
)

@Serializable
data class Dashboard(
    val kpis: List<Kpi>, val machines: List<MachineStatus>, val productionTrend: List<TrendPoint>, val downtimePareto: List<ParetoItem>,
    val scrapPareto: List<ParetoItem>, val activeWorkOrders: List<WorkOrder>, val activeAlarms: List<Alarm>, val plantOee: Oee
)

@Serializable
data class ProductionReportRequest(
    val workOrderId: String, val operationId: String?, val goodQty: Double, val scrapQty: Double, val scrapReasonId: String? = null,
    val employeeId: String? = null, val machineId: String? = null, val startTime: String? = null, val endTime: String? = null,
    val remarks: String? = null, val completeOperation: Boolean = false, val source: String = "Mobile"
)

@Serializable
data class OperationActionRequest(
    val operationId: String, val action: String, val machineId: String? = null, val employeeId: String? = null, val remarks: String? = null,
    val at: String? = null
)

@Serializable
data class DowntimeRequest(val machineId: String, val reasonId: String?, val startTime: String? = null, val endTime: String? = null, val remarks: String? = null)

@Serializable
data class DowntimeReason(val id: String, val code: String, val name: String, val category: String, val isPlanned: Boolean, val color: String? = null)

@Serializable
data class QueueEntry(
    val id: String, val workOrderId: String, val workOrder: String, val item: String, val name: String, val sequence: Int,
    val status: String, val statusTitle: String, val plannedQty: Double, val goodQty: Double, val scrapQty: Double, val isCurrent: Boolean,
    val workInstructions: String? = null
)

@Serializable
data class StockBalance(
    val itemId: String, val itemCode: String, val itemName: String, val uom: String? = null, val warehouseId: String, val warehouse: String,
    val lot: String? = null, val quantity: Double, val reserved: Double = 0.0, val available: Double = 0.0, val averageCost: Double = 0.0,
    val value: Double = 0.0, val reorderPoint: Double = 0.0, val belowReorder: Boolean = false
)

@Serializable
data class ItemScan(
    val itemId: String, val code: String, val name: String, val barcode: String? = null, val uom: String? = null, val type: String,
    val onHand: Double, val balances: List<StockBalance>
)

@Serializable
data class InventoryPostRequest(
    val type: String, val itemId: String, val warehouseId: String, val quantity: Double, val unitCost: Double? = null,
    val toWarehouseId: String? = null, val lotNumber: String? = null, val referenceNumber: String? = null, val remarks: String? = null
)

@Serializable
data class Alarm(
    val id: String, val message: String, val severity: String, val severityTitle: String, val state: String, val raisedAt: String,
    val acknowledgedAt: String? = null, val acknowledgedBy: String? = null, val clearedAt: String? = null, val value: Double? = null,
    val machineId: String? = null, val machine: String? = null, val tag: String? = null
)

@Serializable
data class TagHistoryPoint(val time: String, val value: Double, val min: Double? = null, val max: Double? = null)

@Serializable
data class AckBody(val comment: String? = null)

@Serializable
data class RemoteCommand(
    val id: String, val name: String, val deviceId: String, val device: String, val kind: String, val kindTitle: String,
    val tagId: String? = null, val tag: String? = null, val defaultValue: String? = null, val minValue: Double? = null, val maxValue: Double? = null,
    val requiresApproval: Boolean, val requiresConfirmation: Boolean, val interlockOk: Boolean, val interlockMessage: String? = null,
    val icon: String? = null, val color: String? = null, val machineName: String? = null
)

@Serializable
data class ExecuteCommandRequest(val commandId: String?, val deviceId: String? = null, val tagId: String? = null, val value: String? = null, val reason: String? = null)

@Serializable
data class CommandExecution(
    val id: String, val command: String? = null, val device: String, val kind: String, val value: String? = null, val status: String, val statusTitle: String,
    val requestedBy: String, val requestedAt: String, val approvedBy: String? = null, val executedAt: String? = null, val result: String? = null, val reason: String? = null
)

@Serializable
data class MaintenanceRequest(val machineId: String, val title: String, val description: String?, val type: String, val priority: String, val machineStopped: Boolean)

@Serializable
data class ReportParameter(val name: String, val title: String, val type: String, val defaultValue: String? = null, val options: List<LookupItem>? = null)

@Serializable
data class ReportDefinition(
    val key: String, val title: String, val category: String, val description: String? = null, val icon: String? = null,
    val chartType: String? = null, val parameters: List<ReportParameter> = emptyList()
)

@Serializable
data class ReportColumn(val key: String, val title: String, val type: String, val format: String? = null, val sum: Boolean = false)

@Serializable
data class ReportRunRequest(val key: String, val parameters: Map<String, String?>)

@Serializable
data class ReportResult(
    val key: String, val title: String, val generatedAt: String, val columns: List<ReportColumn>, val rows: List<Map<String, JsonElement>>,
    val summary: Map<String, String>? = null
)

@Serializable
data class Notification(val id: String, val title: String, val body: String? = null, val level: String, val link: String? = null, val createdAt: String, val isRead: Boolean)

@Serializable
data class Telemetry(val tagId: String, val deviceId: String, val machineId: String? = null, val tag: String, val value: Double? = null, val stringValue: String? = null, val timestamp: String, val qualityGood: Boolean)

@Serializable
data class MachineStateChanged(val machineId: String, val state: String, val stateTitle: String, val since: String, val totalCount: Long)

@Serializable
data class LabelPrinter(val name: String, val address: String)

@Serializable
data class LabelRequest(
    val kind: String, val ids: List<String>, val template: String = "medium", val symbology: String = "qr", val copies: Int = 1,
    val printer: String? = null
)

/** نام مجوزها (هم‌نام با NovinERP.Contracts.Permissions). */
object Perm {
    const val DashboardView = "Dashboard.View"
    const val ProductionView = "Production.View"
    const val ProductionReport = "Production.Report"
    const val ProductionRelease = "Production.Release"
    const val ProductionClose = "Production.Close"
    const val ProductionTerminal = "Production.Terminal"
    const val InventoryView = "Inventory.View"
    const val InventoryPost = "Inventory.Post"
    const val MaintenanceRequest = "Maintenance.Request"
    const val IIoTView = "IIoT.View"
    const val AckAlarms = "IIoT.AckAlarms"
    const val RemoteView = "RemoteControl.View"
    const val RemoteExecute = "RemoteControl.Execute"
    const val RemoteApprove = "RemoteControl.Approve"
    const val RemoteEmergencyStop = "RemoteControl.EmergencyStop"
    const val ReportsView = "Reports.View"
}

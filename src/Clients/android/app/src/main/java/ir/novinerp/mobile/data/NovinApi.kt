package ir.novinerp.mobile.data

import okhttp3.RequestBody
import okhttp3.ResponseBody
import retrofit2.Response
import retrofit2.http.Body
import retrofit2.http.Header
import retrofit2.http.Url
import retrofit2.http.GET
import retrofit2.http.POST
import retrofit2.http.Path
import retrofit2.http.Query

/** نقاط پایانی REST نوین ERP (نسخه ۱). */
interface NovinApi {
    @POST("api/v1/auth/login") suspend fun login(@Body request: LoginRequest): LoginResponse
    @POST("api/v1/auth/refresh") suspend fun refresh(@Body request: RefreshRequest): LoginResponse

    @GET("api/v1/dashboard") suspend fun dashboard(): Dashboard
    @GET("api/v1/machines/status") suspend fun machines(): List<MachineStatus>
    @GET("api/v1/machines/{id}/status") suspend fun machine(@Path("id") id: String): MachineStatus

    @GET("api/v1/work-orders") suspend fun workOrders(
        @Query("status") status: String?, @Query("search") search: String?, @Query("page") page: Int = 1, @Query("pageSize") pageSize: Int = 100
    ): PagedResult<WorkOrder>
    @GET("api/v1/work-orders/{id}") suspend fun workOrder(@Path("id") id: String): WorkOrderDetail
    @POST("api/v1/work-orders/{id}/{action}") suspend fun workOrderAction(@Path("id") id: String, @Path("action") action: String): OperationResult

    @POST("api/v1/production/report") suspend fun reportProduction(@Body request: ProductionReportRequest, @Header(IDEMPOTENCY) key: String? = null): OperationResult
    @POST("api/v1/production/operation-action") suspend fun operationAction(@Body request: OperationActionRequest, @Header(IDEMPOTENCY) key: String? = null): OperationResult
    @POST("api/v1/production/downtime") suspend fun downtime(@Body request: DowntimeRequest, @Header(IDEMPOTENCY) key: String? = null): OperationResult
    @POST("api/v1/production/downtime/{machineId}/end") suspend fun endDowntime(
        @Path("machineId") machineId: String, @Query("at") at: String? = null, @Header(IDEMPOTENCY) key: String? = null
    ): OperationResult
    @GET("api/v1/production/downtime-reasons") suspend fun downtimeReasons(): List<DowntimeReason>
    @GET("api/v1/production/machine/{id}/queue") suspend fun machineQueue(@Path("id") id: String): List<QueueEntry>

    @GET("api/v1/inventory/stock") suspend fun stock(@Query("search") search: String?): List<StockBalance>
    @GET("api/v1/inventory/scan/{code}") suspend fun scan(@Path("code") code: String): ItemScan
    @POST("api/v1/inventory/transactions") suspend fun postInventory(@Body request: InventoryPostRequest, @Header(IDEMPOTENCY) key: String? = null): OperationResult
    @GET("api/v1/data/{route}/lookup") suspend fun lookup(@Path("route") route: String, @Query("search") search: String? = null): List<LookupItem>

    @GET("api/v1/iiot/alarms") suspend fun alarms(@Query("activeOnly") activeOnly: Boolean = true): List<Alarm>
    @GET("api/v1/iiot/tags/{id}/history") suspend fun tagHistory(@Path("id") id: String, @Query("from") from: String? = null): List<TagHistoryPoint>
    @POST("api/v1/iiot/alarms/ack-all") suspend fun ackAll(): OperationResult
    @POST("api/v1/iiot/alarms/{id}/ack") suspend fun ackAlarm(@Path("id") id: String, @Body body: AckBody = AckBody())

    @GET("api/v1/remote/commands") suspend fun remoteCommands(@Query("machineId") machineId: String? = null): List<RemoteCommand>
    @POST("api/v1/remote/execute") suspend fun execute(@Body request: ExecuteCommandRequest): CommandExecution
    @GET("api/v1/remote/executions") suspend fun commandLog(): List<CommandExecution>
    @POST("api/v1/remote/executions/{id}/approve") suspend fun approve(@Path("id") id: String): CommandExecution
    @POST("api/v1/remote/executions/{id}/reject") suspend fun reject(@Path("id") id: String): CommandExecution

    @POST("api/v1/maintenance/requests") suspend fun maintenanceRequest(@Body request: MaintenanceRequest, @Header(IDEMPOTENCY) key: String? = null): OperationResult

    @GET("api/v1/reports") suspend fun reports(): List<ReportDefinition>
    @POST("api/v1/reports/run") suspend fun runReport(@Body request: ReportRunRequest): ReportResult

    @GET("api/v1/notifications") suspend fun notifications(): List<Notification>

    @GET("api/v1/labels/printers") suspend fun labelPrinters(): List<LabelPrinter>
    @POST("api/v1/labels/print") suspend fun printLabels(@Body request: LabelRequest): OperationResult

    /** ارسال عمومی برای صف آفلاین (بدنه JSON از پیش سریال‌شده). */
    @POST suspend fun postRaw(@Url url: String, @Body body: RequestBody, @Header(IDEMPOTENCY) key: String): Response<ResponseBody>

    companion object {
        /** هدر استاندارد جلوگیری از ثبت تکراری هنگام ارسال مجدد. */
        const val IDEMPOTENCY = "Idempotency-Key"
    }
}

namespace NovinERP.Contracts;

// ======================= عمومی =======================

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

public sealed class QueryRequest
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
    public string? Search { get; set; }
    public string? SortBy { get; set; }
    public bool Descending { get; set; }
    /// <summary>فیلترها به شکل field=value یا field>value (چندتایی با ;).</summary>
    public string? Filter { get; set; }
}

public sealed record LookupItem(Guid Id, string Text);

public sealed record OperationResult(bool Success, string? Message = null, Guid? Id = null)
{
    public static OperationResult Ok(string? message = null, Guid? id = null) => new(true, message, id);
    public static OperationResult Fail(string message) => new(false, message);
}

public sealed record EntityFieldDto(
    string Name, string Title, string Type, bool Required, bool ReadOnly, bool ShowInGrid,
    int? MaxLength, string? LookupEntity, IReadOnlyList<LookupItem>? EnumValues);

public sealed record EntityMetadataDto(
    string Route, string Title, string Module, string? Icon, bool AllowImport,
    IReadOnlyList<EntityFieldDto> Fields);

// ======================= احراز هویت =======================

/// <param name="TwoFactorCode">کد ۶ رقمی برنامه احراز هویت یا کد بازیابی (برای کاربرانی که ورود دومرحله‌ای دارند).</param>
public sealed record LoginRequest(string UserName, string Password, string? DeviceName = null, string? TwoFactorCode = null);

public sealed record TwoFactorStatusDto(bool Enabled, int RecoveryCodesLeft);

public sealed record TwoFactorSetupDto(string SharedKey, string AuthenticatorUri, string QrSvg);

public sealed record TwoFactorCodeRequest(string Code);

public sealed record TwoFactorDisableRequest(string Password);

public sealed record RecoveryCodesDto(IReadOnlyList<string> Codes);

public sealed record LoginResponse(
    string AccessToken, DateTime ExpiresAt, string RefreshToken,
    UserInfoDto User);

public sealed record RefreshRequest(string RefreshToken);

public sealed record UserInfoDto(
    Guid Id, string UserName, string FullName, string? Email,
    IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions, Guid? SiteId);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record UserDto(Guid Id, string UserName, string FullName, string? Email, string? Phone,
    bool IsActive, IReadOnlyList<string> Roles, DateTime? LastLoginAt, bool TwoFactorEnabled = false);

public sealed record SaveUserRequest(Guid? Id, string UserName, string FullName, string? Email, string? Phone,
    bool IsActive, string? Password, IReadOnlyList<string> Roles);

public sealed record RoleDto(Guid Id, string Name, string? Description, IReadOnlyList<string> Permissions, int UserCount);

public sealed record SaveRoleRequest(Guid? Id, string Name, string? Description, IReadOnlyList<string> Permissions);

// ======================= داشبورد =======================

public sealed record KpiDto(string Key, string Title, double Value, string? Unit, double? Target, double? Change, string? Icon, string? Color);

public sealed record DashboardDto(
    IReadOnlyList<KpiDto> Kpis,
    IReadOnlyList<MachineStatusDto> Machines,
    IReadOnlyList<TrendPointDto> ProductionTrend,
    IReadOnlyList<ParetoItemDto> DowntimePareto,
    IReadOnlyList<ParetoItemDto> ScrapPareto,
    IReadOnlyList<WorkOrderDto> ActiveWorkOrders,
    IReadOnlyList<AlarmDto> ActiveAlarms,
    OeeDto PlantOee);

public sealed record TrendPointDto(DateTime Time, string Label, double Value, double? Value2 = null, double? Target = null);

public sealed record ParetoItemDto(string Label, double Value, double CumulativePercent, string? Color = null);

public sealed record OeeDto(
    Guid? MachineId, string Name, double Availability, double Performance, double Quality, double Oee,
    double PlannedMinutes, double RunMinutes, double DowntimeMinutes, double IdealCycleSeconds,
    double TotalCount, double GoodCount, double ScrapCount)
{
    public static OeeDto Empty(string name) => new(null, name, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}

public sealed record MachineStatusDto(
    Guid Id, string Code, string Name, string? WorkCenter, string State, string StateTitle, DateTime? StateSince,
    double Oee, double Availability, double Performance, double Quality,
    string? CurrentWorkOrder, string? CurrentItem, double? CurrentProgress,
    long TotalCount, IReadOnlyList<TagValueDto> Tags, int ActiveAlarms, bool HasDevice, bool CanRemoteControl);

public sealed record TagValueDto(Guid TagId, string Name, string? DisplayName, double? Value, string? StringValue,
    string? Unit, DateTime? Timestamp, bool QualityGood, string Purpose, double? Min = null, double? Max = null, bool Writable = false);

// ======================= تولید =======================

public sealed record WorkOrderDto(
    Guid Id, string Number, Guid ItemId, string ItemCode, string ItemName,
    decimal PlannedQty, decimal GoodQty, decimal ScrapQty, string Status, string StatusTitle,
    string Priority, DateTime PlannedStart, DateTime PlannedEnd, DateTime? DueDate,
    DateTime? ActualStart, DateTime? ActualEnd, decimal ProgressPercent, bool IsLate, string? SalesOrderNumber);

public sealed record WorkOrderOperationDto(
    Guid Id, int Sequence, string Name, Guid WorkCenterId, string WorkCenter, Guid? MachineId, string? Machine,
    string Status, string StatusTitle, DateTime? PlannedStart, DateTime? PlannedEnd, DateTime? ActualStart, DateTime? ActualEnd,
    decimal GoodQty, decimal ScrapQty, decimal PlannedMinutes, decimal ActualRunMinutes, string? WorkInstructions, bool RequiresInspection);

public sealed record WorkOrderMaterialDto(Guid Id, Guid ItemId, string ItemCode, string ItemName, string? Uom,
    decimal RequiredQty, decimal IssuedQty, decimal AvailableQty, bool Backflush, int? OperationSeq);

public sealed record WorkOrderDetailDto(
    WorkOrderDto Header, IReadOnlyList<WorkOrderOperationDto> Operations, IReadOnlyList<WorkOrderMaterialDto> Materials,
    IReadOnlyList<ProductionReportDto> Reports, CostBreakdownDto Cost, string? Notes);

public sealed record CostBreakdownDto(decimal Material, decimal Labor, decimal Machine, decimal Overhead, decimal Total,
    decimal UnitCost, decimal StandardUnitCost, decimal VariancePercent);

public sealed record CreateWorkOrderRequest(
    Guid ItemId, decimal Quantity, DateTime? PlannedStart, DateTime? DueDate, string? Priority,
    Guid? SalesOrderId, bool Release = false, bool CreateChildOrders = false, string? Notes = null);

public sealed record ProductionReportRequest(
    Guid WorkOrderId, Guid? OperationId, decimal GoodQty, decimal ScrapQty, Guid? ScrapReasonId,
    Guid? EmployeeId, Guid? MachineId, DateTime? StartTime, DateTime? EndTime, string? Remarks,
    bool CompleteOperation = false, string Source = "Manual");

public sealed record ProductionReportDto(Guid Id, DateTime StartTime, DateTime EndTime, string? Operation, string? Employee,
    string? Machine, decimal GoodQty, decimal ScrapQty, string? ScrapReason, string Source, string? CreatedBy);

/// <param name="At">زمان واقعی رویداد (برای ارسال‌های آفلاین با تأخیر)؛ پیش‌فرض: اکنون.</param>
public sealed record OperationActionRequest(Guid OperationId, string Action, Guid? MachineId = null, Guid? EmployeeId = null, string? Remarks = null,
    DateTime? At = null);

public sealed record DowntimeRequest(Guid MachineId, Guid? ReasonId, DateTime? StartTime, DateTime? EndTime, string? Remarks);

public sealed record DowntimeDto(Guid Id, Guid MachineId, string Machine, DateTime StartTime, DateTime? EndTime,
    double DurationMinutes, string? Reason, string? Category, string Source, string? Remarks);

// ======================= برنامه‌ریزی =======================

public sealed record MrpRunRequest(int HorizonDays = 90, bool IncludeForecast = true, bool RespectSafetyStock = true);

public sealed record MrpSuggestionDto(Guid Id, string Type, string TypeTitle, Guid ItemId, string ItemCode, string ItemName,
    int BomLevel, decimal Quantity, DateTime NeedDate, DateTime ReleaseDate, decimal GrossRequirement,
    decimal ProjectedOnHand, string? Pegging, bool IsFirmed, bool IsLate);

public sealed record MrpRunResultDto(Guid RunId, DateTime RunAt, long DurationMs, int ItemsProcessed,
    IReadOnlyList<MrpSuggestionDto> Suggestions);

public sealed record ScheduleRequest(DateTime? From = null, bool FiniteCapacity = true, string Strategy = "EDD");

public sealed record GanttBarDto(Guid Id, Guid WorkOrderId, string WorkOrderNumber, string Label, Guid ResourceId, string Resource,
    DateTime Start, DateTime End, string Status, double Progress, string Color, bool IsLate);

public sealed record GanttResourceDto(Guid Id, string Name, double LoadPercent);

public sealed record ScheduleResultDto(IReadOnlyList<GanttResourceDto> Resources, IReadOnlyList<GanttBarDto> Bars,
    int LateOrders, DateTime Horizon);

public sealed record CapacityLoadDto(Guid WorkCenterId, string WorkCenter, DateTime Day, double AvailableMinutes, double LoadMinutes)
{
    public double LoadPercent => AvailableMinutes <= 0 ? 0 : Math.Round(LoadMinutes * 100 / AvailableMinutes, 1);
}

// ======================= انبار =======================

public sealed record StockBalanceDto(Guid ItemId, string ItemCode, string ItemName, string? Uom, Guid WarehouseId, string Warehouse,
    string? Lot, DateOnly? Expiry, decimal Quantity, decimal Reserved, decimal Available, decimal AverageCost, decimal Value,
    decimal ReorderPoint, bool BelowReorder);

public sealed record InventoryPostRequest(
    string Type, Guid ItemId, Guid WarehouseId, decimal Quantity, decimal? UnitCost = null,
    Guid? ToWarehouseId = null, string? LotNumber = null, DateOnly? ExpiryDate = null,
    string? ReferenceType = null, Guid? ReferenceId = null, string? ReferenceNumber = null, string? Remarks = null);

public sealed record ItemScanDto(Guid ItemId, string Code, string Name, string? Barcode, string? Uom, string Type,
    decimal OnHand, IReadOnlyList<StockBalanceDto> Balances);

public sealed record TraceNodeDto(Guid LotId, string LotNumber, string ItemCode, string ItemName, decimal Quantity,
    string? WorkOrder, string? Supplier, DateOnly? ManufactureDate, IReadOnlyList<TraceNodeDto> Children);

// ======================= کیفیت =======================

public sealed record SpcPointDto(int Subgroup, DateTime Time, double Mean, double Range, bool OutOfControl, string? Rule);

public sealed record SpcResultDto(Guid CharacteristicId, string Name, string? Unit, double? Lsl, double? Usl, double? Nominal,
    double GrandMean, double MeanRange, double StdDev,
    double Ucl, double Lcl, double UclR, double LclR, double Cp, double Cpk, double Pp, double Ppk,
    int SampleCount, IReadOnlyList<SpcPointDto> Points, IReadOnlyList<HistogramBinDto> Histogram);

public sealed record HistogramBinDto(double From, double To, int Count);

public sealed record MeasurementEntry(Guid CharacteristicId, double? Value, bool? Passed);

public sealed record RecordInspectionRequest(Guid? InspectionId, Guid? InspectionPlanId, Guid ItemId, Guid? WorkOrderId, Guid? LotId,
    string Type, decimal InspectedQty, IReadOnlyList<MeasurementEntry> Measurements, string? Notes, Guid? MachineId = null);

// ======================= نگهداری و تعمیرات =======================

public sealed record MaintenanceKpiDto(Guid MachineId, string Machine, double MtbfHours, double MttrHours,
    int Failures, double Availability, decimal TotalCost, int OpenOrders, int OverduePm);

public sealed record MaintenanceRequestDto(Guid MachineId, string Title, string? Description, string Type, string Priority,
    bool MachineStopped);

// ======================= IIoT و کنترل از راه دور =======================

public sealed record AlarmDto(Guid Id, string Message, string Severity, string SeverityTitle, string State, DateTime RaisedAt,
    DateTime? AcknowledgedAt, string? AcknowledgedBy, DateTime? ClearedAt, double? Value, Guid? MachineId, string? Machine, string? Tag);

public sealed record DeviceStatusDto(Guid Id, string Code, string Name, string Protocol, string Endpoint, string Status,
    DateTime? LastSeenAt, string? LastError, int TagCount, string? Machine, bool AllowRemoteControl);

public sealed record TelemetryDto(Guid TagId, Guid DeviceId, Guid? MachineId, string Tag, double? Value, string? StringValue, DateTime Timestamp, bool QualityGood);

public sealed record TagHistoryPointDto(DateTime Time, double Value, double? Min = null, double? Max = null);

public sealed record RemoteCommandDto(Guid Id, string Name, Guid DeviceId, string Device, string Kind, string KindTitle,
    Guid? TagId, string? Tag, string? DefaultValue, double? MinValue, double? MaxValue, bool RequiresApproval,
    bool RequiresConfirmation, bool InterlockOk, string? InterlockMessage, string? Icon, string? Color, string? MachineName);

public sealed record ExecuteCommandRequest(Guid? CommandId, Guid? DeviceId, Guid? TagId, string? Value, string? Reason, string? Kind = null);

public sealed record CommandExecutionDto(Guid Id, string? Command, string Device, string Kind, string? Value, string Status, string StatusTitle,
    string RequestedBy, DateTime RequestedAt, string? ApprovedBy, DateTime? ExecutedAt, string? Result, string? Reason);

public sealed record DeviceTestResult(bool Success, string Message, long LatencyMs, IReadOnlyList<TagValueDto> Values);

// ======================= گزارش‌ها =======================

public sealed record ReportParameterDto(string Name, string Title, string Type, string? DefaultValue, IReadOnlyList<LookupItem>? Options = null);

public sealed record ReportDefinitionDto(string Key, string Title, string Category, string? Description, string? Icon,
    string? ChartType, IReadOnlyList<ReportParameterDto> Parameters);

public sealed record ReportColumnDto(string Key, string Title, string Type, string? Format = null, bool Sum = false);

public sealed record ReportResultDto(string Key, string Title, DateTime GeneratedAt, IReadOnlyList<ReportColumnDto> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows, string? ChartType, string? ChartLabelColumn,
    IReadOnlyList<string>? ChartValueColumns, IReadOnlyDictionary<string, string>? Summary);

public sealed record ReportRunRequest(string Key, Dictionary<string, string?> Parameters);

// ======================= ورود و خروج داده =======================

public sealed record ImportResultDto(int Total, int Inserted, int Updated, int Failed, IReadOnlyList<string> Errors);

// ======================= اعلان =======================

public sealed record NotificationDto(Guid Id, string Title, string? Body, string Level, string? Link, DateTime CreatedAt, bool IsRead);

public sealed record SearchResultDto(string Type, string TypeTitle, Guid Id, string Title, string? Subtitle, string Link, string? Icon);

// ------------------------------------------------------------------ پشتیبان‌گیری و بازیابی
/// <summary>فایل پشتیبان. Kind: backup (دستی/خودکار)، prerestore (خودکار پیش از بازیابی)، upload (بارگذاری‌شده).</summary>
public sealed record BackupFileDto(string Name, long SizeBytes, DateTime CreatedAt, string Kind, string KindTitle);

/// <summary>بازیابی پایگاه داده؛ رمز عبور کاربر جاری برای تأیید دوباره الزامی است.</summary>
public sealed record RestoreBackupRequest(string Password);

public sealed record RestoreResultDto(string Restored, string SafetyBackup, string Message);

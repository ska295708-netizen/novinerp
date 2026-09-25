namespace NovinERP.Application.Abstractions;

/// <summary>
/// دروازهٔ حالت نگهداری (مثلاً هنگام بازیابی پشتیبان): کارهای پس‌زمینه پیش از دسترسی به پایگاه داده مجوز می‌گیرند،
/// ورود به حالت نگهداری تا پایان کارهای در جریان صبر می‌کند و درخواست‌های جدید تا پایان آن رد می‌شوند.
/// پس از هر بازیابی <see cref="Generation"/> افزایش می‌یابد تا کش‌های زمان اجرا دوباره بارگذاری شوند.
/// </summary>
public sealed class MaintenanceGate
{
    private readonly object _sync = new();
    private int _running;
    private TaskCompletionSource? _drained;
    private TaskCompletionSource _opened = CompletedSource();

    public bool IsActive { get; private set; }
    public string? Message { get; private set; }
    public int Generation { get; private set; }

    /// <summary>مجوز انجام یک کار کوتاه روی پایگاه داده؛ در حالت نگهداری null برمی‌گرداند.</summary>
    public IDisposable? TryBeginWork()
    {
        lock (_sync)
        {
            if (IsActive) return null;
            _running++;
            return new Lease(this);
        }
    }

    /// <summary>مانند <see cref="TryBeginWork"/> ولی تا پایان حالت نگهداری صبر می‌کند.</summary>
    public async Task<IDisposable> BeginWorkAsync(CancellationToken ct = default)
    {
        while (true)
        {
            Task wait;
            lock (_sync)
            {
                if (!IsActive)
                {
                    _running++;
                    return new Lease(this);
                }
                wait = _opened.Task;
            }
            await wait.WaitAsync(ct);
        }
    }

    /// <summary>ورود به حالت نگهداری؛ اگر کارهای در جریان تا مهلت تمام نشوند، خطا می‌دهد و حالت نگهداری لغو می‌شود.</summary>
    public async Task<IAsyncDisposable> EnterAsync(string message, TimeSpan drainTimeout, CancellationToken ct = default)
    {
        Task drained;
        lock (_sync)
        {
            if (IsActive) throw new BusinessException("عملیات نگهداری دیگری در جریان است؛ کمی بعد دوباره تلاش کنید.");
            IsActive = true;
            Message = message;
            _opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_running == 0) _drained.TrySetResult();
            drained = _drained.Task;
        }
        try
        {
            await drained.WaitAsync(drainTimeout, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            Exit();
            throw new BusinessException("کارهای پس‌زمینه در زمان مقرر متوقف نشدند؛ عملیات انجام نشد. دوباره تلاش کنید.");
        }
        return new Scope(this);
    }

    /// <summary>اعلام تغییر داده‌های زیربنایی (پس از بازیابی) تا سرویس‌های دارای کش، وضعیت خود را از نو بخوانند.</summary>
    public void MarkDataReplaced()
    {
        lock (_sync) Generation++;
    }

    private void EndWork()
    {
        lock (_sync)
        {
            _running--;
            if (_running == 0) _drained?.TrySetResult();
        }
    }

    private void Exit()
    {
        TaskCompletionSource opened;
        lock (_sync)
        {
            IsActive = false;
            Message = null;
            _drained = null;
            opened = _opened;
        }
        opened.TrySetResult();
    }

    private static TaskCompletionSource CompletedSource()
    {
        var tcs = new TaskCompletionSource();
        tcs.SetResult();
        return tcs;
    }

    private sealed class Lease(MaintenanceGate gate) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) gate.EndWork();
        }
    }

    private sealed class Scope(MaintenanceGate gate) : IAsyncDisposable
    {
        private int _disposed;
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) gate.Exit();
            return ValueTask.CompletedTask;
        }
    }
}

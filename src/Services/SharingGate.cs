namespace UltimateControlCenter.Services;

/// <summary>Serialize listener changes. A delayed sign-in task can never overrule a later decision.</summary>
internal sealed class SharingGate
{
    private readonly SemaphoreSlim _gate=new(1,1);
    private int _changed;
    private volatile bool _disposed;

    internal async Task<bool> ChangeAsync(Func<Task<bool>> apply, bool startup=false, bool shutdown=false)
    {
        if (!startup)Interlocked.Exchange(ref _changed,1);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || startup && Volatile.Read(ref _changed)!=0)return false;
            if (shutdown)_disposed=true;
            return await apply().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}

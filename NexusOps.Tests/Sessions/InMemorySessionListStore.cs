using NexusOps.AgentHost.Services;

namespace NexusOps.Tests.Sessions;

public enum SessionListOp { Append, Read, Refresh, Delete }

/// <summary>
/// An in-memory <see cref="ISessionListStore"/> with call recording, failure and hang injection, and
/// gated appends, so atomicity and the time bound can be tested offline (021 research D6).
/// </summary>
public sealed class InMemorySessionListStore : ISessionListStore
{
    private sealed record Pending(string Key, IReadOnlyList<string> Elements, int Max, TimeSpan Ttl, TaskCompletionSource Done)
    {
        /// <summary>Set once applied; a released append is never applied again.</summary>
        public bool Released { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, List<string>> _lists = [];
    private readonly Dictionary<string, TimeSpan> _ttls = [];
    private readonly List<(SessionListOp Op, string Key)> _calls = [];
    private readonly Dictionary<SessionListOp, Exception> _failures = [];
    private readonly HashSet<SessionListOp> _hangs = [];
    private readonly List<TaskCompletionSource> _hung = [];
    private readonly List<Pending> _pending = [];
    private bool _holdAppends;

    // ---- inspection ----

    public IReadOnlyList<(SessionListOp Op, string Key)> Calls { get { lock (_gate) return [.. _calls]; } }

    public int CallCount(SessionListOp op) { lock (_gate) return _calls.Count(c => c.Op == op); }

    public IReadOnlyList<string> ElementsOf(string key)
    {
        lock (_gate) return _lists.TryGetValue(key, out var l) ? [.. l] : [];
    }

    public TimeSpan? TtlOf(string key)
    {
        lock (_gate) return _ttls.TryGetValue(key, out var t) ? t : null;
    }

    public bool Exists(string key) { lock (_gate) return _lists.ContainsKey(key); }

    public void SeedRaw(string key, TimeSpan? ttl, params string[] elements)
    {
        lock (_gate)
        {
            _lists[key] = [.. elements];
            if (ttl is { } t) _ttls[key] = t; else _ttls.Remove(key);
        }
    }

    // ---- controls ----

    public void FailOn(SessionListOp op, Exception ex) { lock (_gate) _failures[op] = ex; }

    public void HangOn(SessionListOp op) { lock (_gate) _hangs.Add(op); }

    /// <summary>Ends an outage: later calls to <paramref name="op"/> neither fail nor hang.</summary>
    public void Recover(SessionListOp op) { lock (_gate) { _failures.Remove(op); _hangs.Remove(op); } }

    /// <summary>Faults every hung call, as a late failure of an abandoned command would.</summary>
    public void FaultHung(Exception ex)
    {
        TaskCompletionSource[] hung;
        lock (_gate) { hung = [.. _hung]; _hung.Clear(); }
        foreach (var h in hung) h.TrySetException(ex);
    }

    public void HoldAppends() { lock (_gate) _holdAppends = true; }

    public int PendingAppends { get { lock (_gate) return _pending.Count; } }

    public async Task WaitForPendingAppendsAsync(int n)
    {
        while (PendingAppends < n) await Task.Delay(1);
    }

    public void ReleaseAppend(int ordinal)
    {
        Pending p;
        lock (_gate)
        {
            p = _pending[ordinal];
            if (p.Released) return;
            p.Released = true;
            ApplyAppend(p.Key, p.Elements, p.Max, p.Ttl);
        }
        p.Done.TrySetResult();
    }

    public void ReleaseAll()
    {
        List<Pending> all;
        lock (_gate)
        {
            all = [.. _pending.Where(p => !p.Released)];
            foreach (var p in all) { p.Released = true; ApplyAppend(p.Key, p.Elements, p.Max, p.Ttl); }
            _pending.Clear();
            _holdAppends = false;
        }
        foreach (var p in all) p.Done.TrySetResult();
    }

    // ---- ISessionListStore ----

    public Task AppendAsync(string key, IReadOnlyList<string> elements, int maxElements, TimeSpan ttl)
    {
        lock (_gate)
        {
            _calls.Add((SessionListOp.Append, key));
            if (Gate(SessionListOp.Append) is { } gated) return gated;
            if (elements.Count == 0) return Task.CompletedTask;
            if (_holdAppends)
            {
                var p = new Pending(key, elements, maxElements, ttl, new(TaskCreationOptions.RunContinuationsAsynchronously));
                _pending.Add(p);
                return p.Done.Task;
            }
            ApplyAppend(key, elements, maxElements, ttl);
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyList<string>> ReadAsync(string key)
    {
        lock (_gate)
        {
            _calls.Add((SessionListOp.Read, key));
            if (Gate(SessionListOp.Read) is { } gated) return Typed(gated);
            return Task.FromResult<IReadOnlyList<string>>(_lists.TryGetValue(key, out var l) ? [.. l] : []);
        }
    }

    public Task RefreshAsync(string key, TimeSpan ttl)
    {
        lock (_gate)
        {
            _calls.Add((SessionListOp.Refresh, key));
            if (Gate(SessionListOp.Refresh) is { } gated) return gated;
            if (_lists.ContainsKey(key)) _ttls[key] = ttl;
            return Task.CompletedTask;
        }
    }

    public Task<bool> DeleteAsync(string key)
    {
        lock (_gate)
        {
            _calls.Add((SessionListOp.Delete, key));
            if (Gate(SessionListOp.Delete) is { } gated) return Typed<bool>(gated, false);
            _ttls.Remove(key);
            return Task.FromResult(_lists.Remove(key));
        }
    }

    // Caller holds _gate.
    private Task? Gate(SessionListOp op)
    {
        if (_failures.TryGetValue(op, out var ex)) return Task.FromException(ex);
        if (_hangs.Contains(op))
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _hung.Add(tcs);
            return tcs.Task;
        }
        return null;
    }

    private static async Task<IReadOnlyList<string>> Typed(Task t)
    {
        await t;
        return [];
    }

    private static async Task<T> Typed<T>(Task t, T result)
    {
        await t;
        return result;
    }

    // Caller holds _gate.
    private void ApplyAppend(string key, IReadOnlyList<string> elements, int max, TimeSpan ttl)
    {
        if (!_lists.TryGetValue(key, out var list)) _lists[key] = list = [];
        list.AddRange(elements);
        if (list.Count > max) list.RemoveRange(0, list.Count - max);
        _ttls[key] = ttl;
    }
}

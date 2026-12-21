using RoadGuardSystem.Repositories.Processing;

namespace RoadGuardSystem.Services.Processing.Worker;

/// <summary>Bounded process-local scheduling only; never an authority, lease or durable GPS result.</summary>
public sealed class AiVideoSourceCooldowns
{
    private const int MaximumEntries = 1024;
    private readonly object _gate = new();
    private readonly Dictionary<(string Configuration, AiVideoSourceIdentity Source), DateTimeOffset> _due = [];

    public HashSet<AiVideoSourceIdentity> Deferred(string configuration, DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var key in _due.Where(x => x.Value <= now).Select(x => x.Key).ToArray()) _due.Remove(key);
            return _due.Where(x => x.Key.Configuration == configuration).Select(x => x.Key.Source).ToHashSet();
        }
    }

    public void Defer(string configuration, AiVideoSourceIdentity source, DateTimeOffset now, TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero || delay > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(delay));
        lock (_gate)
        {
            var key = (configuration, source);
            if (_due.Count >= MaximumEntries && !_due.ContainsKey(key))
                _due.Remove(_due.MinBy(x => x.Value).Key);
            _due[key] = now.Add(delay);
        }
    }

    public void Clear(string configuration, AiVideoSourceIdentity source)
    {
        lock (_gate) _due.Remove((configuration, source));
    }
}

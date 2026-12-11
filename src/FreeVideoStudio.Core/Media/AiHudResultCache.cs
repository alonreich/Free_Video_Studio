using System;
using System.Collections.Generic;

namespace FreeVideoStudio.Core.Media;

public readonly record struct AiHudCacheKey(string SourceFingerprint, string FrameKey, string Model)
{
    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(SourceFingerprint)
     && !string.IsNullOrWhiteSpace(FrameKey)
     && !string.IsNullOrWhiteSpace(Model);
}

public sealed class AiHudResultCache
{
    public const int DefaultCapacity = 16;

    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Dictionary<AiHudCacheKey, AiHudDetectionResult> _entries = new();
    private readonly LinkedList<AiHudCacheKey> _order = new();

    public AiHudResultCache(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public bool TryGet(AiHudCacheKey key, out AiHudDetectionResult? result)
    {
        result = null;
        if (!key.IsComplete) return false;
        lock (_gate) return _entries.TryGetValue(key, out result);
    }

    public int RemoveSource(string sourceFingerprint)
    {
        lock (_gate)
        {
            var gone = new List<AiHudCacheKey>();
            foreach (AiHudCacheKey key in _entries.Keys)
                if (string.Equals(key.SourceFingerprint, sourceFingerprint, StringComparison.Ordinal)) gone.Add(key);
            foreach (AiHudCacheKey key in gone)
            {
                _entries.Remove(key);
                _order.Remove(key);
            }
            return gone.Count;
        }
    }

    public void Store(AiHudCacheKey key, AiHudDetectionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!key.IsComplete || result.Outcome != AiHudOutcome.Success) return;

        lock (_gate)
        {
            if (_entries.ContainsKey(key))
            {
                _entries[key] = result;
                return;
            }

            _entries[key] = result;
            _order.AddLast(key);
            while (_entries.Count > _capacity && _order.First != null)
            {
                _entries.Remove(_order.First.Value);
                _order.RemoveFirst();
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
        }
    }
}

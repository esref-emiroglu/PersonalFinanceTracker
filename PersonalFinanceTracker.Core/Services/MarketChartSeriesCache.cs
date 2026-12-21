using System.Collections.Concurrent;

namespace PersonalFinanceTracker.Core;

internal sealed class MarketChartSeriesCache
{
    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _ttl;
    private readonly Func<DateTime> _utcNow;

    internal MarketChartSeriesCache(TimeSpan? ttl = null, Func<DateTime>? utcNow = null)
    {
        _ttl = ttl ?? TimeSpan.FromSeconds(90);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    internal static string BuildKey(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        string rangeKey)
        => $"{(symbol ?? string.Empty).Trim().ToUpperInvariant()}|{(int)assetType}|{(currencyCode ?? string.Empty).Trim().ToUpperInvariant()}|{(rangeKey ?? string.Empty).Trim().ToUpperInvariant()}";

    internal bool TryGet(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        string rangeKey,
        out MarketAssetSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(symbol))
            return false;

        var key = BuildKey(symbol, assetType, currencyCode, rangeKey);
        if (!_entries.TryGetValue(key, out var entry))
            return false;

        if (_utcNow() - entry.StoredAtUtc >= _ttl)
        {
            _entries.TryRemove(key, out _);
            return false;
        }

        snapshot = entry.Snapshot;
        return true;
    }

    internal void Set(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        string rangeKey,
        MarketAssetSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(symbol) || snapshot is null || snapshot.History.Count == 0)
            return;

        var key = BuildKey(symbol, assetType, currencyCode, rangeKey);
        _entries[key] = new CacheEntry(snapshot, _utcNow());
    }

    internal void InvalidateSymbol(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode)
    {
        if (string.IsNullOrWhiteSpace(symbol))
            return;

        var prefix = $"{symbol.Trim().ToUpperInvariant()}|{(int)assetType}|{(currencyCode ?? string.Empty).Trim().ToUpperInvariant()}|";
        foreach (var key in _entries.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                _entries.TryRemove(key, out _);
        }
    }

    internal void Clear() => _entries.Clear();

    private sealed record CacheEntry(MarketAssetSnapshot Snapshot, DateTime StoredAtUtc);
}

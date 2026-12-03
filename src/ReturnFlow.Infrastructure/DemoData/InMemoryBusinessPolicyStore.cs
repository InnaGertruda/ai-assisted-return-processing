using System.Collections.Concurrent;
using ReturnFlow.Application;

namespace ReturnFlow.Infrastructure.DemoData;

public sealed class InMemoryBusinessPolicyStore : IBusinessPolicyStore
{
    private readonly ConcurrentDictionary<string, BusinessPolicySnapshot> _policies =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _inFlight =
        new(StringComparer.Ordinal);

    public Task<BusinessPolicySnapshot> GetAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(sessionId);
        return _policies.TryGetValue(normalized, out var policy)
            ? Task.FromResult(policy)
            : throw new DemoResourceNotFoundException();
    }

    public Task<BusinessPolicySnapshot?> SetBrRet011Async(
        string sessionId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(sessionId);
        if (!_policies.ContainsKey(normalized))
        {
            return Task.FromResult<BusinessPolicySnapshot?>(null);
        }

        if (IsExecutionInProgress(normalized))
        {
            throw new DemoRequestException("POLICY_UPDATE_BLOCKED_IN_FLIGHT");
        }

        var updated = _policies[normalized] with { BrRet011Enabled = enabled };
        _policies[normalized] = updated;
        return Task.FromResult<BusinessPolicySnapshot?>(updated);
    }

    public Task<BusinessPolicySnapshot?> SetShippingRefundPolicyAsync(
        string sessionId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        // Legacy endpoint compatibility: SHIP-REFUND used to be the public parent ID.
        return SetBrRet011Async(sessionId, enabled, cancellationToken);
    }

    public Task<BusinessPolicySnapshot?> SetShippingRefundBlackFridayAsync(
        string sessionId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(sessionId);
        if (!_policies.ContainsKey(normalized))
            return Task.FromResult<BusinessPolicySnapshot?>(null);
        if (IsExecutionInProgress(normalized))
            throw new DemoRequestException("POLICY_UPDATE_BLOCKED_IN_FLIGHT");

        var updated = _policies[normalized] with { ShippingRefundBlackFridayEnabled = enabled };
        _policies[normalized] = updated;
        return Task.FromResult<BusinessPolicySnapshot?>(updated);
    }

    public Task InitializeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(sessionId);
        _policies[normalized] = BusinessPolicySnapshot.Default;
        return Task.CompletedTask;
    }

    public Task ResetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(sessionId);
        if (_policies.ContainsKey(normalized))
        {
            _policies[normalized] = BusinessPolicySnapshot.Default;
        }

        return Task.CompletedTask;
    }

    public Task RemoveSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(sessionId);
        _policies.TryRemove(normalized, out _);
        _inFlight.TryRemove(normalized, out _);
        return Task.CompletedTask;
    }

    public bool TryBeginExecution(string sessionId)
    {
        var normalized = Normalize(sessionId);
        if (!_policies.ContainsKey(normalized))
        {
            return false;
        }

        _inFlight.AddOrUpdate(normalized, 1, (_, current) => current + 1);
        return true;
    }

    public void EndExecution(string sessionId)
    {
        var normalized = Normalize(sessionId);
        while (_inFlight.TryGetValue(normalized, out var current))
        {
            if (current <= 1)
            {
                if (_inFlight.TryRemove(normalized, out _))
                {
                    return;
                }

                continue;
            }

            if (_inFlight.TryUpdate(normalized, current - 1, current))
            {
                return;
            }
        }
    }

    public bool IsExecutionInProgress(string sessionId) =>
        _inFlight.TryGetValue(Normalize(sessionId), out var count)
        && count > 0;

    private static string Normalize(string sessionId) => sessionId.Trim();
}

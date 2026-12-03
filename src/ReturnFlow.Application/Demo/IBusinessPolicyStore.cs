namespace ReturnFlow.Application;

public interface IBusinessPolicyStore
{
    Task<BusinessPolicySnapshot> GetAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task<BusinessPolicySnapshot?> SetBrRet011Async(
        string sessionId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task<BusinessPolicySnapshot?> SetShippingRefundPolicyAsync(
        string sessionId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task<BusinessPolicySnapshot?> SetShippingRefundBlackFridayAsync(
        string sessionId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task InitializeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task ResetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task RemoveSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    bool TryBeginExecution(string sessionId);

    void EndExecution(string sessionId);

    bool IsExecutionInProgress(string sessionId);
}

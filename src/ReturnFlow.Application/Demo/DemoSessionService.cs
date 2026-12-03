namespace ReturnFlow.Application;

public sealed class DemoSessionService
{
    private readonly IDemoDataStore _dataStore;
    private readonly IBusinessPolicyStore _policyStore;
    private readonly IDemoSessionIdGenerator _idGenerator;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _sessionLifetime;

    public DemoSessionService(
        IDemoDataStore dataStore,
        IBusinessPolicyStore policyStore,
        IDemoSessionIdGenerator idGenerator,
        TimeProvider timeProvider,
        TimeSpan sessionLifetime)
    {
        ArgumentNullException.ThrowIfNull(dataStore);
        ArgumentNullException.ThrowIfNull(policyStore);
        ArgumentNullException.ThrowIfNull(idGenerator);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (sessionLifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sessionLifetime),
                "Session lifetime must be positive.");
        }

        _dataStore = dataStore;
        _policyStore = policyStore;
        _idGenerator = idGenerator;
        _timeProvider = timeProvider;
        _sessionLifetime = sessionLifetime;
    }

    public Task<IReadOnlyList<DemoScenarioSummary>> GetScenariosAsync(
        CancellationToken cancellationToken = default) =>
        _dataStore.GetScenariosAsync(cancellationToken);

    public async Task<DemoSessionSnapshot> CreateSessionAsync(
        string scenarioId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            throw new DemoRequestException("SCENARIO_ID_REQUIRED");
        }

        var now = _timeProvider.GetUtcNow();
        await _dataStore.DeleteExpiredSessionsAsync(now, cancellationToken);
        var newSessionId = _idGenerator.Create();
        await _policyStore.InitializeSessionAsync(newSessionId, cancellationToken);

        var session = await _dataStore.CreateSessionAsync(
            newSessionId,
            scenarioId.Trim(),
            now,
            now.Add(_sessionLifetime),
            cancellationToken);

        if (session is null)
        {
            await _policyStore.RemoveSessionAsync(newSessionId, cancellationToken);
            throw new DemoRequestException("SCENARIO_NOT_FOUND");
        }
        return session;
    }

    public async Task<DemoOrderWorkspaceSnapshot> CreateOrderWorkspaceAsync(
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        await _dataStore.DeleteExpiredSessionsAsync(now, cancellationToken);
        var newSessionId = _idGenerator.Create();
        await _policyStore.InitializeSessionAsync(newSessionId, cancellationToken);
        var workspace = await _dataStore.CreateOrderWorkspaceAsync(
            newSessionId,
            now,
            now.Add(_sessionLifetime),
            cancellationToken);
        return workspace;
    }

    public async Task<DemoOrderWorkspaceSnapshot> GetOrderWorkspaceAsync(
        string sessionId,
        CancellationToken cancellationToken = default) =>
        await _dataStore.GetOrderWorkspaceAsync(
            sessionId,
            _timeProvider.GetUtcNow(),
            cancellationToken)
        ?? throw new DemoResourceNotFoundException();

    public async Task<DemoOrderSummary> GetOrderAsync(
        string sessionId,
        string orderId,
        CancellationToken cancellationToken = default)
    {
        var order = await _dataStore.GetOrderAsync(
            sessionId,
            orderId,
            _timeProvider.GetUtcNow(),
            cancellationToken);

        return order ?? throw new DemoResourceNotFoundException();
    }

    public async Task<IReadOnlyList<DemoReturnCaseSummary>> GetReturnCasesAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var cases = await _dataStore.GetReturnCasesAsync(
            sessionId,
            _timeProvider.GetUtcNow(),
            cancellationToken);

        return cases ?? throw new DemoResourceNotFoundException();
    }

    public async Task<DemoSessionSnapshot> ResetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var session = await _dataStore.ResetSessionAsync(
            sessionId,
            now,
            now.Add(_sessionLifetime),
            cancellationToken);
        if (session is null)
        {
            await _policyStore.RemoveSessionAsync(sessionId, cancellationToken);
            throw new DemoResourceNotFoundException();
        }

        await _policyStore.ResetSessionAsync(session.SessionId, cancellationToken);
        return session;
    }

    public async Task<DemoOrderWorkspaceSnapshot> ResetOrderWorkspaceAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var workspace = await _dataStore.ResetOrderWorkspaceAsync(
            sessionId,
            now,
            now.Add(_sessionLifetime),
            cancellationToken);
        if (workspace is null)
        {
            await _policyStore.RemoveSessionAsync(sessionId, cancellationToken);
            throw new DemoResourceNotFoundException();
        }

        return workspace;
    }
}

public sealed class DemoRequestException(string reasonCode) : Exception(reasonCode)
{
    public string ReasonCode { get; } = reasonCode;
}

public sealed class DemoResourceNotFoundException : Exception
{
    public const string SafeReasonCode = "DEMO_RESOURCE_NOT_FOUND";

    public DemoResourceNotFoundException()
        : base(SafeReasonCode)
    {
    }
}

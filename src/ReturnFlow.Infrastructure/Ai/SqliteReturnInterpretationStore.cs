using System.Data;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ReturnFlow.Application;
using ReturnFlow.Domain;
using ReturnFlow.Infrastructure.Persistence;

namespace ReturnFlow.Infrastructure.Ai;

public sealed class SqliteReturnInterpretationStore(
    ReturnFlowDbContext dbContext,
    IBusinessPolicyStore policyStore,
    IBusinessRuleRegistry? ruleRegistry = null)
    : IReturnInterpretationStore
{
    private const int MaximumBusyAttempts = 4;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IBusinessRuleRegistry ruleRegistry = ruleRegistry ?? BusinessRuleRegistry.LoadDefault();
    private readonly ShippingRefundPolicyEvaluator shippingRefundEvaluator = new(
        ruleRegistry ?? BusinessRuleRegistry.LoadDefault());

    public async Task<ReturnInterpretationContext?> GetContextAsync(string sessionId, string orderId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var session = await dbContext.DemoSessions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == sessionId && x.ExpiresAt > now, cancellationToken);
        var order = await dbContext.Orders.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == orderId && x.DemoSessionId == sessionId,
            cancellationToken);
        if (session is null || order is null)
        {
            return null;
        }

        var orderItems = await dbContext.OrderItems.AsNoTracking()
            .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId)
            .OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var returnItems = await dbContext.ReturnItems.AsNoTracking()
            .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId)
            .ToListAsync(cancellationToken);
        var shippingAlreadyRefunded = await dbContext.ReturnCases.AsNoTracking()
            .AnyAsync(x => x.OrderId == orderId && x.DemoSessionId == sessionId
                && x.ShippingRefundAdjustmentMinorUnits > 0, cancellationToken);
        var policy = await policyStore.GetAsync(sessionId, cancellationToken);
        var shippingAllowed = policy.DeliveryChargeReturnsAllowed;
        var summaries = orderItems.Select(item =>
        {
            var matching = returnItems.Where(x => x.OrderItemId == item.Id).ToArray();
            var capacity = ReturnCapacity.Calculate(item.PurchasedQuantity, matching.Select(x => (x.State, x.Quantity)));
            var shipping = item.LineType == OrderLineType.ShippingCharge;
            return new DemoOrderItemSummary(item.Id, item.ProductCode, item.ProductName,
                capacity.PurchasedQuantity, capacity.ActiveAllocatedQuantity,
                capacity.CompletedConsumedQuantity,
                shipping
                    ? shippingAllowed
                        ? capacity.AvailableQuantity
                        : 0
                    : capacity.AvailableQuantity,
                matching.Select(x => x.ReturnCaseId).Distinct().Order().ToArray(),
                item.LineType.ToString(), item.OriginalChargeMinorUnits,
                shipping
                    ? shippingAllowed
                        ? "Returnable"
                        : "NotReturnable"
                    : "Returnable",
                item.OriginalPaidUnitPriceMinorUnits,
                item.CurrencyCode,
                checked(item.PurchasedQuantity * item.OriginalPaidUnitPriceMinorUnits));
        }).ToArray();
        return new ReturnInterpretationContext(sessionId, order.ReplayScenarioId, orderId, summaries,
            summaries.SingleOrDefault(x => x.LineType == "ShippingCharge")?.OriginalChargeMinorUnits ?? 0,
            order.CurrencyCode,
            policy,
            order.DestinationCountryCode,
            order.PurchaseCampaignCode,
            shippingAlreadyRefunded);
    }

    public async Task<IdempotencyCheckResult> CheckIdempotencyAsync(
        string sessionId, string submissionKey, string payloadHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await FindIdempotencyAsync(sessionId, submissionKey, now, cancellationToken);
        return existing is null
            ? new IdempotencyCheckResult(IdempotencyCheckStatus.NotFound)
            : existing.Value.PayloadHash == payloadHash
                ? new IdempotencyCheckResult(IdempotencyCheckStatus.Match, existing.Value.Trace)
                : new IdempotencyCheckResult(IdempotencyCheckStatus.Conflict);
    }

    public Task<StoredTraceResult> SaveTraceAsync(
        AiExecutionTrace trace, string submissionKey, string payloadHash, CancellationToken cancellationToken) =>
        ExecuteWriteAsync(async transaction =>
        {
            var existing = await FindIdempotencyInTransactionAsync(trace.DemoSessionId, submissionKey, cancellationToken);
            if (existing is not null)
            {
                if (existing.Value.PayloadHash != payloadHash) throw new AiSubmissionConflictException();
                await transaction.RollbackAsync(cancellationToken);
                return new StoredTraceResult(existing.Value.Trace, true);
            }

            AddTraceAndIdempotency(trace, submissionKey, payloadHash);
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new StoredTraceResult(trace, false);
        }, cancellationToken);

    public Task<StoredTraceResult> CommitAsync(ReturnCommitRequest request, CancellationToken cancellationToken) =>
        ExecuteWriteAsync(async transaction =>
        {
            var intake = request.Intake;
            var sessionId = intake.DemoSessionId.Trim();
            var submissionKey = intake.SubmissionKey.Trim();
            var existing = await FindIdempotencyInTransactionAsync(sessionId, submissionKey, cancellationToken);
            if (existing is not null)
            {
                if (existing.Value.PayloadHash != request.PayloadHash) throw new AiSubmissionConflictException();
                await transaction.RollbackAsync(cancellationToken);
                return new StoredTraceResult(existing.Value.Trace, true);
            }

            var now = request.PreCommitTrace.ReceivedAt;
            var orderId = intake.SelectedOrderId.Trim();
            var sessionExists = await dbContext.DemoSessions.AsNoTracking().AnyAsync(
                x => x.Id == sessionId && x.ExpiresAt > now, cancellationToken);
            var order = await dbContext.Orders.AsNoTracking().SingleOrDefaultAsync(
                x => x.Id == orderId && x.DemoSessionId == sessionId, cancellationToken);
            if (!sessionExists || order is null) throw new AiResourceNotFoundException();

            var requested = request.Proposal.Items
                .GroupBy(x => x.CandidateOrderItemId!, StringComparer.Ordinal)
                .Select(x => new RequestedLine(x.Key, x.Sum(item => item.RequestedQuantity!.Value)))
                .OrderBy(x => x.OrderItemId, StringComparer.Ordinal).ToArray();
            if (requested.Length == 0 || requested.Any(x => x.Quantity <= 0))
            {
                return new StoredTraceResult(await SaveBusinessRejectionAsync(request, submissionKey,
                    "AUTHORITATIVE_QUANTITY_INVALID",
                    [
                        Evaluation("BR-RET-003", "Failed",
                            "The authoritative transaction requires at least one positive requested quantity.",
                            new SafeEvidence("requestedLineCount", requested.Length.ToString())),
                        NotEvaluated("BR-RET-002", "Item scope was not checked because quantity validation failed."),
                        NotEvaluated("BR-RET-004", "Capacity was not checked because quantity validation failed."),
                    ],
                    transaction, cancellationToken), false);
            }

            var requestedIds = requested.Select(x => x.OrderItemId).ToArray();
            var orderItems = await dbContext.OrderItems.AsNoTracking()
                .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId && requestedIds.Contains(x.Id))
                .OrderBy(x => x.Id).ToListAsync(cancellationToken);
            if (orderItems.Count != requested.Length)
            {
                return new StoredTraceResult(await SaveBusinessRejectionAsync(request, submissionKey,
                    "AUTHORITATIVE_ITEM_SCOPE_INVALID",
                    [
                        Evaluation("BR-RET-003", "Passed",
                            "Every aggregated requested quantity is positive.",
                            new SafeEvidence("requestedLineCount", requested.Length.ToString())),
                        Evaluation("BR-RET-002", "Failed",
                            "At least one proposed OrderItem is outside the selected order and session.",
                            new SafeEvidence("requestedItemCount", requested.Length.ToString()),
                            new SafeEvidence("matchedItemCount", orderItems.Count.ToString())),
                        NotEvaluated("BR-RET-004", "Capacity was not checked because item scope validation failed."),
                    ],
                    transaction, cancellationToken), false);
            }
            if (orderItems.Any(x => !string.Equals(x.CurrencyCode, order.CurrencyCode, StringComparison.Ordinal)))
            {
                return new StoredTraceResult(await SaveBusinessRejectionAsync(request, submissionKey,
                    "AUTHORITATIVE_CURRENCY_MISMATCH",
                    [
                        Evaluation("BR-RET-002", "Failed",
                            "A purchase-price currency does not match the selected order currency."),
                        NotEvaluated("BR-RET-004", "Capacity was not checked because financial currency validation failed."),
                    ],
                    transaction, cancellationToken), false);
            }
            var policy = request.Policy
                ?? request.PreCommitTrace.Policy
                ?? await policyStore.GetAsync(sessionId, cancellationToken);
            var shippingAllowed = policy.DeliveryChargeReturnsAllowed;
            if (orderItems.Any(x => x.LineType != OrderLineType.Product)
                && !shippingAllowed)
            {
                return new StoredTraceResult(await SaveBusinessRejectionAsync(request, submissionKey,
                    "AUTHORITATIVE_NON_RETURNABLE_ITEM",
                    [
                        Evaluation("BR-RET-012", "Failed",
                            "The mandatory physical-delivery-line invariant excludes shipping from Return Item allocation."),
                        NotEvaluated("BR-RET-004",
                            "Capacity was not checked for the non-returnable shipping line."),
                    ],
                    transaction, cancellationToken), false);
            }

            var allocated = await dbContext.ReturnItems.AsNoTracking()
                .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId && requestedIds.Contains(x.OrderItemId))
                .ToListAsync(cancellationToken);
            var capacityFacts = new List<SafeEvidence>();
            foreach (var line in requested)
            {
                var orderItem = orderItems.Single(x => x.Id == line.OrderItemId);
                var capacity = ReturnCapacity.Calculate(orderItem.PurchasedQuantity,
                    allocated.Where(x => x.OrderItemId == line.OrderItemId).Select(x => (x.State, x.Quantity)));
                capacityFacts.Add(new SafeEvidence(
                    "capacityLine",
                    $"{line.OrderItemId}: purchased={capacity.PurchasedQuantity}; active={capacity.ActiveAllocatedQuantity}; completed={capacity.CompletedConsumedQuantity}; available={capacity.AvailableQuantity}; requested={line.Quantity}"));
                if (line.Quantity > capacity.AvailableQuantity)
                {
                    return new StoredTraceResult(await SaveBusinessRejectionAsync(request, submissionKey,
                        "AUTHORITATIVE_CAPACITY_UNAVAILABLE",
                        [
                            Evaluation("BR-RET-003", "Passed",
                                "Every aggregated requested quantity is positive.",
                                new SafeEvidence("requestedLineCount", requested.Length.ToString())),
                            Evaluation("BR-RET-002", "Passed",
                                "Every proposed OrderItem belongs to the selected order and session.",
                                new SafeEvidence("matchedItemCount", orderItems.Count.ToString())),
                            Evaluation("BR-RET-004", "Failed",
                                "Authoritative capacity changed or is insufficient for at least one requested line.",
                                capacityFacts.ToArray()),
                        ],
                        transaction, cancellationToken), false);
                }
            }

            var suffix = Guid.NewGuid().ToString("N");
            var submissionId = $"sub-{suffix}";
            var returnCaseId = $"rc-{suffix}";
            var financial = ReturnFinancialCalculator.Calculate(
                order.CurrencyCode,
                requested.Join(orderItems.Where(x => x.LineType == OrderLineType.Product),
                    line => line.OrderItemId,
                    item => item.Id,
                    (line, item) => (item.Id, line.Quantity, item.OriginalPaidUnitPriceMinorUnits)));
            var allOrderItems = await dbContext.OrderItems.AsNoTracking()
                .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId)
                .OrderBy(x => x.Id).ToListAsync(cancellationToken);
            var allAllocated = await dbContext.ReturnItems.AsNoTracking()
                .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId)
                .ToListAsync(cancellationToken);
            var shippingItem = allOrderItems.SingleOrDefault(x => x.LineType == OrderLineType.ShippingCharge);
            var shippingAlreadyRefunded = await dbContext.ReturnCases.AsNoTracking()
                .AnyAsync(x => x.OrderId == orderId && x.DemoSessionId == sessionId
                    && x.ShippingRefundAdjustmentMinorUnits > 0, cancellationToken);
            var authoritativeShippingPolicy = shippingRefundEvaluator.Evaluate(
                new ShippingRefundPolicyInput(
                    policy.ShippingRefundPolicyEnabled,
                    request.ShippingRefundPolicy?.ShippingIncludedInScope == true,
                    financial.ProductsSubtotal.Amount.MinorUnits,
                    order.CurrencyCode,
                    order.DestinationCountryCode,
                    order.PurchaseCampaignCode,
                    shippingItem?.OriginalChargeMinorUnits ?? 0,
                    shippingAlreadyRefunded,
                    policy.ShippingRefundBlackFridayEnabled));
            var authoritativeShippingEvaluations = authoritativeShippingPolicy.RuleEvaluations
                .Select(x => x with
                {
                    Stage = "Commit",
                    Explanation = $"Authoritative transaction revalidation: {x.Explanation}",
                }).ToArray();
            var finalItemDecisions = request.PreCommitTrace.ItemDecisions.Select(decision =>
            {
                var committed = requested.FirstOrDefault(x => x.OrderItemId == decision.OrderItemId)?.Quantity ?? 0;
                return committed > 0
                    ? decision with
                    {
                        Status = "ReturnInitiated",
                        ReasonCode = "RETURN_INITIATED",
                        CommittedQuantity = committed,
                        CommittedProductAmountMinorUnits = decision.LineType == "Product"
                            ? checked(committed * decision.OriginalPaidUnitPriceMinorUnits) : 0,
                    }
                    : decision with { CommittedQuantity = 0, CommittedProductAmountMinorUnits = 0 };
            }).ToArray();
            var finalOrderItems = allOrderItems.Select(item =>
            {
                var capacity = ReturnCapacity.Calculate(item.PurchasedQuantity,
                    allAllocated.Where(x => x.OrderItemId == item.Id).Select(x => (x.State, x.Quantity)));
                var newQuantity = requested.FirstOrDefault(x => x.OrderItemId == item.Id)?.Quantity ?? 0;
                var decision = finalItemDecisions.FirstOrDefault(x => x.OrderItemId == item.Id);
                return new OrderItemReturnOutcome(item.Id, item.ProductName, item.LineType.ToString(),
                    item.PurchasedQuantity, capacity.CompletedConsumedQuantity,
                    capacity.ActiveAllocatedQuantity, newQuantity,
                    item.LineType == OrderLineType.ShippingCharge && !shippingAllowed
                        ? 0
                        : capacity.AvailableQuantity - newQuantity,
                    item.LineType == OrderLineType.ShippingCharge && !shippingAllowed
                        ? "NotReturnable"
                        : "Returnable",
                    decision?.Status ?? "NotRequested",
                    item.OriginalPaidUnitPriceMinorUnits,
                    item.CurrencyCode,
                    checked(item.PurchasedQuantity * item.OriginalPaidUnitPriceMinorUnits));
            }).ToArray();
            var accepted = BusinessRuleEvidenceDecorator.Decorate(request.PreCommitTrace with
            {
                FinalOutcome = "Accepted",
                CommitStatus = "Committed",
                CreatedReturnCaseId = returnCaseId,
                OrderItems = finalOrderItems,
                ItemDecisions = finalItemDecisions,
                Financials = ReturnFinancialProjection.FromDecisions(
                    finalItemDecisions, order.CurrencyCode, authoritativeShippingPolicy.OriginalShippingChargeMinorUnits,
                    authoritativeShippingPolicy),
                ShippingRefundPolicy = authoritativeShippingPolicy,
                Stages = request.PreCommitTrace.Stages.Append(new AiStageResult(
                    "Commit", "Passed", ["ATOMIC_RETURN_COMMITTED"],
                    ["BR-RET-001", "BR-RET-002", "BR-RET-003", "BR-RET-004", "BR-RET-006", "BR-RET-012", "BR-RET-011"],
                    [new SafeEvidence("returnCaseId", returnCaseId)])
                {
                    RuleEvaluations =
                    [
                        Evaluation("BR-RET-001", "Passed",
                            "The committed Return Case references exactly one selected order."),
                        Evaluation("BR-RET-002", "Passed",
                            "Every committed Return Item belongs to the same selected order and session.",
                            new SafeEvidence("committedItemCount", requested.Length.ToString())),
                        Evaluation("BR-RET-003", "Passed",
                            "Every committed Return Item quantity is positive.",
                            new SafeEvidence("requestedQuantityTotal", requested.Sum(x => x.Quantity).ToString())),
                        Evaluation("BR-RET-004", "Passed",
                            "The write transaction re-read capacity and the complete allocation fits.",
                            capacityFacts.ToArray()),
                        Evaluation("BR-RET-012", "Passed",
                            "The mandatory physical-delivery-line exclusion remained enforced during commit."),
                        Evaluation("BR-RET-005", "Passed",
                            "Capacity used authoritative Return Item states; released quantities do not consume capacity and completed quantities do."),
                        Evaluation("BR-RET-006", "Passed",
                            "The new submission identity committed one idempotency record and one logical result."),
                        Evaluation("BR-AUD-001", "Passed",
                            "The committed operation, decision evidence, and safe trace are stored atomically.",
                            new SafeEvidence("commitStatus", "Committed")),
                        .. authoritativeShippingEvaluations,
                    ],
                }).ToArray(),
            }, ruleRegistry, policy);

            dbContext.ReturnSubmissions.Add(new ReturnSubmission(submissionId, orderId, sessionId,
                submissionKey, intake.Message.Trim(), SubmissionChannel.SimulatedEmail, now));
            dbContext.ReturnCases.Add(new ReturnCase(returnCaseId, orderId, sessionId,
                submissionId, ReturnCaseOrigin.VerifiedSubmission, now,
                financial.CurrencyCode,
                financial.ProductsSubtotal.Amount.MinorUnits,
                authoritativeShippingPolicy.ShippingRefundAmountMinorUnits,
                authoritativeShippingPolicy.TotalSimulatedRefundMinorUnits,
                authoritativeShippingPolicy.PolicyId,
                authoritativeShippingPolicy.PolicyVersion,
                authoritativeShippingPolicy.MatchedRuleId,
                authoritativeShippingPolicy.ReasonCode));
            foreach (var line in requested)
            {
                var item = orderItems.Single(x => x.Id == line.OrderItemId);
                var unitPrice = item.LineType == OrderLineType.Product
                    ? item.OriginalPaidUnitPriceMinorUnits : 0;
                dbContext.ReturnItems.Add(new ReturnItem($"ri-{Guid.NewGuid():N}", returnCaseId,
                    orderId, line.OrderItemId, sessionId, line.Quantity, ReturnItemState.Reserved,
                    unitPrice, order.CurrencyCode, checked(unitPrice * line.Quantity)));
            }

            AddTraceAndIdempotency(accepted, submissionKey, request.PayloadHash);
            dbContext.DecisionRecords.Add(new DecisionRecord($"decision-{suffix}", sessionId,
                submissionId, returnCaseId, accepted.RunId, accepted.FinalOutcome,
                "BR-RET-001,BR-RET-002,BR-RET-003,BR-RET-004,BR-RET-006,BR-RET-012,BR-RET-011,BR-AUD-001", now));
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new StoredTraceResult(accepted, false);
        }, cancellationToken);

    public async Task<AiExecutionTrace?> GetTraceAsync(
        string sessionId, string runId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var payload = await dbContext.AiTraces.AsNoTracking()
            .Where(x => x.Id == runId && x.DemoSessionId == sessionId
                && dbContext.DemoSessions.Any(session => session.Id == sessionId && session.ExpiresAt > now))
            .Select(x => x.PayloadJson).SingleOrDefaultAsync(cancellationToken);
        return Deserialize(payload);
    }

    private async Task<AiExecutionTrace> SaveBusinessRejectionAsync(
        ReturnCommitRequest request, string submissionKey, string reasonCode,
        IReadOnlyList<BusinessRuleEvaluation> ruleEvaluations,
        SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var orderId = request.Intake.SelectedOrderId.Trim();
        var sessionId = request.Intake.DemoSessionId.Trim();
        var currentItems = await dbContext.OrderItems.AsNoTracking()
            .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId)
            .OrderBy(x => x.Id).ToArrayAsync(cancellationToken);
        var currentReturns = await dbContext.ReturnItems.AsNoTracking()
            .Where(x => x.OrderId == orderId && x.DemoSessionId == sessionId)
            .ToArrayAsync(cancellationToken);
        var policy = request.Policy
            ?? request.PreCommitTrace.Policy
            ?? await policyStore.GetAsync(sessionId, cancellationToken);
        var shippingAllowed = policy.DeliveryChargeReturnsAllowed;
        var finalItemDecisions = request.PreCommitTrace.ItemDecisions.Select(decision =>
            reasonCode == "AUTHORITATIVE_CAPACITY_UNAVAILABLE"
                && decision.LineType == "Product"
                ? decision with
                {
                    Status = "RejectedInsufficientCapacity",
                    ReasonCode = reasonCode,
                    EligibleQuantity = 0,
                    CommittedQuantity = 0,
                }
                : decision with { CommittedQuantity = 0 }).ToArray();
        var currentOutcomes = currentItems.Select(item =>
        {
            var capacity = ReturnCapacity.Calculate(item.PurchasedQuantity,
                currentReturns.Where(x => x.OrderItemId == item.Id).Select(x => (x.State, x.Quantity)));
            var status = finalItemDecisions
                .FirstOrDefault(x => x.OrderItemId == item.Id)?.Status ?? "NotRequested";
            return new OrderItemReturnOutcome(item.Id, item.ProductName, item.LineType.ToString(),
                item.PurchasedQuantity, capacity.CompletedConsumedQuantity,
                capacity.ActiveAllocatedQuantity, 0,
                item.LineType == OrderLineType.ShippingCharge && !shippingAllowed
                    ? 0
                    : capacity.AvailableQuantity,
                item.LineType == OrderLineType.ShippingCharge && !shippingAllowed
                    ? "NotReturnable"
                    : "Returnable", status,
                item.OriginalPaidUnitPriceMinorUnits,
                item.CurrencyCode,
                checked(item.PurchasedQuantity * item.OriginalPaidUnitPriceMinorUnits));
        }).ToArray();
        var rejected = BusinessRuleEvidenceDecorator.Decorate(request.PreCommitTrace with
        {
            FinalOutcome = "CannotProceed",
            CommitStatus = "Not committed",
            CreatedReturnCaseId = null,
            OrderItems = currentOutcomes,
            ItemDecisions = finalItemDecisions,
            Financials = ReturnFinancialProjection.FromDecisions(
                finalItemDecisions,
                currentItems.FirstOrDefault()?.CurrencyCode ?? "PLN",
                currentItems.SingleOrDefault(x => x.LineType == OrderLineType.ShippingCharge)?.OriginalChargeMinorUnits ?? 0),
            Stages = request.PreCommitTrace.Stages.Append(new AiStageResult(
                "Commit", "Failed", [reasonCode],
                ruleEvaluations.Select(x => x.RuleId).Distinct().ToArray(),
                [new SafeEvidence("commitStatus", "Not committed")])
            {
                RuleEvaluations = ruleEvaluations,
            }).ToArray(),
        }, ruleRegistry, policy);
        AddTraceAndIdempotency(rejected, submissionKey, request.PayloadHash);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return rejected;
    }

    private static BusinessRuleEvaluation Evaluation(
        string ruleId,
        string status,
        string explanation,
        params SafeEvidence[] safeFacts) =>
        new(
            ruleId,
            status,
            "Commit",
            explanation,
            safeFacts,
            $"{ruleId.Replace('-', '_')}_{status.ToUpperInvariant()}",
            status == "Failed" ? "Block" : "Inform");

    private static BusinessRuleEvaluation NotEvaluated(string ruleId, string explanation) =>
        Evaluation(ruleId, "NotEvaluated", explanation);

    private void AddTraceAndIdempotency(AiExecutionTrace trace, string submissionKey, string payloadHash)
    {
        dbContext.AiTraces.Add(new AiTraceRecord(trace.RunId, trace.DemoSessionId, trace.ReceivedAt,
            JsonSerializer.Serialize(trace, JsonOptions)));
        dbContext.AiRunIdempotencyRecords.Add(new AiRunIdempotencyRecord(
            trace.DemoSessionId, submissionKey, payloadHash, trace.RunId));
    }

    private async Task<(string PayloadHash, AiExecutionTrace Trace)?> FindIdempotencyAsync(
        string sessionId, string submissionKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await dbContext.AiRunIdempotencyRecords.AsNoTracking()
            .Where(x => x.DemoSessionId == sessionId && x.SubmissionKey == submissionKey
                && dbContext.DemoSessions.Any(session => session.Id == sessionId && session.ExpiresAt > now))
            .Join(dbContext.AiTraces.AsNoTracking(), x => x.AiExecutionTraceId, x => x.Id,
                (idempotency, trace) => new { idempotency.PayloadHash, trace.PayloadJson })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.PayloadHash, Deserialize(row.PayloadJson)!);
    }

    private async Task<(string PayloadHash, AiExecutionTrace Trace)?> FindIdempotencyInTransactionAsync(
        string sessionId, string submissionKey, CancellationToken cancellationToken)
    {
        var row = await dbContext.AiRunIdempotencyRecords.AsNoTracking()
            .Where(x => x.DemoSessionId == sessionId && x.SubmissionKey == submissionKey)
            .Join(dbContext.AiTraces.AsNoTracking(), x => x.AiExecutionTraceId, x => x.Id,
                (idempotency, trace) => new { idempotency.PayloadHash, trace.PayloadJson })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.PayloadHash, Deserialize(row.PayloadJson)!);
    }

    private async Task<T> ExecuteWriteAsync<T>(Func<SqliteTransaction, Task<T>> action, CancellationToken cancellationToken)
    {
        var connection = (SqliteConnection)dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(cancellationToken);
        await using (var timeout = connection.CreateCommand())
        {
            timeout.CommandText = "PRAGMA busy_timeout = 5000;";
            await timeout.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await using var transaction = connection.BeginTransaction(deferred: false);
                    await dbContext.Database.UseTransactionAsync(transaction, cancellationToken);
                    var result = await action(transaction);
                    await dbContext.Database.UseTransactionAsync(null, cancellationToken);
                    return result;
                }
                catch (SqliteException exception) when (attempt < MaximumBusyAttempts && exception.SqliteErrorCode is 5 or 6)
                {
                    dbContext.ChangeTracker.Clear();
                    await dbContext.Database.UseTransactionAsync(null, cancellationToken);
                    await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), cancellationToken);
                }
                catch
                {
                    dbContext.ChangeTracker.Clear();
                    await dbContext.Database.UseTransactionAsync(null, cancellationToken);
                    throw;
                }
            }
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }

    private static AiExecutionTrace? Deserialize(string? payload) => payload is null
        ? null : JsonSerializer.Deserialize<AiExecutionTrace>(payload, JsonOptions);

    private sealed record RequestedLine(string OrderItemId, int Quantity);
}

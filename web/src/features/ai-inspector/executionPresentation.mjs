// @ts-nocheck
const unique = (values) => [...new Set(values.filter(Boolean))]

/** @param {any} trace @param {any} stage */
export function stageExecutionStatus(trace, stage) {
  if (stage?.status === 'Skipped') return 'Not executed'
  if (stage?.status === 'Failed' && trace?.finalOutcome === 'TechnicalFailure') return 'Failed'
  return 'Succeeded'
}

/** @param {any} execution @param {any} stage */
export function stageBusinessOutcome(execution, stage) {
  const trace = execution?.trace
  if (stage?.status === 'Skipped') return 'Not evaluated'
  if (stage?.stage === 'InputGuardrails') return stage.status === 'Passed' ? 'Valid' : 'Rejected'
  if (stage?.stage === 'ContextRetrieval') return stage.status === 'Passed' ? 'Resolved' : 'Unavailable'
  if (stage?.stage === 'Interpretation') return stage.status === 'Passed' ? 'Proposal loaded' : 'No proposal'
  if (stage?.stage === 'ReturnIntentVerification') {
    if (stage.status === 'Passed') return 'Verification completed'
    return trace?.finalOutcome === 'ClarificationRequired' ? 'Clarification required' : 'Invalid proposal'
  }
  if (stage?.stage === 'BusinessValidation') {
    if (stage.status !== 'Passed') return 'Rejected'
    return (trace?.itemDecisions ?? []).some((item) => item.status === 'ExcludedNonReturnable')
      ? 'Eligible with exclusions'
      : 'Eligible'
  }
  if (stage?.stage === 'Commit') {
    if (trace?.processing?.reusedStoredResult || execution?.processing?.reusedStoredResult) return 'Existing result reused'
    if (trace?.commitStatus === 'Committed') return 'Committed'
    return trace?.finalOutcome === 'TechnicalFailure' ? 'Technical failure' : 'Not committed'
  }
  return stage?.status ?? 'Unknown'
}

/** @param {any} execution @param {any} stage */
export function stageResult(execution, stage) {
  const trace = execution?.trace
  const order = execution?.beforeOrder
  const reasons = unique(stage?.reasonCodes ?? [])
  if (stage?.status === 'Skipped') return 'An earlier stage stopped processing.'

  if (stage?.stage === 'InputGuardrails') {
    return stage.status === 'Passed'
      ? `Valid request for order ${order?.displayNumber ?? 'selected order'}.`
      : fallbackReasons(reasons, 'The request did not pass input validation.')
  }

  if (stage?.stage === 'ContextRetrieval') {
    if (stage.status !== 'Passed') return fallbackReasons(reasons, 'Authoritative order context was unavailable.')
    const items = trace?.orderItems?.length ? trace.orderItems : order?.items ?? []
    const products = items.filter((item) => item.lineType !== 'ShippingCharge')
    const charges = items.filter((item) => item.lineType === 'ShippingCharge')
    const reserved = products.reduce((total, item) =>
      total + Number(item.previouslyReservedQuantity ?? item.activeAllocatedQuantity ?? 0), 0)
    return `${products.length} product line${products.length === 1 ? '' : 's'}, ${charges.length} delivery charge${charges.length === 1 ? '' : 's'}, ${reserved} unit${reserved === 1 ? '' : 's'} already reserved.`
  }

  if (stage?.stage === 'Interpretation') {
    if (stage.status !== 'Passed' || !trace?.proposal) return fallbackReasons(reasons, 'No valid structured proposal was produced.')
    const proposal = trace.proposal
    return `Intent ${proposal.intent}; ${proposal.items?.length ?? 0} proposed line${proposal.items?.length === 1 ? '' : 's'}; clarification proposed: ${proposal.requiresClarification ? 'yes' : 'no'}.`
  }

  if (stage?.stage === 'ReturnIntentVerification') {
    if (stage.status === 'Passed') {
      const transformations = trace?.proposalTransformations?.length ?? 0
      return transformations
        ? `Applicable checks completed after ${transformations} recorded deterministic transformation${transformations === 1 ? '' : 's'}. Attribute results remain limited to evidence explicitly returned below.`
        : 'Applicable structural and grounding checks completed. This does not independently verify every AI-proposed attribute.'
    }
    return primaryBlockingReason(trace, trace?.finalOutcome === 'ClarificationRequired'
      ? 'The request could not be resolved without clarification.'
      : 'The proposal could not be independently verified.')
  }

  if (stage?.stage === 'BusinessValidation') {
    const decisions = trace?.itemDecisions ?? []
    if (stage.status !== 'Passed') return primaryBlockingReason(trace, 'No eligible physical item could proceed.')
    const eligible = decisions.filter((item) => item.eligibleQuantity > 0)
    const eligibleShipping = eligible.filter((item) => item.lineType === 'ShippingCharge')
    const excluded = decisions.filter((item) => item.status === 'ExcludedNonReturnable')
    const units = eligible.reduce((total, item) => total + Number(item.eligibleQuantity ?? 0), 0)
    return `${units} unit${units === 1 ? '' : 's'} eligible across ${eligible.length} line${eligible.length === 1 ? '' : 's'}${eligibleShipping.length ? `; ${eligibleShipping.length} delivery charge line included` : ''}${excluded.length ? `; ${excluded.length} line excluded` : ''}.`
  }

  if (stage?.stage === 'Commit') {
    if (execution?.processing?.reusedStoredResult) return 'The stored result was returned; no stage executed and no additional capacity was consumed.'
    if (trace?.commitStatus === 'Committed') {
      const committed = (trace?.orderItems ?? []).filter((item) => item.newlyAllocatedQuantity > 0)
      const shippingCommitted = committed.filter((item) => item.lineType === 'ShippingCharge').length
      const units = committed.reduce((total, item) => total + Number(item.newlyAllocatedQuantity ?? 0), 0)
      return `1 Return Case created with ${committed.length} line${committed.length === 1 ? '' : 's'} and ${units} reserved unit${units === 1 ? '' : 's'}${shippingCommitted ? `, including ${shippingCommitted} delivery charge line` : ''}.`
    }
    return primaryBlockingReason(trace, trace?.finalOutcome === 'TechnicalFailure'
      ? 'A technical failure prevented an authoritative commit.'
      : 'No Return Case was created and order state did not change.')
  }

  return fallbackReasons(reasons, 'The backend returned no familiar presentation summary for this stage.')
}

/** @param {any} execution @param {any} stage */
export function stageVisibleResult(execution, stage) {
  const trace = execution?.trace
  if (stage?.stage === 'Interpretation' && stage.status === 'Passed' && trace?.proposal) {
    const proposal = trace.proposal
    const lines = proposal.items?.length ?? 0
    return `${proposal.intent} proposed; ${lines} line${lines === 1 ? '' : 's'} identified; ${proposal.requiresClarification ? 'clarification requested' : 'no clarification requested'}.`
  }

  if (stage?.stage === 'ReturnIntentVerification' && stage.status === 'Passed') {
    const attributes = proposalAttributeVerification(trace)
    if (attributes.length) {
      const targets = attributes.filter((item) => item.targetVerification.startsWith('Verified')).length
      const quantities = attributes.filter((item) => item.quantityVerification.startsWith('Verified')).length
      return `${verifiedCount(targets, attributes.length, 'target')} verified; ${lowerFirst(verifiedCount(quantities, attributes.length, 'quantity'))} verified; return reasons not independently verified.`
    }
  }

  if (stage?.stage === 'Commit' && trace?.commitStatus === 'Committed' && !execution?.processing?.reusedStoredResult) {
    const reserved = (trace.orderItems ?? [])
      .filter((item) => item.lineType !== 'ShippingCharge')
      .reduce((total, item) => total + Number(item.newlyAllocatedQuantity ?? 0), 0)
    return `1 Return Case created; ${reserved} unit${reserved === 1 ? '' : 's'} reserved; commit completed.`
  }

  return stageResult(execution, stage)
}

function verifiedCount(count, total, noun) {
  const plural = noun === 'quantity' ? 'quantities' : `${noun}s`
  if (total === 2 && count === total) return `Both ${plural}`
  if (total === 1 && count === total) return `The ${noun}`
  return `${count} of ${total} ${total === 1 ? noun : plural}`
}

function lowerFirst(value) {
  return value.charAt(0).toLowerCase() + value.slice(1)
}

/** @param {any} execution */
export function finalResult(execution) {
  const trace = execution?.trace
  const reused = Boolean(execution?.processing?.reusedStoredResult)
  const changed = execution?.quantityChanges ?? []
  const changedState = changed.length > 0
  if (reused) {
    return {
      kind: 'reused', heading: 'Existing result reused',
      summary: 'The submission key matched a stored result. No pipeline stage ran again and no additional return capacity was consumed.',
      stateChanged: false,
    }
  }
  if (trace?.commitStatus === 'Committed') {
    const excluded = meaningfulCommitExclusions(trace).length
    return {
      kind: excluded ? 'committed-with-exclusions' : 'committed',
      heading: excluded ? 'Return Case committed with exclusions' : 'Return Case committed',
      summary: excluded
        ? `Eligible product quantities were reserved in one authoritative database transaction; ${excluded} non-returnable line${excluded === 1 ? ' was' : 's were'} excluded.`
        : 'Eligible product quantities were reserved in one authoritative database transaction.',
      stateChanged: changedState,
    }
  }
  if (trace?.finalOutcome === 'ClarificationRequired') {
    return {
      kind: 'clarification', heading: 'Clarification required',
      summary: primaryBlockingReason(trace, 'The request was not clear enough for automatic action.'),
      stateChanged: false,
    }
  }
  if (trace?.finalOutcome === 'TechnicalFailure') {
    return {
      kind: 'technical', heading: 'Technical failure',
      summary: primaryBlockingReason(trace, 'The execution failed technically. No business action was committed.'),
      stateChanged: false,
    }
  }
  if (trace?.finalOutcome === 'ManualReview') {
    return {
      kind: 'review', heading: 'Manual review required',
      summary: primaryBlockingReason(trace, 'The pipeline could not safely make an automatic decision.'),
      stateChanged: false,
    }
  }
  return {
    kind: 'rejected', heading: 'Request rejected',
    summary: primaryBlockingReason(trace, 'Business constraints prevented this request from proceeding.'),
    stateChanged: false,
  }
}

/**
 * A shipping charge is never a physical ReturnItem. That invariant is not a
 * customer-visible exclusion when the requested monetary refund was committed.
 * @param {any} trace
 */
export function meaningfulCommitExclusions(trace) {
  const shippingRefundIncluded = Number(trace?.financials?.shippingRefundAmountMinorUnits ?? 0) > 0

  return (trace?.itemDecisions ?? []).filter((decision) => {
    const requested = Number(decision.requestedQuantity ?? 0)
    if (decision.lineType === 'ShippingCharge') {
      return requested > 0 && !shippingRefundIncluded
    }

    const accepted = Number(decision.acceptedQuantity ?? decision.committedQuantity ?? 0)
    const excluded = Number(decision.excludedQuantity ?? Math.max(0, requested - accepted))
    return excluded > 0
      || (requested > 0 && accepted < requested)
      || decision.status === 'ExcludedNonReturnable'
      || decision.status === 'RejectedInsufficientCapacity'
  })
}

/** @param {any} execution */
export function resultStatus(execution) {
  const trace = execution?.trace
  if (trace?.commitStatus === 'Committed') {
    return meaningfulCommitExclusions(trace).length
      ? { key: 'warning', symbol: '!', label: 'Committed with exclusions or partial acceptance', tone: 'border-amber-600 text-amber-700' }
      : { key: 'success', symbol: '✓', label: 'Successfully committed', tone: 'border-moss text-moss' }
  }
  if (trace?.finalOutcome === 'ClarificationRequired') {
    return { key: 'clarification', symbol: '?', label: 'Clarification required', tone: 'border-amber-600 text-amber-700' }
  }
  if (trace?.finalOutcome === 'TechnicalFailure') {
    return { key: 'error', symbol: '!', label: 'Technical execution failure', tone: 'border-coral text-coral' }
  }
  return { key: 'rejected', symbol: '×', label: 'Rejected or blocked', tone: 'border-coral text-coral' }
}

/**
 * Attribute labels are intentionally conservative. A passed stage is not treated as
 * proof that every field in the model proposal was independently established.
 * @param {any} trace
 */
export function proposalAttributeVerification(trace) {
  const grounding = (trace?.stages ?? []).find((stage) => stage.stage === 'GroundingVerification')
  const evaluations = grounding?.ruleEvaluations ?? []
  const scopedItemEvaluation = evaluations.find((item) => item.ruleId === 'BR-RET-002')
  const reasonCodes = new Set(grounding?.reasonCodes ?? [])
  const quantityVerified = reasonCodes.has('ITEM_QUANTITY_EVIDENCE_GROUNDED')
    || reasonCodes.has('WHOLE_ORDER_SCOPE_RESOLVED')
  const quantityConflicted = reasonCodes.has('QUANTITY_EVIDENCE_CONFLICT')

  return (trace?.proposal?.items ?? []).map((item, index) => ({
    index,
    proposedTarget: item.productMention ?? item.candidateOrderItemId ?? 'Unresolved',
    proposedQuantity: item.requestedQuantity ?? 'Unresolved',
    proposedReason: item.reason ?? 'Not supplied',
    targetVerification: scopedItemEvaluation?.status === 'Passed'
      ? 'Verified against scoped order context'
      : scopedItemEvaluation?.status === 'Failed'
        ? 'Not verified'
        : 'Not separately reported',
    quantityVerification: quantityVerified
      ? 'Verified from customer evidence'
      : quantityConflicted
        ? 'Conflicting evidence'
        : 'Not separately reported',
    reasonVerification: 'Not independently verified',
  }))
}

/** @param {any} trace */
export function recordingProvenance(trace) {
  return trace?.originalResponseSource
    || 'Recording provenance was not provided by this execution response.'
}

/** @param {any} trace */
export function primaryBlockingReason(trace, fallback) {
  const stage = [...(trace?.stages ?? [])].reverse().find((item) => item.status === 'Failed')
  const evaluation = stage?.ruleEvaluations?.find((item) => item.status === 'Failed')
  if (evaluation?.explanation) return evaluation.explanation
  return fallbackReasons(stage?.reasonCodes ?? [], fallback)
}

/** @param {string[]} reasons @param {string} fallback */
function fallbackReasons(reasons, fallback) {
  return reasons.length ? reasons.join(' · ') : fallback
}

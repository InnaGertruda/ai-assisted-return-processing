import assert from 'node:assert/strict'
import test from 'node:test'
import {
  finalResult,
  meaningfulCommitExclusions,
  proposalAttributeVerification,
  recordingProvenance,
  resultStatus,
  stageBusinessOutcome,
  stageExecutionStatus,
  stageResult,
  stageVisibleResult,
} from './executionPresentation.mjs'

test('separates completed execution from a rejected business outcome', () => {
  const execution = { trace: { finalOutcome: 'CannotProceed', itemDecisions: [] } }
  const stage = { stage: 'BusinessValidation', status: 'Failed', reasonCodes: ['QUANTITY_EXCEEDS_AVAILABLE'] }
  assert.equal(stageExecutionStatus(execution.trace, stage), 'Succeeded')
  assert.equal(stageBusinessOutcome(execution, stage), 'Rejected')
  assert.equal(stageResult(execution, stage), 'No eligible physical item could proceed.')
})

test('marks skipped stages as not executed', () => {
  const stage = { stage: 'Commit', status: 'Skipped' }
  assert.equal(stageExecutionStatus({}, stage), 'Not executed')
  assert.equal(stageBusinessOutcome({ trace: {} }, stage), 'Not evaluated')
})

test('summarizes partial eligibility from authoritative item decisions', () => {
  const execution = { trace: { itemDecisions: [
    { eligibleQuantity: 2, status: 'Eligible' },
    { eligibleQuantity: 0, status: 'ExcludedNonReturnable' },
  ] } }
  const stage = { stage: 'BusinessValidation', status: 'Passed' }
  assert.equal(stageBusinessOutcome(execution, stage), 'Eligible with exclusions')
  assert.match(stageResult(execution, stage), /2 units eligible.*1 line excluded/)
})

test('presents idempotent reuse as no new execution or state change', () => {
  const execution = { processing: { reusedStoredResult: true }, trace: {}, quantityChanges: [] }
  assert.deepEqual(finalResult(execution), {
    kind: 'reused',
    heading: 'Existing result reused',
    summary: 'The submission key matched a stored result. No pipeline stage ran again and no additional return capacity was consumed.',
    stateChanged: false,
  })
})

test('stored context summary uses the original trace quantities instead of current order state', () => {
  const execution = {
    beforeOrder: { items: [{ lineType: 'Product', activeAllocatedQuantity: 2 }] },
    trace: { orderItems: [
      { lineType: 'Product', previouslyReservedQuantity: 1 },
      { lineType: 'ShippingCharge', previouslyReservedQuantity: 0 },
    ] },
  }
  const summary = stageResult(execution, { stage: 'ContextRetrieval', status: 'Passed' })
  assert.equal(summary, '1 product line, 1 delivery charge, 1 unit already reserved.')
})

test('keeps AI-proposed reason unverified while using explicit grounding evidence for target and quantity', () => {
  const trace = {
    proposal: { items: [{ productMention: 'lamp', requestedQuantity: 1, reason: 'Defective' }] },
    stages: [{
      stage: 'GroundingVerification',
      reasonCodes: ['ITEM_QUANTITY_EVIDENCE_GROUNDED'],
      ruleEvaluations: [{ ruleId: 'BR-RET-002', status: 'Passed' }],
    }],
  }

  assert.deepEqual(proposalAttributeVerification(trace), [{
    index: 0,
    proposedTarget: 'lamp',
    proposedQuantity: 1,
    proposedReason: 'Defective',
    targetVerification: 'Verified against scoped order context',
    quantityVerification: 'Verified from customer evidence',
    reasonVerification: 'Not independently verified',
  }])
})

test('does not infer attribute verification from a passed stage alone', () => {
  const trace = {
    proposal: { items: [{ candidateOrderItemId: 'oi-1', requestedQuantity: 2, reason: 'Other' }] },
    stages: [{ stage: 'GroundingVerification', status: 'Passed', reasonCodes: [], ruleEvaluations: [] }],
  }
  const [attributes] = proposalAttributeVerification(trace)
  assert.equal(attributes.targetVerification, 'Not separately reported')
  assert.equal(attributes.quantityVerification, 'Not separately reported')
  assert.equal(attributes.reasonVerification, 'Not independently verified')
})

test('collapsed clarification stage uses the rule explanation instead of internal reason codes', () => {
  const execution = { trace: {
    finalOutcome: 'ClarificationRequired',
    stages: [{
      stage: 'GroundingVerification',
      status: 'Failed',
      reasonCodes: ['AMBIGUITY_UNRESOLVED'],
      ruleEvaluations: [{ status: 'Failed', explanation: 'The product reference is ambiguous.' }],
    }],
  } }
  const summary = stageResult(execution, {
    stage: 'ReturnIntentVerification',
    status: 'Failed',
    reasonCodes: ['AMBIGUITY_UNRESOLVED'],
  })
  assert.equal(summary, 'The product reference is ambiguous.')
})

test('displays the actual runtime recording provenance and an honest missing-data fallback', () => {
  assert.equal(recordingProvenance({ originalResponseSource: 'Normalized stored JSON from capture A.' }), 'Normalized stored JSON from capture A.')
  assert.match(recordingProvenance({}), /not provided/)
})

test('distinguishes committed exclusions and manual review from ordinary rejection', () => {
  assert.equal(finalResult({ trace: {
    commitStatus: 'Committed',
    itemDecisions: [{ status: 'ExcludedNonReturnable' }],
  }, quantityChanges: [{}] }).kind, 'committed-with-exclusions')
  assert.equal(finalResult({ trace: { finalOutcome: 'ManualReview', stages: [] } }).heading, 'Manual review required')
})

test('maps every supported result outcome to a semantic status', () => {
  assert.deepEqual(resultStatus({ trace: { commitStatus: 'Committed', itemDecisions: [] } }), {
    key: 'success', symbol: '✓', label: 'Successfully committed', tone: 'border-moss text-moss',
  })
  assert.equal(resultStatus({ trace: {
    commitStatus: 'Committed',
    itemDecisions: [{ lineType: 'Product', requestedQuantity: 2, acceptedQuantity: 1, excludedQuantity: 1 }],
  } }).key, 'warning')
  assert.equal(resultStatus({ trace: { finalOutcome: 'ClarificationRequired' } }).key, 'clarification')
  assert.equal(resultStatus({ trace: { finalOutcome: 'CannotProceed' } }).key, 'rejected')
  assert.equal(resultStatus({ trace: { finalOutcome: 'ManualReview' } }).key, 'rejected')
  assert.equal(resultStatus({ trace: { finalOutcome: 'TechnicalFailure' } }).key, 'error')
})

test('refunded shipping physical exclusion does not downgrade a committed result', () => {
  const trace = {
    commitStatus: 'Committed',
    financials: { shippingRefundAmountMinorUnits: 499 },
    itemDecisions: [
      { lineType: 'Product', requestedQuantity: 1, acceptedQuantity: 1, excludedQuantity: 0, status: 'Eligible' },
      { lineType: 'ShippingCharge', requestedQuantity: 1, acceptedQuantity: 0, excludedQuantity: 1, status: 'ExcludedNonReturnable' },
    ],
  }
  assert.deepEqual(meaningfulCommitExclusions(trace), [])
  assert.equal(finalResult({ trace, quantityChanges: [{}] }).kind, 'committed')
  assert.equal(resultStatus({ trace }).key, 'success')
})

test('requested shipping without a committed refund remains a meaningful exclusion', () => {
  const trace = {
    commitStatus: 'Committed',
    financials: { shippingRefundAmountMinorUnits: 0 },
    itemDecisions: [
      { lineType: 'Product', requestedQuantity: 1, acceptedQuantity: 1 },
      { lineType: 'ShippingCharge', requestedQuantity: 1, status: 'ExcludedNonReturnable' },
    ],
  }
  assert.equal(meaningfulCommitExclusions(trace).length, 1)
  assert.equal(resultStatus({ trace }).key, 'warning')
})

test('commit and validation summaries explicitly describe delivery-charge participation when policy allows it', () => {
  const execution = {
    trace: {
      commitStatus: 'Committed',
      orderItems: [
        { lineType: 'Product', newlyAllocatedQuantity: 1 },
        { lineType: 'ShippingCharge', newlyAllocatedQuantity: 1 },
      ],
      itemDecisions: [
        { lineType: 'Product', eligibleQuantity: 1, status: 'Eligible' },
        { lineType: 'ShippingCharge', eligibleQuantity: 1, status: 'Eligible' },
      ],
    },
  }

  assert.match(stageResult(execution, { stage: 'BusinessValidation', status: 'Passed' }), /delivery charge line included/)
  assert.match(stageResult(execution, { stage: 'Commit', status: 'Passed' }), /including 1 delivery charge line/)
})

test('visible stage results use concise operational wording without changing evidence', () => {
  const interpretation = {
    trace: { proposal: { intent: 'CreateReturn', items: [{}, {}], requiresClarification: false } },
  }
  assert.equal(stageVisibleResult(interpretation, { stage: 'Interpretation', status: 'Passed' }),
    'CreateReturn proposed; 2 lines identified; no clarification requested.')

  const verification = { trace: {
    proposal: { items: [{ productMention: 'lamp', requestedQuantity: 1 }, { productMention: 'shipping', requestedQuantity: 1 }] },
    stages: [{
      stage: 'GroundingVerification',
      reasonCodes: ['ITEM_QUANTITY_EVIDENCE_GROUNDED'],
      ruleEvaluations: [{ ruleId: 'BR-RET-002', status: 'Passed' }],
    }],
  } }
  assert.equal(stageVisibleResult(verification, { stage: 'ReturnIntentVerification', status: 'Passed' }),
    'Both targets verified; both quantities verified; return reasons not independently verified.')

  const committed = { trace: {
    commitStatus: 'Committed',
    orderItems: [{ lineType: 'Product', newlyAllocatedQuantity: 1 }, { lineType: 'ShippingCharge', newlyAllocatedQuantity: 0 }],
  } }
  assert.equal(stageVisibleResult(committed, { stage: 'Commit', status: 'Passed' }),
    '1 Return Case created; 1 unit reserved; commit completed.')
})

import assert from 'node:assert/strict'
import test from 'node:test'
import { idempotentRetryFeedback } from './retryPresentation.mjs'

test('successful stored retry exposes original identifiers and no new effects', () => {
  const feedback = idempotentRetryFeedback({
    trace: {
      runId: 'run-original',
      createdReturnCaseId: 'case-original',
      finalOutcome: 'Accepted',
      commitStatus: 'Committed',
    },
    processing: {
      reusedStoredResult: true,
      aiInterpretationExecutedThisRequest: false,
      returnCaseCreatedThisRequest: false,
      returnQuantityAllocatedThisRequest: false,
    },
  })

  assert.deepEqual(feedback, {
    heading: 'Request already processed',
    runId: 'run-original',
    returnCaseId: 'case-original',
    originalOutcome: 'Accepted',
    originalCommitStatus: 'Committed',
    interpretationExecuted: false,
    caseCreated: false,
    quantityAllocated: false,
  })
})

test('stored technical failure remains a failure and has no Return Case ID', () => {
  const feedback = idempotentRetryFeedback({
    trace: {
      runId: 'run-failed',
      createdReturnCaseId: null,
      finalOutcome: 'TechnicalFailure',
      commitStatus: 'Not committed',
    },
    processing: { reusedStoredResult: true },
  })

  assert.ok(feedback)
  assert.equal(feedback.originalOutcome, 'TechnicalFailure')
  assert.equal(feedback.originalCommitStatus, 'Not committed')
  assert.equal(feedback.returnCaseId, null)
})

test('new processing never displays idempotent retry feedback', () => {
  assert.equal(idempotentRetryFeedback({
    trace: { runId: 'run-new' },
    processing: { reusedStoredResult: false },
  }), null)
})

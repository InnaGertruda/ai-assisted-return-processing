/** @param {any} execution */
export function idempotentRetryFeedback(execution) {
  const trace = execution?.trace
  const processing = execution?.processing ?? trace?.processing
  if (!trace || !processing?.reusedStoredResult) return null

  return {
    heading: 'Request already processed',
    runId: trace.runId,
    returnCaseId: trace.createdReturnCaseId ?? null,
    originalOutcome: trace.finalOutcome,
    originalCommitStatus: trace.commitStatus,
    interpretationExecuted: processing.aiInterpretationExecutedThisRequest,
    caseCreated: processing.returnCaseCreatedThisRequest,
    quantityAllocated: processing.returnQuantityAllocatedThisRequest,
  }
}

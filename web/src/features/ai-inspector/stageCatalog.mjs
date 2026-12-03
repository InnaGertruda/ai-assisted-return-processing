// @ts-nocheck
export const pipelineGroups = Object.freeze([
  { id: 'context', title: 'A · Understand the Request Context' },
  { id: 'intent', title: "B · Understand the Customer's Intention" },
  { id: 'decision', title: 'C · Decide Whether the Return Can Proceed' },
])

export const pipelineStages = Object.freeze([
  { id: 'InputGuardrails', group: 'context', step: 1, title: 'Request Input Verifier', purpose: 'Validates the submitted request format and required inputs.', question: 'Can we safely process this request?', responsibility: 'Verifies required request fields and input limits before interpretation.', checks: 'Session and order identifiers, submission key, and message bounds.', why: 'Customer text is untrusted, and malformed input must not reach the LLM.' },
  { id: 'ContextRetrieval', group: 'context', step: 2, title: 'Order Request Verifier', purpose: 'Loads and scopes the order context for this request.', question: 'Do we have sufficient, trustworthy order context to understand this request?', responsibility: 'Resolves the selected order from isolated demo-session data and establishes the authoritative context supplied to interpretation.', checks: 'Session expiry, selected-order scope, product and shipping-charge OrderItems, existing returns, and current derived availability.', why: 'The LLM may propose facts only within trusted order context; it cannot create authoritative order data.' },
  { id: 'Interpretation', group: 'intent', step: 3, title: 'Recorded Return Intent — LLM', purpose: 'Converts the customer message into a structured return proposal.', question: 'What did Groq propose for this exact message?', responsibility: 'Loads the stored JSON response previously captured from Groq for the selected exact message.', checks: 'Exact message and order scenario match; no provider call, tools, or writes.', why: 'The recorded model response remains an untrusted proposal and cannot authorize an operation.' },
  { id: 'ReturnIntentVerification', group: 'intent', step: 4, title: 'Return Intent Verifier', purpose: 'Checks proposed targets and quantities against scoped order context and customer evidence.', question: 'Is the interpreted customer intention supported by trustworthy evidence?', responsibility: 'Verifies structural validity, recorded-response compatibility (when applicable), grounding, and request scope before business guardrails.', checks: 'Schema checks, recorded shipment resolution, scope and ambiguity checks, literal evidence grounding, and trusted order-item references.', why: 'Untrusted model proposals must be deterministically verified before eligibility and commit.' },
  { id: 'BusinessValidation', group: 'decision', step: 5, title: 'Return Eligibility Business Guardrail', purpose: 'Applies deterministic business rules to determine eligibility and exclusions.', question: 'Do the applicable business rules permit this return?', responsibility: 'Evaluates applicable deterministic business rules against verified proposal data and current state.', checks: 'Supported intent, shipment-charge exclusion, positive quantities, current availability, and independent additional-return permission.', why: 'The LLM does not approve returns or declare business-rule compliance.' },
  { id: 'Commit', group: 'decision', step: 6, title: 'Return Decision & Execution', purpose: 'Commits the authoritative result and updates reserved quantities.', question: 'What action should happen, and can it be committed safely?', responsibility: 'Maps verified results to an outcome, then revalidates and atomically commits eligible product lines.', checks: 'Fresh item scope and capacity, idempotency, atomic persistence of accepted lines, decision evidence, and commit status.', why: 'Preflight state can become stale; only the SQLite transaction can prove that an operation committed.' },
])

const stagesById = new Map(pipelineStages.map((stage) => [stage.id, stage]))

const stageAliases = new Map([
  ['SchemaVerification', 'ReturnIntentVerification'],
  ['GroundingVerification', 'ReturnIntentVerification'],
])

/** @type {(stageId: string) => string} */
export const businessStageId = (stageId) => stageAliases.get(stageId) ?? stageId

/** @type {(stageId: string) => any} */
export const pipelineStageById = (stageId) => {
  const normalizedId = businessStageId(stageId)
  return stagesById.get(normalizedId) ?? { id: normalizedId, group: 'decision', step: '?', title: normalizedId || 'Unknown pipeline stage', purpose: 'Reports a backend stage that this UI version does not yet describe.', question: 'What did this stage determine?', responsibility: 'The backend returned a stage that this UI version does not yet describe.', checks: 'See the actual backend reason codes and safe evidence below.', why: 'Unknown stages are shown honestly instead of being hidden or assigned invented behavior.' }
}

/** @type {(stages: any[] | undefined, groupId: string) => any[]} */
export const stagesForGroup = (stages, groupId) => {
  const values = /** @type {any[]} */ (stages ?? [])
  return values.filter((stage) => pipelineStageById(stage.stage).group === groupId)
}

/** @type {(stageId: string, mode: string, status?: string) => { label: string, detail: string, kind: string }} */
export const stageActor = (stageId, mode, status = 'Passed') => {
  if (stageId === 'Interpretation') {
    if (status !== 'Passed') return { label: 'AI interpretation attempt', detail: 'No accepted structured model response was produced.', kind: 'model' }
    if (mode === 'RecordedGroq') return { label: 'Recorded AI response', detail: 'The AI model produced this untrusted JSON during the documented capture run; no live model call occurred now.', kind: 'model' }
    return { label: 'Recorded interpretation response', detail: 'The runtime accepts only stored recordings; no visitor-triggered provider call is available.', kind: 'model' }
  }
  return { label: 'ReturnFlow application', detail: 'Deterministic application code produced this stage result; the LLM did not decide it.', kind: 'application' }
}

/** @type {(stage: { status?: string, reasonCodes?: string[] } | undefined) => string} */
export const skippedStageExplanation = (stage) => {
  if (stage?.status !== 'Skipped') return ''
  const reasons = stage.reasonCodes ?? []
  if (reasons.includes('UPSTREAM_STAGE_DID_NOT_PASS')) return 'The backend skipped this stage because an earlier stage did not pass. No checks in this stage were executed.'
  if (reasons.length) return `The backend skipped this stage: ${reasons.join(' · ')}. No checks in this stage were executed.`
  return 'The backend marked this stage as skipped and supplied no additional reason code.'
}

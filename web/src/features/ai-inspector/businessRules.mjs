export const businessRules = Object.freeze([
  {
    id: 'BR-RET-001',
    capability: 'execution',
    title: 'One order per return case',
    purpose: 'Keep every accepted return operation tied to one authoritative order.',
    description: 'Every accepted Return Case must reference exactly one Order.',
    constraints: ['A case cannot span multiple orders.', 'The order relationship must exist when the case commits.'],
    appliesAt: 'Case commit',
    usedBy: ['Commit'],
    proof: 'SQLite foreign keys and atomic return API tests',
  },
  {
    id: 'BR-RET-002',
    capability: 'intention',
    title: 'Items stay inside the trusted order',
    purpose: 'Prevent an interpreted item from crossing order or visitor-session boundaries.',
    description:
      'Every Return Item must reference an Order Item belonging to the same Order and demo session as its Return Case.',
    constraints: ['Order, item, case, and session IDs must agree.', 'Model-proposed IDs are never accepted without trusted-context checks.'],
    appliesAt: 'Output verification and commit',
    usedBy: ['ContextRetrieval', 'GroundingVerification', 'Commit'],
    proof: 'Composite foreign keys, authoritative revalidation, and cross-session rejection tests',
  },
  {
    id: 'BR-RET-003',
    capability: 'intention',
    title: 'Quantity must be positive',
    purpose: 'Ensure a return allocation always represents at least one purchased unit.',
    description: 'A requested return quantity must be a positive integer.',
    constraints: ['Zero, negative, fractional, or unresolved quantities cannot allocate capacity.'],
    appliesAt: 'Output verification and commit',
    usedBy: ['SchemaVerification', 'BusinessValidation', 'Commit'],
    proof: 'Domain, schema, SQLite, and authoritative transaction checks',
  },
  {
    id: 'BR-RET-004',
    capability: 'eligibility',
    title: 'Purchased quantity cannot be exceeded',
    purpose: 'Protect the order from allocating more return quantity than the customer purchased.',
    description:
      'For each Order Item, active allocated quantity plus completed consumed quantity must never exceed purchased quantity.',
    constraints: ['Availability is re-read inside the SQLite write transaction.', 'Concurrent final-unit requests cannot both commit.'],
    appliesAt: 'Business validation and atomic allocation commit',
    usedBy: ['BusinessValidation', 'Commit'],
    proof: 'Capacity tests and the real-SQLite concurrent final-unit test',
  },
  {
    id: 'BR-RET-005',
    capability: 'eligibility',
    title: 'Released capacity becomes available',
    purpose: 'Count only Return Item states that still consume purchased capacity.',
    description:
      'Released or cancelled reservations stop consuming capacity; completed returns continue to consume purchased quantity.',
    constraints: ['A Return Item belongs to one capacity state.', 'Completed quantity remains unavailable for another return.'],
    appliesAt: 'Capacity calculation',
    usedBy: ['ContextRetrieval', 'BusinessValidation', 'Commit'],
    proof: 'Return Item state-semantics and capacity tests',
  },
  {
    id: 'BR-RET-006',
    capability: 'acceptance',
    title: 'Retries are idempotent',
    purpose: 'Make network retries safe without creating duplicate cases or allocations.',
    description:
      'The same session and submission key with the same payload returns the prior result; reusing the key with a different payload conflicts.',
    constraints: ['An identical completed retry returns stored evidence.', 'The key cannot be reused for a different order, message, or mode.'],
    appliesAt: 'Pre-interpreter check and commit',
    usedBy: ['InputGuardrails', 'Commit'],
    proof: 'AI quota, retry, payload-conflict, and parallel tests',
  },
  {
    id: 'BR-RET-007',
    capability: 'eligibility',
    title: 'Additional returns are allowed',
    purpose: 'Allow legitimate later requests while purchased capacity remains.',
    description: 'A separate return submission may create an independent Return Case when capacity is available.',
    constraints: ['The submission must use a new identity.', 'All normal verification and capacity checks still apply.'],
    appliesAt: 'Business validation and commit',
    usedBy: ['BusinessValidation', 'Commit'],
    proof: 'Separate-submission and order-first repeated-return tests',
  },
  {
    id: 'BR-RET-008',
    capability: 'intention',
    title: 'Unresolved ambiguity blocks creation',
    purpose: 'Stop unresolved AI interpretation from becoming authoritative business data while allowing backend-resolved or informational issues to continue.',
    description:
      'Blocking ambiguity requires clarification. A literal whole-order reference may continue only after deterministic expansion from trusted availability; informational issues still pass every ordinary grounding check.',
    constraints: ['The backend, not the model, decides the ambiguity consequence.', 'Resolved item and quantity facts must be reverified.', 'Evidence quotes must occur in the customer message.'],
    appliesAt: 'Post-model grounding verification',
    usedBy: ['GroundingVerification'],
    proof: 'Blocking-ambiguity, whole-order resolution, missing-referent, duplicate-name, evidence, and quantity-conflict scenarios',
  },
  {
    id: 'BR-RET-010',
    capability: 'acceptance',
    title: 'AI output is only a proposal',
    purpose: 'Keep model output outside the application authority boundary.',
    description:
      'Model output cannot directly authorize a refund, mutate business state, issue arbitrary SQL, or bypass application guardrails.',
    constraints: ['Only supported application operations may continue.', 'Every proposal passes independent verification and deterministic rules.'],
    appliesAt: 'Input and interpreter trust boundary',
    usedBy: ['InputGuardrails', 'Interpretation', 'SchemaVerification', 'BusinessValidation'],
    proof: 'Prompt-injection, unsupported-intent, and no-business-write tests',
  },
  {
    id: 'BR-RET-011',
    capability: 'eligibility',
    title: 'Shipping refund',
    purpose: 'Select at most one monetary shipping-refund outcome from trusted purchase and return facts.',
    description: 'First matching enabled rule wins. Remaining rules are skipped.',
    constraints: ['Shipping must be in verified scope.', 'At least one physical product must have an accepted amount.', 'The original charge must be positive and not previously refunded.', 'Missing facts and currency disagreement fail safely.'],
    appliesAt: 'Business validation and transactional commit',
    usedBy: ['BusinessValidation', 'Commit'],
    proof: 'Decision-matrix, disabled-policy, idempotency, and real-SQLite concurrency tests',
    type: 'DecisionPolicy',
    version: '2.0.0',
    evaluationStrategy: 'FirstMatch',
    configurable: true,
  },
  {
    id: 'BR-RET-012',
    capability: 'eligibility',
    title: 'Delivery charge is not a physical return item',
    purpose: 'Exclude the original delivery charge from physical Return Items independently of refund configuration.',
    description: 'A ShippingCharge line can never become a physical ReturnItem. Eligible product lines may continue.',
    constraints: ['Always enforced.', 'Not configurable.', 'Independent of BR-RET-011 shipping reimbursement.'],
    appliesAt: 'Order context, business validation, and commit',
    usedBy: ['ContextRetrieval', 'GroundingVerification', 'BusinessValidation', 'Commit'],
    proof: 'Order API, shipment rejection traces, and transactional type checks',
    type: 'CodeBackedRule',
    version: '1.0.0',
  },
  {
    id: 'BR-AUD-001',
    capability: 'execution',
    title: 'Public traces stay safe and truthful',
    purpose: 'Expose useful decision evidence without secrets, hidden reasoning, or false commit claims.',
    description:
      'Public decision traces retain safe evidence, outcomes, rule and version references, and the actual commit status.',
    constraints: ['Accepted requires a durable commit.', 'Public traces exclude provider secrets and private chain-of-thought.'],
    appliesAt: 'Trace writer and read API',
    usedBy: ['InputGuardrails', 'ContextRetrieval', 'Interpretation', 'SchemaVerification', 'GroundingVerification', 'BusinessValidation', 'Commit'],
    proof: 'Trace redaction, rollback, and accepted-versus-uncommitted tests',
  },
  {
    id: 'SHIP-REFUND-01',
    capability: 'eligibility',
    title: 'UK exclusion',
    purpose: 'Exclude monetary shipping reimbursement for GB destinations before any exception or threshold.',
    description: 'A destination country of GB is not refundable and wins at priority 10.',
    constraints: ['Uses the trusted ISO alpha-2 destination country.', 'Evaluated before every other child rule.'],
    appliesAt: 'BR-RET-011 first-match evaluation',
    usedBy: ['BusinessValidation', 'Commit'],
    proof: 'GB boundary and GB plus BLACK_FRIDAY priority tests',
    parentId: 'BR-RET-011',
    priority: 10,
    version: '1.0.0',
    condition: 'Destination country equals GB',
    threshold: 'No monetary threshold',
    type: 'DecisionCase',
    result: 'Not refundable',
  },
  {
    id: 'SHIP-REFUND-04',
    capability: 'eligibility',
    title: 'Black Friday',
    purpose: 'Refund shipping for trusted BLACK_FRIDAY purchases outside GB regardless of product threshold.',
    description: 'A trusted BLACK_FRIDAY campaign and non-GB destination is refundable at priority 20.',
    constraints: ['Campaign and destination come from immutable purchase data.', 'GB remains excluded by the higher-priority rule.'],
    appliesAt: 'BR-RET-011 first-match evaluation',
    usedBy: ['BusinessValidation', 'Commit'],
    proof: 'Below-threshold, PL overlap, and GB exclusion tests',
    parentId: 'BR-RET-011',
    priority: 20,
    version: '1.0.0',
    condition: 'Campaign is BLACK_FRIDAY and destination is not GB',
    threshold: 'No monetary threshold',
    type: 'DecisionCase',
    configurable: true,
    result: 'Refundable',
  },
  {
    id: 'SHIP-REFUND-02',
    capability: 'eligibility',
    title: 'Poland threshold',
    purpose: 'Refund shipping for PL destinations only when accepted product value exceeds 10 PLN.',
    description: 'PL is refundable when eligibleProductsSubtotalMinor is strictly greater than 1000 PLN minor units.',
    constraints: ['Exactly 10 PLN does not qualify.', 'Integer minor units and matching PLN currency are required.'],
    appliesAt: 'BR-RET-011 first-match evaluation',
    usedBy: ['BusinessValidation', 'Commit'],
    proof: 'Below, exact, and above 10 PLN boundary tests',
    parentId: 'BR-RET-011',
    priority: 30,
    version: '1.0.0',
    condition: 'Destination is PL and eligible products subtotal is greater than 10,00 PLN',
    threshold: '> 10,00 PLN',
    type: 'DecisionCase',
    result: 'Refundable',
  },
  {
    id: 'SHIP-REFUND-03',
    capability: 'eligibility',
    title: 'Standard threshold',
    purpose: 'Refund shipping for other destinations only when accepted product value exceeds 20 PLN.',
    description: 'Destinations outside GB and PL are refundable when eligibleProductsSubtotalMinor is strictly greater than 2000 PLN minor units.',
    constraints: ['Exactly 20 PLN does not qualify.', 'Integer minor units and matching PLN currency are required.'],
    appliesAt: 'BR-RET-011 first-match evaluation',
    usedBy: ['BusinessValidation', 'Commit'],
    proof: 'Below, exact, and above 20 PLN boundary tests',
    parentId: 'BR-RET-011',
    priority: 40,
    version: '1.0.0',
    condition: 'Destination is neither GB nor PL and eligible products subtotal is greater than 20,00 PLN',
    threshold: '> 20,00 PLN',
    type: 'DecisionCase',
    result: 'Refundable',
  },
])

export const businessRuleCapabilities = Object.freeze([
  { id: 'acceptance', title: 'Return Request Acceptance' },
  { id: 'intention', title: 'Return Intention' },
  { id: 'eligibility', title: 'Return Eligibility' },
  { id: 'execution', title: 'Return Execution' },
])

export const businessRulesByCapability = Object.freeze(
  businessRuleCapabilities.map((capability) => ({
    ...capability,
    rules: businessRules.filter((rule) => rule.capability === capability.id),
  })),
)

export const shippingRefundPolicy = Object.freeze({
  parent: businessRules.find((rule) => rule.id === 'BR-RET-011'),
  children: businessRules
    .filter((rule) => rule.parentId === 'BR-RET-011')
    .sort((left, right) =>
      (left.priority ?? Number.MAX_SAFE_INTEGER) - (right.priority ?? Number.MAX_SAFE_INTEGER)),
})

const rulesById = new Map(businessRules.map((rule) => [rule.id, rule]))

/** @param {string} ruleId */
export function businessRuleById(ruleId) {
  return rulesById.get(ruleId)
}

/** @param {string} ruleId */
export function resolveBusinessRule(ruleId) {
  const rule = businessRuleById(ruleId)
  return rule
    ? { found: true, requestedId: ruleId, rule }
    : { found: false, requestedId: ruleId, rule: null }
}

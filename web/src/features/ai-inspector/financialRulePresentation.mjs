import { formatMoney } from '../return-simulator/financialPresentation.mjs'

/** @param {any} shippingPolicy */
export function shippingPolicyTree(shippingPolicy) {
  if (!shippingPolicy) return null
  const evaluations = shippingPolicy.ruleEvaluations ?? []
  return {
    id: shippingPolicy.policyId,
    version: shippingPolicy.policyVersion,
    enabled: shippingPolicy.policyEnabled,
    result: shippingPolicy.result,
    reasonCode: shippingPolicy.reasonCode,
    matchedRuleId: shippingPolicy.matchedRuleId,
    monetaryEffect: formatMoney(shippingPolicy.shippingRefundAmountMinorUnits, 'PLN'),
    parent: evaluations.find((/** @type {any} */ evaluation) => evaluation.ruleId === shippingPolicy.policyId),
    children: evaluations
      .filter((/** @type {any} */ evaluation) => evaluation.parentPolicyId === shippingPolicy.policyId)
      .sort((/** @type {any} */ left, /** @type {any} */ right) =>
        (left.evaluationOrder ?? Number.MAX_SAFE_INTEGER) - (right.evaluationOrder ?? Number.MAX_SAFE_INTEGER)),
  }
}

/** @param {any} evaluation */
export function evaluationConditions(evaluation) {
  return (evaluation?.matchedConditions ?? []).map((/** @type {any} */ condition) => ({
    fact: condition.fact,
    comparison: `${condition.operator} ${String(condition.expected).replaceAll('"', '')}`,
    actual: condition.actual ?? 'Missing',
    matched: Boolean(condition.matched),
    failure: condition.failureReasonCode,
  }))
}

/** @param {any} evaluation */
export function evaluationFacts(evaluation) {
  return (evaluation?.trustedFacts ?? []).map((/** @type {any} */ fact) => ({
    name: fact.name,
    value: fact.type === 'Money'
      ? `${fact.integerValue} ${fact.currency} minor units`
      : fact.stringValue ?? fact.integerValue ?? fact.booleanValue,
  }))
}

/** @param {any} evaluation */
export function evaluationStatusLabel(evaluation) {
  if (evaluation?.status === 'Passed') return 'Matched'
  if (evaluation?.status === 'NotApplicable') return 'Not matched'
  if (evaluation?.status === 'NotEvaluated' && evaluation?.skipReason === 'RULE_DISABLED') return 'Not evaluated — rule disabled'
  if (evaluation?.status === 'NotEvaluated' && evaluation?.skipReason === 'PARENT_POLICY_DISABLED') return 'Not evaluated — parent disabled'
  if (evaluation?.status === 'NotEvaluated' && evaluation?.skipReason === 'FIRST_MATCH_SELECTED') return 'Not evaluated — FirstMatch resolved'
  return evaluation?.status ?? 'Not evaluated'
}

/** @param {any} trace @param {any} order */
export function productFinancialDecisions(trace, order) {
  return (trace?.itemDecisions ?? [])
    .filter((/** @type {any} */ decision) => decision.lineType === 'Product')
    .map((/** @type {any} */ decision) => ({
      orderItemId: decision.orderItemId,
      productName: order?.items?.find((/** @type {any} */ item) => item.id === decision.orderItemId)?.productName
        ?? 'Product',
      requestedQuantity: decision.requestedQuantity ?? 0,
      eligibleQuantity: decision.eligibleQuantity,
      acceptedQuantity: decision.acceptedQuantity ?? decision.committedQuantity ?? 0,
      excludedQuantity: decision.excludedQuantity,
      unitPrice: formatMoney(decision.originalPaidUnitPriceMinorUnits, decision.currencyCode),
      eligibleAmount: formatMoney(decision.eligibleProductAmountMinorUnits, decision.currencyCode),
      committedAmount: formatMoney(decision.committedProductAmountMinorUnits, decision.currencyCode),
    }))
}

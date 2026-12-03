import assert from 'node:assert/strict'
import test from 'node:test'
import {
  evaluationConditions,
  evaluationFacts,
  productFinancialDecisions,
  shippingPolicyTree,
} from './financialRulePresentation.mjs'

test('shipping policy hierarchy sorts child evaluations by declared priority', () => {
  const tree = shippingPolicyTree({
    policyId: 'BR-RET-011', policyVersion: '2.0.0', policyEnabled: true,
    result: 'Refundable', reasonCode: 'BLACK_FRIDAY_EXCEPTION', matchedRuleId: 'SHIP-REFUND-04',
    shippingRefundAmountMinorUnits: 1499,
    ruleEvaluations: [
      { ruleId: 'BR-RET-011', status: 'Passed' },
      { ruleId: 'SHIP-REFUND-02', parentPolicyId: 'BR-RET-011', evaluationOrder: 30, status: 'NotEvaluated' },
      { ruleId: 'SHIP-REFUND-04', parentPolicyId: 'BR-RET-011', evaluationOrder: 20, status: 'Passed' },
      { ruleId: 'SHIP-REFUND-01', parentPolicyId: 'BR-RET-011', evaluationOrder: 10, status: 'NotApplicable' },
    ],
  })
  if (!tree) throw new Error('Expected a policy tree.')
  assert.deepEqual(tree.children.map((/** @type {any} */ child) => child.ruleId), [
    'SHIP-REFUND-01', 'SHIP-REFUND-04', 'SHIP-REFUND-02',
  ])
  assert.equal(tree.matchedRuleId, 'SHIP-REFUND-04')
  assert.equal(tree.monetaryEffect, '14,99 PLN')
})

test('matched conditions and trusted money facts remain explicit', () => {
  const evaluation = {
    matchedConditions: [{ fact: 'order.campaignCode', operator: 'Equals', expected: '"BLACK_FRIDAY"', actual: 'BLACK_FRIDAY', matched: true }],
    trustedFacts: [{ name: 'eligibleProductsSubtotalMinor', type: 'Money', integerValue: 500, currency: 'PLN' }],
  }
  assert.deepEqual(evaluationConditions(evaluation), [{
    fact: 'order.campaignCode', comparison: 'Equals BLACK_FRIDAY', actual: 'BLACK_FRIDAY', matched: true, failure: undefined,
  }])
  assert.deepEqual(evaluationFacts(evaluation), [{
    name: 'eligibleProductsSubtotalMinor', value: '500 PLN minor units',
  }])
})

test('physical product decisions preserve proposed, eligible and committed values', () => {
  const rows = productFinancialDecisions({ itemDecisions: [{
    orderItemId: 'p1', lineType: 'Product', requestedQuantity: 2, eligibleQuantity: 1,
    acceptedQuantity: 1, excludedQuantity: 1, originalPaidUnitPriceMinorUnits: 1500,
    currencyCode: 'PLN', eligibleProductAmountMinorUnits: 1500, committedProductAmountMinorUnits: 1500,
  }] }, { items: [{ id: 'p1', productName: 'Demo product' }] })
  assert.deepEqual(rows[0], {
    orderItemId: 'p1', productName: 'Demo product', requestedQuantity: 2,
    eligibleQuantity: 1, acceptedQuantity: 1, excludedQuantity: 1,
    unitPrice: '15,00 PLN', eligibleAmount: '15,00 PLN', committedAmount: '15,00 PLN',
  })
})

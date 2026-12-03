import assert from 'node:assert/strict'
import test from 'node:test'
import {
  acceptedRefundLines,
  formatMoney,
  historicalReturnRows,
  orderFinancialRows,
  refundPresentation,
  shippingRefundExplanation,
} from './financialPresentation.mjs'

const order = {
  currencyCode: 'PLN',
  destinationCountryCode: 'DE',
  items: [
    { id: 'product-1', lineType: 'Product', productName: 'Demo lamp', purchasedQuantity: 2, originalPaidUnitPriceMinorUnits: 1001, productAmountMinorUnits: 2002, currencyCode: 'PLN' },
    { id: 'shipping-1', lineType: 'ShippingCharge', productName: 'Original delivery charge' },
  ],
}

test('formats integer minor units and presents trusted order prices', () => {
  assert.equal(formatMoney(2001, 'PLN'), '20,01 PLN')
  assert.deepEqual(orderFinancialRows(order), [{
    id: 'product-1',
    productName: 'Demo lamp',
    purchasedQuantity: 2,
    unitPrice: '10,01 PLN',
    lineTotal: '20,02 PLN',
  }])
})

test('accepted quantity and purchase price produce the committed product amount', () => {
  const trace = {
    financials: {
      currencyCode: 'PLN',
      lines: [{ orderItemId: 'product-1', acceptedQuantity: 2, originalPaidUnitPriceMinorUnits: 1001, refundableLineAmountMinorUnits: 2002 }],
    },
  }
  assert.deepEqual(acceptedRefundLines(trace, order), [{
    orderItemId: 'product-1',
    productName: 'Demo lamp',
    acceptedQuantity: 2,
    unitPrice: '10,01 PLN',
    productAmount: '20,02 PLN',
  }])
})

test('refund breakdown distinguishes committed results from pending calculations', () => {
  const trace = {
    finalOutcome: 'Accepted',
    commitStatus: 'Committed',
    financials: {
      currencyCode: 'PLN',
      lines: [{ orderItemId: 'product-1', acceptedQuantity: 1, originalPaidUnitPriceMinorUnits: 1001, refundableLineAmountMinorUnits: 1001 }],
      productsSubtotalMinorUnits: 1001,
      shippingRefundAmountMinorUnits: 1299,
      totalSimulatedRefundMinorUnits: 2300,
    },
    shippingRefundPolicy: { reasonCode: 'STANDARD_THRESHOLD_MET' },
  }
  const presented = refundPresentation(trace, order)
  if (!presented) throw new Error('Expected a refund presentation.')
  assert.equal(presented.stateLabel, 'Committed simulated refund')
  assert.equal(presented.productsSubtotal, '10,01 PLN')
  assert.equal(presented.shippingRefund, '12,99 PLN')
  assert.equal(presented.total, '23,00 PLN')
  assert.match(presented.shippingExplanation, /exceeds 20,00 PLN/)

  trace.commitStatus = 'Not committed'
  const pending = refundPresentation(trace, order)
  if (!pending) throw new Error('Expected a pending refund presentation.')
  assert.equal(pending.stateLabel, 'Pending calculation')
})

test('shipping explanations cover Black Friday, UK, disabled and threshold outcomes', () => {
  assert.match(shippingRefundExplanation({ reasonCode: 'BLACK_FRIDAY_EXCEPTION' }, {}, order), /Black Friday/)
  assert.match(shippingRefundExplanation({ reasonCode: 'UK_SHIPPING_REFUND_EXCLUDED' }, {}, order), /destination/)
  assert.match(shippingRefundExplanation({ reasonCode: 'SHIPPING_REFUND_POLICY_DISABLED' }, {}, order), /disabled/)
  assert.match(shippingRefundExplanation({ reasonCode: 'SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE' }, { currencyCode: 'PLN' }, order), /does not exceed 20,00 PLN/)
})

test('historical return totals retain product and shipping components', () => {
  const rows = historicalReturnRows([{
    id: 'case-1', origin: 'VerifiedSubmission', currencyCode: 'PLN',
    productsSubtotalMinorUnits: 2002, shippingRefundAmountMinorUnits: 1299,
    totalSimulatedRefundMinorUnits: 3301, shippingRefundMatchedRuleId: 'SHIP-REFUND-03',
    items: [{ id: 'item-1', orderItemId: 'product-1', quantity: 2, productAmountMinorUnits: 2002, currencyCode: 'PLN' }],
  }], order)
  assert.equal(rows[0].products[0].amount, '20,02 PLN')
  assert.equal(rows[0].shippingRefund, '12,99 PLN')
  assert.equal(rows[0].total, '33,01 PLN')
  assert.equal(rows[0].policyRule, 'SHIP-REFUND-03')
})

const moneyFormatter = new Intl.NumberFormat('pl-PL', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
})

/** @param {number | null | undefined} minorUnits @param {string | null | undefined} currencyCode */
export function formatMoney(minorUnits, currencyCode = 'PLN') {
  const amount = Number.isFinite(minorUnits) ? Number(minorUnits) : 0
  return `${moneyFormatter.format(amount / 100)} ${currencyCode || 'PLN'}`
}

/** @param {any} order */
export function orderFinancialRows(order) {
  return (order?.items ?? [])
    .filter((/** @type {any} */ item) => item.lineType === 'Product')
    .map((/** @type {any} */ item) => ({
      id: item.id,
      productName: item.productName,
      purchasedQuantity: item.purchasedQuantity,
      unitPrice: formatMoney(item.originalPaidUnitPriceMinorUnits, item.currencyCode ?? order.currencyCode),
      lineTotal: formatMoney(item.productAmountMinorUnits, item.currencyCode ?? order.currencyCode),
    }))
}

/** @param {any} trace @param {any} order */
export function acceptedRefundLines(trace, order) {
  return (trace?.financials?.lines ?? [])
    .filter((/** @type {any} */ line) => line.acceptedQuantity > 0)
    .map((/** @type {any} */ line) => ({
      orderItemId: line.orderItemId,
      productName: order?.items?.find((/** @type {any} */ item) => item.id === line.orderItemId)?.productName
        ?? 'Product',
      acceptedQuantity: line.acceptedQuantity,
      unitPrice: formatMoney(line.originalPaidUnitPriceMinorUnits, trace.financials.currencyCode),
      productAmount: formatMoney(line.refundableLineAmountMinorUnits, trace.financials.currencyCode),
    }))
}

/** @param {any} policy @param {any} financials @param {any} order */
export function shippingRefundExplanation(policy, financials, order) {
  const reason = policy?.reasonCode ?? financials?.shippingRefundReasonCode
  const currency = financials?.currencyCode ?? order?.currencyCode ?? 'PLN'
  const country = order?.destinationCountryCode
  switch (reason) {
    case 'BLACK_FRIDAY_EXCEPTION':
      return 'Shipping is refundable under the Black Friday return policy.'
    case 'UK_SHIPPING_REFUND_EXCLUDED':
      return 'Original shipping is not refundable for this destination.'
    case 'SHIPPING_REFUND_POLICY_DISABLED':
      return 'Shipping refund is disabled under the current demo policy.'
    case 'SHIPPING_NOT_IN_VERIFIED_SCOPE':
      return 'Original shipping was not included in the verified return request.'
    case 'NO_ELIGIBLE_PHYSICAL_PRODUCTS':
      return 'Shipping is not refundable because no physical product was accepted.'
    case 'ORIGINAL_SHIPPING_CHARGE_UNAVAILABLE':
      return 'Shipping is not refundable because no positive original shipping charge is available.'
    case 'SHIPPING_ALREADY_REFUNDED':
      return 'Original shipping was already included in an earlier simulated refund.'
    case 'SHIPPING_POLICY_FACTS_MISSING':
    case 'CURRENCY_MISMATCH':
      return 'Shipping is not refundable because the trusted policy facts could not be verified.'
    case 'POLAND_THRESHOLD_MET':
      return 'Shipping is refundable because the returned products total exceeds 10,00 PLN.'
    case 'STANDARD_THRESHOLD_MET':
      return 'Shipping is refundable because the returned products total exceeds 20,00 PLN.'
    case 'SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE': {
      const threshold = country === 'PL' ? 1000 : 2000
      return `Shipping is not refundable because the returned products total does not exceed ${formatMoney(threshold, currency)}.`
    }
    default:
      return financials?.shippingRefundAmountMinorUnits > 0
        ? 'Original shipping is included in this simulated refund.'
        : 'Original shipping is not included in this simulated refund.'
  }
}

/** @param {any} trace @param {any} order */
export function refundPresentation(trace, order) {
  const financials = trace?.financials
  if (!financials) return null
  const committed = trace.commitStatus === 'Committed' && trace.finalOutcome === 'Accepted'
  return {
    committed,
    stateLabel: committed ? 'Committed simulated refund' : 'Pending calculation',
    lines: acceptedRefundLines(trace, order),
    productsSubtotal: formatMoney(financials.productsSubtotalMinorUnits, financials.currencyCode),
    shippingRefund: formatMoney(financials.shippingRefundAmountMinorUnits, financials.currencyCode),
    total: formatMoney(financials.totalSimulatedRefundMinorUnits, financials.currencyCode),
    shippingExplanation: shippingRefundExplanation(trace.shippingRefundPolicy, financials, order),
  }
}

/** @param {any[]} returnCases @param {any} order */
export function historicalReturnRows(returnCases, order) {
  return (returnCases ?? []).map((/** @type {any} */ returnCase) => ({
    id: returnCase.id,
    origin: returnCase.origin,
    products: (returnCase.items ?? []).map((/** @type {any} */ item) => ({
      id: item.id,
      productName: order?.items?.find((/** @type {any} */ line) => line.id === item.orderItemId)?.productName
        ?? 'Product',
      quantity: item.quantity,
      amount: formatMoney(item.productAmountMinorUnits, item.currencyCode ?? returnCase.currencyCode),
    })),
    productsSubtotal: formatMoney(returnCase.productsSubtotalMinorUnits, returnCase.currencyCode),
    shippingRefund: formatMoney(returnCase.shippingRefundAmountMinorUnits, returnCase.currencyCode),
    total: formatMoney(returnCase.totalSimulatedRefundMinorUnits, returnCase.currencyCode),
    policyRule: returnCase.shippingRefundMatchedRuleId,
  }))
}

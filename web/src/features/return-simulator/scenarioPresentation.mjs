/** @param {{ message?: string } | undefined} scenario */
export function requestBodyPreview(scenario) {
  return JSON.stringify(
    {
      selectedOrderId: '<created from this order on Run>',
      submissionKey: '<generated for a new submission; reused for retry>',
      message: scenario?.message ?? '',
    },
    null,
    2,
  )
}

/** @param {any} beforeOrder @param {any} afterOrder */
export function quantityChanges(beforeOrder, afterOrder) {
  if (!beforeOrder || !afterOrder) return []

  return afterOrder.items.map((/** @type {any} */ afterItem) => {
    const beforeItem = beforeOrder.items.find((/** @type {any} */ item) => item.id === afterItem.id)
    return {
      id: afterItem.id,
      productName: afterItem.productName,
      lineType: afterItem.lineType,
      beforePurchased: beforeItem?.purchasedQuantity ?? afterItem.purchasedQuantity,
      afterPurchased: afterItem.purchasedQuantity,
      beforeReserved: beforeItem?.activeAllocatedQuantity ?? afterItem.activeAllocatedQuantity,
      afterReserved: afterItem.activeAllocatedQuantity,
      beforeCompleted: beforeItem?.completedConsumedQuantity ?? afterItem.completedConsumedQuantity,
      afterCompleted: afterItem.completedConsumedQuantity,
      beforeAvailable: beforeItem?.availableQuantity ?? afterItem.availableQuantity,
      afterAvailable: afterItem.availableQuantity,
      allocatedDelta:
        afterItem.activeAllocatedQuantity - (beforeItem?.activeAllocatedQuantity ?? afterItem.activeAllocatedQuantity),
    }
  }).filter((/** @type {any} */ change) =>
    change.beforePurchased !== change.afterPurchased
    || change.beforeReserved !== change.afterReserved
    || change.beforeCompleted !== change.afterCompleted
    || change.beforeAvailable !== change.afterAvailable)
}


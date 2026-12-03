import assert from 'node:assert/strict'
import test from 'node:test'
import { quantityChanges, requestBodyPreview } from './scenarioPresentation.mjs'

test('request preview shows runtime identifiers as placeholders and preserves the fixture message', () => {
  const preview = JSON.parse(requestBodyPreview({ message: 'I want to return one more lamp.' }))

  assert.equal(preview.selectedOrderId, '<created from this order on Run>')
  assert.equal(preview.submissionKey, '<generated for a new submission; reused for retry>')
  assert.equal(preview.message, 'I want to return one more lamp.')
  assert.equal('mode' in preview, false)
})

test('quantity changes compare actual before and after order summaries', () => {
  const changes = quantityChanges(
    { items: [{ id: 'oi-1', productName: 'Arc floor lamp', lineType: 'Product', purchasedQuantity: 3, availableQuantity: 2, activeAllocatedQuantity: 1, completedConsumedQuantity: 0 }] },
    { items: [{ id: 'oi-1', productName: 'Arc floor lamp', lineType: 'Product', purchasedQuantity: 3, availableQuantity: 1, activeAllocatedQuantity: 2, completedConsumedQuantity: 0 }] },
  )

  assert.deepEqual(changes, [
    {
      id: 'oi-1',
      productName: 'Arc floor lamp',
      lineType: 'Product',
      beforePurchased: 3,
      afterPurchased: 3,
      beforeReserved: 1,
      afterReserved: 2,
      beforeCompleted: 0,
      afterCompleted: 0,
      beforeAvailable: 2,
      afterAvailable: 1,
      allocatedDelta: 1,
    },
  ])
})

test('quantity changes omit unchanged order lines and expose no allocation on rejection or retry', () => {
  const unchanged = quantityChanges(
    { items: [{ id: 'oi-1', productName: 'Arc floor lamp', availableQuantity: 1, activeAllocatedQuantity: 2 }] },
    { items: [{ id: 'oi-1', productName: 'Arc floor lamp', availableQuantity: 1, activeAllocatedQuantity: 2 }] },
  )

  assert.deepEqual(unchanged, [])
})

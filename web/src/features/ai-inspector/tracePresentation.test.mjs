import assert from 'node:assert/strict'
import test from 'node:test'
import {
  businessRuleById,
  businessRuleCapabilities,
  businessRules,
  businessRulesByCapability,
  resolveBusinessRule,
} from './businessRules.mjs'
import { outcomeExplanation, outcomeKind, outcomeLabel, stageTone } from './tracePresentation.mjs'

test('dry-run outcome always includes the actual commit status', () => {
  assert.equal(
    outcomeLabel({ finalOutcome: 'EligibleForCommit', commitStatus: 'Not committed' }),
    'EligibleForCommit · Not committed',
  )
  assert.equal(stageTone('Skipped'), 'text-white/45')
})
test('business rejection and technical failure are presented as different outcomes', () => {
  assert.equal(outcomeKind({ finalOutcome: 'CannotProceed', commitStatus: 'Not committed' }), 'business-rejection')
  assert.equal(outcomeKind({ finalOutcome: 'TechnicalFailure', commitStatus: 'Not committed' }), 'technical-failure')
  assert.match(outcomeExplanation({ finalOutcome: 'TechnicalFailure', commitStatus: 'Not committed' }), /failed technically/)
})

test('accepted outcome is labeled with committed state', () => {
  assert.equal(
    outcomeLabel({ finalOutcome: 'Accepted', commitStatus: 'Committed' }),
    'Accepted · Committed',
  )
})

test('rule catalog covers every documented MVP rule and resolves trace references', () => {
  assert.deepEqual(
    businessRules.map((rule) => rule.id),
    [
      'BR-RET-001',
      'BR-RET-002',
      'BR-RET-003',
      'BR-RET-004',
      'BR-RET-005',
      'BR-RET-006',
      'BR-RET-007',
      'BR-RET-008',
      'BR-RET-010',
      'BR-RET-011',
      'BR-RET-012',
      'BR-AUD-001',
      'SHIP-REFUND-01',
      'SHIP-REFUND-04',
      'SHIP-REFUND-02',
      'SHIP-REFUND-03',
    ],
  )

  assert.equal(businessRuleById('BR-RET-008')?.title, 'Unresolved ambiguity blocks creation')
  assert.equal(businessRuleById('BR-UNKNOWN'), undefined)
  assert.ok(businessRules.every((rule) =>
    rule.purpose && rule.constraints.length && rule.usedBy.length && rule.proof))
  assert.equal(resolveBusinessRule('BR-RET-004').found, true)
  assert.deepEqual(resolveBusinessRule('BR-UNKNOWN'), {
    found: false,
    requestedId: 'BR-UNKNOWN',
    rule: null,
  })
})

test('the single rule registry is grouped into documented business capabilities', () => {
  assert.deepEqual(
    businessRuleCapabilities.map((capability) => capability.title),
    ['Return Request Acceptance', 'Return Intention', 'Return Eligibility', 'Return Execution'],
  )
  assert.deepEqual(
    businessRulesByCapability.flatMap((capability) => capability.rules.map((rule) => rule.id)).sort(),
    businessRules.map((rule) => rule.id).sort(),
  )
  assert.ok(businessRulesByCapability.every((capability) => capability.rules.length > 0))
})

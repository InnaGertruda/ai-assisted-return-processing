import assert from 'node:assert/strict'
import test from 'node:test'
import { ruleEvaluationsFor, ruleEvaluationTone } from './ruleEvaluationPresentation.mjs'

test('rule evaluations use backend statuses without inferring from rule references', () => {
  const evaluations = [
    { ruleId: 'BR-RET-004', status: 'Failed', safeFacts: [] },
    { ruleId: 'BR-RET-007', status: 'NotEvaluated', safeFacts: [] },
  ]
  assert.strictEqual(ruleEvaluationsFor({
    ruleReferences: ['BR-RET-004', 'BR-RET-007'],
    ruleEvaluations: evaluations,
  }), evaluations)
  assert.deepEqual(ruleEvaluationsFor({ ruleReferences: ['BR-RET-004'] }), [])
})

test('rule evaluation tones distinguish passed, failed, needs information, and not evaluated', () => {
  assert.match(ruleEvaluationTone('Passed'), /limewash/)
  assert.match(ruleEvaluationTone('Failed'), /coral/)
  assert.match(ruleEvaluationTone('NeedsInformation'), /amber/)
  assert.match(ruleEvaluationTone('NotEvaluated'), /white/)
})

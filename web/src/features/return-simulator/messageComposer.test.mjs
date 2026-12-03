import assert from 'node:assert/strict'
import test from 'node:test'
import { messageExecutionState } from './messageComposer.mjs'

test('only an exact recorded message is executable', () => {
  const recorded = ['I want to return one lamp.']
  assert.equal(messageExecutionState('Custom request', recorded).executable, false)
  assert.equal(messageExecutionState(recorded[0], recorded).code, 'RECORDED_RESPONSE_READY')
  assert.equal(messageExecutionState('I want to return one lamp!', recorded).executable, false)
})

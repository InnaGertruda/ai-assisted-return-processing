import assert from 'node:assert/strict'
import test from 'node:test'
import { businessStageId, pipelineGroups, pipelineStageById, pipelineStages, skippedStageExplanation, stageActor, stagesForGroup } from './stageCatalog.mjs'

test('every backend pipeline stage has visitor-facing responsibility, checks, and rationale', () => {
  assert.deepEqual(
    pipelineStages.map((stage) => stage.id),
    [
      'InputGuardrails',
      'ContextRetrieval',
      'Interpretation',
      'ReturnIntentVerification',
      'BusinessValidation',
      'Commit',
    ],
  )
  for (const stage of pipelineStages) {
    assert.ok(stage.title)
    assert.ok(stage.question)
    assert.ok(stage.group)
    assert.ok(stage.responsibility)
    assert.ok(stage.purpose)
    assert.ok(stage.checks)
    assert.ok(stage.why)
  }
})

test('stages are organized into six business groups with stage-4 compatibility mapping', () => {
  assert.deepEqual(pipelineGroups.map((group) => group.id), ['context', 'intent', 'decision'])
  assert.deepEqual([...new Set(pipelineStages.map((stage) => stage.step))], [1, 2, 3, 4, 5, 6])
  assert.deepEqual(stagesForGroup(
    [{ stage: 'SchemaVerification' }, { stage: 'GroundingVerification' }, { stage: 'Commit' }],
    'intent',
  ).map((stage) => stage.stage), ['SchemaVerification', 'GroundingVerification'])
  assert.equal(pipelineStageById('InputGuardrails').title, 'Request Input Verifier')
  assert.equal(pipelineStageById('SchemaVerification').id, 'ReturnIntentVerification')
  assert.equal(pipelineStageById('GroundingVerification').id, 'ReturnIntentVerification')
  assert.equal(businessStageId('SchemaVerification'), 'ReturnIntentVerification')
  assert.equal(businessStageId('GroundingVerification'), 'ReturnIntentVerification')
  assert.equal(pipelineStageById('BusinessValidation').title, 'Return Eligibility Business Guardrail')
})

test('unknown stages remain visible without invented execution details', () => {
  const unknown = pipelineStageById('FutureStage')
  assert.equal(unknown.id, 'FutureStage')
  assert.match(unknown.responsibility, /does not yet describe/)
})

test('skipped explanation uses the actual backend reason code', () => {
  assert.match(
    skippedStageExplanation({ status: 'Skipped', reasonCodes: ['UPSTREAM_STAGE_DID_NOT_PASS'] }),
    /earlier stage did not pass/,
  )
  assert.match(
    skippedStageExplanation({ status: 'Skipped', reasonCodes: ['BACKEND_REASON'] }),
    /BACKEND_REASON/,
  )
  assert.equal(skippedStageExplanation({ status: 'Passed', reasonCodes: [] }), '')
})

test('only interpretation is attributed to the AI model', () => {
  assert.deepEqual(stageActor('Interpretation', 'RecordedGroq'), {
    label: 'Recorded AI response',
    detail: 'The AI model produced this untrusted JSON during the documented capture run; no live model call occurred now.',
    kind: 'model',
  })
  assert.match(stageActor('Interpretation', 'RecordedGroq', 'Failed').detail, /No accepted structured model response/)
  assert.deepEqual(stageActor('Interpretation', 'OtherMode'), {
    label: 'Recorded interpretation response',
    detail: 'The runtime accepts only stored recordings; no visitor-triggered provider call is available.',
    kind: 'model',
  })
  assert.match(stageActor('BusinessValidation', 'Live').detail, /LLM did not decide it/)
  assert.equal(stageActor('Commit', 'Live').kind, 'application')
})

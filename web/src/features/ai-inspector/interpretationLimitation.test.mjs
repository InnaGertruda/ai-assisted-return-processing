import assert from 'node:assert/strict'
import test from 'node:test'
import { interpretationLimitation } from './interpretationLimitation.mjs'

test('session minute limit explains the wait and requires a new submission', () => {
  const result = interpretationLimitation({
    stages: [{ stage: 'Interpretation', reasonCodes: ['LIVE_SESSION_MINUTE_LIMIT_REACHED'] }],
  })

  assert.equal(result?.heading, 'Session AI request limit reached')
  assert.match(result?.action ?? '', /one minute/)
  assert.match(result?.retryNote ?? '', /will not make another AI call/)
})

test('provider and daily limits receive dedicated explanations', () => {
  assert.equal(interpretationLimitation({
    stages: [{ stage: 'Interpretation', reasonCodes: ['LIVE_PROVIDER_RATE_LIMITED'] }],
  })?.heading, 'AI provider request limit reached')
  assert.equal(interpretationLimitation({
    stages: [{ stage: 'Interpretation', reasonCodes: ['LIVE_GLOBAL_DAILY_LIMIT_REACHED'] }],
  })?.heading, 'Demo daily AI limit reached')
})

test('ordinary interpretation failures do not display a limitation notice', () => {
  assert.equal(interpretationLimitation({
    stages: [{ stage: 'Interpretation', reasonCodes: ['LIVE_PROVIDER_RESPONSE_INVALID'] }],
  }), undefined)
})

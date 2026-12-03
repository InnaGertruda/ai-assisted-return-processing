import assert from 'node:assert/strict'
import test from 'node:test'
import {
  createOrderWorkspace,
  createSession,
  getPolicy,
  getInterpretationStatus,
  getOrder,
  getOrderWorkspace,
  getReturnCases,
  resetOrderWorkspace,
  resetSession,
  runInterpretation,
  setBrRet011Policy,
  setShippingRefundPolicy,
} from './demoApi.mjs'

/** @param {any} body @param {number} status */
function jsonResponse(body, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

test('multiple AI runs reuse one session and refresh its authoritative state', async () => {
  /** @type {Array<{ url: string, options: RequestInit }>} */
  const calls = []
  /** @param {string} url @param {RequestInit} options */
  /** @param {string} url @param {RequestInit} options */
  const fetcher = async (url, options = {}) => {
    calls.push({ url, options })
    if (url.endsWith('/sessions')) return jsonResponse({ sessionId: 'session-1', order: { id: 'order-1' } }, 201)
    if (url.endsWith('/ai-runs')) return jsonResponse({ runId: `run-${calls.length}`, finalOutcome: 'Accepted' })
    if (url.endsWith('/orders/order-1')) return jsonResponse({ id: 'order-1', items: [] })
    if (url.endsWith('/return-cases')) return jsonResponse([])
    throw new Error(`Unexpected URL ${url}`)
  }

  const session = await createSession(fetcher, '', 'S01')
  await runInterpretation(fetcher, '', {
    sessionId: session.sessionId,
    orderId: session.order.id,
    submissionKey: 'key-1',
    message: 'I want to return one more lamp.',
  })
  await getOrder(fetcher, '', session.sessionId, session.order.id)
  await getReturnCases(fetcher, '', session.sessionId)
  await runInterpretation(fetcher, '', {
    sessionId: session.sessionId,
    orderId: session.order.id,
    submissionKey: 'key-2',
    message: 'I want to return one more lamp.',
  })

  assert.equal(calls.filter((call) => call.url.endsWith('/sessions')).length, 1)
  assert.equal(calls.filter((call) => call.url.endsWith('/sessions/session-1/ai-runs')).length, 2)
  assert.deepEqual(
    calls.filter((call) => call.url.endsWith('/ai-runs')).map((call) => JSON.parse(String(call.options.body)).submissionKey),
    ['key-1', 'key-2'],
  )
})

test('reset targets only the active session and returns its restored order', async () => {
  /** @type {Array<{ url: string, options: RequestInit }>} */
  const calls = []
  /** @param {string} url @param {RequestInit} options */
  const fetcher = async (url, options = {}) => {
    calls.push({ url, options })
    return jsonResponse({ sessionId: 'session-1', scenarioId: 'S01', order: { id: 'order-1' } })
  }

  const snapshot = await resetSession(fetcher, '', 'session-1')

  assert.equal(snapshot.scenarioId, 'S01')
  assert.equal(calls[0].url, '/api/demo/sessions/session-1/reset')
  assert.equal(calls[0].options.method, 'POST')
})

test('API reason codes are preserved in visible errors', async () => {
  const fetcher = async () => jsonResponse({ reasonCode: 'SUBMISSION_KEY_PAYLOAD_CONFLICT' }, 409)

  await assert.rejects(
    runInterpretation(fetcher, '', {
      sessionId: 'session-1',
      orderId: 'order-1',
      submissionKey: 'reused-key',
      message: 'different payload',
    }),
    /SUBMISSION_KEY_PAYLOAD_CONFLICT/,
  )
})

test('recorded interpretation capability comes from the backend and requests expose no mode selector', async () => {
  /** @type {Array<{ url: string, options: RequestInit }>} */
  const calls = []
  /** @param {string} url @param {RequestInit} options */
  const fetcher = async (url, options = {}) => {
    calls.push({ url, options })
    if (url.endsWith('/interpretation-status')) {
      return jsonResponse({ source: 'RecordedGroq', liveProviderEnabled: false, recordedMessageCount: 12, authoredDemonstrationCount: 0 })
    }
    return jsonResponse({
      runId: 'live-run',
      finalOutcome: 'TechnicalFailure',
      processing: { status: 'ReusedStoredResult', reusedStoredResult: true },
    })
  }

  const status = await getInterpretationStatus(fetcher, '')
  const result = await runInterpretation(fetcher, '', {
    sessionId: 'session-1',
    orderId: 'order-1',
    submissionKey: 'live-key',
    message: 'Return one lamp.',
  })

  assert.equal(status.source, 'RecordedGroq')
  assert.equal(status.liveProviderEnabled, false)
  assert.equal(status.recordedMessageCount, 12)
  assert.equal(status.authoredDemonstrationCount, 0)
  assert.equal('mode' in JSON.parse(String(calls[1].options.body)), false)
  assert.equal(result.processing.reusedStoredResult, true)
})

test('order workspace creation, refresh and reset keep one session identity', async () => {
  /** @type {Array<{ url: string, options: RequestInit }>} */
  const calls = []
  /** @param {string} url @param {RequestInit} options */
  const fetcher = async (url, options = {}) => {
    calls.push({ url, options })
    return jsonResponse({ sessionId: 'workspace-1', orders: [{ order: { id: 'order-1' } }] }, 201)
  }

  await createOrderWorkspace(fetcher, '')
  await getOrderWorkspace(fetcher, '', 'workspace-1')
  await resetOrderWorkspace(fetcher, '', 'workspace-1')

  assert.deepEqual(calls.map((call) => call.url), [
    '/api/demo/order-sessions',
    '/api/demo/sessions/workspace-1/orders',
    '/api/demo/sessions/workspace-1/order-workspace-reset',
  ])
  assert.equal(calls[0].options.method, 'POST')
  assert.equal(calls[2].options.method, 'POST')
})

test('policy state is loaded and BR-RET-011 updates are sent to backend authoritatively', async () => {
  /** @type {Array<{ url: string, options: RequestInit }>} */
  const calls = []
  /** @param {string} url @param {RequestInit} options */
  const fetcher = async (url, options = {}) => {
    calls.push({ url, options })
    if (url.endsWith('/policy')) {
      return jsonResponse({
        sessionId: 'workspace-1',
        brRet011Enabled: true,
        deliveryChargeReturnsAllowed: false,
        updateBlockedByInFlightExecution: false,
      })
    }

    return jsonResponse({
      sessionId: 'workspace-1',
      brRet011Enabled: false,
      deliveryChargeReturnsAllowed: false,
      updateBlockedByInFlightExecution: false,
    })
  }

  const policy = await getPolicy(fetcher, '', 'workspace-1')
  const updated = await setBrRet011Policy(fetcher, '', {
    sessionId: 'workspace-1',
    enabled: false,
  })

  assert.equal(policy.brRet011Enabled, true)
  assert.equal(updated.brRet011Enabled, false)
  assert.equal(calls[0].url, '/api/demo/sessions/workspace-1/policy')
  assert.equal(calls[1].url, '/api/demo/sessions/workspace-1/policy/br-ret-011')
  assert.equal(calls[1].options.method, 'PUT')
  assert.deepEqual(JSON.parse(String(calls[1].options.body)), { enabled: false })
})

test('legacy shipping refund endpoint maps to the BR-RET-011 root without weakening physical exclusion', async () => {
  /** @type {Array<{ url: string, options: RequestInit }>} */
  const calls = []
  /** @param {string} url @param {RequestInit} options */
  const fetcher = async (url, options = {}) => {
    calls.push({ url, options })
    return jsonResponse({
      sessionId: 'workspace-1',
      brRet011Enabled: false,
      shippingRefundPolicyEnabled: false,
      deliveryChargeReturnsAllowed: false,
      updateBlockedByInFlightExecution: false,
    })
  }

  const updated = await setShippingRefundPolicy(fetcher, '', {
    sessionId: 'workspace-1',
    enabled: false,
  })

  assert.equal(updated.shippingRefundPolicyEnabled, false)
  assert.equal(updated.brRet011Enabled, false)
  assert.equal(calls[0].url, '/api/demo/sessions/workspace-1/policy/ship-refund')
  assert.equal(calls[0].options.method, 'PUT')
  assert.deepEqual(JSON.parse(String(calls[0].options.body)), { enabled: false })
})


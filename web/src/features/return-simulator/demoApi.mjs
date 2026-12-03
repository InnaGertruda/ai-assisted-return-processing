/** @param {Response} response @param {string} fallbackMessage */
async function readResponse(response, fallbackMessage) {
  if (response.ok) return response.json()

  let reasonCode = ''
  try {
    reasonCode = (await response.json()).reasonCode ?? ''
  } catch {
    // An HTTP failure can legitimately have no JSON body.
  }

  const detail = reasonCode ? ` (${reasonCode})` : ''
  throw new Error(`${fallbackMessage}${detail}`)
}

/** @param {string} apiBase @param {string} path */
function url(apiBase, path) {
  return `${apiBase}${path}`
}

/** @param {DemoFetcher} fetcher @param {string} apiBase */
export async function getScenarioCatalog(fetcher, apiBase) {
  const response = await fetcher(url(apiBase, '/api/demo/scenarios'))
  return readResponse(response, 'Scenario catalog could not be loaded.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase */
export async function getInterpretationStatus(fetcher, apiBase) {
  const response = await fetcher(url(apiBase, '/api/demo/interpretation-status'))
  return readResponse(response, 'Interpretation status could not be loaded.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {string} scenarioId */
export async function createSession(fetcher, apiBase, scenarioId) {
  const response = await fetcher(url(apiBase, '/api/demo/sessions'), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ scenarioId }),
  })
  return readResponse(response, 'A fictional demo session could not be created.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase */
export async function createOrderWorkspace(fetcher, apiBase) {
  const response = await fetcher(url(apiBase, '/api/demo/order-sessions'), { method: 'POST' })
  return readResponse(response, 'The fictional order workspace could not be created.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {string} sessionId */
export async function getOrderWorkspace(fetcher, apiBase, sessionId) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${sessionId}/orders`))
  return readResponse(response, 'The fictional order workspace could not be loaded.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {string} sessionId @param {string} orderId */
export async function getOrder(fetcher, apiBase, sessionId, orderId) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${sessionId}/orders/${orderId}`))
  return readResponse(response, 'The authoritative order summary could not be loaded.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {string} sessionId */
export async function getReturnCases(fetcher, apiBase, sessionId) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${sessionId}/return-cases`))
  return readResponse(response, 'Return cases could not be loaded.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {string} sessionId */
export async function getPolicy(fetcher, apiBase, sessionId) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${sessionId}/policy`))
  return readResponse(response, 'Business policy could not be loaded.')
}

/**
 * @param {DemoFetcher} fetcher
 * @param {string} apiBase
 * @param {{ sessionId: string, enabled: boolean }} request
 */
export async function setBrRet011Policy(fetcher, apiBase, request) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${request.sessionId}/policy/br-ret-011`), {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ enabled: request.enabled }),
  })
  return readResponse(response, 'Business policy could not be updated.')
}

/**
 * @param {DemoFetcher} fetcher
 * @param {string} apiBase
 * @param {{ sessionId: string, enabled: boolean }} request
 */
export async function setShippingRefundPolicy(fetcher, apiBase, request) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${request.sessionId}/policy/ship-refund`), {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ enabled: request.enabled }),
  })
  return readResponse(response, 'Shipping refund policy could not be updated.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {{ sessionId: string, ruleId: string, enabled: boolean }} request */
export async function setRuleConfiguration(fetcher, apiBase, request) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${request.sessionId}/policy/rules/${request.ruleId}`), {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ enabled: request.enabled }),
  })
  return readResponse(response, 'Business rule configuration could not be updated.')
}

/**
 * @param {DemoFetcher} fetcher
 * @param {string} apiBase
 * @param {{ sessionId: string, orderId: string, submissionKey: string, message: string }} request
 */
export async function runInterpretation(fetcher, apiBase, request) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${request.sessionId}/ai-runs`), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      selectedOrderId: request.orderId,
      submissionKey: request.submissionKey,
      message: request.message,
    }),
  })
  return readResponse(response, 'AI interpretation could not be completed.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {string} sessionId */
export async function resetSession(fetcher, apiBase, sessionId) {
  const response = await fetcher(url(apiBase, `/api/demo/sessions/${sessionId}/reset`), { method: 'POST' })
  return readResponse(response, 'The fictional demo session could not be reset.')
}

/** @param {DemoFetcher} fetcher @param {string} apiBase @param {string} sessionId */
export async function resetOrderWorkspace(fetcher, apiBase, sessionId) {
  const response = await fetcher(
    url(apiBase, `/api/demo/sessions/${sessionId}/order-workspace-reset`),
    { method: 'POST' },
  )
  return readResponse(response, 'The fictional order workspace could not be reset.')
}

/** @typedef {(url: string, options?: RequestInit) => Promise<Response>} DemoFetcher */


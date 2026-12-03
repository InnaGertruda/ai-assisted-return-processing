/** @type {Record<string, { heading: string, description: string, action: string }>} */
const limitations = {
  LIVE_SESSION_MINUTE_LIMIT_REACHED: {
    heading: 'Session AI request limit reached',
    description: 'This demo session allows two AI requests per minute. No model call was made for this attempt.',
    action: 'Wait about one minute, then choose Submit new return.',
  },
  LIVE_CLIENT_MINUTE_LIMIT_REACHED: {
    heading: 'AI request limit reached',
    description: 'This browser reached the short-term AI request allowance. No model call was made for this attempt.',
    action: 'Wait about one minute, then choose Submit new return.',
  },
  LIVE_SESSION_DAILY_LIMIT_REACHED: {
    heading: 'Session daily AI limit reached',
    description: 'This demo session has used its daily AI request allowance. No model call was made for this attempt.',
    action: 'Try again later with a new submission after the allowance resets.',
  },
  LIVE_GLOBAL_DAILY_LIMIT_REACHED: {
    heading: 'Demo daily AI limit reached',
    description: 'The shared demo has used its daily AI request allowance. No model call was made for this attempt.',
    action: 'Try again after the daily allowance resets.',
  },
  LIVE_PROVIDER_RATE_LIMITED: {
    heading: 'AI provider request limit reached',
    description: 'The AI provider temporarily declined this request because its request limit was reached.',
    action: 'Wait briefly, then choose Submit new return.',
  },
}

/** @param {any} trace */
export function interpretationLimitation(trace) {
  const interpretation = trace?.stages?.find(
    (/** @type {any} */ stage) => stage.stage === 'Interpretation')
  const code = interpretation?.reasonCodes?.find(
    (/** @type {string} */ reasonCode) => limitations[reasonCode])
  if (!code) return undefined
  return {
    code,
    ...limitations[code],
    retryNote: 'Retry same request reuses the stored result and will not make another AI call.',
  }
}

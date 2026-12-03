/**
 * @param {string} message
 * @param {string[]} recordedMessages
 */
export function messageExecutionState(message, recordedMessages) {
  return recordedMessages.includes(message)
    ? { executable: true, code: 'RECORDED_RESPONSE_READY' }
    : { executable: false, code: 'RECORDED_RESPONSE_NOT_FOUND' }
}

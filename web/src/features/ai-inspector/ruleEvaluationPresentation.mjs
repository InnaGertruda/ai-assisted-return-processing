/** @param {string} status */
export function ruleEvaluationTone(status) {
  if (status === 'Passed') return 'border-limewash/20 bg-limewash/10 text-limewash'
  if (status === 'Failed') return 'border-coral/30 bg-coral/10 text-coral'
  if (status === 'NeedsInformation') return 'border-amber-200/25 bg-amber-200/10 text-amber-200'
  return 'border-white/10 bg-white/5 text-white/50'
}

/** @param {{ ruleEvaluations?: unknown, ruleReferences?: unknown }} stage */
export function ruleEvaluationsFor(stage) {
  return Array.isArray(stage?.ruleEvaluations) ? stage.ruleEvaluations : []
}

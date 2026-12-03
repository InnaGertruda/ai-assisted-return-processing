<script setup>
// @ts-nocheck
import { computed, ref } from 'vue'
import { businessRules } from './businessRules.mjs'
import {
  evaluationConditions,
  evaluationStatusLabel,
  productFinancialDecisions,
  shippingPolicyTree,
} from './financialRulePresentation.mjs'
import { refundPresentation } from '../return-simulator/financialPresentation.mjs'
import { businessStageId, pipelineStageById } from './stageCatalog.mjs'
import {
  finalResult,
  resultStatus,
  stageBusinessOutcome,
  stageExecutionStatus,
  stageVisibleResult,
} from './executionPresentation.mjs'

const props = defineProps({ execution: { type: Object, required: true } })
const emit = defineEmits(['open-rule'])
const copied = ref('')
const copyFeedback = ref('')
const clipboardAvailable = computed(() => Boolean(globalThis.navigator?.clipboard?.writeText))
const trace = computed(() => props.execution.trace)
const result = computed(() => finalResult(props.execution))
const status = computed(() => resultStatus(props.execution))
const reused = computed(() => Boolean(props.execution.processing?.reusedStoredResult))
const stageSourceLabel = computed(() => {
  if (trace.value?.mode === 'TestAuthoredDemonstration') return 'Test-authored deterministic proposal.'
  if (trace.value?.mode === 'Live') return 'Live LLM proposal.'
  return 'Recorded LLM proposal.'
})
const refund = computed(() => refundPresentation(trace.value, props.execution.afterOrder ?? props.execution.beforeOrder))
const shippingRequested = computed(() => (trace.value?.itemDecisions ?? []).some((decision) =>
  decision.lineType === 'ShippingCharge' && Number(decision.requestedQuantity ?? 0) > 0))
const policyTree = computed(() => shippingPolicyTree(trace.value?.shippingRefundPolicy))
const productFinancials = computed(() => productFinancialDecisions(
  trace.value,
  props.execution.afterOrder ?? props.execution.beforeOrder,
))
const reservedUnits = computed(() => (trace.value?.orderItems ?? [])
  .filter((item) => item.lineType !== 'ShippingCharge')
  .reduce((total, item) => total + Number(item.newlyAllocatedQuantity ?? 0), 0))
const resultFact = computed(() => {
  if (reused.value) return 'Stored result reused · no additional units reserved'
  if (trace.value?.createdReturnCaseId) {
    return `1 return case created · ${reservedUnits.value} unit${reservedUnits.value === 1 ? '' : 's'} reserved`
  }
  return 'No return case created · no units reserved'
})
const resultRows = computed(() => (trace.value?.itemDecisions ?? [])
  .filter((decision) => decision.currentRequestStatus !== 'NotRequested'
    && (decision.requestedQuantity != null || decision.status !== 'NotRequested'))
  .map((decision) => {
    const financial = productFinancials.value.find((row) => row.orderItemId === decision.orderItemId)
    const accepted = Number(decision.acceptedQuantity ?? decision.committedQuantity ?? 0)
    const isShipping = decision.lineType === 'ShippingCharge'
    return {
      id: decision.orderItemId,
      name: itemName(decision.orderItemId),
      physical: isShipping
        ? ''
        : accepted > 0
          ? `${accepted} unit${accepted === 1 ? '' : 's'} reserved`
          : decision.status === 'ExcludedNonReturnable' ? 'Excluded' : 'Not reserved',
      refund: refund.value?.committed
        ? isShipping ? refund.value.shippingRefund : financial?.committedAmount ?? '—'
        : '—',
    }
  }))
const policyStoppedAfterMatch = computed(() => policyTree.value?.children?.some((child) =>
  child.status === 'NotEvaluated' && child.skipReason === 'FIRST_MATCH_SELECTED'))

const displayStages = computed(() => {
  const merged = []
  for (const source of trace.value?.stages ?? []) {
    const stage = { ...source, stage: businessStageId(source.stage) }
    const previous = merged.at(-1)
    if (stage.stage === 'ReturnIntentVerification' && previous?.stage === stage.stage) {
      previous.status = mergeStatus(previous.status, stage.status)
      previous.reasonCodes = unique([...(previous.reasonCodes ?? []), ...(stage.reasonCodes ?? [])])
      previous.ruleReferences = unique([...(previous.ruleReferences ?? []), ...(stage.ruleReferences ?? [])])
      previous.safeEvidence = [...(previous.safeEvidence ?? []), ...(stage.safeEvidence ?? [])]
      previous.ruleEvaluations = [...(previous.ruleEvaluations ?? []), ...(stage.ruleEvaluations ?? [])]
    } else {
      merged.push(stage)
    }
  }
  return merged
})

function unique(values) { return [...new Set(values)] }
function mergeStatus(first, second) {
  if (first === 'Failed' || second === 'Failed') return 'Failed'
  if (first === 'Passed' || second === 'Passed') return 'Passed'
  return second || first
}
function resultTone(statusKey) {
  if (statusKey === 'success') return 'border-l-4 border-l-moss'
  if (statusKey === 'warning' || statusKey === 'clarification') return 'border-l-4 border-l-amber-600'
  return 'border-l-4 border-l-coral'
}
function stageIndicator(stage) {
  const status = stageExecutionStatus(trace.value, stage)
  if (status === 'Failed') return { symbol: '!', label: 'Failed', tone: 'border-coral text-coral' }
  if (status === 'Not executed') return { symbol: '–', label: 'Not executed', tone: 'border-black/20 text-ink/45' }
  if (stage.status === 'Failed') return { symbol: '!', label: stageBusinessOutcome(props.execution, stage), tone: 'border-amber-500 text-amber-800' }
  return { symbol: '✓', label: 'Completed', tone: 'border-moss text-moss' }
}
function stageOutcomeTone(stage) {
  const executionStatus = stageExecutionStatus(trace.value, stage)
  if (executionStatus === 'Failed') return 'text-coral'
  if (executionStatus === 'Not executed') return 'text-ink/45'
  if (stage.status === 'Failed') return 'text-amber-800'
  return 'text-moss'
}
function visibleStageResult(stage) {
  const result = stageVisibleResult(props.execution, stage)
  if (stage.stage === 'BusinessValidation' && policyTree.value) {
    return `${result.replace(/\.$/, '')}; shipping refund outcome: ${policyTree.value.result}.`
  }
  return result
}
function ruleTitle(ruleId) {
  return businessRules.find((rule) => rule.id === ruleId)?.title ?? ruleId
}
function itemName(orderItemId) {
  return props.execution.afterOrder?.items?.find((item) => item.id === orderItemId)?.productName
    ?? props.execution.beforeOrder?.items?.find((item) => item.id === orderItemId)?.productName
    ?? 'Order line'
}
function formatJson(value) { return JSON.stringify(value, null, 2) }
async function copyText(key, value) {
  if (!clipboardAvailable.value || !value) {
    copyFeedback.value = 'Clipboard copying is not available in this browser.'
    return
  }
  try {
    await navigator.clipboard.writeText(value)
    copied.value = key
    copyFeedback.value = 'JSON copied to the clipboard.'
    window.setTimeout(() => {
      if (copied.value === key) copied.value = ''
      copyFeedback.value = ''
    }, 1500)
  } catch {
    copyFeedback.value = 'JSON could not be copied. Select it from the evidence panel instead.'
  }
}

/** @param {string | undefined} ruleId */
function openRule(ruleId) {
  if (!ruleId) return
  emit('open-rule', ruleId)
}
</script>

<template>
  <section class="grid min-w-0 max-w-full gap-5" aria-labelledby="execution-title">
    <p id="copy-status" class="sr-only" aria-live="polite">{{ copyFeedback }}</p>
    <article :class="resultTone(status.key)" class="min-w-0 border-y border-black/10 bg-white px-4 py-5 sm:rounded-2xl sm:border sm:p-6" aria-live="polite">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <p class="text-xs font-semibold uppercase tracking-[0.12em] text-ink/55">Return result</p>
        <p class="text-xs font-medium text-ink/55">Order {{ execution.beforeOrder?.displayNumber }}</p>
      </div>
      <blockquote class="mt-2 text-base font-medium leading-7 text-ink">“{{ execution.request?.message }}”</blockquote>
      <div class="mt-4 flex flex-wrap items-start justify-between gap-4 border-t border-black/10 pt-4">
        <div>
          <div class="flex items-center gap-2">
            <span :class="status.tone" class="grid size-6 shrink-0 place-items-center rounded-full border-2 text-sm font-bold leading-none" role="img" :aria-label="status.label">{{ status.symbol }}</span>
            <h2 id="execution-title" class="text-xl font-semibold tracking-tight text-ink">{{ result.heading }}</h2>
          </div>
          <p class="mt-1 text-sm text-ink/65">{{ resultFact }}</p>
          <p v-if="result.kind !== 'committed' && result.kind !== 'committed-with-exclusions'" class="mt-2 max-w-3xl text-sm leading-6 text-ink/70">{{ result.summary }}</p>
        </div>
        <div v-if="refund?.committed" class="text-right">
          <strong class="block text-xl font-semibold text-ink">{{ refund.total }}</strong>
          <span class="text-xs text-ink/55">Simulated refund</span>
        </div>
      </div>
      <div v-if="resultRows.length" class="mt-4 overflow-x-auto">
        <table class="w-full table-fixed border-collapse text-left text-sm">
          <thead class="border-y border-black/10 text-xs text-ink/55"><tr><th class="w-[38%] px-2 py-2 font-medium">Order line</th><th class="w-[38%] px-2 py-2 font-medium">Physical return</th><th class="w-[24%] px-2 py-2 text-right font-medium">Refund</th></tr></thead>
          <tbody class="divide-y divide-black/5"><tr v-for="row in resultRows" :key="row.id"><th scope="row" class="px-2 py-2.5 font-medium text-ink">{{ row.name }}</th><td class="px-2 py-2.5 text-ink/70">{{ row.physical }}</td><td class="px-2 py-2.5 text-right font-semibold text-ink">{{ row.refund }}</td></tr></tbody>
        </table>
      </div>
      <p v-if="refund?.committed && shippingRequested" class="mt-3 text-sm font-medium text-ink/75">{{ refund.shippingExplanation }}</p>
      <p class="mt-2 text-xs text-ink/55">Simulation only. No payment processed.</p>
    </article>

    <section class="min-w-0 border-y border-black/10 bg-white px-4 py-5 sm:rounded-2xl sm:border sm:p-6" aria-labelledby="stages-title">
      <div class="flex flex-wrap items-baseline justify-between gap-2 border-b border-black/10 pb-4">
        <h2 id="stages-title" class="text-xl font-semibold tracking-tight text-ink">{{ reused ? 'Original stored execution' : 'Execution stages' }}</h2>
        <p class="text-sm text-ink/60">{{ displayStages.length }} stages shown in actual order</p>
      </div>
      <p v-if="reused" class="mt-2 border-l-2 border-amber-400 pl-3 text-sm text-amber-900">The current retry reused this stored trace. No stage ran again.</p>
      <ol class="border-b border-black/10" aria-label="Execution stages">
        <li v-for="(stage, index) in displayStages" :key="`${stage.stage}-${index}`" class="border-b border-black/10 last:border-b-0">
          <div>
            <div class="flex items-start gap-4 px-1 py-5">
              <span :class="stageIndicator(stage).tone" class="mt-0.5 grid size-8 shrink-0 place-items-center rounded-full border-2 text-base font-bold" :aria-label="stageIndicator(stage).label">{{ stageIndicator(stage).symbol }}</span>
              <span class="min-w-0 flex-1">
                <span class="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1">
                  <strong class="text-base text-ink sm:text-lg">{{ pipelineStageById(stage.stage).step }}. {{ pipelineStageById(stage.stage).title }}</strong>
                  <span :class="stageOutcomeTone(stage)" class="text-sm font-semibold">{{ reused ? 'Stored result' : stageBusinessOutcome(execution, stage) }}</span>
                </span>
                <span class="mt-1 block text-sm leading-6 text-ink/60"><span class="font-medium text-ink/70">Purpose:</span> {{ pipelineStageById(stage.stage).purpose }}</span>
                <span class="block text-sm leading-6 text-ink"><strong>Result:</strong> {{ visibleStageResult(stage) }}</span>
                <span v-if="stage.stage === 'Interpretation'" class="block text-sm leading-6 text-ink/60"><span class="font-medium">Source:</span> {{ stageSourceLabel }}</span>
              </span>
            </div>

            <div v-if="stage.stage === 'BusinessValidation' || stage.stage === 'Commit'" class="px-1 pb-4">
              <section v-if="stage.stage === 'BusinessValidation' && trace.itemDecisions?.length" aria-label="Financial policy evaluation">
                <div v-if="policyTree" class="mt-4" aria-label="Shipping refund policy evaluation">
                  <div class="flex flex-wrap items-baseline justify-between gap-2"><h4 class="font-semibold text-ink">Financial policy evaluation</h4><p class="text-sm font-semibold text-ink">{{ policyTree.result }} · {{ policyTree.monetaryEffect }}</p></div>
                  <div class="mt-2 overflow-x-auto"><table class="w-full min-w-[36rem] text-left text-xs"><thead class="border-y border-black/10 text-ink/50"><tr><th class="w-20 px-2 py-2 font-medium">Priority</th><th class="px-2 py-2 font-medium">Rule</th><th class="px-2 py-2 font-medium">Evaluation</th></tr></thead><tbody><tr v-for="child in policyTree.children" :key="`${child.ruleId}-${child.evaluationOrder}`" class="border-b border-black/5" :class="{ 'bg-limewash/45': child.ruleId === policyTree.matchedRuleId }"><td class="px-2 py-2 font-semibold tabular-nums text-moss">{{ child.evaluationOrder }}</td><td class="px-2 py-2"><button type="button" class="text-left font-semibold text-ink underline decoration-black/15 underline-offset-2" @click="openRule(child.ruleId)">{{ ruleTitle(child.ruleId) }}</button><span class="ml-2 text-ink/45">{{ child.ruleId }}</span></td><td class="px-2 py-2 font-medium" :class="child.status === 'Passed' ? 'text-moss' : 'text-ink/60'">{{ evaluationStatusLabel(child) }}</td></tr></tbody><tfoot><tr class="border-t border-black/10"><th colspan="2" class="px-2 py-2 text-left font-medium text-ink/55">Selected outcome</th><td class="px-2 py-2 font-semibold text-ink">{{ policyTree.matchedRuleId ?? 'Default · no shipping refund' }}</td></tr></tfoot></table></div>
                  <dl class="mt-3 grid gap-x-6 gap-y-2 text-xs sm:grid-cols-2"><template v-for="child in policyTree.children" :key="`conditions-${child.ruleId}`"><div v-for="condition in evaluationConditions(child)" :key="`${child.ruleId}-${condition.fact}-${condition.comparison}`"><dt class="font-semibold text-ink">{{ child.ruleId }} · {{ condition.fact }}</dt><dd class="text-ink/60">Actual {{ condition.actual }} · {{ condition.matched ? 'matched' : 'not matched' }}</dd></div></template></dl>
                  <p v-if="policyStoppedAfterMatch" class="mt-2 text-xs text-ink/55">Evaluation stopped after the first match.</p>
                </div>
              </section>

              <section v-if="stage.stage === 'Commit'" aria-label="Authoritative execution outcome">
                <dl class="grid gap-2 text-sm sm:grid-cols-3"><div><dt class="text-xs text-ink/45">Commit outcome</dt><dd class="font-semibold text-ink">{{ trace.commitStatus }}</dd></div><div><dt class="text-xs text-ink/45">Return Case</dt><dd class="break-all font-semibold text-ink">{{ trace.createdReturnCaseId ?? 'Not created' }}</dd></div><div><dt class="text-xs text-ink/45">New reservation</dt><dd class="font-semibold text-ink">{{ reservedUnits }} unit{{ reservedUnits === 1 ? '' : 's' }}</dd></div></dl>
                <p v-if="reused" class="mt-2 text-sm font-semibold text-amber-800">Stored outcome reused. No additional reservation was made.</p>
              </section>

            </div>
          </div>
        </li>
      </ol>
    </section>

    <details class="min-w-0 border-y border-black/10 bg-white px-4 py-4 text-sm sm:rounded-2xl sm:border sm:px-6">
      <summary class="cursor-pointer font-semibold text-ink focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss">Technical evidence</summary>
      <div class="mt-4 grid min-w-0 max-w-full gap-4"><section class="json-container"><div class="flex min-w-0 items-center justify-between gap-3"><h3 class="font-semibold text-ink">API request</h3><button type="button" :disabled="!clipboardAvailable" aria-describedby="copy-status" class="text-xs font-semibold text-moss underline disabled:text-ink/35" @click="copyText('request', formatJson(execution.request))">{{ copied === 'request' ? 'Copied' : 'Copy JSON' }}</button></div><pre class="json-viewer mt-2 max-h-80 rounded-lg bg-ink p-3 text-[11px] leading-5 text-limewash">{{ formatJson(execution.request) }}</pre></section><section class="json-container"><div class="flex min-w-0 items-center justify-between gap-3"><h3 class="font-semibold text-ink">Completed execution trace</h3><button type="button" :disabled="!clipboardAvailable" aria-describedby="copy-status" class="text-xs font-semibold text-moss underline disabled:text-ink/35" @click="copyText('trace', formatJson(trace))">{{ copied === 'trace' ? 'Copied' : 'Copy JSON' }}</button></div><pre class="json-viewer mt-2 max-h-96 rounded-lg bg-ink p-3 text-[11px] leading-5 text-limewash">{{ formatJson(trace) }}</pre></section></div>
    </details>
  </section>
</template>

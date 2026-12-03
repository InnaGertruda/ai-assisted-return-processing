<script setup>
import { computed, onMounted, ref, watch } from 'vue'
import {
  createOrderWorkspace,
  getPolicy,
  getOrder,
  getReturnCases,
  resetOrderWorkspace,
  runInterpretation,
} from './demoApi.mjs'
import { messageExecutionState } from './messageComposer.mjs'
import {
  formatMoney,
  historicalReturnRows,
  refundPresentation,
} from './financialPresentation.mjs'
import { quantityChanges } from './scenarioPresentation.mjs'
import { createSubmissionWorkflow } from './submissionWorkflow.mjs'

const emit = defineEmits(['execution', 'session-ready', 'policy-updated', 'processing-change'])
const props = defineProps({
  hasExecution: { type: Boolean, default: false },
  sharedPolicy: { type: Object, default: null },
})
const apiBase = import.meta.env.VITE_API_BASE_URL ?? ''
/** @type {import('vue').Ref<any>} */
const workspace = ref(null)
const selectedOrderId = ref('')
const message = ref('')
/** @type {import('vue').Ref<any[]>} */
const returnCases = ref([])
/** @type {import('vue').Ref<any>} */
const lastExecution = ref(null)
/** @type {import('vue').Ref<Readonly<{ sessionId: string, orderId: string, submissionKey: string, message: string }> | null>} */
const lastSubmissionRequest = ref(null)
const loading = ref(true)
const running = ref(false)
const resetting = ref(false)
const error = ref('')
/** @type {import('vue').Ref<any>} */
const policy = ref(null)
/** @type {Map<string, string>} */
const drafts = new Map()

const selectedEntry = computed(() =>
  workspace.value?.orders.find((/** @type {any} */ entry) => entry.order.id === selectedOrderId.value))
const order = computed(() => selectedEntry.value?.order ?? null)
const shipmentCharge = computed(() => order.value
  ? `${order.value.currencyCode} ${new Intl.NumberFormat('pl-PL', {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  }).format(order.value.shipmentChargeMinorUnits / 100)}`
  : '')
const examples = computed(() => selectedEntry.value?.messageExamples ?? [])
const selectedCases = computed(() =>
  returnCases.value.filter((/** @type {any} */ returnCase) => returnCase.orderId === selectedOrderId.value))
const composerState = computed(() =>
  messageExecutionState(message.value, examples.value.map((/** @type {any} */ example) => example.message)))
const busy = computed(() => loading.value || running.value || resetting.value)
const canRetry = computed(() => Boolean(lastSubmissionRequest.value))
const changedItemIds = computed(() => new Set(
  (lastExecution.value?.quantityChanges ?? []).map((/** @type {any} */ change) => change.id)))
const refund = computed(() => refundPresentation(lastExecution.value?.trace, order.value))
const historicalReturns = computed(() => historicalReturnRows(selectedCases.value, order.value))
const productOrderItems = computed(() => (order.value?.items ?? []).filter(
  (/** @type {any} */ line) => line.lineType === 'Product'))

const submissionWorkflow = createSubmissionWorkflow({
  keyFactory: () => crypto.randomUUID(),
  execute: executeRequest,
  onProcessingChange: (next) => {
    running.value = next
    emit('processing-change', next)
  },
})

onMounted(async () => {
  try {
    const created = await createOrderWorkspace(fetch, apiBase)
    workspace.value = created
    selectedOrderId.value = created.orders[0]?.order.id ?? ''
    returnCases.value = await getReturnCases(fetch, apiBase, created.sessionId)
    policy.value = await getPolicy(fetch, apiBase, created.sessionId)
    emit('session-ready', created.sessionId)
    emit('policy-updated', policy.value)
  } catch (reason) {
    error.value = reason instanceof Error ? reason.message : 'The order simulator could not be initialized.'
  } finally {
    loading.value = false
  }
})

watch(() => props.sharedPolicy, (next) => {
  if (!next) return
  policy.value = next
})

watch(selectedOrderId, (nextId, previousId) => {
  if (previousId) drafts.set(previousId, message.value)
  const entry = workspace.value?.orders.find((/** @type {any} */ item) => item.order.id === nextId)
  message.value = drafts.get(nextId) ?? entry?.messageExamples[0]?.message ?? ''
  clearExecution()
})

watch(message, (value) => {
  if (selectedOrderId.value) drafts.set(selectedOrderId.value, value)
})

function clearExecution() {
  lastExecution.value = null
  lastSubmissionRequest.value = null
  submissionWorkflow.clear()
  emit('execution', undefined)
}

/** @param {{ message: string }} example */
function insertExample(example) {
  if (!example) return
  message.value = example.message
  clearExecution()
}

/** @param {Event} event */
function selectExample(event) {
  const value = event.target instanceof HTMLSelectElement ? event.target.value : ''
  insertExample(examples.value.find((/** @type {any} */ example) => example.message === value))
}

/** @param {any} entry */
function orderProductNames(entry) {
  const products = entry.order.items
    .filter((/** @type {any} */ item) => item.lineType === 'Product')
    .map((/** @type {any} */ item) => item.productName).join(', ')
  return `${entry.order.destinationCountryCode} · ${formatMoney(entry.order.productsSubtotalMinorUnits, entry.order.currencyCode)} · ${products}`
}

/** @param {Readonly<{ sessionId: string, orderId: string, submissionKey: string, message: string }>} request */
async function executeRequest(request) {
  if (!workspace.value || !order.value) return undefined
  error.value = ''
  const beforeOrder = JSON.parse(JSON.stringify(order.value))

  try {
    const trace = await runInterpretation(fetch, apiBase, request)
    const [afterOrder, cases] = await Promise.all([
      getOrder(fetch, apiBase, request.sessionId, request.orderId),
      getReturnCases(fetch, apiBase, request.sessionId),
    ])
    workspace.value = {
      ...workspace.value,
      orders: workspace.value.orders.map((/** @type {any} */ entry) =>
        entry.order.id === afterOrder.id ? { ...entry, order: afterOrder } : entry),
    }
    returnCases.value = cases
    lastExecution.value = {
      trace,
      processing: trace.processing,
      request: Object.freeze({ ...request }),
      beforeOrder,
      afterOrder,
      returnCases: cases.filter((/** @type {any} */ returnCase) => returnCase.orderId === request.orderId),
      quantityChanges: quantityChanges(beforeOrder, afterOrder),
    }
    emit('execution', lastExecution.value)
    return lastExecution.value
  } catch (reason) {
    error.value = reason instanceof Error ? reason.message : 'AI interpretation could not be completed.'
    return undefined
  }
}

async function submitNew() {
  if (busy.value || !workspace.value || !order.value || !composerState.value.executable) return
  try {
    await submissionWorkflow.submitNew({
      sessionId: workspace.value.sessionId,
      orderId: order.value.id,
      message: message.value,
    })
  } finally {
    lastSubmissionRequest.value = submissionWorkflow.lastRequest
  }
}

async function retrySame() {
  if (busy.value || !submissionWorkflow.lastRequest) return
  await submissionWorkflow.retrySame()
}

async function reset() {
  if (!workspace.value) return
  resetting.value = true
  error.value = ''
  try {
    const restored = await resetOrderWorkspace(fetch, apiBase, workspace.value.sessionId)
    workspace.value = restored
    returnCases.value = await getReturnCases(fetch, apiBase, restored.sessionId)
    policy.value = await getPolicy(fetch, apiBase, restored.sessionId)
    emit('session-ready', restored.sessionId)
    emit('policy-updated', policy.value)
    drafts.clear()
    const entry = restored.orders.find((/** @type {any} */ item) => item.order.id === selectedOrderId.value) ?? restored.orders[0]
    selectedOrderId.value = entry?.order.id ?? ''
    message.value = entry?.messageExamples[0]?.message ?? ''
    clearExecution()
  } catch (reason) {
    error.value = reason instanceof Error ? reason.message : 'The fictional order state could not be reset.'
  } finally {
    resetting.value = false
  }
}
</script>

<template>
  <section class="grid min-w-0 max-w-full gap-5" aria-label="Return request workspace">
    <details v-if="historicalReturns.length" class="min-w-0 border-y border-black/10 bg-white px-4 py-4 text-sm sm:rounded-2xl sm:border sm:px-6">
      <summary class="cursor-pointer font-semibold text-ink focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss">Historical returns ({{ historicalReturns.length }})</summary>
      <div class="mt-3 border-t border-black/10">
        <article v-for="historical in historicalReturns" :key="historical.id" class="border-b border-black/5 py-3 text-xs text-ink/60 last:border-b-0">
          <div class="flex flex-wrap justify-between gap-2"><strong class="text-ink">{{ historical.origin }} return</strong><span class="font-semibold text-ink">{{ historical.total }}</span></div>
          <p v-for="product in historical.products" :key="product.id" class="mt-1">{{ product.productName }} · {{ product.quantity }} × purchase price · {{ product.amount }}</p>
          <p class="mt-1">Products {{ historical.productsSubtotal }} · shipping {{ historical.shippingRefund }}<span v-if="historical.policyRule"> · {{ historical.policyRule }}</span></p>
        </article>
      </div>
    </details>

    <section :class="props.hasExecution ? 'border-black/10' : 'border-black/5 shadow-[0_18px_60px_rgb(19_35_31/0.07)]'" class="min-w-0 rounded-2xl border bg-white p-5 sm:p-6" aria-labelledby="simulator-title">
      <h2 id="simulator-title" class="text-lg font-semibold tracking-tight text-ink">
        {{ props.hasExecution ? 'Submit another request' : 'Prepare a return request' }}
      </h2>

      <div class="mt-4">

    <div class="mt-4 grid gap-3 sm:grid-cols-[1fr_auto] sm:items-end">
      <div>
        <label for="order" class="block text-sm font-medium text-ink">Customer order</label>
        <select id="order" v-model="selectedOrderId" :disabled="busy || !workspace?.orders.length" class="mt-1.5 w-full rounded-xl border border-black/10 bg-mist px-3 py-2.5 text-sm focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss disabled:cursor-not-allowed disabled:opacity-60">
          <option v-if="loading" disabled value="">Loading fictional orders…</option>
          <option v-for="entry in workspace?.orders ?? []" :key="entry.order.id" :value="entry.order.id">
            {{ entry.order.displayNumber }} · {{ orderProductNames(entry) }}
          </option>
        </select>
      </div>
      <button type="button" :disabled="busy || !workspace" class="rounded-xl border border-amber-300/70 bg-amber-200 px-4 py-2.5 text-sm font-semibold text-amber-950 hover:bg-amber-300 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss disabled:cursor-not-allowed disabled:opacity-35" @click="reset">
        {{ resetting ? 'Resetting…' : 'Reset Demo' }}
      </button>
    </div>

    <div v-if="loading" role="status" class="mt-4 rounded-xl bg-mist p-4 text-sm text-ink/60">Creating isolated fictional orders…</div>

    <template v-else-if="order">
      <section class="mt-4 overflow-hidden rounded-xl border border-black/10" aria-labelledby="order-title">
        <div class="flex flex-wrap items-center justify-between gap-2 bg-limewash/35 px-3 py-2.5">
          <h3 id="order-title" class="text-sm font-semibold text-ink">Order {{ order.displayNumber }} · current state</h3>
          <span class="text-xs text-ink/50">{{ selectedCases.length }} return case{{ selectedCases.length === 1 ? '' : 's' }}</span>
        </div>
        <dl class="grid gap-2 border-t border-black/5 bg-white px-3 py-3 text-xs text-ink/60 sm:grid-cols-4">
          <div><dt class="text-ink/40">Currency</dt><dd class="mt-0.5 font-semibold text-ink">{{ order.currencyCode }}</dd></div>
          <div><dt class="text-ink/40">Destination</dt><dd class="mt-0.5 font-semibold text-ink">{{ order.destinationCountryCode }}</dd></div>
          <div v-if="order.purchaseCampaignCode && order.purchaseCampaignCode !== 'REGULAR'"><dt class="text-ink/40">Purchase campaign</dt><dd class="mt-0.5 font-semibold text-ink">{{ order.purchaseCampaignCode }}</dd></div>
          <div><dt class="text-ink/40">Original shipping</dt><dd class="mt-0.5 font-semibold text-ink">{{ shipmentCharge }}</dd></div>
        </dl>
        <div class="overflow-x-auto">
          <table class="w-full min-w-[820px] border-collapse text-left text-sm">
            <caption class="sr-only">Authoritative purchase prices and current order quantities</caption>
            <thead class="border-y border-black/5 bg-mist text-xs text-ink/50">
              <tr><th class="px-3 py-2 font-medium">Product</th><th class="px-3 py-2 text-right font-medium">Purchased</th><th class="px-3 py-2 text-right font-medium">Unit price</th><th class="px-3 py-2 text-right font-medium">Line total</th><th class="px-3 py-2 text-right font-medium">Reserved</th><th class="px-3 py-2 text-right font-medium">Completed</th><th class="px-3 py-2 text-right font-medium">Available</th></tr>
            </thead>
            <tbody class="divide-y divide-black/5">
              <tr v-for="item in productOrderItems" :key="item.id" :class="changedItemIds.has(item.id) ? 'bg-limewash/45' : 'bg-white'">
                <th scope="row" class="px-3 py-2.5 font-medium text-ink"><span class="block">{{ item.productName }}</span><span class="text-[11px] font-normal text-ink/40">{{ item.productCode }} · trusted purchase data</span></th>
                <td class="px-3 py-2.5 text-right">{{ item.purchasedQuantity }}</td>
                <td class="px-3 py-2.5 text-right">{{ formatMoney(item.originalPaidUnitPriceMinorUnits, item.currencyCode) }}</td>
                <td class="px-3 py-2.5 text-right font-semibold">{{ formatMoney(item.productAmountMinorUnits, item.currencyCode) }}</td>
                <td class="px-3 py-2.5 text-right font-semibold">{{ item.activeAllocatedQuantity }}</td><td class="px-3 py-2.5 text-right">{{ item.completedConsumedQuantity }}</td><td class="px-3 py-2.5 text-right font-semibold text-moss">{{ item.availableQuantity }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>

      <section v-if="refund && !props.hasExecution" class="mt-4 rounded-xl border border-moss/20 bg-limewash/35 p-4" aria-labelledby="refund-title">
        <div class="flex flex-wrap items-start justify-between gap-2">
          <div><p class="text-xs font-semibold uppercase tracking-[0.12em] text-moss/70">Return result</p><h3 id="refund-title" class="mt-1 font-semibold text-ink">{{ refund.stateLabel }}</h3></div>
          <span class="rounded-full border border-black/10 bg-white px-2.5 py-1 text-xs font-semibold text-ink">{{ lastExecution.trace.commitStatus }}</span>
        </div>
        <div v-if="refund.lines.length" class="mt-3 overflow-x-auto rounded-lg border border-black/10 bg-white/70">
          <table class="w-full min-w-[580px] text-left text-sm">
            <thead class="border-b border-black/5 text-xs text-ink/50"><tr><th class="px-3 py-2 font-medium">Accepted product</th><th class="px-3 py-2 text-right font-medium">Quantity</th><th class="px-3 py-2 text-right font-medium">Unit price</th><th class="px-3 py-2 text-right font-medium">Product amount</th></tr></thead>
            <tbody><tr v-for="line in refund.lines" :key="line.orderItemId"><th scope="row" class="px-3 py-2.5 font-medium text-ink">{{ line.productName }}</th><td class="px-3 py-2.5 text-right">{{ line.acceptedQuantity }}</td><td class="px-3 py-2.5 text-right">{{ line.unitPrice }}</td><td class="px-3 py-2.5 text-right font-semibold">{{ line.productAmount }}</td></tr></tbody>
          </table>
        </div>
        <p v-else class="mt-3 text-sm text-ink/60">No physical product amount was committed.</p>
        <dl class="mt-3 grid gap-2 text-sm sm:grid-cols-3">
          <div class="rounded-lg bg-white/70 p-3"><dt class="text-xs text-ink/45">Products subtotal</dt><dd class="mt-1 font-semibold text-ink">{{ refund.productsSubtotal }}</dd></div>
          <div class="rounded-lg bg-white/70 p-3"><dt class="text-xs text-ink/45">Shipping refund</dt><dd class="mt-1 font-semibold text-ink">{{ refund.shippingRefund }}</dd></div>
          <div class="rounded-lg bg-ink p-3 text-white"><dt class="text-xs text-white/60">Total simulated refund</dt><dd class="mt-1 text-lg font-semibold">{{ refund.total }}</dd></div>
        </dl>
        <p class="mt-3 text-sm leading-6 text-ink/70">{{ refund.shippingExplanation }}</p>
        <p class="mt-1 text-xs text-ink/45">Simulation only · no payment was processed · shipping is a monetary adjustment, not a physically returned item.</p>
      </section>

      <div class="mt-4 grid gap-3 sm:grid-cols-[1fr_auto] sm:items-end">
        <div>
          <label for="message-example" class="block text-sm font-medium text-ink">Customer message</label>
          <select id="message-example" :value="message" :disabled="busy" class="mt-1.5 w-full rounded-xl border border-black/10 bg-white px-3 py-2.5 text-sm focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss disabled:opacity-50" @change="selectExample">
            <option v-for="example in examples" :key="example.message" :value="example.message">{{ example.label }} — {{ example.message }}</option>
          </select>
        </div>
        <button type="button" :disabled="busy || !workspace || !order || !message.trim() || !composerState.executable" class="rounded-xl bg-ink px-5 py-2.5 text-sm font-semibold text-white focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss disabled:cursor-not-allowed disabled:opacity-35" @click="submitNew">
        {{ running ? 'Processing request…' : 'Submit new return' }}
        </button>
      </div>
      <div class="mt-2 flex flex-wrap items-center justify-between gap-2">
        <p v-if="running" role="status" aria-live="polite" class="text-xs font-semibold text-moss">Processing the request. Results will appear when the completed trace returns.</p>
        <span v-else></span>
        <button type="button" :disabled="busy || !canRetry" class="text-xs font-semibold text-moss underline decoration-moss/30 underline-offset-4 disabled:cursor-not-allowed disabled:text-ink/30 disabled:no-underline" @click="retrySame">Retry same submission key</button>
      </div>
    </template>

      <p v-if="error" role="alert" class="mt-4 rounded-xl bg-coral/10 px-4 py-3 text-sm text-coral">{{ error }}</p>
      </div>
    </section>
  </section>
</template>

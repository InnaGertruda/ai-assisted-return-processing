<script setup>
// @ts-nocheck
import { computed, nextTick, ref, watch } from 'vue'
import { getPolicy, setRuleConfiguration } from '../return-simulator/demoApi.mjs'
import BusinessRuleRow from './BusinessRuleRow.vue'
import RuleEvaluationOrder from './RuleEvaluationOrder.vue'
import { businessRules, resolveBusinessRule, shippingRefundPolicy } from './businessRules.mjs'

const emit = defineEmits(['open-simulator', 'policy-updated'])
const props = defineProps({
  navigationRequest: { type: Object, default: null },
  sessionId: { type: String, default: '' },
  sharedPolicy: { type: Object, default: null },
  policyLocked: { type: Boolean, default: false },
})
const apiBase = import.meta.env.VITE_API_BASE_URL ?? ''
const highlightedRuleId = ref('')
const unknownRuleId = ref('')
const policy = ref(null)
const updatingPolicy = ref(false)
const policyError = ref('')

const ordinaryRules = computed(() => businessRules.filter((rule) =>
  !rule.parentId && rule.id !== 'BR-RET-011'))
const parentEnabled = computed(() => policy.value?.shippingRefundPolicyEnabled ?? true)
const configurations = computed(() => new Map(
  (policy.value?.ruleConfiguration ?? []).map((configuration) => [configuration.ruleId, configuration]),
))
const shippingChildren = computed(() => [...shippingRefundPolicy.children]
  .filter((rule) => configurations.value.get(rule.id)?.parentPolicyId === 'BR-RET-011'
    || rule.parentId === 'BR-RET-011')
  .toSorted((left, right) =>
    (configurations.value.get(left.id)?.priority ?? left.priority ?? Number.MAX_SAFE_INTEGER)
      - (configurations.value.get(right.id)?.priority ?? right.priority ?? Number.MAX_SAFE_INTEGER)))

function configuredEnabled(rule) {
  const configured = configurations.value.get(rule.id)?.configuredEnabled
  if (typeof configured === 'boolean') return configured
  if (rule.id === 'BR-RET-011') return parentEnabled.value
  if (rule.id === 'SHIP-REFUND-04') return policy.value?.shippingRefundBlackFridayEnabled !== false
  return true
}
function configurable(rule) { return configurations.value.get(rule.id)?.configurable ?? Boolean(rule.configurable) }
function effectiveEnabled(rule) { return configuredEnabled(rule) && (!rule.parentId || parentEnabled.value) }
function rowTone(ruleId) { return highlightedRuleId.value === ruleId }

watch(() => props.navigationRequest?.token, async () => {
  const requestedRuleId = props.navigationRequest?.ruleId
  if (!requestedRuleId) return
  const resolved = resolveBusinessRule(requestedRuleId)
  if (!resolved.found || !resolved.rule) {
    unknownRuleId.value = resolved.requestedId
    highlightedRuleId.value = ''
    return
  }
  unknownRuleId.value = ''
  highlightedRuleId.value = resolved.rule.id
  await nextTick()
  globalThis.document?.getElementById('business-rule-' + resolved.rule.id)
    ?.scrollIntoView({ behavior: 'smooth', block: 'center' })
})

watch(() => props.sharedPolicy, (next) => { if (next) policy.value = next })
watch(() => props.sessionId, async (sessionId) => {
  if (!sessionId) { policy.value = null; return }
  try {
    policyError.value = ''
    policy.value = await getPolicy(fetch, apiBase, sessionId)
    emit('policy-updated', policy.value)
  } catch (reason) {
    policyError.value = reason instanceof Error ? reason.message : 'Policy state could not be loaded.'
  }
}, { immediate: true })

function toggleDisabled(rule) {
  return updatingPolicy.value || props.policyLocked || (rule.id !== 'BR-RET-011' && !props.sessionId)
}
function childToggleDisabled(rule) {
  if (updatingPolicy.value || props.policyLocked) return true
  if (rule.id === 'SHIP-REFUND-04') return false
  if (!props.sessionId) return true
  return !parentEnabled.value
}
function updateLocalRuleConfiguration(ruleId, enabled) {
  const entries = [...(policy.value?.ruleConfiguration ?? [])]
  const index = entries.findIndex((entry) => entry.ruleId === ruleId)
  const next = { ...(index >= 0 ? entries[index] : {}), ruleId, configuredEnabled: enabled }
  if (index >= 0) entries[index] = next
  else entries.push(next)
  return entries
}
async function toggleRule(rule, enabled) {
  if ((updatingPolicy.value || props.policyLocked) || !configurable(rule)) return
  if (!props.sessionId) {
    if (rule.id !== 'BR-RET-011' && rule.id !== 'SHIP-REFUND-04') return
    policy.value = {
      ...(policy.value ?? {}),
      shippingRefundPolicyEnabled: rule.id === 'BR-RET-011' ? enabled : (policy.value?.shippingRefundPolicyEnabled ?? true),
      shippingRefundBlackFridayEnabled: rule.id === 'SHIP-REFUND-04' ? enabled : (policy.value?.shippingRefundBlackFridayEnabled ?? true),
      ruleConfiguration: updateLocalRuleConfiguration(rule.id, enabled),
    }
    emit('policy-updated', policy.value)
    return
  }
  const previous = policy.value
  try {
    updatingPolicy.value = true
    policyError.value = ''
    const updated = await setRuleConfiguration(fetch, apiBase, {
      sessionId: props.sessionId, ruleId: rule.id, enabled,
    })
    policy.value = updated
    emit('policy-updated', updated)
  } catch (reason) {
    policyError.value = reason instanceof Error ? reason.message : 'Rule configuration update failed.'
    try {
      policy.value = await getPolicy(fetch, apiBase, props.sessionId)
      emit('policy-updated', policy.value)
    } catch { policy.value = previous }
  } finally { updatingPolicy.value = false }
}
</script>

<template>
  <section class="border-y border-black/10 bg-white px-4 py-5 sm:rounded-2xl sm:border sm:p-6" aria-labelledby="rules-title">
    <div class="flex flex-wrap items-center justify-between gap-3">
      <div><h2 id="rules-title" class="text-xl font-semibold text-ink">Business Rules</h2><p class="text-xs text-ink/55">{{ businessRules.length }} definitions</p></div>
      <button type="button" class="text-xs font-semibold text-moss underline decoration-moss/40 underline-offset-4" @click="emit('open-simulator')">Back to simulator</button>
    </div>
    <p v-if="unknownRuleId" role="status" class="mt-3 rounded-xl border border-amber-300/60 bg-amber-50 px-3 py-2 text-xs text-amber-900">Rule {{ unknownRuleId }} is referenced in execution evidence but is not present in the current registry.</p>
    <p v-if="policyError" role="alert" class="mt-3 rounded-xl border border-coral/35 bg-coral/10 px-3 py-2 text-xs text-coral">{{ policyError }}</p>

    <section class="mt-5 border-y border-black/10" aria-label="Shipping refund rules">
        <BusinessRuleRow
          :rule="shippingRefundPolicy.parent"
          :configured-enabled="parentEnabled"
          :effective-enabled="parentEnabled"
          :configurable="true"
          :disabled="toggleDisabled(shippingRefundPolicy.parent)"
          :highlighted="rowTone(shippingRefundPolicy.parent.id)"
          display-description="First matching enabled rule wins."
          heading
          @toggle="toggleRule(shippingRefundPolicy.parent, $event)"
        />
        <div v-if="!parentEnabled" class="flex flex-wrap items-center justify-between gap-2 px-4 py-3 text-xs text-ink/65">
          <span>Child rules are inactive while shipping refund is disabled.</span>
        </div>
        <RuleEvaluationOrder
          :rules="shippingChildren"
          :configured-enabled="configuredEnabled"
          :configurable="configurable"
          :is-disabled="childToggleDisabled"
          :highlighted-rule-id="highlightedRuleId"
          @toggle="toggleRule"
        />
    </section>

    <section class="mt-9" aria-label="Business rules list">
      <BusinessRuleRow
        v-for="rule in ordinaryRules"
        :key="rule.id"
        :rule="rule"
        :configured-enabled="true"
        :effective-enabled="effectiveEnabled(rule)"
        :configurable="true"
        :disabled="true"
        :highlighted="rowTone(rule.id)"
      />
    </section>
    <p v-if="updatingPolicy" class="mt-3 text-xs text-ink/45">Saving configuration…</p>
    <p v-else-if="policyLocked" class="mt-3 text-xs text-ink/45">Configuration is locked while a request is processing.</p>
  </section>
</template>

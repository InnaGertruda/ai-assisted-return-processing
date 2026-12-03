<script setup>
import { ref } from 'vue'
import AiExecutionInspector from './features/ai-inspector/AiExecutionInspector.vue'
import BusinessRulesRegistry from './features/ai-inspector/BusinessRulesRegistry.vue'
import ReturnSimulator from './features/return-simulator/ReturnSimulator.vue'

/** @type {import('vue').Ref<Record<string, any> | undefined>} */
const execution = ref(undefined)
const activeView = ref('simulator')
/** @type {import('vue').Ref<{ ruleId: string, token: string } | undefined>} */
const ruleNavigationRequest = ref(undefined)
/** @type {import('vue').Ref<string>} */
const sessionId = ref('')
/** @type {import('vue').Ref<any>} */
const policy = ref(null)
const processing = ref(false)

/** @param {string | undefined} [ruleId] */
function openBusinessRules(ruleId) {
  activeView.value = 'business-rules'
  if (!ruleId) {
    ruleNavigationRequest.value = undefined
    return
  }
  ruleNavigationRequest.value = {
    ruleId,
    token: crypto.randomUUID(),
  }
}

function openSimulator() {
  activeView.value = 'simulator'
}

/** @param {string} value */
function onSessionReady(value) {
  sessionId.value = value
}

/** @param {any} snapshot */
function onPolicyUpdated(snapshot) {
  policy.value = snapshot
}
</script>

<template>
  <div class="min-h-screen">
    <header class="border-b border-black/5 bg-white/75 backdrop-blur">
      <div class="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-3 px-5 py-4 lg:px-8">
        <div>
          <h1 class="text-xl font-semibold tracking-[-0.03em] text-ink">ReturnFlow</h1>
          <p class="mt-0.5 text-sm text-ink/60">AI proposes. Business rules verify. Database commits.</p>
        </div>
        <p class="text-xs font-medium text-moss">Fictional orders · Recorded AI responses · No live model calls</p>
      </div>
    </header>

    <main id="main" class="mx-auto grid min-w-0 max-w-6xl gap-5 px-5 py-6 lg:px-8 lg:py-8">
      <nav aria-label="Primary view" class="flex flex-wrap gap-2 rounded-2xl border border-black/10 bg-white p-2">
        <button
          type="button"
          class="rounded-xl px-4 py-2 text-sm font-semibold"
          :class="activeView === 'simulator' ? 'bg-ink text-white' : 'text-ink/70 hover:bg-mist'"
          @click="openSimulator"
        >
          Simulator
        </button>
        <button
          type="button"
          class="rounded-xl px-4 py-2 text-sm font-semibold"
          :class="activeView === 'business-rules' ? 'bg-ink text-white' : 'text-ink/70 hover:bg-mist'"
          @click="openBusinessRules()"
        >
          Business Rules
        </button>
      </nav>

      <section v-show="activeView === 'simulator'" class="grid min-w-0 gap-5">
        <AiExecutionInspector v-if="execution" :execution="execution" @open-rule="openBusinessRules" />
        <ReturnSimulator
          :has-execution="Boolean(execution)"
          :shared-policy="policy"
          @execution="execution = $event"
          @session-ready="onSessionReady"
          @policy-updated="onPolicyUpdated"
          @processing-change="processing = $event"
        />
      </section>

      <section v-show="activeView === 'business-rules'" class="min-w-0">
        <BusinessRulesRegistry
          :navigation-request="ruleNavigationRequest"
          :session-id="sessionId"
          :shared-policy="policy"
          :policy-locked="processing"
          @open-simulator="openSimulator"
          @policy-updated="onPolicyUpdated"
        />
      </section>
    </main>
  </div>
</template>

<script setup>
// @ts-nocheck
defineProps({
  rules: { type: Array, required: true },
  configuredEnabled: { type: Function, required: true },
  configurable: { type: Function, required: true },
  isDisabled: { type: Function, required: true },
  highlightedRuleId: { type: String, default: '' },
})
defineEmits(['toggle'])
</script>

<template>
  <div class="overflow-x-auto" tabindex="0" aria-label="Ordered shipping refund rules">
    <table class="w-full min-w-[42rem] table-fixed border-collapse text-left text-sm">
      <thead class="border-b border-black/10 text-[11px] font-semibold uppercase tracking-[0.08em] text-ink/55">
        <tr>
          <th scope="col" class="w-20 px-3 py-2 sm:px-4">Priority</th>
          <th scope="col" class="w-40 px-3 py-2">Rule</th>
          <th scope="col" class="px-3 py-2">Condition</th>
          <th scope="col" class="w-28 px-3 py-2">Outcome</th>
          <th scope="col" class="w-36 px-3 py-2">Configuration</th>
        </tr>
      </thead>
      <tbody>
        <tr
          v-for="rule in rules"
          :id="`business-rule-${rule.id}`"
          :key="rule.id"
          class="border-b border-black/5 align-top"
          :class="{ 'bg-limewash/45 ring-1 ring-inset ring-moss/35': highlightedRuleId === rule.id }"
        >
          <td class="px-3 py-3 text-sm font-semibold tabular-nums text-moss sm:px-4">{{ rule.priority }}</td>
          <td class="px-3 py-3 text-left">
            <p class="text-sm font-semibold leading-5 text-ink">{{ rule.title }}</p>
            <p class="mt-0.5 text-xs font-medium text-moss">{{ rule.id }}</p>
          </td>
          <td class="px-3 py-3 text-sm leading-6 text-ink/80">{{ rule.condition }}</td>
          <td class="px-3 py-3 text-sm font-semibold leading-6 text-ink/80">{{ rule.result }}</td>
          <td class="px-3 py-3">
            <label v-if="configurable(rule)" class="inline-flex items-center gap-2 text-sm font-semibold text-ink">
              <input
                type="checkbox"
                class="h-4 w-4 rounded border-black/25 text-moss focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss"
                :checked="configuredEnabled(rule)"
                :disabled="isDisabled(rule)"
                :aria-label="`${rule.id} enabled`"
                @change="$emit('toggle', rule, $event.target.checked)"
              >
            </label>
            <label v-else class="inline-flex items-center gap-2 text-sm font-semibold text-ink">
              <input
                type="checkbox"
                class="h-4 w-4 rounded border-black/25 text-moss focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss"
                :checked="true"
                :disabled="true"
                :aria-label="`${rule.id} enabled`"
              >
            </label>
          </td>
        </tr>
      </tbody>
      <tfoot>
        <tr class="border-t border-black/10">
          <th scope="row" colspan="3" class="px-3 py-3 text-left text-xs font-semibold text-ink/60">Default outcome</th>
          <td colspan="2" class="px-3 py-3 text-left font-semibold text-ink">No shipping refund</td>
        </tr>
      </tfoot>
    </table>
  </div>
</template>

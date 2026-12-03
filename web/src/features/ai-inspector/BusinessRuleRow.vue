<script setup>
// @ts-nocheck

defineProps({
  rule: { type: Object, required: true },
  configuredEnabled: { type: Boolean, default: true },
  effectiveEnabled: { type: Boolean, default: true },
  configurable: { type: Boolean, default: false },
  disabled: { type: Boolean, default: false },
  highlighted: { type: Boolean, default: false },
  heading: { type: Boolean, default: false },
  displayDescription: { type: String, default: '' },
})
const emit = defineEmits(['toggle'])
</script>

<template>
  <article
    :id="`business-rule-${rule.id}`"
    class="border-b border-black/5 px-3 py-3 last:border-b-0 sm:px-4"
    :class="{ 'bg-limewash/45 ring-1 ring-inset ring-moss/35': highlighted }"
  >
    <div
      class="grid items-start gap-2 sm:gap-5"
      :class="heading
        ? 'sm:grid-cols-[minmax(0,1fr)_auto]'
        : (configurable
            ? 'sm:grid-cols-[minmax(12rem,0.55fr)_minmax(0,1.2fr)_auto]'
            : 'sm:grid-cols-[minmax(12rem,0.65fr)_minmax(0,1.35fr)]')"
    >
      <div class="min-w-0">
        <h3 v-if="heading" class="text-lg font-semibold leading-6 text-ink">{{ rule.title }}</h3>
        <p v-else class="text-sm font-semibold leading-5 text-ink">{{ rule.title }}</p>
        <p class="mt-0.5 break-words text-xs font-medium text-moss">{{ rule.id }}</p>
        <p v-if="heading" class="mt-2 text-sm leading-6 text-ink/80">{{ displayDescription || rule.description }}</p>
      </div>
      <div v-if="!heading" class="min-w-0">
        <p class="text-sm leading-6 text-ink/80">{{ rule.description }}</p>
        <p v-if="rule.condition" class="mt-1 text-sm leading-6 text-ink/75">{{ rule.condition }}</p>
      </div>
      <div v-if="configurable" class="min-w-40 sm:self-center sm:justify-self-end sm:text-right">
        <label class="inline-flex items-center gap-2 text-sm font-semibold text-ink">
          <input
            type="checkbox"
            class="h-4 w-4 rounded border-black/25 text-moss focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-moss"
            :checked="configuredEnabled"
            :disabled="disabled"
            :aria-label="`${rule.id} enabled`"
            @change="emit('toggle', $event.target.checked)"
          >
        </label>
        <p v-if="configuredEnabled && !effectiveEnabled" class="mt-1 text-xs font-medium text-amber-800">Inactive while parent is disabled</p>
      </div>
    </div>
  </article>
</template>

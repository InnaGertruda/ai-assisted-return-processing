import assert from 'node:assert/strict'
import test from 'node:test'
import { readFileSync } from 'node:fs'
import { businessRules, resolveBusinessRule } from './businessRules.mjs'

const expectedRuleIds = [
  'BR-RET-001',
  'BR-RET-002',
  'BR-RET-003',
  'BR-RET-004',
  'BR-RET-005',
  'BR-RET-006',
  'BR-RET-007',
  'BR-RET-008',
  'BR-RET-010',
  'BR-RET-011',
  'BR-RET-012',
  'BR-AUD-001',
  'SHIP-REFUND-01',
  'SHIP-REFUND-04',
  'SHIP-REFUND-02',
  'SHIP-REFUND-03',
]

test('business rules registry preserves the complete authoritative catalog and original ids', () => {
  assert.equal(businessRules.length, expectedRuleIds.length)
  assert.deepEqual(businessRules.map((rule) => rule.id), expectedRuleIds)
})

test('business rules keep existing metadata for cross-component usage and documentation', () => {
  for (const rule of businessRules) {
    assert.ok(rule.id)
    assert.ok(rule.title)
    assert.ok(rule.description)
    assert.ok(rule.appliesAt)
    assert.ok(rule.capability)
    assert.ok(Array.isArray(rule.constraints))
    assert.ok(Array.isArray(rule.usedBy))
    assert.ok(rule.proof)
  }
})

test('unknown rule references remain explicit and are not invented', () => {
  assert.deepEqual(resolveBusinessRule('BR-RET-004'), {
    found: true,
    requestedId: 'BR-RET-004',
    rule: businessRules.find((rule) => rule.id === 'BR-RET-004'),
  })
  assert.deepEqual(resolveBusinessRule('BR-RET-999'), {
    found: false,
    requestedId: 'BR-RET-999',
    rule: null,
  })
})

test('app exposes simulator and business-rules navigation while keeping simulator mounted', () => {
  const app = readFileSync(new URL('../../App.vue', import.meta.url), 'utf8')
  assert.match(app, />\s*Simulator\s*</)
  assert.match(app, />\s*Business Rules\s*</)
  assert.match(app, /<section v-show="activeView === 'simulator'"/)
  assert.match(app, /<ReturnSimulator/)
  assert.match(app, /:has-execution="Boolean\(execution\)"/)
  assert.match(app, /:shared-policy="policy"/)
  assert.match(app, /@execution="execution = \$event"/)
  assert.match(app, /<section v-show="activeView === 'business-rules'"/)
})

test('visible financial policy evaluation can navigate to registry definitions', () => {
  const inspector = readFileSync(new URL('./AiExecutionInspector.vue', import.meta.url), 'utf8')
  assert.match(inspector, /defineEmits\(\['open-rule'\]\)/)
  assert.match(inspector, /@click="openRule\(child\.ruleId\)"/)
})

test('business-rules view is readable before execution and remains responsive', () => {
  const catalog = readFileSync(new URL('./businessRules.mjs', import.meta.url), 'utf8')
  const registry = readFileSync(new URL('./BusinessRulesRegistry.vue', import.meta.url), 'utf8')
  const row = readFileSync(new URL('./BusinessRuleRow.vue', import.meta.url), 'utf8')
  const order = readFileSync(new URL('./RuleEvaluationOrder.vue', import.meta.url), 'utf8')
  assert.match(registry, /\{\{ businessRules\.length \}\} definitions/)
  assert.doesNotMatch(registry, />Shipping Charge</)
  assert.equal((catalog.match(/First matching enabled rule wins\. Remaining rules are skipped\./g) ?? []).length, 1)
  assert.match(registry, /display-description="First matching enabled rule wins\."/)
  assert.doesNotMatch(registry, /Remaining rules are skipped/)
  assert.match(registry, /RuleEvaluationOrder/)
  assert.match(registry, /shippingRefundBlackFridayEnabled/)
  assert.equal((registry.match(/Child rules are inactive while shipping refund is disabled\./g) ?? []).length, 1)
  assert.match(registry, /v-if="!parentEnabled"/)
  assert.doesNotMatch(registry, /childrenExpanded/)
  assert.doesNotMatch(registry, /Inspect child definitions/)
  assert.doesNotMatch(registry, /Always-enforced rules/)
  assert.match(registry, /:configurable="true"/)
  assert.match(registry, /:disabled="true"/)
  assert.match(registry, /:is-disabled="childToggleDisabled"/)
  assert.match(registry, /class="mt-9"/)
  assert.doesNotMatch(row, /Always enforced/)
  assert.match(row, /displayDescription \|\| rule\.description/)
  assert.doesNotMatch(row, /Rule version/)
  assert.doesNotMatch(row, /Registry JSON/)
  assert.match(order, />Priority</)
  assert.match(order, /\{\{ rule\.priority \}\}/)
  assert.match(order, />Condition</)
  assert.match(order, />Outcome</)
  assert.match(order, />Configuration</)
  assert.match(order, /:checked="configuredEnabled\(rule\)"/)
  assert.match(order, /:disabled="isDisabled\(rule\)"/)
  assert.doesNotMatch(order, /parentEnabled && configuredEnabled/)
  assert.doesNotMatch(order, /Inactive while parent is disabled/)
  assert.match(order, /text-sm leading-6 text-ink\/80/)
  assert.match(order, /Default outcome/)
  assert.match(order, /No shipping refund/)
  assert.doesNotMatch(order, /if not matched/)
  assert.doesNotMatch(registry, /toggleBrRet011/)
})

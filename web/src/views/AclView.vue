<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { api } from '../api/client'
import type { AclInfo, AclRule } from '../api/types'
import { useToast } from '../composables/useToast'
import { t } from '../i18n'
import EmptyState from '../components/EmptyState.vue'
import Icon from '../components/Icon.vue'

const toast = useToast()

const empty: AclInfo = { defaultPolicy: 'deny', rules: [] }
const data = ref<AclInfo>({ ...empty })
const saved = ref<AclInfo>({ ...empty })
const loading = ref(true)
const saving = ref(false)
const error = ref<string | null>(null)

const dirty = computed(() => JSON.stringify(data.value) !== JSON.stringify(saved.value))

function clone(value: AclInfo): AclInfo {
  return JSON.parse(JSON.stringify(value)) as AclInfo
}

async function load(): Promise<void> {
  loading.value = true
  error.value = null

  try {
    data.value = await api.acl()
    saved.value = clone(data.value)
  } catch (cause) {
    error.value = cause instanceof Error ? cause.message : t('common.error')
  } finally {
    loading.value = false
  }
}

function addRule(): void {
  const rule: AclRule = { effect: 'allow', action: 'both', topic: '#' }
  data.value.rules.push(rule)
}

function removeRule(index: number): void {
  data.value.rules.splice(index, 1)
}

function moveRule(index: number, delta: number): void {
  const target = index + delta
  if (target < 0 || target >= data.value.rules.length) return
  const [rule] = data.value.rules.splice(index, 1)
  data.value.rules.splice(target, 0, rule)
}

async function save(): Promise<void> {
  if (saving.value) return

  const emptyTopic = data.value.rules.findIndex((rule) => rule.topic.trim().length === 0)
  if (emptyTopic >= 0) {
    toast.error(t('acl.invalidTopic', { index: emptyTopic + 1 }))
    return
  }

  saving.value = true

  try {
    data.value = await api.updateAcl(data.value)
    saved.value = clone(data.value)
    toast.success(t('acl.saved'))
  } catch (cause) {
    toast.error(cause instanceof Error ? cause.message : t('common.error'))
  } finally {
    saving.value = false
  }
}

onMounted(load)
</script>

<template>
  <div class="view">
    <header class="page-header">
      <div>
        <p class="eyebrow">{{ t('nav.system') }}</p>
        <h2>{{ t('acl.title') }}</h2>
        <p>{{ t('acl.subtitle') }}</p>
      </div>
      <div class="header-actions">
        <button class="button ghost" type="button" :disabled="loading" @click="load">
          <Icon name="refresh" :size="16" :class="{ spin: loading }" />
          {{ t('common.refresh') }}
        </button>
        <button class="button primary" type="button" :disabled="saving || !dirty" @click="save">
          <Icon name="check" :size="16" />
          {{ saving ? t('acl.saving') : t('acl.save') }}
        </button>
      </div>
    </header>

    <div v-if="error" class="alert error">
      <Icon name="alert" :size="17" />
      <span>{{ error }}</span>
    </div>

    <section class="panel acl-policy">
      <div>
        <h3>{{ t('acl.defaultPolicy') }}</h3>
        <p>{{ t('acl.defaultPolicyHint') }}</p>
      </div>
      <label class="field compact">
        <span>{{ t('acl.defaultPolicy') }}</span>
        <select v-model="data.defaultPolicy">
          <option value="deny">{{ t('acl.deny') }}</option>
          <option value="allow">{{ t('acl.allow') }}</option>
        </select>
      </label>
    </section>

    <div class="toolbar">
      <div>
        <strong>{{ t('acl.rules') }}</strong>
        <span class="toolbar-hint">
          {{ t('acl.ruleCount', { count: data.rules.length }) }} · {{ t('acl.firstMatch') }}
        </span>
      </div>
      <button class="button ghost" type="button" @click="addRule">
        <Icon name="plus" :size="16" />
        {{ t('acl.addRule') }}
      </button>
    </div>

    <div v-if="loading" class="inline-loading">{{ t('common.loading') }}…</div>

    <section v-else class="panel table-panel">
      <div class="table-scroll">
        <table class="data-table acl-table">
          <thead>
            <tr>
              <th class="numeric">{{ t('acl.order') }}</th>
              <th>{{ t('acl.effect') }}</th>
              <th>{{ t('acl.action') }}</th>
              <th>{{ t('acl.topic') }}</th>
              <th>{{ t('acl.username') }}</th>
              <th>{{ t('acl.clientId') }}</th>
              <th class="actions-column"></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(rule, index) in data.rules" :key="index">
              <td class="numeric muted">{{ index + 1 }}</td>
              <td>
                <select v-model="rule.effect" class="acl-input">
                  <option value="allow">{{ t('acl.allow') }}</option>
                  <option value="deny">{{ t('acl.deny') }}</option>
                </select>
              </td>
              <td>
                <select v-model="rule.action" class="acl-input">
                  <option value="both">{{ t('acl.both') }}</option>
                  <option value="publish">{{ t('acl.publish') }}</option>
                  <option value="subscribe">{{ t('acl.subscribe') }}</option>
                </select>
              </td>
              <td>
                <input
                  v-model="rule.topic"
                  class="acl-input mono"
                  spellcheck="false"
                  :placeholder="t('acl.topicHint')"
                />
              </td>
              <td>
                <input
                  v-model="rule.username"
                  class="acl-input mono"
                  spellcheck="false"
                  placeholder="*"
                />
              </td>
              <td>
                <input
                  v-model="rule.clientId"
                  class="acl-input mono"
                  spellcheck="false"
                  placeholder="*"
                />
              </td>
              <td class="actions-column acl-actions">
                <button
                  class="icon-button small move-up"
                  type="button"
                  :title="t('acl.moveUp')"
                  :disabled="index === 0"
                  @click="moveRule(index, -1)"
                >
                  <Icon name="chevronLeft" :size="15" />
                </button>
                <button
                  class="icon-button small move-down"
                  type="button"
                  :title="t('acl.moveDown')"
                  :disabled="index === data.rules.length - 1"
                  @click="moveRule(index, 1)"
                >
                  <Icon name="chevronRight" :size="15" />
                </button>
                <button
                  class="icon-button small danger-hover"
                  type="button"
                  :title="t('common.delete')"
                  @click="removeRule(index)"
                >
                  <Icon name="trash" :size="15" />
                </button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <EmptyState
        v-if="data.rules.length === 0"
        icon="shield"
        :title="t('acl.emptyTitle')"
        :hint="t('acl.emptyHint')"
      />
    </section>

    <p class="acl-note">
      <Icon name="info" :size="15" />
      {{ t('acl.note') }}
    </p>
  </div>
</template>

<style scoped>
.acl-policy {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 1.5rem;
  margin-bottom: 1rem;
}

.acl-policy h3 {
  margin: 0 0 0.35rem;
}

.acl-policy p {
  margin: 0;
  max-width: 52rem;
  color: var(--muted);
}

.acl-table {
  min-width: 58rem;
}

.acl-input {
  width: 100%;
  min-width: 7rem;
  padding: 0.45rem 0.55rem;
  border: 1px solid var(--border);
  border-radius: 0.45rem;
  background: var(--panel-raised);
  color: var(--text);
  font: inherit;
}

.acl-input:focus {
  outline: none;
  border-color: var(--accent);
}

.acl-actions {
  white-space: nowrap;
}

.move-up svg {
  transform: rotate(90deg);
}

.move-down svg {
  transform: rotate(-90deg);
}

.acl-note {
  display: flex;
  align-items: flex-start;
  gap: 0.5rem;
  margin-top: 1rem;
  color: var(--muted);
  font-size: 0.875rem;
}

@media (max-width: 720px) {
  .acl-policy {
    align-items: stretch;
    flex-direction: column;
  }
}
</style>

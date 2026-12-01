<script setup lang="ts">
import { storeToRefs } from 'pinia'
import { useDebuggerStore } from '../../stores/debugger'
import { t } from '../../i18n'
import Icon from '../Icon.vue'

const store = useDebuggerStore()
const {
  logs,
  visibleLogs,
  selected,
  filter,
  directionFilter,
  logEncoding,
  trace,
  paused,
} = storeToRefs(store)
const { displayPayload, clearLog, exportLog, copyLog, directionLabel } = store
</script>

<template>
  <section class="panel debug-log-panel">
    <header class="debug-log-header">
      <div>
        <h3>{{ t('debugger.log') }}</h3>
        <p>{{ visibleLogs.length }} / {{ logs.length }}</p>
      </div>
      <div class="debug-log-tools">
        <label class="checkbox-inline">
          <input v-model="trace" type="checkbox" />
          <span>{{ t('debugger.protocolTrace') }}</span>
        </label>
        <select v-model="logEncoding" class="mini-select">
          <option value="plain">{{ t('publish.plain') }}</option>
          <option value="base64">Base64</option>
          <option value="hex">Hex</option>
        </select>
        <button class="icon-button small" type="button" :title="t('debugger.copy')" @click="copyLog">
          <Icon name="copy" :size="14" />
        </button>
        <button class="icon-button small" type="button" :title="t('debugger.export')" @click="exportLog">
          <Icon name="arrowRight" :size="14" />
        </button>
        <button class="icon-button small" type="button" :title="t('debugger.clear')" @click="clearLog">
          <Icon name="trash" :size="14" />
        </button>
      </div>
    </header>

    <div class="debug-log-filter">
      <div class="search-field">
        <Icon name="search" :size="15" />
        <input v-model="filter" type="search" :placeholder="t('debugger.filterMessages')" />
      </div>
      <select v-model="directionFilter" class="mini-select">
        <option value="all">{{ t('common.all') }}</option>
        <option value="in">{{ t('debugger.inbound') }}</option>
        <option value="out">{{ t('debugger.outbound') }}</option>
        <option value="system">{{ t('debugger.system') }}</option>
      </select>
      <button class="pill-button" type="button" @click="paused = !paused">
        {{ paused ? t('debugger.resume') : t('debugger.pause') }}
      </button>
    </div>

    <div v-if="visibleLogs.length" class="debug-log-list">
      <template v-for="entry in visibleLogs" :key="entry.id">
        <button
          class="debug-log-row"
          :data-direction="entry.direction"
          type="button"
          @click="selected = selected?.id === entry.id ? null : entry"
        >
          <span class="log-time">{{ entry.at }}</span>
          <span class="log-direction">{{ directionLabel(entry.direction) }}</span>
          <span class="log-title">
            <strong class="mono">{{ entry.title }}</strong>
            <small v-if="entry.qos !== undefined">QoS {{ entry.qos }}<span v-if="entry.retain"> · retain</span></small>
          </span>
          <span class="log-size">{{ entry.payload ? `${entry.payload.length} B` : '' }}</span>
        </button>
        <div v-if="selected?.id === entry.id" class="debug-log-detail">
          <header>
            <strong class="mono">{{ entry.title }}</strong>
            <button class="icon-button small" type="button" @click="selected = null">
              <Icon name="close" :size="14" />
            </button>
          </header>
          <pre v-if="entry.payload">{{ displayPayload(entry) }}</pre>
          <pre v-if="entry.detail">{{ entry.detail }}</pre>
        </div>
      </template>
    </div>
    <p v-else class="debug-empty muted">{{ t('debugger.emptyLog') }}</p>
  </section>
</template>

<script setup lang="ts">
import { storeToRefs } from 'pinia'
import { useDebuggerStore } from '../../stores/debugger'
import { t } from '../../i18n'
import Icon from '../Icon.vue'

const store = useDebuggerStore()
const { connection, status, connected } = storeToRefs(store)
const { connect, disconnect } = store
</script>

<template>
  <section class="panel">
    <header class="panel-header">
      <div>
        <h3>{{ t('debugger.connection') }}</h3>
        <p>{{ t('debugger.wsHint') }}</p>
      </div>
      <span class="debug-status" :data-state="status">{{ t(`debugger.state.${status}`) }}</span>
    </header>

    <form class="debug-form" @submit.prevent="connect">
      <label class="field">
        <span>{{ t('debugger.url') }}</span>
        <input v-model="connection.url" spellcheck="false" placeholder="ws://localhost:8080/mqtt" />
      </label>

      <div class="form-row compact-row">
        <label class="field">
          <span>{{ t('debugger.clientId') }}</span>
          <input v-model="connection.clientId" spellcheck="false" />
        </label>
        <label class="field">
          <span>{{ t('debugger.protocol') }}</span>
          <select v-model.number="connection.protocolVersion">
            <option :value="5">MQTT 5.0</option>
            <option :value="4">MQTT 3.1.1</option>
          </select>
        </label>
      </div>

      <div class="form-row compact-row">
        <label class="field">
          <span>{{ t('debugger.keepalive') }}</span>
          <input v-model.number="connection.keepalive" type="number" min="0" max="65535" />
        </label>
        <label class="checkbox-inline">
          <input v-model="connection.clean" type="checkbox" />
          <span>{{ t('debugger.cleanStart') }}</span>
        </label>
      </div>

      <div class="form-row compact-row">
        <label class="field">
          <span>{{ t('debugger.username') }}</span>
          <input v-model="connection.username" autocomplete="username" />
        </label>
        <label class="field">
          <span>{{ t('debugger.password') }}</span>
          <input v-model="connection.password" type="password" autocomplete="current-password" />
        </label>
      </div>

      <details class="debug-details">
        <summary>{{ t('debugger.advanced') }}</summary>
        <div class="details-body">
          <div class="form-row compact-row">
            <label class="field">
              <span>{{ t('debugger.sessionExpiry') }}</span>
              <input v-model.number="connection.sessionExpiry" type="number" min="0" />
            </label>
            <label class="field">
              <span>{{ t('debugger.receiveMaximum') }}</span>
              <input v-model.number="connection.receiveMaximum" type="number" min="1" max="65535" />
            </label>
          </div>
          <div class="form-row compact-row">
            <label class="field">
              <span>{{ t('debugger.maxPacketSize') }}</span>
              <input v-model.number="connection.maximumPacketSize" type="number" min="1" />
            </label>
            <label class="field">
              <span>{{ t('debugger.topicAliasMaximum') }}</span>
              <input v-model.number="connection.topicAliasMaximum" type="number" min="0" max="65535" />
            </label>
          </div>
          <label class="checkbox-inline">
            <input v-model="connection.requestResponseInformation" type="checkbox" />
            <span>{{ t('debugger.requestResponseInfo') }}</span>
          </label>
          <label class="checkbox-inline">
            <input v-model="connection.requestProblemInformation" type="checkbox" />
            <span>{{ t('debugger.requestProblemInfo') }}</span>
          </label>

          <p class="details-label">{{ t('debugger.will') }}</p>
          <label class="field">
            <span>{{ t('debugger.willTopic') }}</span>
            <input v-model="connection.willTopic" spellcheck="false" />
          </label>
          <div class="form-row compact-row">
            <label class="field">
              <span>{{ t('debugger.willPayload') }}</span>
              <input v-model="connection.willPayload" />
            </label>
            <label class="field">
              <span>{{ t('publish.qos') }}</span>
              <select v-model.number="connection.willQos">
                <option :value="0">QoS 0</option>
                <option :value="1">QoS 1</option>
                <option :value="2">QoS 2</option>
              </select>
            </label>
          </div>
          <div class="form-row compact-row">
            <label class="field">
              <span>{{ t('debugger.willDelay') }}</span>
              <input v-model.number="connection.willDelay" type="number" min="0" />
            </label>
            <label class="checkbox-inline">
              <input v-model="connection.willRetain" type="checkbox" />
              <span>{{ t('publish.retain') }}</span>
            </label>
          </div>
        </div>
      </details>

      <div class="debug-actions">
        <button v-if="!connected" class="button primary" type="submit">
          <Icon name="wifi" :size="16" />
          {{ t('debugger.connect') }}
        </button>
        <button v-else class="button danger" type="button" @click="disconnect">
          <Icon name="close" :size="16" />
          {{ t('debugger.disconnect') }}
        </button>
        <span class="debug-tip">{{ t('debugger.secureHint') }}</span>
      </div>
    </form>
  </section>
</template>

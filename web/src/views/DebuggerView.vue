<script setup lang="ts">
import { storeToRefs } from 'pinia'
import { useDebuggerStore } from '../stores/debugger'
import { t } from '../i18n'
import Icon from '../components/Icon.vue'
import DebuggerConnectionPanel from '../components/debugger/DebuggerConnectionPanel.vue'
import DebuggerSubscriptionPanel from '../components/debugger/DebuggerSubscriptionPanel.vue'
import DebuggerPublishPanel from '../components/debugger/DebuggerPublishPanel.vue'
import DebuggerLogPanel from '../components/debugger/DebuggerLogPanel.vue'

const debuggerStore = useDebuggerStore()
const {
  status,
  messagesIn,
  messagesOut,
  packetsIn,
  packetsOut,
  uptime,
  subscriptions,
  connected,
} = storeToRefs(debuggerStore)
const { ping } = debuggerStore
</script>

<template>
  <div class="view">
    <header class="page-header">
      <div>
        <p class="eyebrow">{{ t('nav.messaging') }}</p>
        <h2>{{ t('debugger.title') }}</h2>
        <p>{{ t('debugger.subtitle') }}</p>
      </div>
      <div class="header-actions">
        <span class="debug-status" :data-state="status">
          <span class="status-dot" :class="status"></span>
          {{ t(`debugger.state.${status}`) }}
        </span>
        <button class="button ghost" type="button" :disabled="!connected" @click="ping">
          <Icon name="activity" :size="15" />
          PING
        </button>
      </div>
    </header>

    <div class="debugger-stats">
      <div><span>{{ t('debugger.messagesIn') }}</span><strong>{{ messagesIn }}</strong></div>
      <div><span>{{ t('debugger.messagesOut') }}</span><strong>{{ messagesOut }}</strong></div>
      <div><span>{{ t('debugger.packets') }}</span><strong>{{ packetsIn }} / {{ packetsOut }}</strong></div>
      <div><span>{{ t('debugger.uptime') }}</span><strong>{{ uptime }}</strong></div>
      <div><span>{{ t('debugger.subscriptions') }}</span><strong>{{ subscriptions.length }}</strong></div>
    </div>

    <div class="debugger-layout">
      <div class="debugger-side">
        <DebuggerConnectionPanel />
        <DebuggerSubscriptionPanel />
      </div>

      <div class="debugger-main">
        <DebuggerPublishPanel />
        <DebuggerLogPanel />
      </div>
    </div>
  </div>
</template>

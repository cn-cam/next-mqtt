<script setup lang="ts">
import { storeToRefs } from 'pinia'
import { useDebuggerStore } from '../../stores/debugger'
import { t } from '../../i18n'
import Icon from '../Icon.vue'

const store = useDebuggerStore()
const { subscribeForm, subscriptions, connected } = storeToRefs(store)
const { addSubscription, removeSubscription } = store
</script>

<template>
  <section class="panel">
    <header class="panel-header">
      <div>
        <h3>{{ t('debugger.subscriptions') }}</h3>
        <p>{{ t('debugger.subHint') }}</p>
      </div>
      <span class="tag">{{ subscriptions.length }}</span>
    </header>

    <div class="debug-form">
      <label class="field">
        <span>{{ t('debugger.filter') }}</span>
        <input v-model="subscribeForm.filter" spellcheck="false" placeholder="sensors/#" />
      </label>
      <div class="form-row compact-row">
        <label class="field">
          <span>{{ t('debugger.qos') }}</span>
          <select v-model.number="subscribeForm.qos">
            <option :value="0">QoS 0</option>
            <option :value="1">QoS 1</option>
            <option :value="2">QoS 2</option>
          </select>
        </label>
        <label class="field">
          <span>{{ t('debugger.retainHandling') }}</span>
          <select v-model.number="subscribeForm.retainHandling">
            <option :value="0">0</option>
            <option :value="1">1</option>
            <option :value="2">2</option>
          </select>
        </label>
      </div>
      <div class="form-row compact-row">
        <label class="field">
          <span>{{ t('debugger.subscriptionId') }}</span>
          <input v-model.number="subscribeForm.identifier" type="number" min="1" />
        </label>
        <label class="checkbox-inline">
          <input v-model="subscribeForm.noLocal" type="checkbox" />
          <span>noLocal</span>
        </label>
        <label class="checkbox-inline">
          <input v-model="subscribeForm.retainAsPublished" type="checkbox" />
          <span>RAP</span>
        </label>
      </div>
      <button class="button" type="button" :disabled="!connected" @click="addSubscription">
        <Icon name="plus" :size="16" />
        {{ t('debugger.subscribe') }}
      </button>

      <ul v-if="subscriptions.length" class="debug-subscriptions">
        <li v-for="subscription in subscriptions" :key="subscription.filter">
          <div>
            <span class="mono">{{ subscription.filter }}</span>
            <small>QoS {{ subscription.qos }}<span v-if="subscription.noLocal"> · noLocal</span><span v-if="subscription.retainAsPublished"> · RAP</span></small>
          </div>
          <button class="icon-button small danger-hover" type="button" @click="removeSubscription(subscription)">
            <Icon name="trash" :size="14" />
          </button>
        </li>
      </ul>
      <p v-else class="muted debug-empty">{{ t('debugger.noSubscriptions') }}</p>
    </div>
  </section>
</template>

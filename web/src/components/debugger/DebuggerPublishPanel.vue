<script setup lang="ts">
import { storeToRefs } from 'pinia'
import { useDebuggerStore } from '../../stores/debugger'
import { t } from '../../i18n'
import Icon from '../Icon.vue'

const store = useDebuggerStore()
const { connection, publishForm, publishHistory, canPublish } = storeToRefs(store)
const { publish } = store
</script>

<template>
  <section class="panel">
    <header class="panel-header">
      <div>
        <h3>{{ t('debugger.publish') }}</h3>
        <p>{{ t('debugger.publishHint') }}</p>
      </div>
      <button class="button primary small" type="button" :disabled="!canPublish" @click="publish">
        <Icon name="publish" :size="15" />
        {{ t('debugger.publishMessage') }}
      </button>
    </header>

    <div class="debug-form">
      <div class="form-row compact-row">
        <label class="field">
          <span>{{ t('debugger.topic') }}</span>
          <input v-model="publishForm.topic" spellcheck="false" list="publish-history" />
          <datalist id="publish-history">
            <option v-for="topic in publishHistory" :key="topic" :value="topic" />
          </datalist>
        </label>
        <label class="field">
          <span>{{ t('debugger.encoding') }}</span>
          <select v-model="publishForm.encoding">
            <option value="plain">{{ t('publish.plain') }}</option>
            <option value="base64">Base64</option>
            <option value="hex">Hex</option>
          </select>
        </label>
      </div>

      <label class="field">
        <span>{{ t('debugger.payload') }}</span>
        <textarea v-model="publishForm.payload" rows="7" spellcheck="false"></textarea>
      </label>

      <div class="form-row compact-row">
        <label class="field">
          <span>{{ t('debugger.qos') }}</span>
          <select v-model.number="publishForm.qos">
            <option :value="0">QoS 0</option>
            <option :value="1">QoS 1</option>
            <option :value="2">QoS 2</option>
          </select>
        </label>
        <label class="checkbox-inline">
          <input v-model="publishForm.retain" type="checkbox" />
          <span>{{ t('publish.retain') }}</span>
        </label>
      </div>

      <details v-if="connection.protocolVersion === 5" class="debug-details" open>
        <summary>{{ t('debugger.properties') }}</summary>
        <div class="details-body">
          <div class="form-row compact-row">
            <label class="field">
              <span>{{ t('debugger.contentType') }}</span>
              <input v-model="publishForm.contentType" placeholder="application/json" />
            </label>
            <label class="field">
              <span>{{ t('debugger.responseTopic') }}</span>
              <input v-model="publishForm.responseTopic" />
            </label>
          </div>
          <div class="form-row compact-row">
            <label class="field">
              <span>{{ t('debugger.correlationData') }}</span>
              <input v-model="publishForm.correlationData" />
            </label>
            <label class="field">
              <span>{{ t('debugger.messageExpiry') }}</span>
              <input v-model.number="publishForm.messageExpiry" type="number" min="1" />
            </label>
          </div>
          <div class="form-row compact-row">
            <label class="field">
              <span>{{ t('debugger.userKey') }}</span>
              <input v-model="publishForm.userKey" />
            </label>
            <label class="field">
              <span>{{ t('debugger.userValue') }}</span>
              <input v-model="publishForm.userValue" />
            </label>
          </div>
        </div>
      </details>
    </div>
  </section>
</template>

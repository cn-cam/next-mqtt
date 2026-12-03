<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { api } from '../api/client'
import type { UserInfo } from '../api/types'
import { useToast } from '../composables/useToast'
import { t } from '../i18n'
import { formatDate } from '../utils/format'
import ConfirmDialog from '../components/ConfirmDialog.vue'
import EmptyState from '../components/EmptyState.vue'
import Icon from '../components/Icon.vue'

const toast = useToast()

const users = ref<UserInfo[]>([])
const loading = ref(true)
const refreshing = ref(false)
const error = ref<string | null>(null)
const saving = ref(false)
const formOpen = ref(false)
const editingUsername = ref<string | null>(null)
const deleteTarget = ref<UserInfo | null>(null)

const form = ref({
  username: '',
  password: '',
  roles: '',
  isSuperuser: false,
  enabled: true,
})

const isEditing = computed(() => editingUsername.value !== null)
const deleteOpen = computed(() => deleteTarget.value !== null)

async function load(refresh = false): Promise<void> {
  if (refresh) {
    refreshing.value = true
  } else {
    loading.value = true
  }

  error.value = null

  try {
    users.value = await api.users()
  } catch (cause) {
    error.value = cause instanceof Error ? cause.message : t('common.error')
  } finally {
    loading.value = false
    refreshing.value = false
  }
}

function resetForm(): void {
  editingUsername.value = null
  form.value = {
    username: '',
    password: '',
    roles: '',
    isSuperuser: false,
    enabled: true,
  }
}

function openCreate(): void {
  resetForm()
  formOpen.value = true
}

function openEdit(user: UserInfo): void {
  editingUsername.value = user.username
  form.value = {
    username: user.username,
    password: '',
    roles: user.roles.join(', '),
    isSuperuser: user.isSuperuser,
    enabled: user.enabled,
  }
  formOpen.value = true
}

function closeForm(): void {
  if (saving.value) return
  formOpen.value = false
  resetForm()
}

async function submit(): Promise<void> {
  const username = form.value.username.trim()
  const password = form.value.password
  const roles = form.value.roles
    .split(',')
    .map((role) => role.trim())
    .filter(Boolean)

  if (!username || (!isEditing.value && password.length < 8) || (password && password.length < 8)) {
    toast.error(t('users.invalid'))
    return
  }

  saving.value = true

  try {
    if (editingUsername.value) {
      await api.updateUser(editingUsername.value, {
        password: password || undefined,
        roles,
        isSuperuser: form.value.isSuperuser,
        enabled: form.value.enabled,
      })
      toast.success(t('users.updatedToast'))
    } else {
      await api.createUser({
        username,
        password,
        roles,
        isSuperuser: form.value.isSuperuser,
        enabled: form.value.enabled,
      })
      toast.success(t('users.created'))
    }

    formOpen.value = false
    resetForm()
    await load(true)
  } catch (cause) {
    toast.error(cause instanceof Error ? cause.message : t('common.error'))
  } finally {
    saving.value = false
  }
}

async function confirmDelete(): Promise<void> {
  const target = deleteTarget.value
  deleteTarget.value = null

  if (!target) return

  try {
    await api.deleteUser(target.username)
    toast.success(t('users.deleted'))
    await load(true)
  } catch (cause) {
    toast.error(cause instanceof Error ? cause.message : t('common.error'))
  }
}

onMounted(() => load())
</script>

<template>
  <div class="view">
    <header class="page-header">
      <div>
        <p class="eyebrow">{{ t('nav.system') }}</p>
        <h2>{{ t('users.title') }}</h2>
        <p>{{ t('users.subtitle') }}</p>
      </div>
      <div class="header-actions">
        <button class="button primary" type="button" @click="openCreate">
          <Icon name="plus" :size="16" />
          {{ t('users.new') }}
        </button>
        <button class="button ghost" type="button" :disabled="refreshing" @click="load(true)">
          <Icon name="refresh" :size="16" :class="{ spin: refreshing }" />
          {{ t('common.refresh') }}
        </button>
      </div>
    </header>

    <div v-if="error" class="alert error">
      <Icon name="alert" :size="17" />
      <span>{{ error }}</span>
    </div>

    <section v-if="formOpen" class="panel form-panel">
      <header class="panel-header">
        <div>
          <h3>{{ isEditing ? t('users.edit') : t('users.new') }}</h3>
          <p>{{ t('users.passwordHint') }}</p>
        </div>
        <button class="icon-button small" type="button" :title="t('common.close')" @click="closeForm">
          <Icon name="close" :size="15" />
        </button>
      </header>

      <form class="publish-form" @submit.prevent="submit">
        <div class="form-row">
          <label class="field">
            <span>{{ t('users.username') }}</span>
            <input v-model="form.username" :disabled="isEditing" spellcheck="false" autocomplete="off" />
          </label>

          <label class="field">
            <span>{{ t('users.password') }}</span>
            <input
              v-model="form.password"
              type="password"
              autocomplete="new-password"
              :placeholder="isEditing ? t('users.passwordHint') : ''"
            />
          </label>
        </div>

        <label class="field">
          <span>{{ t('users.roles') }}</span>
          <input v-model="form.roles" spellcheck="false" :placeholder="t('users.rolesHint')" />
          <small class="field-meta">{{ t('users.rolesHint') }}</small>
        </label>

        <label class="switch-row">
          <input v-model="form.isSuperuser" type="checkbox" />
          <span class="switch"></span>
          <span class="switch-copy">
            <strong>{{ t('users.superuser') }}</strong>
            <small>{{ t('users.superuserHint') }}</small>
          </span>
        </label>

        <label class="switch-row">
          <input v-model="form.enabled" type="checkbox" />
          <span class="switch"></span>
          <span class="switch-copy">
            <strong>{{ t('users.enabled') }}</strong>
            <small>{{ t('users.enabledHint') }}</small>
          </span>
        </label>

        <div class="form-actions">
          <button class="button ghost" type="button" :disabled="saving" @click="closeForm">
            {{ t('common.cancel') }}
          </button>
          <button class="button primary" type="submit" :disabled="saving">
            <Icon name="check" :size="17" />
            {{ saving ? t('users.saving') : t('users.save') }}
          </button>
        </div>
      </form>
    </section>

    <div v-if="loading" class="inline-loading">{{ t('common.loading') }}…</div>

    <section v-else class="panel table-panel">
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>{{ t('users.username') }}</th>
              <th>{{ t('users.roles') }}</th>
              <th>{{ t('users.status') }}</th>
              <th>{{ t('users.updated') }}</th>
              <th class="actions-column"></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="user in users" :key="user.username">
              <td class="mono strong">
                {{ user.username }}
                <span v-if="user.isSuperuser" class="tag amber">{{ t('users.superuser') }}</span>
              </td>
              <td>
                <template v-if="user.roles.length === 0">
                  <span class="muted">{{ t('users.noRoles') }}</span>
                </template>
                <template v-else>
                  <span v-for="role in user.roles" :key="role" class="tag">{{ role }}</span>
                </template>
              </td>
              <td>
                <span class="tag" :class="user.enabled ? 'green' : ''">
                  {{ user.enabled ? t('users.enabled') : t('users.disabled') }}
                </span>
              </td>
              <td class="muted">{{ formatDate(user.updatedAt) }}</td>
              <td class="actions-column">
                <button
                  class="icon-button small"
                  type="button"
                  :title="t('users.edit')"
                  @click="openEdit(user)"
                >
                  <Icon name="settings" :size="15" />
                </button>
                <button
                  class="icon-button small danger-hover"
                  type="button"
                  :title="t('users.delete')"
                  @click="deleteTarget = user"
                >
                  <Icon name="trash" :size="15" />
                </button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <EmptyState
        v-if="users.length === 0"
        icon="key"
        :title="t('users.emptyTitle')"
        :hint="t('users.emptyHint')"
      />
    </section>

    <ConfirmDialog
      :open="deleteOpen"
      :title="t('users.deleteTitle')"
      :message="t('users.deleteHint')"
      :confirm-label="t('common.delete')"
      @confirm="confirmDelete"
      @cancel="deleteTarget = null"
    />
  </div>
</template>

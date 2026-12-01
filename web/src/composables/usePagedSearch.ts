import { ref, watch } from 'vue'
import type { Paged } from '../api/types'
import { useAutoRefresh } from './useAutoRefresh'

/** Query shape shared by the paged management endpoints. */
export interface PagedQuery {
  search?: string
  page?: number
  pageSize?: number
}

/**
 * Keeps page, debounced search and the last page of a resource in sync.
 * The loader is called immediately, on an interval and after page/search edits.
 */
export function usePagedSearch<T>(
  fetcher: (query: PagedQuery) => Promise<Paged<T>>,
  pageSize: number,
  intervalMs = 5000,
) {
  const page = ref(1)
  const search = ref('')
  const appliedSearch = ref('')
  const data = ref<Paged<T>>({ items: [], total: 0, page: 1, pageSize })
  let debounce: number | undefined

  async function load(): Promise<void> {
    data.value = await fetcher({
      search: appliedSearch.value,
      page: page.value,
      pageSize,
    })
  }

  const { refresh, refreshing, lastUpdated, error } = useAutoRefresh(load, intervalMs)

  watch(page, () => void refresh())

  function onSearchInput(): void {
    window.clearTimeout(debounce)
    debounce = window.setTimeout(() => {
      appliedSearch.value = search.value
      page.value = 1
      void refresh()
    }, 250)
  }

  function clearSearch(): void {
    search.value = ''
    appliedSearch.value = ''
    page.value = 1
    void refresh()
  }

  return {
    page,
    pageSize,
    search,
    appliedSearch,
    data,
    refresh,
    refreshing,
    lastUpdated,
    error,
    onSearchInput,
    clearSearch,
  }
}

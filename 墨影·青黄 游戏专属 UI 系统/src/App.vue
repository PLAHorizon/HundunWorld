<script setup>
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  ArrowLeft,
  ArrowRight,
  ArrowUpRight,
  Check,
  ChevronLeft,
  ChevronRight,
  ExternalLink,
  GalleryHorizontalEnd,
  Grid2X2,
  ListFilter,
  Maximize2,
  Menu,
  Minimize2,
  RotateCcw,
  Search,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-vue-next'
import { getPageIndex, groups, pages } from './pages'

const query = ref('')
const activeGroup = ref('all')
const selectedId = ref(pages[0].id)
const viewMode = ref('viewer')
const zoom = ref(100)
const sidebarOpen = ref(false)
const isFullscreen = ref(false)
const searchInput = ref(null)
const previewShell = ref(null)
const previewStage = ref(null)
const imageLoading = ref(true)

const currentPage = computed(() => pages[getPageIndex(selectedId.value)] || pages[0])
const currentGroup = computed(() => groups.find((group) => group.id === currentPage.value.group))
const normalizedQuery = computed(() => query.value.trim().toLocaleLowerCase('zh-CN'))

const filteredPages = computed(() => pages.filter((page) => {
  const inGroup = activeGroup.value === 'all' || page.group === activeGroup.value
  const haystack = `${page.id} ${page.title} ${page.fileName}`.toLocaleLowerCase('zh-CN')
  return inGroup && (!normalizedQuery.value || haystack.includes(normalizedQuery.value))
}))

const currentPosition = computed(() => filteredPages.value.findIndex((page) => page.id === currentPage.value.id))
const hasPrevious = computed(() => currentPosition.value > 0 || (currentPosition.value === -1 && filteredPages.value.length > 0))
const hasNext = computed(() => currentPosition.value >= 0 && currentPosition.value < filteredPages.value.length - 1)
const resultLabel = computed(() => normalizedQuery.value || activeGroup.value !== 'all'
  ? `筛选结果 · ${filteredPages.value.length}`
  : `全部界面 · ${pages.length}`)

function groupCount(groupId) {
  return pages.filter((page) => page.group === groupId).length
}

function writeHash() {
  const hash = `#page=${encodeURIComponent(selectedId.value)}`
  if (location.hash !== hash) history.replaceState(null, '', hash)
}

function readHash() {
  const match = location.hash.match(/^#page=(.+)$/)
  if (!match) return false
  const id = decodeURIComponent(match[1])
  if (getPageIndex(id) < 0) return false
  selectedId.value = id
  return true
}

function selectPage(page) {
  selectedId.value = page.id
  zoom.value = 100
  imageLoading.value = true
  sidebarOpen.value = false
  writeHash()
  if (viewMode.value === 'viewer') nextTick(() => previewStage.value?.scrollTo({ top: 0, left: 0 }))
}

function selectGroup(groupId) {
  activeGroup.value = groupId
  const firstPage = filteredPages.value[0]
  if (firstPage) selectPage(firstPage)
}

function navigate(direction) {
  const index = currentPosition.value
  let nextIndex
  if (index < 0) nextIndex = direction > 0 ? 0 : filteredPages.value.length - 1
  else nextIndex = index + direction
  const page = filteredPages.value[nextIndex]
  if (page) selectPage(page)
}

function setZoom(value) {
  zoom.value = Math.min(250, Math.max(50, value))
}

function toggleView(mode) {
  viewMode.value = mode
  if (mode === 'viewer') nextTick(() => previewStage.value?.scrollTo({ top: 0, left: 0 }))
}

async function toggleFullscreen() {
  if (!document.fullscreenElement) await previewShell.value?.requestFullscreen?.()
  else await document.exitFullscreen?.()
}

function onFullscreenChange() {
  isFullscreen.value = Boolean(document.fullscreenElement)
}

function onKeydown(event) {
  const tag = document.activeElement?.tagName
  if (tag === 'INPUT' || tag === 'TEXTAREA' || event.metaKey || event.ctrlKey || event.altKey) return
  if (event.key === 'ArrowLeft') navigate(-1)
  if (event.key === 'ArrowRight') navigate(1)
  if (event.key === '/') {
    event.preventDefault()
    searchInput.value?.focus()
  }
  if (event.key.toLowerCase() === 'g') toggleView(viewMode.value === 'viewer' ? 'grid' : 'viewer')
  if (event.key === 'Escape') sidebarOpen.value = false
}

function onHashChange() {
  readHash()
}

watch([query, activeGroup], () => {
  if (filteredPages.value.length && currentPosition.value < 0) selectPage(filteredPages.value[0])
})

watch(selectedId, () => {
  imageLoading.value = true
})

onMounted(() => {
  readHash()
  writeHash()
  window.addEventListener('keydown', onKeydown)
  window.addEventListener('hashchange', onHashChange)
  document.addEventListener('fullscreenchange', onFullscreenChange)
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKeydown)
  window.removeEventListener('hashchange', onHashChange)
  document.removeEventListener('fullscreenchange', onFullscreenChange)
})
</script>

<template>
  <div class="app-shell">
    <div v-if="sidebarOpen" class="sidebar-scrim" @click="sidebarOpen = false"></div>

    <aside class="sidebar" :class="{ 'is-open': sidebarOpen }">
      <div class="brand">
        <div class="brand-seal">墨</div>
        <div>
          <div class="brand-title">墨影 · 青黄</div>
          <div class="brand-subtitle">GAME UI ARCHIVE</div>
        </div>
        <button class="icon-button sidebar-close" aria-label="关闭导航" @click="sidebarOpen = false">
          <X :size="19" />
        </button>
      </div>

      <div class="sidebar-intro">
        <span class="eyebrow">界面志 / 2026</span>
        <p>以青为骨，黄绿为韵。<br />一览江湖中的每一处界面。</p>
        <div class="archive-stat"><strong>{{ pages.length }}</strong><span>份原创界面设计</span></div>
      </div>

      <nav class="group-nav" aria-label="界面分组">
        <button class="group-item" :class="{ active: activeGroup === 'all' }" @click="selectGroup('all')">
          <span class="group-icon"><GalleryHorizontalEnd :size="17" /></span>
          <span class="group-copy"><strong>全部界面</strong><small>COMPLETE ARCHIVE</small></span>
          <span class="group-count">{{ pages.length }}</span>
        </button>
        <div class="nav-divider"><span>设计目录</span></div>
        <button
          v-for="group in groups"
          :key="group.id"
          class="group-item"
          :class="{ active: activeGroup === group.id }"
          @click="selectGroup(group.id)"
        >
          <span class="group-index">{{ group.range.split(' ')[0] }}</span>
          <span class="group-copy"><strong>{{ group.name }}</strong><small>{{ group.range }}</small></span>
          <span class="group-count">{{ groupCount(group.id) }}</span>
        </button>
      </nav>

      <div class="sidebar-footer">
        <span class="status-dot"></span>
        <span>本地矢量原稿</span>
        <span class="footer-line"></span>
        <span>SVG</span>
      </div>
    </aside>

    <main class="main-panel">
      <header class="topbar">
        <div class="topbar-leading">
          <button class="icon-button menu-button" aria-label="打开导航" @click="sidebarOpen = true">
            <Menu :size="21" />
          </button>
          <div class="breadcrumb">
            <span>UI 界面志</span>
            <ChevronRight :size="14" />
            <strong>{{ activeGroup === 'all' ? '全部界面' : groups.find((group) => group.id === activeGroup)?.name }}</strong>
          </div>
        </div>

        <label class="search-box">
          <Search :size="17" />
          <input ref="searchInput" v-model="query" type="search" placeholder="搜索界面名称或编号…" aria-label="搜索界面" />
          <kbd>/</kbd>
        </label>

        <div class="view-switch" aria-label="浏览模式">
          <button :class="{ active: viewMode === 'viewer' }" @click="toggleView('viewer')">
            <GalleryHorizontalEnd :size="16" /><span>单页</span>
          </button>
          <button :class="{ active: viewMode === 'grid' }" @click="toggleView('grid')">
            <Grid2X2 :size="16" /><span>索引</span>
          </button>
        </div>
      </header>

      <section v-if="viewMode === 'viewer'" class="viewer-layout">
        <div class="viewer-heading">
          <div>
            <div class="heading-kicker">
              <span>{{ currentPage.code || 'DESIGN SYSTEM' }}</span>
              <i></i>
              <span>{{ currentGroup?.name }}</span>
            </div>
            <h1>{{ currentPage.title }}</h1>
            <p>{{ currentGroup?.description }}</p>
          </div>
          <div class="heading-actions">
            <a class="text-button" :href="currentPage.url" target="_blank" rel="noopener noreferrer">
              <ExternalLink :size="15" /><span>打开原图</span><ArrowUpRight :size="14" />
            </a>
          </div>
        </div>

        <div ref="previewShell" class="preview-shell" :class="{ fullscreen: isFullscreen }">
          <div class="preview-toolbar">
            <div class="page-position">
              <span class="position-current">{{ String(Math.max(currentPosition, 0) + 1).padStart(2, '0') }}</span>
              <span class="position-total">/ {{ String(filteredPages.length).padStart(2, '0') }}</span>
              <span class="toolbar-divider"></span>
              <span class="file-name">{{ currentPage.fileName }}</span>
            </div>
            <div class="preview-controls">
              <button class="icon-button" :disabled="!hasPrevious" aria-label="上一页" title="上一页（←）" @click="navigate(-1)">
                <ChevronLeft :size="18" />
              </button>
              <button class="icon-button" :disabled="!hasNext" aria-label="下一页" title="下一页（→）" @click="navigate(1)">
                <ChevronRight :size="18" />
              </button>
              <span class="toolbar-divider"></span>
              <button class="icon-button" aria-label="缩小" title="缩小" @click="setZoom(zoom - 25)"><ZoomOut :size="17" /></button>
              <button class="zoom-value" title="恢复适应画布" @click="setZoom(100)">{{ zoom }}%</button>
              <button class="icon-button" aria-label="放大" title="放大" @click="setZoom(zoom + 25)"><ZoomIn :size="17" /></button>
              <button class="icon-button fit-button" aria-label="适应画布" title="适应画布" @click="setZoom(100)"><RotateCcw :size="16" /></button>
              <span class="toolbar-divider"></span>
              <button class="icon-button" aria-label="切换全屏" @click="toggleFullscreen">
                <Minimize2 v-if="isFullscreen" :size="17" />
                <Maximize2 v-else :size="17" />
              </button>
            </div>
          </div>

          <div ref="previewStage" class="preview-stage">
            <div v-if="imageLoading" class="image-loading"><span></span><p>正在展开界面…</p></div>
            <div class="page-mat" :style="{ width: `${zoom}%` }">
              <img
                :key="currentPage.id"
                class="page-image"
                :src="currentPage.url"
                :alt="currentPage.title"
                :style="{ aspectRatio: currentPage.ratio }"
                @load="imageLoading = false"
                @error="imageLoading = false"
              />
            </div>
          </div>

          <div class="preview-footer">
            <div><span class="status-dot"></span><span>矢量预览</span><span class="footer-dot">·</span><span>方向键切换页面</span></div>
            <div class="preview-pagination">
              <button :disabled="!hasPrevious" @click="navigate(-1)"><ArrowLeft :size="14" />上一页</button>
              <button :disabled="!hasNext" @click="navigate(1)">下一页<ArrowRight :size="14" /></button>
            </div>
          </div>
        </div>
      </section>

      <section v-else class="index-layout">
        <div class="index-heading">
          <div>
            <div class="heading-kicker"><span>VISUAL INDEX</span><i></i><span>{{ resultLabel }}</span></div>
            <h1>界面索引</h1>
            <p>从全局规范到细节组件，快速定位设计页面。</p>
          </div>
          <div class="index-filter"><ListFilter :size="16" /><span>{{ resultLabel }}</span></div>
        </div>

        <div v-if="filteredPages.length" class="page-grid">
          <button
            v-for="(page, index) in filteredPages"
            :key="page.id"
            class="page-card"
            :class="{ selected: page.id === currentPage.id }"
            @click="selectPage(page); toggleView('viewer')"
          >
            <div class="card-preview" :style="{ aspectRatio: page.ratio }">
              <img :src="page.url" :alt="page.title" loading="lazy" />
              <span class="card-open"><ArrowUpRight :size="16" /></span>
              <span v-if="page.id === currentPage.id" class="current-badge"><Check :size="12" />当前</span>
            </div>
            <div class="card-meta">
              <span class="card-code">{{ page.code || 'SYS' }}</span>
              <div><strong>{{ page.title }}</strong><small>{{ groups.find((group) => group.id === page.group)?.name }}</small></div>
              <span class="card-number">{{ String(index + 1).padStart(2, '0') }}</span>
            </div>
          </button>
        </div>

        <div v-else class="empty-state">
          <Search :size="30" />
          <h2>没有找到匹配的界面</h2>
          <p>试试其他关键词，或清除当前分组筛选。</p>
          <button class="primary-button" @click="query = ''; activeGroup = 'all'">清除筛选</button>
        </div>
      </section>
    </main>
  </div>
</template>

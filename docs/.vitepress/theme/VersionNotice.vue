<script setup>
import { computed } from 'vue';
import { useData } from 'vitepress';
import { noticeForPage } from '../version-notice.mjs';

const { localeIndex, page, theme } = useData();

const notice = computed(() =>
  noticeForPage(theme.value.versionNotice, {
    locale: localeIndex.value,
    relativePath: page.value.relativePath,
    publishedHref: page.value.publishedHref,
  }),
);
</script>

<template>
  <aside v-if="notice" class="version-notice" :aria-label="notice.label">
    <p>
      <template v-if="notice.version">{{ notice.beforeVersion }}<strong>{{ notice.version }}</strong>{{ notice.afterVersion }}<a :href="notice.href" target="_self">{{ notice.linkText }}</a>{{ notice.afterLink }}</template>
      <template v-else>{{ notice.lead }}</template>
      <template v-if="notice.diagnosticNote">{{ ' ' }}{{ notice.diagnosticNote }}</template>
    </p>
  </aside>
</template>

<style scoped>
.version-notice {
  margin: 0 0 24px;
  padding: 12px 16px;
  border: 1px solid var(--vp-c-warning-soft);
  border-left: 4px solid var(--vp-c-warning-1);
  border-radius: 8px;
  background-color: var(--vp-custom-block-warning-bg);
  color: var(--vp-custom-block-warning-text);
  font-size: 0.9375rem;
  line-height: 1.5;
}

.version-notice p {
  margin: 0;
}

.version-notice strong {
  font-weight: 600;
}

.version-notice a {
  color: var(--vp-c-warning-1);
  font-weight: 500;
  text-decoration: underline;
  text-underline-offset: 2px;
}

.version-notice a:hover {
  color: var(--vp-c-warning-2);
}

.version-notice a:focus-visible {
  outline: 2px solid var(--vp-c-warning-1);
  outline-offset: 2px;
  border-radius: 2px;
}
</style>

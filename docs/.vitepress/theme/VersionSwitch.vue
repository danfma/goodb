<script setup>
import { computed } from 'vue';
import { useData } from 'vitepress';
import { versionLinks } from '../version-notice.mjs';

defineOptions({ inheritAttrs: false });

const { localeIndex, theme } = useData();

const versions = computed(() => versionLinks(theme.value.versions, localeIndex.value));
</script>

<template>
  <nav v-if="versions" class="version-switch" :aria-label="versions.label">
    <!-- `target` keeps the router of this part from handling a link to the other one. -->
    <a
      v-for="link in versions.links"
      :key="link.href"
      :href="link.href"
      :aria-current="link.current ? 'true' : undefined"
      target="_self"
    >{{ link.text }}</a>
  </nav>
</template>

<style scoped>
.version-switch {
  display: flex;
  gap: 4px;
  align-items: center;
  margin-left: 12px;
  font-size: 0.8125rem;
  font-weight: 500;
  white-space: nowrap;
}

.version-switch a {
  padding: 2px 8px;
  border: 1px solid var(--vp-c-divider);
  border-radius: 6px;
  color: var(--vp-c-text-2);
}

.version-switch a[aria-current] {
  border-color: var(--vp-c-brand-1);
  color: var(--vp-c-brand-1);
}

.version-switch a:focus-visible {
  outline: 2px solid var(--vp-c-brand-1);
  outline-offset: 2px;
}
</style>

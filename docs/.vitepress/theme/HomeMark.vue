<script setup>
// The mark beside the name, over the home page of each language. It is of the theme, and not of the page, so
// that the home page of a tag shows it too.
import { computed } from 'vue';
import { useData, withBase } from 'vitepress';

const { localeIndex, page } = useData();

const isHome = computed(() => page.value.relativePath === (localeIndex.value === 'root' ? 'index.md' : `${localeIndex.value}/index.md`));
</script>

<template>
  <p v-if="isHome" class="home-mark">
    <img class="light" :src="withBase('/brand/wordmark.svg')" alt="Goodb" width="328" height="96" />
    <img class="dark" :src="withBase('/brand/wordmark-dark.svg')" alt="Goodb" width="328" height="96" />
  </p>
</template>

<style scoped>
.home-mark {
  margin: 0 0 24px;
}

.home-mark img {
  max-width: 100%;
  height: auto;
}

.home-mark .dark,
.dark .home-mark .light {
  display: none;
}

.dark .home-mark .dark {
  display: inline;
}
</style>

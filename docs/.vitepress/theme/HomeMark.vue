<script setup>
// The mark beside the name, over the home page of each language. It is of the theme, and not of the page, so
// that the home page of a tag shows it too.
import { useData, withBase } from 'vitepress';

const { page } = useData();

const HOME_PAGES = ['index.md', 'pt/index.md'];
</script>

<template>
  <p v-if="HOME_PAGES.includes(page.relativePath)" class="home-mark">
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
:global(.dark .home-mark .light) {
  display: none;
}

:global(.dark .home-mark .dark) {
  display: inline;
}
</style>

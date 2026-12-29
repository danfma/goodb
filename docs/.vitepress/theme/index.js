import { h } from 'vue';
import DefaultTheme from 'vitepress/theme';
import VersionNotice from './VersionNotice.vue';

export default {
  extends: DefaultTheme,
  Layout() {
    return h(DefaultTheme.Layout, null, {
      'doc-before': () => h(VersionNotice),
    });
  },
};

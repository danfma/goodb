import { h } from 'vue';
import DefaultTheme from 'vitepress/theme';
import HomeMark from './HomeMark.vue';
import VersionNotice from './VersionNotice.vue';
import VersionSwitch from './VersionSwitch.vue';

export default {
  extends: DefaultTheme,
  enhanceApp({ app }) {
    app.component('VersionSwitch', VersionSwitch);
  },
  Layout() {
    return h(DefaultTheme.Layout, null, {
      'doc-before': () => [h(VersionNotice), h(HomeMark)],
    });
  },
};

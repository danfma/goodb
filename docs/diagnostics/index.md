---
editLink: false
---

<script setup>
import { data as diagnostics } from './diagnostics.data.mjs';
</script>

# Diagnostics

Every `ORM` error and warning emitted by GoodbQL and Goodb migrations has its own page below.

<table>
  <thead>
    <tr>
      <th>Code</th>
      <th>Severity</th>
      <th>Title</th>
    </tr>
  </thead>
  <tbody>
    <tr v-for="item in diagnostics" :key="item.id">
      <td><a :href="`./${item.id}.html`"><code>{{ item.id }}</code></a></td>
      <td>{{ item.severity }}</td>
      <td>{{ item.title }}</td>
    </tr>
  </tbody>
</table>

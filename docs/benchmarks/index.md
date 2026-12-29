---
editLink: false
---

<script setup>
import { data } from './benchmarks.data.mjs';

const peers = ['Dapper.AOT', 'EF Core', 'NHibernate'];

function formatBytes(bytes) {
  if (!bytes) return '—';
  if (bytes < 1024) return `${bytes.toFixed(0)} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}
</script>

# Benchmarks

Goodb compared against **Dapper.AOT**, **EF Core** (both standard and compiled/split queries), and **NHibernate**
(standard and stateless sessions) across PostgreSQL, PostgreSQL with a simulated 1 ms network round-trip delay,
in-memory SQLite, and process cold start (first call). Before any benchmark runs, every library is checked to return
identical data and leave identical rows in the database. Operations where Goodb is slower are published beside the ones
where it is faster.

> [!NOTE]
> GitHub Actions runners and other shared machines are noisy: compare the **ratios within a single run**, never absolute
> times across two runs. Two rows whose confidence intervals overlap are reported as *level*.

<template v-if="data.latest">
  <div v-if="data.latest.isTrial" class="warning custom-block">
    <p class="custom-block-title">TRIAL RUN</p>
    <p>
      Results for <code>{{ data.latest.version }}</code> are from a short trial run
      (<code>--job short</code>, single round) used to verify the pipeline, not an official measurement.
    </p>
  </div>

  <p>
    Showing results for <strong>{{ data.latest.version }}</strong>
    (<a :href="`./${data.latest.version}.html`">permalink</a>).
  </p>

  <h2 id="summary">Summary</h2>
  <p>
    Each peer column compares Goodb with the fastest variant of that library for the operation. Differences inside the
    confidence interval are marked <em>level</em>.
  </p>

  <template v-for="suite in data.latest.suites" :key="suite.key">
    <template v-if="suite.summaryRows.length > 0">
      <h3 :id="`summary-${suite.key}`">{{ suite.title }}</h3>
      <table>
        <thead>
          <tr>
            <th>Operation</th>
            <th style="text-align: right">Goodb</th>
            <th v-for="peer in peers" :key="peer">vs {{ peer }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in suite.summaryRows" :key="row.label">
            <td>{{ row.label }}</td>
            <td style="text-align: right">{{ row.goodbTime }}</td>
            <td v-for="peer in peers" :key="peer">
              <strong v-if="row.peers[peer].verdict === 'goodb'">{{ row.peers[peer].plain }}</strong>
              <em v-else-if="row.peers[peer].verdict === 'level'">{{ row.peers[peer].plain }}</em>
              <template v-else>{{ row.peers[peer].plain }}</template>
            </td>
          </tr>
        </tbody>
      </table>
    </template>
  </template>

  <template v-if="data.latest.firstCall.length > 0">
    <h2 id="first-call">First call (process cold start)</h2>
    <p>Time from process start until the first row is read from PostgreSQL, plus process memory.</p>
    <table>
      <thead>
        <tr>
          <th>Library</th>
          <th style="text-align: right">Median</th>
          <th style="text-align: right">Working set</th>
          <th style="text-align: right">Peak working set</th>
          <th>Result</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in data.latest.firstCall" :key="row.library">
          <td>{{ row.library }}</td>
          <td style="text-align: right">{{ row.medianMs.toFixed(1) }} ms</td>
          <td style="text-align: right">{{ formatBytes(row.workingSet) }}</td>
          <td style="text-align: right">{{ formatBytes(row.peakWorkingSet) }}</td>
          <td>{{ row.vsGoodb }}</td>
        </tr>
      </tbody>
    </table>
  </template>

  <h2 id="detailed-tables">Detailed tables</h2>
  <template v-for="suite in data.latest.suites" :key="`detail-${suite.key}`">
    <h3 :id="`detail-${suite.key}`">{{ suite.title }} (all variants)</h3>
    <template v-for="group in suite.detailGroups" :key="`${suite.key}-${group.operation}-${group.parameter}`">
      <h4>{{ group.label }}</h4>
      <table>
        <thead>
          <tr>
            <th>Method</th>
            <th style="text-align: right">Time</th>
            <th style="text-align: right">Runs apart</th>
            <th style="text-align: right">× Goodb</th>
            <th style="text-align: right">Allocated</th>
            <th style="text-align: right">× Goodb</th>
            <th>Result</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in group.rows" :key="row.method">
            <td>{{ row.method }}</td>
            <td style="text-align: right">{{ row.time }}</td>
            <td style="text-align: right">{{ row.spread }}</td>
            <td style="text-align: right">{{ row.ratioTime }}</td>
            <td style="text-align: right">{{ row.allocated }}</td>
            <td style="text-align: right">{{ row.ratioAllocated }}</td>
            <td>
              <strong v-if="row.comparison.verdict === 'goodb'">{{ row.comparison.plain }}</strong>
              <em v-else-if="row.comparison.verdict === 'level'">{{ row.comparison.plain }}</em>
              <template v-else>{{ row.comparison.plain }}</template>
            </td>
          </tr>
        </tbody>
      </table>
    </template>
  </template>

  <template v-if="data.latest.statements.length > 0">
    <h2 id="statements">Statements and round trips on the wire</h2>
    <table>
      <thead>
        <tr>
          <th>Operation</th>
          <th>Method</th>
          <th style="text-align: right">Statements</th>
          <th style="text-align: right">Round trips</th>
          <th style="text-align: right">Resets</th>
          <th style="text-align: right">Prepared</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="(row, i) in data.latest.statements" :key="i">
          <td>{{ row.label }}</td>
          <td>{{ row.method }}</td>
          <td style="text-align: right">{{ row.statements }}</td>
          <td style="text-align: right">{{ row.roundTrips }}</td>
          <td style="text-align: right">{{ row.resets }}</td>
          <td style="text-align: right">{{ row.prepared }}</td>
        </tr>
      </tbody>
    </table>
  </template>

  <template v-if="data.latest.noisy.length > 0">
    <h2 id="noisy-rows">Noisy rows</h2>
    <p>Rows whose means varied by more than 10% across runs (or that were re-measured individually).</p>
    <table>
      <thead>
        <tr>
          <th>Suite</th>
          <th>Operation</th>
          <th>Method</th>
          <th style="text-align: right">Whole-run spread</th>
          <th style="text-align: right">Final spread</th>
          <th>Re-measured</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="(row, i) in data.latest.noisy" :key="i">
          <td>{{ row.suite }}</td>
          <td>{{ row.operation }}</td>
          <td>{{ row.method }}</td>
          <td style="text-align: right">{{ row.wholeSpread }}</td>
          <td style="text-align: right">{{ row.finalSpread }}</td>
          <td>{{ row.again ? 'yes' : 'no' }}</td>
        </tr>
      </tbody>
    </table>
  </template>

  <h2 id="environment">Environment</h2>
  <table>
    <thead>
      <tr>
        <th>Field</th>
        <th>Value</th>
      </tr>
    </thead>
    <tbody>
      <tr v-for="(value, key) in data.latest.environment.fields" :key="key">
        <td>{{ key }}</td>
        <td><code>{{ value }}</code></td>
      </tr>
      <tr v-if="data.latest.postgresqlVersion">
        <td>PostgreSQL</td>
        <td><code>{{ data.latest.postgresqlVersion }}</code></td>
      </tr>
    </tbody>
  </table>

  <template v-if="data.latest.environment.packages.length > 0">
    <h3 id="library-versions">Library versions</h3>
    <table>
      <thead>
        <tr>
          <th>Package</th>
          <th>Version</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="pkg in data.latest.environment.packages" :key="pkg.name">
          <td><code>{{ pkg.name }}</code></td>
          <td><code>{{ pkg.version }}</code></td>
        </tr>
      </tbody>
    </table>
  </template>

  <template v-if="data.latest.ping.length > 0">
    <h3 id="relay-latency-check">Relay latency check</h3>
    <ul>
      <li v-for="entry in data.latest.ping" :key="entry.run">
        <strong>{{ entry.run }}</strong>: {{ entry.lines.join('; ') }}
      </li>
    </ul>
  </template>

  <template v-if="data.latest.uptime.length > 0">
    <h3 id="machine-load">Machine load during runs</h3>
    <pre><code>{{ data.latest.uptime.join('\n') }}</code></pre>
  </template>

  <template v-if="data.olderVersions.length > 0">
    <h2 id="previous-versions">Previous versions</h2>
    <ul>
      <li v-for="ver in data.olderVersions" :key="ver">
        <a :href="`./${ver}.html`">{{ ver }}</a>
      </li>
    </ul>
  </template>
</template>

<template v-else>
  <h2 id="no-results-yet">No published measurements yet</h2>
  <p>
    Comparative benchmarks are run by hand on a quiet Linux machine with Docker and committed under
    <code>docs/benchmarks/results/&lt;version&gt;/</code> in a pull request. This page is generated automatically from
    those stored BenchmarkDotNet CSV reports and environment files when the documentation site is built.
  </p>

  <h2 id="how-to-run">Running the suite</h2>
  <p>On a quiet Linux machine with Docker and the .NET 10 SDK:</p>
  <pre><code>tooling/benchmarks/run-all.sh 0.1.0-alpha.2</code></pre>
  <p>
    For a quick end-to-end trial (one round with <code>--job short</code>, marked as a trial):
  </p>
  <pre><code>tooling/benchmarks/run-all.sh --trial 0.1.0-alpha.2-trial</code></pre>
  <p>
    You can also trigger the manual <strong>Benchmarks</strong> GitHub Actions workflow
    (<code>.github/workflows/benchmarks.yml</code>, <code>workflow_dispatch</code>), which runs the same command and
    uploads the results folder as an artifact.
  </p>
</template>

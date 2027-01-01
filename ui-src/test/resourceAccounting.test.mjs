// From ui-src: node --test test/resourceAccounting.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  finite, mib, gib, pct, sumKnown, gpuDevice, processRows, historyPath, compareRows, continuousPlayback
} from '../src/utils/resourceAccounting.js';

const MiB = 1024 ** 2;
const startedUtc = '2026-01-02T03:04:00.000Z';
const capturedUtc = '2026-01-02T03:04:05.000Z';
const app = (pid, name, extra = {}) => ({ pid, name, startedUtc, ...extra });
const allocation = (pid, extra = {}) => ({ pid, device: 'discrete', startedUtc, ...extra });
const sample = (processes = [], allocations = [], adapters = []) => ({
  processes: { processes },
  gpu: { capturedUtc, adapters, processes: allocations }
});

test('binary memory units keep fractions and measured zero', () => {
  assert.equal(mib(1.5 * MiB), 1.5);
  assert.equal(gib(1280 * MiB), 1.25);
  assert.equal(mib(0), 0);
  assert.equal(100 * gib(1280 * MiB) / gib(2048 * MiB), pct(1280 * MiB, 2048 * MiB));
  assert.equal(pct(0, 100), 0);
  for (const n of [undefined, null, '', '0', false, NaN, Infinity, -Infinity]) {
    assert.equal(finite(n), false);
    assert.equal(mib(n), null);
    assert.equal(gib(n), null);
    assert.equal(pct(n, 100), null);
    assert.equal(pct(2, n), null);
  }
  assert.equal(pct(0, 0), null);
  assert.equal(pct(2, -1), null);
});

test('partial sums ignore missing samples without manufacturing a zero', () => {
  assert.equal(sumKnown([]), null);
  assert.equal(sumKnown([null, '4', undefined, Infinity, NaN]), null);
  assert.equal(sumKnown([undefined, 0, null]), 0);
  assert.equal(sumKnown([1.5, NaN, 3.25, null, 0]), 4.75);
});

test('automatic adapter selection uses dedicated memory only, explicit choices never silently fall back', () => {
  const unknown = { device: 'unknown', sharedMb: 9000 };
  const shared = { device: 'integrated', dedicatedMb: 0, sharedMb: 4096, busyPct: 99 };
  const card = { device: 'discrete', dedicatedMb: 1200, sharedMb: 32, busyPct: 11 };
  const other = { device: 'secondary', dedicatedMb: 1200, sharedMb: 96, busyPct: 80 };
  const data = sample([], [], [unknown, shared, card, other]);
  assert.equal(gpuDevice(data, ''), card);
  assert.equal(gpuDevice(data, 'integrated'), shared);
  assert.equal(gpuDevice(data, 'removed-device'), null);
  assert.equal(gpuDevice(sample([], [], [unknown, shared])), shared);
  assert.equal(gpuDevice(sample()), null);
  assert.equal(gpuDevice(null), null);
});

test('per-process allocations can exceed the physical card total and never replace it', () => {
  const data = sample([app(1, 'Viewer'), app(2, 'Viewer')], [
    allocation(1, { dedicatedMb: 600, sharedMb: 90 }),
    allocation(2, { dedicatedMb: 600, sharedMb: 90 })
  ], [{ device: 'discrete', dedicatedMb: 750, sharedMb: null }]);
  const before = structuredClone(data);
  const card = gpuDevice(data);
  const [row] = processRows(data, card.device, true);
  assert.equal(row.vram, 1200);
  assert.equal(row.shared, 180);
  assert.equal(card.dedicatedMb, 750);
  assert.equal(card.sharedMb, null);
  assert.deepEqual(data, before);
});

test('one PID on two adapters joins CPU and RAM exactly once for the chosen adapter', () => {
  const data = sample([app(5, 'Player', { cpuPct: 7.5, privateResidentBytes: 120 * MiB })], [
    allocation(5, { device: 'integrated', dedicatedMb: 13, busyPct: 40, engine: 'Video Decode' }),
    allocation(5, { dedicatedMb: 900, busyPct: 12, engine: '3D' })
  ]);
  for (const [device, vram, usage, engine] of [
    ['discrete', 900, 12, '3D'], ['integrated', 13, 40, 'Video Decode'],
    ['removed', null, null, ''], [undefined, null, null, '']
  ]) {
    const rows = processRows(data, device, false);
    assert.equal(rows.length, 1);
    const row = rows[0];
    assert.deepEqual(row.pids, [5]);
    assert.equal(row.cpu, 7.5);
    assert.equal(row.ram, 120);
    assert.equal(row.vram, vram);
    assert.equal(row.gpu, usage);
    assert.equal(row.engine, engine);
  }
});

test('case-insensitive app groups sum known counters but retain the busiest process engine', () => {
  const memory = [
    app(1, 'Browser.exe', { cpuPct: 2, privateResidentBytes: 40 * MiB, workingSetBytes: 90 * MiB }),
    app(2, 'BROWSER.EXE', { cpuPct: 5.25, privateResidentBytes: 3.5 * MiB, privateCommitBytes: 60 * MiB }),
    app(3, 'browser.exe', { cpuPct: null, workingSetBytes: 12 * MiB, privateCommitBytes: 2 * MiB })
  ];
  const data = sample(memory, [
    allocation(1, { dedicatedMb: 80, sharedMb: 0, busyPct: 43, engine: '3D' }),
    allocation(2, { dedicatedMb: 2.5, sharedMb: null, busyPct: 61, engine: 'Copy' })
  ]);
  const group = processRows(data, 'discrete', true);
  assert.equal(group.length, 1);
  assert.deepEqual(group[0].pids, [1, 2, 3]);
  assert.equal(group[0].cpu, 7.25);
  assert.equal(group[0].ram, 43.5);
  assert.equal(group[0].working, 102);
  assert.equal(group[0].commit, 62);
  assert.equal(group[0].vram, 82.5);
  assert.equal(group[0].shared, 0);
  assert.equal(group[0].gpu, 61);
  assert.equal(group[0].engine, 'Copy');
  assert.equal(group[0].unknown, false);
  const separate = processRows(data, 'discrete', false);
  assert.equal(new Set(separate.map(p => p.key)).size, 3);
  assert.equal(separate.find(p => p.name === 'browser.exe').gpu, null);
});

test('PID reuse leaves prior GPU work unattributed and RAM attached to the new process', () => {
  const replacement = '2026-01-02T03:04:04.800Z';
  const data = sample([app(22, 'New', { startedUtc: replacement, privateResidentBytes: 9 * MiB })], [
    allocation(22, { dedicatedMb: 125, busyPct: 44, engine: 'Compute' })
  ]);
  for (const grouped of [true, false]) {
    const rows = processRows(data, 'discrete', grouped);
    assert.equal(rows.length, 2);
    const current = rows.find(row => !row.unknown);
    const old = rows.find(row => row.unknown);
    assert.notEqual(current.key, old.key);
    assert.equal(current.name, 'New');
    assert.equal(current.ram, 9);
    assert.equal(current.gpu, null);
    assert.equal(current.vram, null);
    assert.equal(old.ram, null);
    assert.equal(old.gpu, 44);
    assert.equal(old.vram, 125);
    assert.equal(old.startedUtc, startedUtc);
  }
});

test('a process born after the GPU snapshot cannot inherit a stale PID even without an allocation start time', () => {
  const newer = app(42, 'Later', { startedUtc: '2026-01-02T03:04:05.001Z' });
  const data = sample([newer], [allocation(42, { startedUtc: null, dedicatedMb: 9 })]);
  const rows = processRows(data, 'discrete', false);
  assert.equal(rows.length, 2);
  assert.equal(rows.find(r => r.name === 'Later').vram, null);
  assert.equal(rows.find(r => r.unknown).vram, 9);
});

test('same instants expressed with different UTC offsets match, but restarted PID keys change', () => {
  const memory = app(22, 'Worker', { startedUtc: '2026-01-02T04:04:00.000+01:00' });
  const rows = processRows(sample([memory], [allocation(22, { busyPct: 0 })]), 'discrete', false);
  assert.equal(rows.length, 1);
  assert.equal(rows[0].gpu, 0);
  const restarted = processRows(sample([app(22, 'Worker', { startedUtc: capturedUtc })]), 'discrete', false);
  assert.notEqual(rows[0].key, restarted[0].key);
});

test('GPU-only and memory-only snapshots retain useful rows and unavailable metrics', () => {
  assert.deepEqual(processRows(null, 'discrete', true), []);
  assert.deepEqual(processRows({}, null, false), []);
  const [memory] = processRows({ processes: { processes: [app(4, 'System', { cpuPct: 0 })] } }, null, false);
  assert.equal(memory.cpu, 0);
  for (const key of ['ram', 'working', 'commit', 'vram', 'shared', 'gpu']) assert.equal(memory[key], null);
  const gpu = { gpu: { capturedUtc, processes: [
    allocation(11, { sharedMb: 5 }), allocation(12, { sharedMb: 8 })
  ] } };
  const [unknown] = processRows(gpu, 'discrete', true);
  assert.equal(unknown.unknown, true);
  assert.deepEqual(unknown.pids, [11, 12]);
  assert.equal(unknown.shared, 13);
  assert.equal(unknown.cpu, null);
  assert.equal(unknown.gpu, null);
  assert.equal(processRows(gpu, 'discrete', false).length, 2);
});

test('plot uses a bounded inverted axis, keeps gaps, and gives isolated points a visible segment', () => {
  assert.equal(historyPath([0, 50, 100], 100), 'M0.00 33.00l0.01 0L50.00 17.50L100.00 2.00');
  assert.equal(historyPath([-10, 120], 100), 'M0.00 33.00l0.01 0L100.00 2.00');
  assert.equal(historyPath([25], 100), 'M100.00 25.25l0.01 0');
  assert.equal(historyPath([0, null, 100, NaN, 50], 100),
    'M0.00 33.00l0.01 0M50.00 2.00l0.01 0M100.00 17.50l0.01 0');
  assert.equal(historyPath([undefined, NaN, Infinity], 100), '');
  assert.equal(historyPath([], 100), '');
  for (const top of [0, -1, null, Infinity, NaN]) assert.equal(historyPath([1], top), '');
});

test('all displayed metric sorts keep missing readings last in either direction and use name to break ties', () => {
  for (const key of ['cpu', 'ram', 'working', 'commit', 'vram', 'shared', 'gpu']) {
    const rows = [
      { name: 'F', [key]: null }, { name: 'B', [key]: 5 }, { name: 'C', [key]: 0 },
      { name: 'D', [key]: NaN }, { name: 'A', [key]: 5 }, { name: 'E' }
    ];
    const order = desc => [...rows].sort((a, b) => compareRows(a, b, key, desc)).map(r => r.name);
    assert.deepEqual(order(true), ['A', 'B', 'C', 'D', 'E', 'F']);
    assert.deepEqual(order(false), ['C', 'A', 'B', 'D', 'E', 'F']);
  }
});

test('unknown births, one millisecond and one FILETIME tick differences cannot attach old GPU work',()=>{
  for(const birth of [null, 'bad', '2026-01-02T03:04:00.001Z','2026-01-02T03:04:00.0000001Z']){
    const data=sample([app(13,'Unattributed',{startedUtc:birth})],[allocation(13,{busyPct:78})]);
    const rows=processRows(data,'discrete',true);
    assert.equal(rows.length,2);
    assert.equal(rows.find(r=>!r.unknown).gpu,null);
    assert.equal(rows.find(r=>r.unknown).gpu,78);
  }
});
test('a nonfinite adapter value cannot override a measured adapter',()=>{
  const card={device:'card',dedicatedMb:120};
  assert.equal(gpuDevice(sample([],[],[{device:'unknown',dedicatedMb:NaN},card])),card);
});

test('playback deltas require the same player, item, counters and continuous timeline',()=>{
  const a={pid:32,session:'one',position:1,sampleTick:1000,paused:false,seeking:false,speed:1,outputDrops:4,decoderDrops:1};
  const b={...a,sampleTick:3000,position:3,outputDrops:6};
  assert(continuousPlayback(a,b,2000));
  for (const patch of [{pid:33},{session:'two'},{session:''},{position:10},{position:0},{paused:true},
    {seeking:true},{outputDrops:0},{decoderDrops:0},{decoderDrops:null},{speed:2},{sampleTick:30000}]){
    assert.equal(continuousPlayback(a,{...b,...patch},2000),false);
  }
  assert.equal(continuousPlayback(null,b,2000),false);
  assert.equal(continuousPlayback(a,null,2000),false);
});

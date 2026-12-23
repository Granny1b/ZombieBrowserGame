#!/usr/bin/env node
// The common browser benchmark (ADR 027, tools/bench/README.md). Needs Node 22+ and Chrome, nothing to install.
//   tools/unity-slot.sh --alone node tools/bench/run.mjs --build client/Builds/WebGL-bench
//   ... --build before=<folder> --build after=<folder> --cpu 1,4 --repeat 3
//   node tools/bench/run.mjs --serve --lan --build <folder>      only hosts the build, for another computer in the house
import { spawn, execFileSync } from 'node:child_process';
import { createServer } from 'node:http';
import { createReadStream, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { createBrotliDecompress } from 'node:zlib';
import { cpus, networkInterfaces, tmpdir } from 'node:os';
import { basename, extname, join, normalize, resolve, sep } from 'node:path';

const args = process.argv.slice(2);
const all = (name) => args.flatMap((a, i) => (a === `--${name}` ? [args[i + 1]] : []));
const one = (name, otherwise) => all(name).at(-1) ?? otherwise;
const has = (name) => args.includes(`--${name}`);
const known = ['build', 'cases', 'seconds', 'settle', 'cpu', 'repeat', 'port', 'size', 'switches', 'pictures', 'out', 'chrome', 'gpu', 'graphics', 'serve', 'lan', 'log', 'help'];
const strange = args.filter((a) => a.startsWith('--') && !known.includes(a.slice(2)));
const builds = all('build').map((b) => {
  const at = b.indexOf('=');
  const folder = resolve(at > 0 ? b.slice(at + 1) : b);
  return { name: at > 0 ? b.slice(0, at) : basename(folder), folder };
});
if (has('help') || strange.length || !builds.length) {
  console.log(readFileSync(new URL('README.md', import.meta.url), 'utf8'));
  if (strange.length) console.error(`unknown: ${strange.join(' ')}`);
  process.exit(has('help') ? 0 : 2);
}
if (new Set(builds.map((b) => b.name)).size < builds.length) { console.error('two builds have the same name: use --build <name>=<folder>'); process.exit(2); }
for (const b of builds) if (!existsSync(join(b.folder, 'index.html'))) { console.error(`no index.html in ${b.folder}`); process.exit(2); }

const port = Number(one('port', '7920'));
const cases = one('cases', 'all');
const seconds = Number(one('seconds', '20'));
const settle = Number(one('settle', '5'));
const speeds = one('cpu', '1').split(',').map(Number);
const repeat = Number(one('repeat', '1'));
const [width, height] = one('size', '1920x1080').split('x').map(Number);
const switches = one('switches', '');
const pictures = one('pictures');
const gpu = one('gpu', 'usual');
if (!['usual', 'weak'].includes(gpu)) { console.error('--gpu is usual or weak'); process.exit(2); }
const graphics = has('graphics');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// ---------------------------------------------------------------- the host

const types = { '.html': 'text/html', '.js': 'text/javascript', '.wasm': 'application/wasm', '.css': 'text/css', '.png': 'image/png', '.ico': 'image/x-icon' };

function host(lan) {
  const server = createServer((request, response) => {
    // /<number of the build>/<file>
    let url, path;
    try { url = new URL(request.url, 'http://x'); path = decodeURIComponent(url.pathname); } catch { response.writeHead(400); response.end(); return; }
    // The page asks for its files relative to its own address, so that has to end with a slash.
    if (path === '/' || /^\/\d+$/.test(path)) { response.writeHead(302, { Location: `${path === '/' ? '/0' : path}/${url.search}` }); response.end(); return; }
    const [, which, ...rest] = path.split('/');
    const root = builds[Number(which)]?.folder;
    const file = root && normalize(join(root, rest.join('/') || 'index.html'));
    if (!root || !file.startsWith(root + sep) || !existsSync(file) || !statSync(file).isFile()) {
      response.writeHead(404); response.end(); return;
    }
    if (basename(file) === 'index.html') {
      // The game fills the window, like in full screen. Unity's page has a small picture with a border.
      const fill = '<style>body{overflow:hidden}#unity-container{position:fixed!important;inset:0!important;transform:none!important}#unity-canvas{display:block;width:100vw!important;height:100vh!important}#unity-footer{display:none!important}</style>';
      response.writeHead(200, { 'Content-Type': 'text/html', 'Cache-Control': 'no-store', 'Cross-Origin-Opener-Policy': 'same-origin', 'Cross-Origin-Embedder-Policy': 'require-corp' });
      response.end(readFileSync(file, 'utf8').replace('</head>', `${fill}</head>`));
      return;
    }
    const packed = file.endsWith('.br');
    const headers = {
      'Content-Type': types[extname(packed ? file.slice(0, -3) : file)] ?? 'application/octet-stream',
      'Cache-Control': 'no-store',
      // These two give the page a clock of 5 microseconds instead of 100.
      'Cross-Origin-Opener-Policy': 'same-origin', 'Cross-Origin-Embedder-Policy': 'require-corp',
    };
    if (packed && lan) {
      // Browsers take Brotli only from https or their own computer.
      response.writeHead(200, headers);
      createReadStream(file).pipe(createBrotliDecompress()).pipe(response);
      return;
    }
    if (packed) headers['Content-Encoding'] = 'br';
    headers['Content-Length'] = statSync(file).size;
    response.writeHead(200, headers);
    createReadStream(file).pipe(response);
  });
  return new Promise((done, failed) => {
    server.on('error', failed);
    server.listen(port, lan ? '0.0.0.0' : '127.0.0.1', () => done(server));
  });
}

// ---------------------------------------------------------------- Chrome

function findChrome() {
  const places = [one('chrome'), process.env.CHROME, 'C:/Program Files/Google/Chrome/Application/chrome.exe',
    'C:/Program Files (x86)/Google/Chrome/Application/chrome.exe', '/usr/bin/google-chrome'];
  return places.find((p) => p && existsSync(p)) ?? (() => { throw new Error('Chrome not found: use --chrome <path>'); })();
}

const clean = (profile) => {
  try { rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }); } catch { console.error(`left behind: ${profile}`); }
};

/**
 * Stopped from outside, this script gets no word of it on Windows. So a second small process waits for its end, then stops the
 * browser (it must not go on drawing the benchmark into somebody else's measurement) and removes the profile.
 */
const guard = `const { existsSync, rmSync } = require('fs'); const [me, chrome, profile] = process.argv.slice(1); let tries = 0;
const timer = setInterval(() => {
  if (!existsSync(profile) || tries > 20) { clearInterval(timer); return; }
  try { process.kill(Number(me), 0); return; } catch { tries++; }
  try { if (tries === 1) process.kill(Number(chrome)); } catch { /* gone already */ }
  try { rmSync(profile, { recursive: true, force: true }); } catch { /* its helpers still hold the files */ }
}, 1000);`;

async function openChrome() {
  const profile = mkdtempSync(join(tmpdir(), 'zgz-bench-'));
  const chrome = spawn(findChrome(), ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profile}`,
    `--window-size=${width},${height}`, '--force-device-scale-factor=1', '--use-angle=d3d11', '--ignore-gpu-blocklist',
    '--mute-audio', '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-background-networking',
    '--disable-component-update', '--disable-renderer-backgrounding', '--disable-background-timer-throttling',
    ...(gpu === 'weak' ? ['--force_low_power_gpu'] : []), 'about:blank'], { stdio: 'ignore' });
  spawn(process.execPath, ['-e', guard, String(process.pid), String(chrome.pid), profile], { detached: true, stdio: 'ignore', windowsHide: true }).unref();
  try { return await connect(chrome, profile); } catch (e) { chrome.kill(); await sleep(500); clean(profile); throw e; }
}

async function connect(chrome, profile) {
  const portFile = join(profile, 'DevToolsActivePort');
  for (let i = 0; !existsSync(portFile) || !readFileSync(portFile, 'utf8').includes('\n'); i++) {
    if (i > 100) throw new Error('Chrome does not start');
    await sleep(100);
  }
  const debug = readFileSync(portFile, 'utf8').split('\n')[0];
  const page = (await (await fetch(`http://127.0.0.1:${debug}/json`)).json()).find((t) => t.type === 'page');
  const socket = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((ok, no) => { socket.onopen = ok; socket.onerror = no; });
  let last = 0;
  const waiting = new Map();
  const heard = [];
  socket.onmessage = ({ data }) => {
    const m = JSON.parse(data);
    if (m.id) { const w = waiting.get(m.id); waiting.delete(m.id); m.error ? w.no(new Error(m.error.message)) : w.ok(m.result); }
    else for (const listen of heard) listen(m.method, m.params);
  };
  return {
    send: (method, params = {}) => new Promise((ok, no) => { waiting.set(++last, { ok, no }); socket.send(JSON.stringify({ id: last, method, params })); }),
    listen: (f) => heard.push(f),
    async close() {
      const gone = new Promise((r) => chrome.once('exit', r));
      await Promise.race([this.send('Browser.close').catch(() => {}), sleep(2000)]);
      await Promise.race([gone, sleep(5000)]);
      if (chrome.exitCode === null) chrome.kill();
      await sleep(300);
      clean(profile);
    },
  };
}

/** Timed from outside the game too: the length of every animation frame callback. It must agree with the game's own clock. */
const clock = `(() => {
  const real = window.requestAnimationFrame.bind(window); let ms = [];
  let picture = -1;
  window.requestAnimationFrame = (f) => real((t) => {
    // Several callbacks can belong to one picture: they have the same time.
    const a = performance.now(); try { f(t); } finally { const b = performance.now() - a; if (t === picture) ms[ms.length - 1] += b; else ms.push(b); picture = t; }
  });
  window.__benchTake = () => { const n = ms.length, sum = ms.reduce((a, b) => a + b, 0); ms = []; picture = -1; return n ? sum / n : 0; };
})()`;

/**
 * With --graphics: how long the graphics card works on each picture. The card answers a few pictures later, so nobody waits for it.
 * Everything the game draws happens inside its animation frame callback.
 */
const cardClock = `(() => {
  const open = HTMLCanvasElement.prototype.getContext; let gl, timer, ns = 0, pictures = 0, take = 0; const waiting = [];
  HTMLCanvasElement.prototype.getContext = function (kind, ...rest) {
    const made = open.call(this, kind, ...rest);
    if (made && kind === 'webgl2' && this.id === 'unity-canvas') { gl = made; timer = gl.getExtension('EXT_disjoint_timer_query_webgl2'); }
    return made;
  };
  const real = window.requestAnimationFrame.bind(window);
  window.requestAnimationFrame = (f) => real((t) => {
    if (!timer || gl.getQuery(timer.TIME_ELAPSED_EXT, gl.CURRENT_QUERY)) return f(t);
    if (gl.getParameter(timer.GPU_DISJOINT_EXT)) { for (const w of waiting) gl.deleteQuery(w.query); waiting.length = 0; }
    while (waiting.length && gl.getQueryParameter(waiting[0].query, gl.QUERY_RESULT_AVAILABLE)) {
      const w = waiting.shift();
      if (w.take === take) { ns += gl.getQueryParameter(w.query, gl.QUERY_RESULT); pictures++; }
      gl.deleteQuery(w.query);
    }
    const query = gl.createQuery();
    gl.beginQuery(timer.TIME_ELAPSED_EXT, query);
    try { f(t); } finally { gl.endQuery(timer.TIME_ELAPSED_EXT); waiting.push({ query, take }); }
  });
  window.__benchCard = () => { const ms = pictures ? ns / pictures / 1e6 : null; ns = 0; pictures = 0; take++; return ms; };
})()`;

async function load(build, index, cpu, turn) {
  const chrome = await openChrome();
  const results = [];
  const trouble = new Map();
  const log = [];
  let timer;
  try {
    let measuring = '';
    let settled, broken;
    const finished = new Promise((ok, no) => { settled = ok; broken = no; });
    const note = (text) => { const key = text.slice(0, 300); trouble.set(key, (trouble.get(key) ?? 0) + 1); };
    const hear = async (method, p) => {
      if (method === 'Runtime.exceptionThrown') note(p.exceptionDetails.exception?.description ?? p.exceptionDetails.text);
      if (method === 'Log.entryAdded' && p.entry.level === 'error' && !/\/favicon\.ico$|\/api\//.test(p.entry.url ?? '')) note(`${p.entry.text} ${p.entry.url ?? ''}`);
      if (method === 'Inspector.targetCrashed') broken(new Error('the page crashed'));
      if (method !== 'Runtime.consoleAPICalled') return;
      const text = p.args.map((a) => a.value ?? a.description ?? '').join(' ');
      log.push(text);
      const line = text.split('\n')[0];
      try {
        if (p.type === 'error' || p.type === 'warning' && /GL_|WebGL/.test(line)) note(line);
        if (line.startsWith('[Bench] ready')) {
          console.log(`  ${line}`);
          const box = (await chrome.send('Runtime.evaluate', { returnByValue: true, expression:
            '(({ x, y, width, height }) => [x, y, width, height].map(Math.round))(document.querySelector("#unity-canvas").getBoundingClientRect())' })).result.value;
          if (box.join() !== [0, 0, width, height].join()) note(`the game does not fill the window: ${box.join()}`);
          if (cpu !== 1) await chrome.send('Emulation.setCPUThrottlingRate', { rate: cpu });
        } else if (line.startsWith('[Bench] measuring')) {
          measuring = line.slice(18).split(': ')[0];
          await chrome.send('Runtime.evaluate', { expression: '__benchTake(); window.__benchCard?.()' });
        } else if (line.startsWith('[Bench] result ')) {
          const outside = (await chrome.send('Runtime.evaluate', { expression: '__benchTake()' })).result.value;
          const card = graphics ? (await chrome.send('Runtime.evaluate', { expression: '__benchCard()' })).result.value ?? null : null;
          const result = { ...JSON.parse(line.slice(15)), build: build.name, cpu, turn, outside, card };
          results.push(result);
          console.log(`  ${result.name}: ${result.busyMean.toFixed(2)} ms, 95% ${result.busyP95.toFixed(2)}, 99% ${result.busyP99.toFixed(2)}${card === null ? '' : `, graphics ${card.toFixed(2)}`}`);
          if (pictures && turn === 0) {
            mkdirSync(pictures, { recursive: true });
            const shot = await chrome.send('Page.captureScreenshot', { format: 'png' });
            writeFileSync(join(pictures, `${build.name}-${measuring.replaceAll(':', '-')}-cpu${cpu}.png`), Buffer.from(shot.data, 'base64'));
          }
        } else if (line.startsWith('[Bench] physics')) console.log(`  ${line}`);
        else if (line.startsWith('[Bench] done')) settled();
        else if (line.startsWith('[Bench]') && p.type === 'error') broken(new Error(line));
      } catch (e) { broken(e); }
    };
    // One after the other: the last result is still being read when the page says that it is done.
    let before = Promise.resolve();
    chrome.listen((method, p) => { before = before.then(() => hear(method, p)); });
    for (const domain of ['Runtime', 'Log', 'Page', 'Inspector']) await chrome.send(`${domain}.enable`);
    await chrome.send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false });
    // First the card's: the outer clock then times the game alone, without these questions to the card.
    if (graphics) await chrome.send('Page.addScriptToEvaluateOnNewDocument', { source: cardClock });
    await chrome.send('Page.addScriptToEvaluateOnNewDocument', { source: clock });
    await chrome.send('Page.navigate', { url: `http://localhost:${port}/${index}/?bench=${cases}&seconds=${seconds}&settle=${settle}${switches ? '&' + switches : ''}` });
    const count = cases === 'all' ? 5 : cases.split(',').length;
    const limit = 240 + count * (seconds + settle + 5) * 1.5;
    await Promise.race([finished, new Promise((_, no) => { timer = setTimeout(() => no(new Error(`nothing more after ${limit.toFixed(0)} s`)), limit * 1000); })]);
  } catch (e) {
    console.error(`  FAILED: ${e.message}\n  last lines of the console:\n    ${log.slice(-15).join('\n    ')}`);
    process.exitCode = 1;
  } finally {
    clearTimeout(timer); // else it keeps this script, and the quiet PC, for minutes after a failure
    await chrome.close();
    if (one('log')) writeFileSync(one('log'), log.join('\n'));
  }
  for (const [text, times] of trouble) console.log(`  browser console, ${times}x: ${text.split('\n')[0]}`);
  return results;
}

// ---------------------------------------------------------------- numbers

const median = (list) => { const s = [...list].sort((a, b) => a - b); const m = s.length >> 1; return s.length % 2 ? s[m] : (s[m - 1] + s[m]) / 2; };

/** One row for each build, case and speed: the median of the repeats, and how far they lie apart. */
function rows(results) {
  const groups = new Map();
  for (const r of results) {
    const key = `${r.name}|${r.cpu}|${r.build}`;
    groups.set(key, [...(groups.get(key) ?? []), r]);
  }
  return [...groups.values()].map((g) => {
    const of = (field) => median(g.map((r) => r[field]));
    const means = g.map((r) => r.busyMean);
    // Nobody counted: the build's zombie code does not fill CrowdDrawStats.
    const seen = (field, digits) => (of('bodies') || !Number(g[0].name.split(':')[1]) ? of(field).toFixed(digits) : '-');
    return {
      case: g[0].name, cpu: g[0].cpu === 1 ? 'full' : `1/${g[0].cpu}`, build: g[0].build,
      'mean ms': of('busyMean').toFixed(2), '95%': of('busyP95').toFixed(2), '99%': of('busyP99').toFixed(2),
      'spread': g.length > 1 ? `${((Math.max(...means) - Math.min(...means)) / of('busyMean') * 100).toFixed(0)}%` : '-',
      'outside': of('outside').toFixed(2), 'pictures/s': of('fps').toFixed(0), 'slow': of('slowFrames').toFixed(0),
      'draws': of('draws').toFixed(0), 'k tris': (of('triangles') / 1000).toFixed(0), 'MB': of('memoryMb').toFixed(0), 'garbage kB': of('garbageKb') ? of('garbageKb').toFixed(1) : '-',
      'seen': seen('drawn', 0), 'moving': seen('fullMotion', 0), 'frozen': seen('frozen', 0), 'bakes': seen('bakes', 1), 'animators': seen('animatorSteps', 1),
      ...(graphics ? { 'graphics ms': g.every((r) => r.card !== null) ? of('card').toFixed(2) : '-' } : {}),
    };
  });
}

function print(table) {
  if (!table.length) return;
  const names = Object.keys(table[0]);
  const wide = names.map((n) => Math.max(n.length, ...table.map((r) => String(r[n]).length)));
  const line = (cells) => `| ${cells.map((c, i) => String(c).padEnd(wide[i])).join(' | ')} |`;
  console.log(line(names));
  console.log(line(wide.map((w) => '-'.repeat(w))));
  for (const r of table) console.log(line(names.map((n) => r[n])));
}

function size(folder) {
  const of = (end) => readdirSync(join(folder, 'Build')).filter((f) => f.endsWith(end)).reduce((s, f) => s + statSync(join(folder, 'Build', f)).size, 0) / 1e6;
  return `data ${of('.data.br').toFixed(2)} MB, code ${of('.wasm.br').toFixed(2)} MB`;
}

/** The share of the processor that other programs use. */
async function load01() {
  const read = () => cpus().reduce((s, c) => { const t = Object.values(c.times).reduce((a, b) => a + b); return [s[0] + t, s[1] + c.times.idle]; }, [0, 0]);
  const a = read(); await sleep(2000); const b = read();
  return 1 - (b[1] - a[1]) / (b[0] - a[0]);
}

const server = await host(has('lan'));
if (has('serve')) {
  const names = has('lan') ? Object.values(networkInterfaces()).flat().filter((n) => n.family === 'IPv4' && !n.internal).map((n) => n.address) : ['localhost'];
  for (const [i, b] of builds.entries()) for (const n of names) console.log(`${b.name}: http://${n}:${port}/${i}/?bench=all`);
  console.log('Ctrl+C ends it.');
} else {
  try {
    const busy = await load01();
    let commit = '';
    try { commit = execFileSync('git', ['rev-parse', '--short', 'HEAD'], { encoding: 'utf8' }).trim(); } catch { /* not in git */ }
    console.log(`${new Date().toISOString()}, commit ${commit}, ${cpus()[0].model.trim()}, ${width}x${height}, other programs use ${(busy * 100).toFixed(0)}% of the processor`);
    if (busy > 0.1) console.log('WARNING: this PC is busy, the numbers will be too high and uneven');
    for (const b of builds) console.log(`${b.name}: ${size(b.folder)}`);
    const results = [];
    for (let turn = 0; turn < repeat; turn++) {
      for (const cpu of speeds) {
        // Builds take turns, so a PC that gets slower or warmer does so for all of them.
        for (const [i, b] of builds.entries()) {
          console.log(`${b.name}, processor ${cpu === 1 ? 'at full speed' : `slowed ${cpu} times`}, turn ${turn + 1} of ${repeat}`);
          results.push(...await load(b, i, cpu, turn));
        }
      }
    }
    console.log('');
    results.sort((a, b) => a.cpu - b.cpu);
    print(rows(results));
    if (one('out')) writeFileSync(one('out'), JSON.stringify(results, null, 1));
  } finally {
    server.close();
    server.closeAllConnections();
  }
}

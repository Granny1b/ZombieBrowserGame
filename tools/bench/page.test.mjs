// Our web page (client/Assets/WebGLTemplates/ZombieGrandZ), without Unity and without a browser: node --test tools/bench/page.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import vm from 'node:vm';

const read = (path) => readFileSync(new URL(`../../${path}`, import.meta.url), 'utf8').replaceAll('\r\n', '\n');
const folder = 'client/Assets/WebGLTemplates/ZombieGrandZ';
const values = {
  PRODUCT_NAME: 'ZombieGrandZ', COMPANY_NAME: 'Company', PRODUCT_VERSION: '1', WIDTH: 960, HEIGHT: 600, USE_WASM: true, USE_THREADS: false, SYMBOLS_FILENAME: '',
  LOADER_FILENAME: 'g.loader.js', DATA_FILENAME: 'g.data.br', FRAMEWORK_FILENAME: 'g.framework.js.br', CODE_FILENAME: 'g.wasm.br', WORKER_FILENAME: '',
};

/** What Unity's Preprocess.js makes of the template: #if and {{{ }}}. */
function page() {
  const shown = [];
  const lines = read(`${folder}/index.html`).split('\n').filter((line) => {
    const [, word, name] = line.match(/^\s*#(if|endif)\s*(\w*)/) ?? [];
    if (word === 'if') { assert(name in values, name); shown.push(!!values[name]); } else if (word) shown.pop();
    return !word && !shown.includes(false);
  });
  assert.equal(shown.length, 0);
  return lines.join('\n').replace(/{{{(.+?)}}}/g, (_, code) => vm.runInNewContext(code, { ...values }));
}

/** Runs the script of the page in a window of this size. */
function open(innerWidth, innerHeight, devicePixelRatio, other = {}) {
  const parts = {}, heard = {}, timers = [], seen = {};
  const element = () => ({ style: {}, children: [], appendChild(e) { this.children.push(e); }, removeChild(e) { this.children.splice(this.children.indexOf(e), 1); } });
  const window = {
    innerWidth, innerHeight, devicePixelRatio, setTimeout: (f) => timers.push(f), alert: (text) => { seen.alert = text; },
    document: {
      querySelector: (id) => (parts[id] ??= element()), createElement: element, addEventListener: (name, f) => { heard[name] = f; }, fullscreenEnabled: true,
      documentElement: { requestFullscreen: async () => { seen.full = true; throw new TypeError('refused'); } },
      body: { ...element(), classList: { toggle: (name, on) => { seen[name] = on; } } }, ...other,
    },
    createUnityInstance: (canvas, config, progress) => {
      const Module = { ...config };
      progress(0.5);
      Object.assign(seen, { config, Module });
      return Promise.resolve({ Module });
    },
  };
  window.window = window;
  vm.runInNewContext(page().match(/<script>([^]*)<\/script>/)[1], window);
  return { window, parts, heard, timers, seen, script: window.document.body.children[0] };
}

test('the build uses our page, and Unity shows no logo first', () => {
  const settings = read('client/ProjectSettings/ProjectSettings.asset');
  assert.match(settings, /^ {2}webGLTemplate: PROJECT:ZombieGrandZ$/m);
  assert.match(settings, /^ {2}m_ShowUnitySplashScreen: 0$/m);
  for (const path of ['', '/index.html', '/TemplateData', '/TemplateData/style.css']) assert(existsSync(new URL(`../../${folder}${path}.meta`, import.meta.url)), path);
});

test('the page has its own title, the ids that Unity and the bench look for, and no footer', () => {
  const html = page();
  assert.match(html, /<title>ZombieGrandZ<\/title>/);
  assert.match(html, /id="unity-canvas"/);
  assert.doesNotMatch(html, /960px|unity-footer|{{{|^\s*#(if|endif)/m);
  assert.match(read(`${folder}/TemplateData/style.css`), /#unity-canvas { display: block; width: 100%; height: 100%/);
});

test('the loader gets the files of the build, and the bar goes when the game is there', async () => {
  const { parts, seen, script } = open(1920, 1080, 1);
  assert.equal(script.src, 'Build/g.loader.js');
  script.onload();
  const { dataUrl, frameworkUrl, codeUrl, companyName, productName, productVersion } = seen.config;
  assert.deepEqual([dataUrl, frameworkUrl, codeUrl, companyName, productName, productVersion],
    ['Build/g.data.br', 'Build/g.framework.js.br', 'Build/g.wasm.br', 'Company', 'ZombieGrandZ', '1']);
  assert.equal(parts['#unity-progress-bar-full'].style.width, '50%');
  await new Promise(setImmediate);
  assert.equal(parts['#unity-loading-bar'].style.display, 'none');
  assert.equal(seen.alert, undefined);
});

test('a screen with a high density gets no more points than Full HD, or one for each CSS pixel', async () => {
  const points = (w, h, density) => { const o = open(w, h, density); o.script.onload(); return Math.round(w * o.seen.config.devicePixelRatio) * Math.round(h * o.seen.config.devicePixelRatio); };
  assert.equal(points(1920, 1080, 1), 1920 * 1080);
  assert.equal(points(1536, 864, 1.25), 1920 * 1080, 'the usual laptop keeps every point');
  assert.equal(points(1920, 1080, 2), 1920 * 1080, '4K at 200 %');
  assert.equal(points(2560, 1440, 1), 2560 * 1440);
  assert.equal(points(3840, 2160, 0.5), 1920 * 1080, 'the page zoomed out');
  assert(points(1440, 900, 2) < 2.1e6);
  assert(points(844, 390, 3) < 2.1e6, 'a phone');

  const { window, seen, script } = open(960, 540, 2);
  script.onload();
  await new Promise(setImmediate);
  assert.equal(seen.Module.devicePixelRatio, 2);
  Object.assign(window, { innerWidth: 1920, innerHeight: 1080 });
  assert.equal(seen.Module.devicePixelRatio, 1, 'the window has grown');
});

test('the mouse turns the view the same in every window', () => {
  let library;
  const module = { devicePixelRatio: 1.25 };
  const window = { devicePixelRatio: 2 };
  new Function('mergeInto', 'LibraryManager', 'Module', 'window', read('client/Assets/Game/Scripts/Player/Plugins/WebGL/MouseScale.jslib'))(
    (_, functions) => { library = functions; }, {}, module, window);
  assert.equal(module.devicePixelRatio * library.ZgzMouseScale(), 2);
  delete module.devicePixelRatio;
  assert.equal(library.ZgzMouseScale(), 1);
});

test('a warning goes, an error stays', () => {
  const { parts, timers, seen, script } = open(1920, 1080, 1);
  script.onload();
  seen.config.showBanner('slow', 'warning');
  seen.config.showBanner('broken', 'error');
  timers.forEach((f) => f());
  assert.deepEqual(parts['#unity-warning'].children.map((e) => [e.className, e.innerHTML]), [['error', 'broken']]);
});

test('the full screen button takes no focus, reports no error, and is away while the game has the mouse', async () => {
  const { window, parts, heard, seen } = open(1920, 1080, 1);
  const button = parts['#unity-fullscreen-button'];
  assert.equal(button.hidden, false);
  let kept = false;
  button.onmousedown({ preventDefault: () => { kept = true; } });
  assert(kept);
  await button.onclick();
  assert(seen.full);
  window.document.pointerLockElement = {};
  heard.pointerlockchange();
  assert.equal(seen.playing, true);
  window.document.pointerLockElement = null;
  heard.pointerlockchange();
  assert.equal(seen.playing, false);
  assert.equal(open(844, 390, 3, { fullscreenEnabled: false }).parts['#unity-fullscreen-button'].hidden, true, 'an iPhone cannot');
});

test('the proxy lets the ETag decide, for the files of the page only', () => {
  const proxy = read('infra/proxy/Caddyfile');
  const files = proxy.slice(proxy.indexOf('root * /srv/webgl'), proxy.indexOf('\t\tfile_server'));
  for (const line of ['\t\trequest_header -If-Modified-Since\n', '\t\theader -Last-Modified\n']) {
    assert(files.includes(line), line);
    assert.equal(proxy.split(line).length, 2, 'nowhere else');
  }
});

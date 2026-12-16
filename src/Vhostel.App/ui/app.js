'use strict';

/**
 * Request channel to the host application. Calls resolve with the result
 * or reject with a message that can be shown to the user.
 */
const host = (() => {
  const pending = new Map();
  const listeners = [];
  let next = 1;
  window.chrome.webview.addEventListener('message', ({ data }) => {
    if (data.event) {
      listeners.forEach((listener) => listener(data));
      return;
    }
    const call = pending.get(data.id);
    pending.delete(data.id);
    if (data.error === undefined) call.resolve(data.result);
    else call.reject(Object.assign(new Error(data.error), { package: data.package }));
  });
  return {
    call: (method, args = {}) => new Promise((resolve, reject) => {
      pending.set(next, { resolve, reject });
      window.chrome.webview.postMessage({ id: next++, method, args });
    }),
    listen: (listener) => listeners.push(listener),
  };
})();

/** Dictionary of the current language; the Polish text is the key, so it is empty for Polish. */
let texts = {};

/** Translates a text, or a template literal whose values are inserted after the translation. */
function t(parts, ...values) {
  if (typeof parts === 'string') return texts[parts] ?? parts;
  const key = parts.reduce((result, part, index) => `${result}{${index - 1}}${part}`);
  return (texts[key] ?? key).replace(/\{(\d+)\}/g, (_, index) => values[index]);
}

/** Translates fixed texts of a component template: quoted literals, text between tags and labels. */
function localize(template) {
  const attribute = (text) => text.replaceAll('"', '&quot;');
  return template
    .replace(/'((?:[^'\\]|\\.)*)'/g, (all, key) => (key in texts ? `'${attribute(texts[key].replace(/['\\]/g, '\\$&'))}'` : all))
    .replace(/(>|\}\})([^<>{}]+)(?=<|\{\{)/g, (all, start, text) => { const key = text.trim(); return key in texts ? start + text.replace(key, () => texts[key]) : all; })
    .replace(/ (title|aria-label|placeholder|label)="([^"]+)"/g, (all, name, key) => (key in texts ? ` ${name}="${attribute(texts[key])}"` : all));
}

const { createApp, reactive, computed, ref, watch, onMounted, onUnmounted, nextTick } = Vue;

const ICONS = {
  home: 'M3 11l9-8 9 8M5 10v10h14V10M10 20v-6h4v6',
  globe: 'M12 3a9 9 0 100 18 9 9 0 000-18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18',
  box: 'M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9',
  pulse: 'M3 12h4l3-8 4 16 3-8h4',
  file: 'M6 3h8l4 4v14H6zM14 3v4h4M9 12h6M9 16h6',
  cog: 'M4 7h10M18 7h2M4 17h2M10 17h10M14 5v4M8 15v4',
  power: 'M12 3v9M6.5 7a8 8 0 1011 0',
  plus: 'M12 5v14M5 12h14',
  open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6',
  folder: 'M3 6h6l2 2h10v11H3z',
  term: 'M4 5h16v14H4zM8 10l2 2-2 2M13 14h3',
  trash: 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13',
  warn: 'M12 4l9 16H3zM12 10v4M12 17v.1',
  check: 'M5 12l5 5 9-10',
  down: 'M12 4v11M7 11l5 5 5-5M5 20h14',
  refresh: 'M20 11a8 8 0 10-2 6M20 5v6h-6',
  play: 'M8 5l11 7-11 7z',
  stop: 'M7 7h10v10H7z',
  copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
  heart: 'M12 20S4 15 4 9a4 4 0 018-1 4 4 0 018 1c0 6-8 11-8 11z',
  star: 'M12 4l2.4 5.2 5.6.7-4.1 3.9 1 5.6L12 16.6l-4.9 2.8 1-5.6L4 9.9l5.6-.7z',
  info: 'M12 3a9 9 0 100 18 9 9 0 000-18zM12 11v5M12 8v.1',
  db: 'M5 6c0-4 14-4 14 0v12c0 4-14 4-14 0zM5 6c0 4 14 4 14 0M5 12c0 4 14 4 14 0',
};

const store = reactive({
  ready: false, state: null, page: sessionStorage.getItem('page') ?? 'home', site: null, busy: {}, progress: {}, toasts: [], adding: false, need: null, editing: null, managing: null, log: '',
  theme: localStorage.getItem('theme') || 'dark',
});

const line = (version) => version.split('.').slice(0, 2).join('.');

function toast(text, bad = false) {
  const item = { id: Math.random(), text: t(text), bad };
  store.toasts.push(item);
  setTimeout(() => { store.toasts = store.toasts.filter((other) => other.id !== item.id); }, bad ? 9000 : 3600);
}

async function refresh() {
  store.state = await host.call('state');
  store.ready = true;
}

/** Runs an operation with a busy marker, a notification and a state refresh. */
async function act(key, method, args, success) {
  store.busy[key] = true;
  try {
    const result = await host.call(method, args);
    if (result?.warning) toast(result.warning, true);
    else if (success) toast(success);
    await refresh();
    return { result };
  } catch (error) {
    if (error.package) store.need = { id: error.package, retry: () => act(key, method, args, success) };
    else toast(error.message, true);
    await refresh();
    return null;
  } finally {
    delete store.busy[key];
  }
}

/** Address that opens in a browser right now: the domain, or the site's own IP while the hosts file lacks an entry. */
function addressOf(site) { return store.state.missingHosts.includes(site.domain) ? site.directUrl : site.url; }

const common = {
  computed: {
    sites() { return store.state.sites; },
    running() { return store.state.common.running; },
    processes() { return store.state.common.snapshot?.processes ?? []; },
    php() { return store.state.common.runtimes.filter((r) => r.component === 'php'); },
    lines() { return [...new Set(this.php.map((r) => line(r.version)))]; },
    web() { return !!store.state.common.snapshot?.web; },
    missingPackages() { return store.state.common.packages.filter((item) => !item.installed); },
  },
  methods: {
    t, addressOf,
    /** Progress of a download; unpacking follows it and reports nothing. */
    stage(key) { const percent = store.progress[key] ?? 0; return percent < 100 ? `${percent}%` : t('rozpakowywanie'); },
    live(domain) { return store.state.common.snapshot?.sites.find((site) => site.domain === domain); },
    problem(domain) { return store.state.common.snapshot?.problems.find((text) => text.startsWith(domain + ':')); },
    stateName(state) { return t({ sleeping: 'uśpiony, ruszy przy pierwszym wejściu', running: 'działa', starting: 'startuje', waiting: 'wznawianie', stopped: 'zatrzymany', failed: 'błąd' }[state]); },
  },
};

const Icon = { props: ['name'], setup: (props) => () => Vue.h('svg', { class: 'i', viewBox: '0 0 24 24', 'aria-hidden': 'true' }, [Vue.h('path', { d: ICONS[props.name] })]) };
const Toggle = {
  props: ['modelValue', 'label'], emits: ['update:modelValue'],
  template: `<button class="switch" :class="{ on: modelValue }" role="switch" :aria-checked="modelValue" :aria-label="label" @click="$emit('update:modelValue', !modelValue)"></button>`,
};

/** Text offered for copying into the configuration of an application. */
function connection(endpoint) {
  const { scheme, address, port, webPort, password } = endpoint;
  return {
    mysql: `DB_CONNECTION=mysql\nDB_HOST=${address}\nDB_PORT=${port}\nDB_USERNAME=root\nDB_PASSWORD=${password}`,
    postgres: `DB_CONNECTION=pgsql\nDB_HOST=${address}\nDB_PORT=${port}\nDB_USERNAME=postgres\nDB_PASSWORD=${password}`,
    mongodb: `MONGODB_URI=mongodb://${address}:${port}`,
    redis: `REDIS_HOST=${address}\nREDIS_PORT=${port}`,
    smtp: `MAIL_MAILER=smtp\nMAIL_HOST=${address}\nMAIL_PORT=${port}`,
  }[scheme] ?? `${address}:${port}${webPort ? ` ${webPort}` : ''}`;
}

/** Address of an installed web panel that manages the given server, or one of its databases. */
function panelsOf(endpoint, database = '') {
  const { common } = store.state;
  const tool = (id) => { const site = common.snapshot.sites.find((item) => item.domain.startsWith(id + '.')); return site && addressOf(site); };
  const panels = [];
  const driver = { mysql: ['server', 'root'], postgres: ['pgsql', 'postgres'] }[endpoint.scheme];
  if (endpoint.scheme === 'mysql' && tool('phpmyadmin')) {
    // phpMyAdmin numbers servers in the order in which its generated configuration lists them.
    const number = common.snapshot.processes.filter((item) => item.kind === 'service' && item.endpoint?.scheme === 'mysql').findIndex((item) => item.name === endpoint.name) + 1;
    panels.push({ label: 'phpMyAdmin', url: `${tool('phpmyadmin')}/index.php?server=${number}${database && `&route=/database/structure&db=${encodeURIComponent(database)}`}` });
  }
  if (driver && tool('adminer')) panels.push({ label: 'Adminer', url: `${tool('adminer')}/?${driver[0]}=${endpoint.address}:${endpoint.port}&username=${driver[1]}${database && `&db=${encodeURIComponent(database)}`}` });
  return panels;
}

/** One controllable item: a server, a background process or nginx with PHP. */
const ServiceRow = {
  mixins: [common],
  props: ['name', 'title', 'process', 'autostart', 'service', 'restartOnly'],
  computed: {
    state() { return this.process?.state ?? 'stopped'; },
    active() { return ['sleeping', 'running', 'starting', 'waiting'].includes(this.state); },
    busy() { return store.busy['control' + this.name]; },
    endpoint() { return this.process?.endpoint; },
    manageable() { return this.state === 'running' && ['mysql', 'postgres', 'redis'].includes(this.endpoint?.scheme); },
    panels() {
      if (!this.endpoint || this.state !== 'running') return [];
      const { address, webPort } = this.endpoint;
      return webPort ? [{ label: t('Otwórz'), url: `http://${address}:${webPort}` }] : panelsOf(this.endpoint);
    },
  },
  methods: {
    control(action) {
      const text = { start: t`Uruchomiono: ${this.title}.`, stop: t`Zatrzymano: ${this.title}.`, restart: t`Uruchomiono ponownie: ${this.title}.` }[action];
      return act('control' + this.name, 'control', { action, name: this.name }, text);
    },
    async copy() { await navigator.clipboard.writeText(connection(this.endpoint)); toast('Skopiowano dane połączenia do pliku .env.'); },
    manage() { store.managing = { service: this.name, name: '' }; },
    showLog() { store.log = this.name.replace(/[/#]/g, '-') + '.log'; store.page = 'logs'; },
  },
  template: `
  <div class="item service"><span class="dot" :class="state"></span>
    <div class="grow"><b class="ell">{{ title }}</b>
      <div v-if="process?.error" class="sub sel" style="color:var(--danger)">{{ process.error }}</div>
      <div v-else-if="endpoint" class="sub mono sel">{{ endpoint.address }}:{{ endpoint.port }}</div>
      <div v-else class="sub"><slot>{{ process?.processId ? 'PID ' + process.processId : state === 'sleeping' ? stateName(state) : 'nie działa' }}</slot></div></div>
    <span v-if="process?.restarts" class="badge warn">wznowienia: {{ process.restarts }}</span>
    <button v-if="manageable" class="btn sm" @click="manage"><icon name="db"/>{{ endpoint.scheme === 'redis' ? 'Zarządzaj' : 'Bazy danych' }}</button>
    <button v-for="panel in panels" :key="panel.label" class="btn sm" @click="act('open', 'openSite', { url: panel.url })"><icon name="open"/>{{ panel.label }}</button>
    <button v-if="endpoint" class="btn icon ghost" title="Kopiuj dane do .env" aria-label="Kopiuj dane do .env" @click="copy"><icon name="copy"/></button>
    <button v-if="service" class="btn icon ghost" title="Dziennik" aria-label="Dziennik" @click="showLog"><icon name="file"/></button>
    <button v-if="service" class="btn icon ghost" title="Ustawienia" aria-label="Ustawienia" @click="store.editing = name"><icon name="cog"/></button>
    <label v-if="autostart !== undefined" class="auto"><span>autostart</span><toggle :label="'Autostart: ' + title" :model-value="autostart" @update:model-value="act('auto' + name, 'serviceAutostart', { name, value: $event })"/></label>
    <div class="controls" role="group" :aria-label="title">
      <span v-if="busy" class="spin"></span>
      <template v-else>
        <button v-if="!restartOnly && !active" title="Uruchom" :aria-label="'Uruchom ' + title" @click="control('start')"><icon name="play"/></button>
        <button v-if="!restartOnly && active" title="Zatrzymaj" :aria-label="'Zatrzymaj ' + title" @click="control('stop')"><icon name="stop"/></button>
        <button v-if="active" title="Uruchom ponownie" :aria-label="'Uruchom ponownie ' + title" @click="control('restart')"><icon name="refresh"/></button>
      </template></div></div>`,
};

const ServiceList = {
  components: { ServiceRow }, mixins: [common],
  computed: {
    webProcess() {
      const own = this.processes.filter((item) => item.kind === 'web');
      if (!this.web) return null;
      return own.find((item) => !['running', 'sleeping'].includes(item.state)) ?? { state: 'running', restarts: own.reduce((sum, item) => sum + item.restarts, 0) };
    },
  },
  methods: {
    process(name) { return this.processes.find((item) => item.kind === 'service' && item.name === name); },
    titleOf(service) {
      const version = this.process(service.name)?.endpoint?.version ?? service.version;
      return `${service.title} ${version}`.trim() + (service.name === service.component ? '' : ` (${service.name})`);
    },
  },
  template: `
  <div class="list">
    <service-row name="web" title="Strony: nginx i PHP" :process="webProcess" :autostart="store.state.webAutostart">{{ web ? t\`Gotowe wersje PHP: \${lines.length}\` : 'nie działa' }}</service-row>
    <service-row v-for="item in store.state.services" :key="item.name" :name="item.name" :title="titleOf(item)" :process="process(item.name)" :autostart="item.autostart" :service="item"/>
  </div>`,
};

const HomePage = {
  components: { ServiceList }, mixins: [common],
  computed: {
    hasNginx() { return store.state.common.runtimes.some((r) => r.component === 'nginx'); },
    setupNeeded() { return !this.hasNginx || !this.php.length; },
  },
  methods: {
    toggle() { return act('power', this.running ? 'stop' : 'start', {}, this.running ? 'Zatrzymano wszystkie usługi.' : 'Usługi uruchomione.'); },
    async prepare() {
      store.busy.setup = true;
      if (!this.hasNginx) await act('nginx', 'install', { component: 'nginx', version: '' });
      if (!this.php.length) await act('php-8.5', 'install', { component: 'php', version: '8.5' });
      delete store.busy.setup;
    },
  },
  template: `
  <div class="page">
    <div class="card hero">
      <button class="power" :class="{ on: running, busy: store.busy.power }" :disabled="setupNeeded && !store.state.services.length" @click="toggle" :aria-label="running ? 'Zatrzymaj usługi' : 'Uruchom usługi'">
        <span v-if="store.busy.power" class="spin"></span><icon v-else name="power"/>
      </button>
      <div>
        <div class="eyebrow">Ten komputer</div>
        <h1>{{ !running ? 'Usługi są zatrzymane' : web ? 'Wszystko działa' : 'Działają wybrane usługi' }}</h1>
        <p class="sub">{{ running ? t('Adres lokalny niewidoczny w sieci:') + ' ' + store.state.address : 'Kliknij przycisk, aby uruchomić wszystko, co ma autostart.' }}</p>
        <button v-if="running" class="btn sm" style="margin-top:12px" :disabled="store.busy.restart" @click="act('restart', 'restart', {}, 'Uruchomiono ponownie.')"><span v-if="store.busy.restart" class="spin"></span><icon v-else name="refresh"/>Uruchom ponownie</button>
      </div>
      <div class="stats">
        <div class="stat"><b>{{ sites.filter((s) => s.enabled).length }}</b><span class="sub">strony</span></div>
        <div class="stat"><b>{{ php.length }}</b><span class="sub">wersje PHP</span></div>
        <div class="stat"><b>{{ processes.filter((p) => p.kind === 'service' && p.state === 'running').length }}<small>/{{ store.state.services.length }}</small></b><span class="sub">usługi</span></div>
      </div>
    </div>

    <div v-if="store.state.error" class="notice bad"><icon name="warn"/><span class="grow sel">{{ store.state.error }}</span></div>
    <div v-for="text in store.state.common.snapshot?.problems" class="notice bad"><icon name="warn"/><span class="grow sel">{{ text }}</span></div>

    <div v-if="setupNeeded" class="notice warn">
      <icon name="down"/><div class="grow"><b>Pierwsze uruchomienie</b><div class="sub">Potrzebne są nginx i co najmniej jedna wersja PHP. Pliki pochodzą z nginx.org i php.net.</div></div>
      <button class="btn main-btn" :disabled="store.busy.setup" @click="prepare"><span v-if="store.busy.setup" class="spin"></span>Pobierz nginx i PHP 8.5</button>
    </div>
    <div v-for="item in missingPackages.filter((p) => p.id === 'vc14')" :key="item.id" class="notice warn">
      <icon name="down"/><div class="grow"><b>Brakuje pakietu {{ item.name }}</b><div class="sub">Potrzebują go: {{ item.purpose }}.</div></div>
      <button class="btn" @click="store.need = { id: item.id }">Pobierz i zainstaluj</button>
    </div>
    <div v-if="store.state.missingHosts.length" class="notice warn">
      <icon name="globe"/><div class="grow"><b>Domeny nie są jeszcze w pliku hosts</b><div class="sub ell">{{ store.state.missingHosts.join(', ') }}</div><div class="sub">Do tego czasu otwierają się pod własnymi adresami IP.</div></div>
      <button class="btn" :disabled="store.busy.hosts" @click="act('hosts', 'hosts', {}, 'Domeny zapisane.')">Dopisz domeny</button>
    </div>
    <div v-if="store.state.staleHosts.length" class="notice warn">
      <icon name="globe"/><div class="grow"><b>W pliku hosts są wpisy usuniętych stron</b><div class="sub ell">{{ store.state.staleHosts.join(', ') }}</div></div>
      <button class="btn" :disabled="store.busy.hosts" @click="act('hosts', 'hosts', {}, 'Usunięto zbędne wpisy.')">Usuń wpisy</button>
    </div>
    <div v-if="!store.state.trusted && sites.some((s) => s.https)" class="notice warn">
      <icon name="warn"/><div class="grow"><b>Przeglądarka nie ufa jeszcze lokalnemu HTTPS</b><div class="sub">Windows zapyta o zgodę na dodanie certyfikatu utworzonego na tym komputerze.</div></div>
      <button class="btn" :disabled="store.busy.trust" @click="act('trust', 'trust', {}, 'Certyfikat jest zaufany.')">Zaufaj certyfikatowi</button>
    </div>

    <div class="duo"><div class="card">
      <div class="head"><h2>Usługi</h2><button class="btn sm" @click="store.page = 'services'"><icon name="plus"/>Dodaj usługę</button></div>
      <service-list style="margin-top:10px"/>
    </div>

    <div class="card">
      <div class="head"><h2>Twoje strony</h2><button class="btn sm" @click="store.adding = true" :disabled="setupNeeded"><icon name="plus"/>Dodaj stronę</button></div>
      <div class="list" style="margin-top:10px">
        <div v-for="site in sites" :key="site.domain" class="item">
          <span class="dot" :class="{ running: live(site.domain) }"></span>
          <div class="grow"><b>{{ site.domain }}</b><div class="sub ell mono">{{ site.path }}</div></div>
          <span class="badge">{{ site.profile }}</span>
          <span class="badge info">PHP {{ live(site.domain)?.php ?? (site.php || 'domyślne') }}</span>
          <button class="btn icon ghost" title="Ustawienia strony" aria-label="Ustawienia strony" @click="store.site = site.domain; store.page = 'sites'"><icon name="cog"/></button>
          <button class="btn sm" :disabled="!live(site.domain)" @click="act('open', 'openSite', { url: addressOf(live(site.domain)) })"><icon name="open"/>Otwórz</button>
        </div>
        <p v-if="!sites.length" class="sub" style="padding:14px 0">Nie ma jeszcze żadnej strony. Wskaż katalog z WordPressem, Joomlą albo dowolnym projektem PHP.</p>
      </div>
    </div>
    </div>
  </div>`,
};

/** Removes hosts entries of deleted sites; Windows asks for consent, and a refusal leaves a notice on the home page. */
function cleanHosts() { if (store.state.staleHosts.length) act('hosts', 'hosts', {}, 'Usunięto też wpis z pliku hosts.'); }

/** Choice of the directory visible in the browser, for projects that keep their code outside of it. */
const DocrootField = {
  props: ['path', 'modelValue'], emits: ['update:modelValue'],
  data: () => ({ found: [] }),
  watch: { path: { immediate: true, async handler(path) { this.found = await host.call('publicDirectories', { path }); } } },
  computed: {
    full() { return this.modelValue === '.' ? this.path : `${this.path}\\${this.modelValue.replaceAll('/', '\\')}`; },
    options() { return [...new Set(['.', ...this.found, this.modelValue])]; },
  },
  methods: {
    async pick() {
      try { const value = await host.call('pickDocroot', { path: this.path }); if (value) this.$emit('update:modelValue', value); } catch (error) { toast(error.message, true); }
    },
  },
  template: `
  <div class="field"><span>Root folder</span>
    <div class="chips"><button v-for="option in options" :key="option" class="chip" :class="{ on: option === modelValue }" @click="option !== modelValue && $emit('update:modelValue', option)">{{ option === '.' ? 'cały katalog strony' : option }}</button><button class="chip" @click="pick">wskaż inny</button></div>
    <small class="sub">Podkatalog, z którego serwer wydaje pliki: <span class="mono sel">{{ full }}</span>. W Laravelu jest to public, a reszta katalogu strony pozostaje niedostępna z przeglądarki.</small></div>`,
};

const SitesPage = {
  components: { DocrootField }, mixins: [common],
  data: () => ({ search: '', tab: 'general', text: '', saved: '', effective: null, removing: false }),
  computed: {
    shown() { return this.sites.filter((site) => (site.domain + site.path).toLowerCase().includes(this.search.toLowerCase())); },
    current() { return this.sites.find((site) => site.domain === store.site) ?? this.sites[0]; },
    servers() { return this.processes.filter((item) => item.state === 'running' && ['mysql', 'postgres'].includes(item.endpoint?.scheme)); },
    inHosts() { return !store.state.missingHosts.includes(this.current.domain); },
    active() { return this.current.php || (store.state.defaultPhp || ''); },
    missingPhp() { const wanted = this.current.php; return wanted && !this.php.some((r) => r.version === wanted || r.version.startsWith(wanted + '.')); },
  },
  watch: {
    'current.domain': { immediate: true, handler() { this.tab = 'general'; this.removing = false; } },
    async tab(tab) {
      if (tab === 'config') this.text = this.saved = await host.call('siteText', { domain: this.current.domain });
      if (tab === 'effective') {
        this.effective = null;
        try { this.effective = await host.call('effective', { domain: this.current.domain }); } catch (error) { toast(error.message, true); this.tab = 'general'; }
      }
    },
  },
  methods: {
    async manage(service) { store.managing = { service, name: await host.call('suggestDatabase', { domain: this.current.domain }) }; },
    setPhp(version) { if (version !== this.active) act('php', 'setPhp', { domain: this.current.domain, version }, t`${this.current.domain} używa PHP ${version}.`); },
    setDocroot(docroot) { act('docroot', 'setDocroot', { domain: this.current.domain, docroot }, 'Zmieniono root folder.'); },
    flag(key, value) { act(key, 'setFlag', { domain: this.current.domain, key, value }); },
    async save() { if (await act('save', 'saveSite', { domain: this.current.domain, text: this.text }, 'Zapisano ustawienia.')) this.saved = this.text; },
    async remove() { if (await act('remove', 'removeSite', { domain: this.current.domain }, 'Usunięto stronę. Pliki projektu pozostały.')) { store.site = null; cleanHosts(); } },
  },
  template: `
  <div class="page">
    <div class="head"><div><h1>Strony</h1><p class="sub">Każda ma własną wersję PHP i własne ustawienia.</p></div>
      <button class="btn main-btn" @click="store.adding = true" :disabled="!php.length"><icon name="plus"/>Dodaj stronę</button></div>
    <div v-if="!sites.length" class="card empty"><icon name="globe"/><h2>Dodaj pierwszą stronę</h2><p class="sub">Wystarczy wskazać katalog. Vhostel rozpozna WordPressa, Joomlę, Laravela i Symfony.</p></div>
    <div v-else class="split">
      <div class="card site-list">
        <input class="input" v-model="search" placeholder="Szukaj strony" aria-label="Szukaj strony" style="margin-bottom:6px">
        <button v-for="site in shown" :key="site.domain" class="site" :class="{ on: site === current }" @click="store.site = site.domain">
          <span class="avatar">{{ site.domain.slice(0, 2) }}</span>
          <span class="grow"><b class="ell">{{ site.domain }}</b><small>{{ site.profile }} · PHP {{ live(site.domain)?.php ?? (site.php || 'domyślne') }}</small></span>
          <span class="dot" :class="{ running: live(site.domain), failed: problem(site.domain) }"></span>
        </button>
      </div>
      <div class="card grid" style="gap:18px">
        <div class="row">
          <div class="grow"><h2 class="ell" style="font-size:20px">{{ current.domain }}</h2><div class="sub mono ell sel">{{ current.path }}</div></div>
          <button class="btn icon" title="Otwórz katalog" aria-label="Otwórz katalog" @click="act('dir', 'openFolder', { domain: current.domain })"><icon name="folder"/></button>
          <button class="btn icon" title="Terminal z PHP tej strony" aria-label="Terminal z PHP tej strony" @click="act('term', 'terminal', { domain: current.domain })"><icon name="term"/></button>
          <button class="btn main-btn" :disabled="!live(current.domain)" @click="act('open', 'openSite', { url: addressOf(live(current.domain)) })"><icon name="open"/>Otwórz</button>
        </div>
        <div v-if="problem(current.domain)" class="notice bad"><icon name="warn"/><span class="grow sel">{{ problem(current.domain) }}</span></div>
        <div v-if="missingPhp" class="notice warn"><icon name="down"/><span class="grow">Ta strona używa PHP {{ current.php }}, którego nie ma na tym komputerze.</span>
          <button class="btn sm" :disabled="store.busy['php' + current.php]" @click="act('php' + current.php, 'install', { component: 'php', version: current.php }, 'Pobrano PHP ' + current.php + '.')"><span v-if="store.busy['php' + current.php]" class="spin"></span>Pobierz PHP {{ current.php }}</button></div>
        <div class="seg" style="justify-self:start">
          <button v-for="[id, name] in [['general', 'Ogólne'], ['config', 'Konfiguracja'], ['effective', 'Wynik']]" :class="{ on: tab === id }" @click="tab = id">{{ name }}</button>
        </div>

        <div v-if="tab === 'general'" class="grid">
          <div class="field"><span>Wersja PHP</span>
            <div class="chips"><button v-for="version in lines" class="chip" :class="{ on: active === version || line(active || '0.0') === version }" :disabled="store.busy.php" @click="setPhp(version)">{{ version }}</button></div>
            <span v-if="!active">Używana jest domyślna: {{ live(current.domain)?.php ?? php[0]?.version }}</span></div>
          <div class="field"><span>Katalog strony</span>
            <div class="row"><input class="input mono" :value="current.path" readonly aria-label="Katalog strony"><button class="btn" :disabled="store.busy.path" @click="act('path', 'pickPath', { domain: current.domain })"><icon name="folder"/>Zmień</button></div>
            <small class="sub">Tu leżą wszystkie pliki projektu.</small></div>
          <docroot-field :path="current.path" :model-value="current.docroot" @update:model-value="setDocroot"/>
          <div class="field"><span>Baza danych</span>
            <div v-if="servers.length" class="chips"><button v-for="server in servers" :key="server.name" class="chip" @click="manage(server.name)"><icon name="db" style="width:14px;height:14px"/>{{ server.name }}</button></div>
            <div v-else class="row"><button class="btn sm" @click="store.page = 'services'"><icon name="db"/>Przejdź do usług</button></div>
            <small class="sub">{{ servers.length ? 'Wybierz serwer, aby utworzyć bazę dla tej strony.' : 'Żaden serwer baz danych nie działa.' }}</small></div>
          <div><div class="setting"><div><b>Adres</b><span class="sub">{{ inHosts ? 'Domena jest w pliku hosts.' : t('Domeny nie ma w pliku hosts, więc strona otwiera się pod adresem:') + ' ' + (live(current.domain)?.directUrl ?? 'IP') }}</span></div>
              <span v-if="inHosts" class="badge ok">{{ current.domain }}</span><button v-else class="btn sm" :disabled="store.busy.hosts" @click="act('hosts', 'hosts', {}, 'Domeny zapisane.')">Dopisz domenę</button></div>
            <div class="setting"><div><b>HTTPS</b><span class="sub">Zwykłe adresy http są przekierowywane.</span></div><toggle label="HTTPS" :model-value="current.https" @update:model-value="flag('https', $event)"/></div>
            <div class="setting"><div><b>Izolacja strony</b><span class="sub">PHP tej strony ma własne procesy, sesje i pliki tymczasowe, a pliki czyta i zapisuje tylko w katalogu strony.</span></div><toggle label="Izolacja strony" :model-value="current.isolate" @update:model-value="flag('isolate', $event)"/></div>
            <div class="setting"><div><b>Strona włączona</b><span class="sub">Wyłączona nie zużywa zasobów i zachowuje ustawienia.</span></div><toggle label="Strona włączona" :model-value="current.enabled" @update:model-value="flag('enabled', $event)"/></div>
            <div class="setting"><div><b>Usuń z Vhostela</b><span class="sub">Zniknie też wpis w pliku hosts. Pliki projektu pozostaną na dysku.</span></div>
              <span v-if="removing" class="row"><button class="btn sm ghost" @click="removing = false">Anuluj</button><button class="btn sm bad" @click="remove">Usuń {{ current.domain }}</button></span>
              <button v-else class="btn sm bad" @click="removing = true"><icon name="trash"/>Usuń</button></div></div>
        </div>

        <div v-else-if="tab === 'config'" class="grid">
          <p class="sub">Rozszerzenia, zmienne, dowolne dyrektywy <b>php.ini</b> i <b>nginx</b> oraz procesy w tle. Przykłady są na dole pliku.</p>
          <textarea class="code" v-model="text" spellcheck="false" aria-label="Ustawienia strony" @keydown.ctrl.s.prevent="save"></textarea>
          <div class="row" style="justify-content:flex-end"><button class="btn ghost" :disabled="text === saved" @click="text = saved">Cofnij</button>
            <button class="btn main-btn" :disabled="text === saved || store.busy.save" @click="save"><span v-if="store.busy.save" class="spin"></span>Sprawdź i zapisz</button></div>
        </div>

        <div v-else class="grid">
          <p class="sub">Dokładnie to, co dostają PHP i nginx po złożeniu wszystkich warstw.</p>
          <div v-if="!effective" class="empty"><span class="spin"></span></div>
          <template v-else><div class="eyebrow">php.ini</div><pre class="code">{{ effective.ini }}</pre><div class="eyebrow">nginx</div><pre class="code">{{ effective.nginx }}</pre></template>
        </div>
      </div>
    </div>
  </div>`,
};

const VersionsPage = {
  mixins: [common],
  data: () => ({ offers: [], nginxOffers: [], loading: true, failed: '' }),
  computed: {
    cards() {
      const lines = [...new Set([...this.offers.map(line), ...this.lines])];
      const order = (a, b) => b.split('.').reduce((sum, part) => sum * 100 + +part, 0) - a.split('.').reduce((sum, part) => sum * 100 + +part, 0);
      return lines.sort(order).map((id) => {
        const installed = this.php.filter((r) => line(r.version) === id);
        const latest = this.offers.find((version) => line(version) === id);
        return { id, installed, latest, update: latest && !installed.some((r) => r.version === latest) };
      });
    },
    nginx() { return store.state.common.runtimes.filter((r) => r.component === 'nginx'); },
  },
  async mounted() {
    try {
      [this.offers, this.nginxOffers] = await Promise.all([host.call('available', { component: 'php' }), host.call('available', { component: 'nginx' })]);
    } catch (error) { this.failed = error.message; }
    this.loading = false;
  },
  methods: {
    async install(component, version) {
      await act(component + version, 'install', { component, version }, t`Zainstalowano ${component === 'php' ? 'PHP' : component} ${version}.`);
      delete store.progress[component + version];
    },
    async add(method) {
      const answer = await act('import', method, { component: 'php' });
      if (answer?.result) toast(t`Dodano PHP ${answer.result.version}.`);
    },
    remove(runtime) { act(runtime.store, 'uninstall', { store: runtime.store }, runtime.linked ? 'Odłączono wersję. Jej katalog pozostał.' : 'Usunięto wersję.'); },
  },
  template: `
  <div class="page">
    <div class="head"><div><h1>Wersje</h1><p class="sub">Wiele wersji działa obok siebie. Pobieranie tylko z php.net i nginx.org.</p></div>
      <div class="row"><button class="btn" :disabled="store.busy.import" @click="add('importFolder')"><icon name="folder"/>Dodaj katalog</button><button class="btn" :disabled="store.busy.import" @click="add('importZip')"><icon name="box"/>Dodaj ZIP</button></div></div>
    <div v-if="failed" class="notice bad"><icon name="warn"/><span class="grow sel">{{ failed }}</span></div>
    <div class="grid versions">
      <div v-for="card in cards" :key="card.id" class="card version lift" :class="{ have: card.installed.length }">
        <div class="row"><span class="grow"><span class="sub">PHP</span><div class="num">{{ card.id }}</div></span>
          <span v-if="card.installed.length" class="badge ok"><icon name="check" style="width:13px;height:13px"/>gotowa</span></div>
        <div v-for="runtime in card.installed" class="row">
          <span class="mono grow ell" :title="runtime.directory">{{ runtime.version }}<span v-if="runtime.linked" class="sub"> z dysku</span></span>
          <button class="btn icon ghost sm bad" :aria-label="'Usuń PHP ' + runtime.version" title="Usuń" @click="remove(runtime)"><icon name="trash" style="width:15px;height:15px"/></button></div>
        <button v-if="card.update" class="btn sm foot" :disabled="store.busy['php' + card.latest]" @click="install('php', card.latest)">
          <template v-if="store.busy['php' + card.latest]"><span class="spin"></span>{{ stage('php' + card.latest) }}</template>
          <template v-else><icon name="down"/>{{ card.installed.length ? 'Dodaj ' : 'Pobierz ' }}{{ card.latest }}</template></button>
        <span v-if="store.busy['php' + card.latest]" class="bar" :style="{ width: (store.progress['php' + card.latest] ?? 0) + '%' }"></span>
      </div>
      <div v-if="loading" class="card empty"><span class="spin"></span><span class="sub">Sprawdzam oficjalną listę</span></div>
    </div>
    <div class="card"><h2>nginx</h2><div class="list" style="margin-top:8px">
      <div v-for="runtime in nginx" class="item"><span class="mono grow">{{ runtime.version }}</span><span class="badge ok">gotowa</span></div>
      <div v-if="nginxOffers[0] && !nginx.some((r) => r.version === nginxOffers[0])" class="item"><span class="mono grow">{{ nginxOffers[0] }}</span>
        <button class="btn sm" :disabled="store.busy['nginx' + nginxOffers[0]]" @click="install('nginx', nginxOffers[0])"><icon name="down"/>Pobierz</button></div></div></div>
  </div>`,
};

const ServicesPage = {
  components: { ServiceRow, ServiceList }, mixins: [common],
  data: () => ({ offers: {}, open: '', instance: null }),
  computed: {
    workers() { return this.processes.filter((item) => item.kind === 'worker'); },
    parts() { return this.processes.filter((item) => item.kind === 'web'); },
    chosen() { return store.state.common.components.find((item) => item.id === this.open); },
  },
  methods: {
    installed(id) { return store.state.common.runtimes.filter((r) => r.component === id); },
    has(component, version) { return this.installed(component.id).some((r) => r.version === version); },
    lineOf(component, version) { return version.split('.').slice(0, component.lineParts).join('.'); },
    /** Newest version of every release line. */
    choices(component) {
      const seen = new Set();
      return (this.offers[component.id] ?? []).filter((version) => { const id = this.lineOf(component, version); return !seen.has(id) && seen.add(id); }).slice(0, component.perLine ? 8 : 1);
    },
    async newInstance(component) {
      const suggestion = await host.call('suggestService', { component: component.id });
      this.instance = { component, ...suggestion, version: this.installed(component.id)[0].version };
    },
    async addInstance() {
      const { component, name, version, port } = this.instance;
      if (await act('instance', 'addService', { component: component.id, name, version, port: port || 0 }, t`Dodano usługę ${name}.`)) this.instance = null;
    },
    async show(component) {
      this.open = component.id;
      if (this.offers[component.id]) return;
      try { this.offers[component.id] = await host.call('available', { component: component.id }); } catch (error) { toast(error.message, true); this.open = ''; }
    },
    async install(component, version) {
      const key = component.id + version;
      await act(key, 'install', { component: component.id, version }, t`Gotowe: ${component.name} ${version}.`);
      delete store.progress[key];
    },
    async add(component, method) {
      const answer = await act('import', method, { component: component.id });
      if (answer?.result) toast(t`Dodano ${component.name} ${answer.result.version}.`);
    },
    remove(runtime, component) { act(runtime.store, 'uninstall', { store: runtime.store }, t`Usunięto ${component.name} ${runtime.version}.`); },
  },
  template: `
  <div class="page">
    <div class="head"><div><h1>Usługi</h1><p class="sub">Vhostel uruchamia je z Windows, pilnuje i wznawia po awarii.</p></div>
      <div class="row"><button class="btn" :disabled="!running || store.busy.reload" @click="act('reload', 'reload', {}, 'Konfiguracja przeładowana.')"><icon name="refresh"/>Przeładuj ustawienia</button>
        <button class="btn" :class="{ 'main-btn': !running }" :disabled="store.busy.power" @click="act('power', running ? 'stop' : 'start', {}, running ? 'Zatrzymano wszystkie usługi.' : 'Usługi uruchomione.')"><span v-if="store.busy.power" class="spin"></span><icon v-else :name="running ? 'stop' : 'play'"/>{{ running ? 'Zatrzymaj wszystko' : 'Uruchom' }}</button></div></div>
    <div class="card"><service-list/></div>
    <div v-if="workers.length" class="card"><h2>Procesy stron</h2><div class="list" style="margin-top:8px"><service-row v-for="item in workers" :key="item.name" :name="item.name" :title="item.name" :process="item"/></div></div>

    <div><h2>Dodaj usługę</h2><p class="sub">Pliki pochodzą od producentów. Kilka wersji tej samej bazy działa obok siebie, każda z własnymi danymi.</p></div>
    <div class="grid versions">
      <div v-for="component in store.state.common.components" :key="component.id" class="card version" :class="{ have: installed(component.id).length }">
        <div class="row"><span class="avatar"><icon :name="component.perLine ? 'db' : 'box'"/></span><b class="grow">{{ component.name }}</b><span v-if="installed(component.id).length" class="badge ok">jest</span></div>
        <p class="sub">{{ component.description }}</p>
        <div v-for="runtime in installed(component.id)" :key="runtime.store" class="row"><span class="mono grow">{{ runtime.version }}</span>
          <button class="btn icon ghost sm bad" title="Usuń" :aria-label="'Usuń ' + component.name + ' ' + runtime.version" @click="remove(runtime, component)"><icon name="trash" style="width:15px;height:15px"/></button></div>
        <button v-if="component.service && installed(component.id).length" class="btn sm" @click="newInstance(component)"><icon name="plus"/>Nowa instancja</button>
        <button class="btn sm foot" @click="show(component)"><icon name="down"/>{{ installed(component.id).length ? 'Inne wersje' : 'Wybierz wersję' }}</button>
      </div>
    </div>

    <teleport to="body"><transition name="modal"><div v-if="chosen" class="modal" @mousedown.self="open = ''" @keydown.esc="open = ''"><div class="dialog" role="dialog" aria-modal="true" :aria-label="chosen.name">
      <div><div class="eyebrow">Wersje od producenta</div><h2>{{ chosen.name }}</h2><p class="sub">{{ chosen.description }}</p></div>
      <p v-if="chosen.notice" class="sub">{{ chosen.notice }}</p>
      <span v-if="!offers[chosen.id]" class="spin"></span>
      <div v-else class="chips"><button v-for="version in choices(chosen)" :key="version" class="chip" :class="{ on: has(chosen, version) }" :disabled="store.busy[chosen.id + version] || has(chosen, version)" @click="install(chosen, version)"><span>{{ version }}</span><span v-if="store.busy[chosen.id + version]" class="progress">{{ stage(chosen.id + version) }}</span></button></div>
      <div class="row"><button class="btn sm ghost" :disabled="store.busy.import" @click="add(chosen, 'importFolder')">z katalogu</button><button class="btn sm ghost" :disabled="store.busy.import" @click="add(chosen, 'importZip')">z pliku ZIP</button><span class="grow"></span><button class="btn" @click="open = ''">Zamknij</button></div>
    </div></div></transition></teleport>

    <teleport to="body"><transition name="modal"><div v-if="instance" class="modal" @mousedown.self="instance = null" @keydown.esc="instance = null"><div class="dialog" role="dialog" aria-modal="true" aria-label="Nowa instancja">
      <div><div class="eyebrow">Nowa instancja</div><h2>{{ instance.component.name }}</h2><p class="sub">Osobny serwer z własnym portem, danymi i ustawieniami.</p></div>
      <label class="field"><span>Nazwa</span><input class="input mono" v-model.trim="instance.name" spellcheck="false"></label>
      <label class="field"><span>Port</span><input class="input mono" type="number" min="1" max="65535" v-model.number="instance.port"></label>
      <div v-if="installed(instance.component.id).length > 1" class="field"><span>Wersja</span><div class="chips"><button v-for="runtime in installed(instance.component.id)" :key="runtime.store" class="chip" :class="{ on: instance.version === runtime.version }" @click="instance.version = runtime.version">{{ runtime.version }}</button></div></div>
      <div class="row" style="justify-content:flex-end"><button class="btn ghost" @click="instance = null">Anuluj</button><button class="btn main-btn" :disabled="!instance.name || store.busy.instance" @click="addInstance"><span v-if="store.busy.instance" class="spin"></span>Dodaj i uruchom</button></div>
    </div></div></transition></teleport>

    <div v-if="parts.length" class="card"><h2>nginx i pule PHP</h2><div class="list" style="margin-top:8px"><service-row v-for="item in parts" :key="item.name" :name="item.name" :title="item.name" :process="item" :restart-only="true"/></div></div>
  </div>`,
};

const LOG_GROUPS = ['Program', 'Strony', 'Usługi', 'PHP'];

const LogsPage = {
  mixins: [common],
  data: () => ({ files: [], name: store.log, text: '', timer: 0, query: '', onlyProblems: false }),
  async mounted() { store.log = ''; await this.load(); this.timer = setInterval(() => { if (!document.hidden) this.load(); }, 2000); },
  unmounted() { clearInterval(this.timer); },
  watch: { name() { this.text = ''; this.load(); } },
  computed: {
    groups() {
      const known = this.files.filter((file) => file.size > 0 || file.name === this.name).map((file) => ({ ...file, ...this.describe(file.name) }));
      return LOG_GROUPS.map((group) => ({ group, files: known.filter((file) => file.group === group) })).filter((item) => item.files.length);
    },
    entries() {
      const query = this.query.trim().toLowerCase();
      return this.text.split('\n').filter(Boolean).map((text) => ({ text, level: this.level(text) }))
        .filter((entry) => (!query || entry.text.toLowerCase().includes(query)) && (!this.onlyProblems || entry.level));
    },
  },
  methods: {
    level(text) {
      if (/\[(error|crit|alert|emerg)\]|fatal|exception|błąd|" 5\d\d /i.test(text)) return 'bad';
      return /\[warn\]|warning|deprecated|notice|problem|" 4\d\d /i.test(text) ? 'warn' : '';
    },
    /** Turns a file name into a label and the group it is listed under. */
    describe(file) {
      const name = file.replace(/\.log$/, '');
      const site = name.match(/^(.+\..+)-(access|error)$/);
      if (site) return { group: 'Strony', title: site[1], note: site[2] === 'access' ? 'wejścia' : 'błędy' };
      const php = name.match(/^php-cgi-(\w+)-(\d+)$/);
      if (php) {
        const version = this.processes.find((item) => item.name.includes(`[${php[1]}]`))?.name.match(/^php (\S+)/)?.[1];
        return { group: 'PHP', title: version ? `PHP ${version}` : 'PHP', note: t`pula ${php[1]}${php[2] === '1' ? '' : ` #${php[2]}`}` };
      }
      if (name === 'vhostel' || name.startsWith('nginx')) return { group: 'Program', title: name === 'vhostel' ? 'Vhostel' : 'nginx', note: name === 'nginx-error' ? 'błędy' : 'praca' };
      if (/^php-/.test(name)) return { group: 'PHP', title: name.replace(/^php-/, 'PHP '), note: 'błędy' };
      return { group: store.state.services.some((item) => item.name === name) ? 'Usługi' : 'Strony', title: name, note: 'proces' };
    },
    async load() {
      this.files = await host.call('logs');
      if (!this.files.some((file) => file.name === this.name)) this.name = (this.files.find((file) => file.size > 0) ?? this.files[0])?.name ?? '';
      if (!this.name) return;
      const name = this.name;
      const text = await host.call('logTail', { name });
      if (name !== this.name || text === this.text) return;
      const view = this.$refs.view;
      const follow = !view || view.scrollHeight - view.scrollTop - view.clientHeight < 40;
      this.text = text;
      await nextTick();
      if (follow && this.$refs.view) this.$refs.view.scrollTop = this.$refs.view.scrollHeight;
    },
  },
  template: `
  <div class="page fill">
    <div class="head"><div><h1>Dzienniki</h1><p class="sub">Odświeżają się na żywo.</p></div>
      <div v-if="files.length" class="row"><input class="input" style="width:260px" v-model="query" type="search" placeholder="Szukaj w dzienniku" aria-label="Szukaj w dzienniku">
        <button class="chip" :class="{ on: onlyProblems }" :aria-pressed="onlyProblems" @click="onlyProblems = !onlyProblems">tylko problemy</button></div></div>
    <div v-if="!files.length" class="card empty"><icon name="file"/><h2>Brak wpisów</h2></div>
    <div v-else class="split"><div class="card site-list"><template v-for="item in groups" :key="item.group"><div class="group">{{ t(item.group) }}</div>
        <button v-for="file in item.files" :key="file.name" class="site" :class="{ on: file.name === name }" :title="file.name" @click="name = file.name"><span class="grow ell"><b class="ell">{{ file.title }}</b><small>{{ t(file.note) }}</small></span><small>{{ Math.ceil(file.size / 1024) }} KB</small></button></template></div>
      <div ref="view" class="card log" tabindex="0" :aria-label="'Dziennik ' + name">
        <div v-for="(entry, index) in entries" :key="index" class="line" :class="entry.level">{{ entry.text }}</div>
        <div v-if="!entries.length" class="empty"><icon name="file"/><span class="sub">{{ text ? 'Nic nie pasuje do filtra.' : 'Ten dziennik jest pusty.' }}</span></div>
      </div></div>
  </div>`,
};

const LANGUAGES = [['pl', 'Polski'], ['en', 'English'], ['de', 'Deutsch']];

const SettingsPage = {
  mixins: [common],
  data: () => ({ text: '', saved: '', LANGUAGES, language: document.documentElement.lang }),
  async mounted() { this.text = this.saved = await host.call('settingsText'); },
  computed: {
    auto() { return store.state.common.autostart; },
    /** Offered times together with one entered by hand; the last button turns sleeping off. */
    idle() { return [...new Set([5, 10, 30, 60, store.state.phpIdleMinutes])].filter(Boolean).sort((a, b) => a - b).concat(0); },
  },
  methods: {
    /** Templates are translated when the page loads, therefore the change reloads it and returns to the same place. */
    async setLanguage(code) { if (code !== this.language && await act('language', 'setLanguage', { code })) { sessionStorage.setItem('page', 'settings'); location.reload(); } },
    async setIdle(minutes) { if (await act('idle', 'setIdle', { minutes: String(minutes) }, 'Zapisano ustawienia.')) this.text = this.saved = await host.call('settingsText'); },
    setAuto(change) { act('auto', 'autostart', { ...this.auto, ...change }); },
    async save() { if (await act('settings', 'saveSettings', { text: this.text }, 'Zapisano ustawienia.')) this.saved = this.text; },
  },
  template: `
  <div class="page">
    <h1>Ustawienia</h1>
    <div class="card">
      <div class="setting"><div><b>Uruchamiaj usługi z Windows</b><span class="sub">Po zalogowaniu wystartuje wszystko, co ma włączony autostart.</span></div><toggle label="Uruchamiaj usługi z Windows" :model-value="auto.services" @update:model-value="setAuto({ services: $event })"/></div>
      <div class="setting"><div><b>Uruchamiaj program z Windows</b><span class="sub">Ikona przy zegarze będzie gotowa od razu, a okno pozostanie schowane.</span></div><toggle label="Uruchamiaj program z Windows" :model-value="auto.tray" @update:model-value="setAuto({ tray: $event })"/></div>
      <div class="setting"><div><b>Katalog danych</b><span class="sub mono sel">{{ store.state.common.home }}</span></div><button class="btn sm" @click="act('dir', 'openFolder', { domain: '' })"><icon name="folder"/>Otwórz</button></div>
    </div>
    <div class="card"><div class="setting"><div><b>Usypianie PHP</b><span class="sub">Po takim czasie bez ruchu na stronach PHP zwalnia pamięć, a przy następnym wejściu startuje sam. Zamknięcie okna programu nie ma na to wpływu.</span></div>
      <div class="seg"><button v-for="minutes in idle" :key="minutes" :class="{ on: store.state.phpIdleMinutes === minutes }" @click="setIdle(minutes)">{{ minutes ? minutes + ' min' : 'nigdy' }}</button></div></div></div>
    <div class="card"><div class="setting"><div><b>Język</b><span class="sub">Dotyczy okna, powiadomień i terminala.</span></div>
      <div class="seg"><button v-for="[code, name] in LANGUAGES" :key="code" :class="{ on: language === code }" :lang="code" @click="setLanguage(code)">{{ name }}</button></div></div></div>
    <div class="card"><h2>Pakiety Windows</h2><p class="sub">Wymagane przez niektóre wersje. Pobierane bezpośrednio od Microsoft.</p><div style="margin-top:8px">
      <div v-for="item in store.state.common.packages" :key="item.id" class="setting"><div><b>{{ item.name }}</b><span class="sub">Dla: {{ item.purpose }}</span></div>
        <span v-if="item.installed" class="badge ok">zainstalowany</span><button v-else class="btn sm" @click="store.need = { id: item.id }"><icon name="down"/>Pobierz i zainstaluj</button></div></div></div>
    <div class="card grid"><div><h2>Ustawienia globalne</h2><p class="sub">Dotyczą wszystkich stron. Ustawienia strony mają pierwszeństwo.</p></div>
      <textarea class="code" v-model="text" spellcheck="false" aria-label="Ustawienia globalne" @keydown.ctrl.s.prevent="save"></textarea>
      <div class="row" style="justify-content:flex-end"><button class="btn ghost" :disabled="text === saved" @click="text = saved">Cofnij</button><button class="btn main-btn" :disabled="text === saved || store.busy.settings" @click="save">Sprawdź i zapisz</button></div></div>
  </div>`,
};

const LINKS = {
  site: 'https://beziworld.eu',
  repository: 'https://github.com/Beziworld/vhostel',
  issues: 'https://github.com/Beziworld/vhostel/issues',
  releases: 'https://github.com/Beziworld/vhostel/releases',
  /** Donation page; the button is hidden while the address is empty. */
  donate: 'https://suppi.pl/kamilcwiertnia',
};

const QUESTIONS = [
  ['Czy potrzebuję innego pakietu z serwerem?', 'Nie. Vhostel sam pobiera nginx, PHP i bazy od ich producentów. Może też działać obok innego pakietu, bo używa własnego adresu 127.77.0.1.'],
  ['Gdzie są wersje PHP, bazy i ustawienia?', 'W podkatalogu environment katalogu, w którym zainstalowano program. Odinstalowanie go nie usuwa.'],
  ['Dlaczego PHP jest „uśpiony”?', 'Tak oszczędza pamięć. Zasypia po 10 minutach bez ruchu na stronach i startuje sam przy następnym wejściu. W Ustawieniach można zmienić ten czas albo wyłączyć usypianie. Zamknięcie okna programu nie ma na to wpływu.'],
  ['Jak połączyć aplikację z bazą?', 'Przy działającej usłudze kliknij ikonę kopiowania. Skopiują się adres, port i dane logowania w formacie pliku .env.'],
  ['Gdzie trafia poczta wysłana ze strony?', 'Gdy działa Mailpit, wiadomości z funkcji mail() zatrzymują się w nim i nie wychodzą do internetu. Aplikacja z własnym SMTP wymaga wpisania adresu Mailpita.'],
  ['Dlaczego katalog programu nie może mieć polskich znaków?', 'PHP dla Windows nie wczytuje rozszerzeń z takich ścieżek. Same projekty mogą leżeć w dowolnym katalogu.'],
];

const AboutPage = {
  mixins: [common],
  data: () => ({ info: null, tab: 'opis', LINKS, QUESTIONS, TABS: [['opis', 'Opis'], ['zmiany', 'Dziennik zmian'], ['pytania', 'Pytania'], ['autor', 'Autor'], ['wsparcie', 'Wsparcie'], ['licencje', 'Licencje']] }),
  async mounted() { this.info = await host.call('about'); },
  computed: {
    releases() {
      return this.info.changelog.split(/^## /m).slice(1).map((part) => {
        const [title, ...rest] = part.split('\n');
        const [, version, date] = title.match(/^\[(.+?)\](?: - (.+))?/) ?? [null, title, ''];
        const [intro, ...sections] = rest.filter((text) => !/^\[.+\]: /.test(text)).join('\n').split(/^### /m);
        return { version, date, intro: intro.trim(), sections: sections.map((text) => { const [name, ...items] = text.split('\n'); return { name, items: items.filter((item) => item.startsWith('- ')).map((item) => item.slice(2).replaceAll('`', '')) }; }) };
      });
    },
    /** Tables of the component list, each with its heading and introduction. */
    components() {
      return this.info.components.split(/^## /m).slice(1).map((part) => {
        const rows = part.split('\n');
        return { name: rows[0], note: rows.slice(1).find((row) => row && !row.startsWith('|')), items: rows.filter((row) => row.startsWith('|')).slice(2).map((row) => row.split('|').slice(1, 4).map((cell) => cell.trim())) };
      });
    },
  },
  methods: {
    visit(url) { act('visit', 'openSite', { url }); },
  },
  template: `
  <div class="page" v-if="info">
    <div class="card about-head"><img src="logo.svg" alt="" width="84" height="84"><div class="grow"><h1>Vhostel</h1><p class="sub">Wersja {{ info.version }}, autor: <button class="link" @click="visit(LINKS.site)">Beziworld</button></p></div>
      <div class="row"><button class="btn" @click="visit(LINKS.releases)"><icon name="down"/>Wydania</button><button class="btn" @click="tab = 'wsparcie'"><icon name="heart"/>Wesprzyj</button><button class="btn" @click="visit(LINKS.issues)"><icon name="warn"/>Zgłoś problem</button></div></div>
    <div class="tabs" role="tablist"><button v-for="[id, name] in TABS" :key="id" role="tab" :aria-selected="tab === id" :class="{ on: tab === id }" @click="tab = id">{{ t(name) }}</button></div>
    <div class="about">
      <div class="card prose sel" role="tabpanel">
        <template v-if="tab === 'opis'">
          <h2>Lokalne strony PHP bez konfigurowania serwera</h2>
          <p>Wskazujesz katalog projektu, a Vhostel daje mu adres, HTTPS i wybraną wersję PHP. WordPress, Joomla, Laravel i dowolna inna aplikacja PHP działają obok siebie, każda z własnymi ustawieniami.</p>
          <h3>Co zawiera</h3>
          <ul><li>PHP od 5.6 do 8.6, wiele wersji jednocześnie</li><li>MariaDB, MySQL, PostgreSQL, MongoDB i Redis</li><li>phpMyAdmin i Adminer</li><li>Mailpit, czyli lokalną skrzynkę na pocztę wysyłaną ze stron</li><li>nadzór nad procesami w tle i autostart z Windows</li></ul>
          <h3>Jak działa</h3>
          <p>Wszystko pozostaje na tym komputerze. Z internetem program łączy się tylko wtedy, gdy sprawdzasz lub pobierasz wersje u producentów.</p>
        </template>
        <template v-else-if="tab === 'zmiany'"><section v-for="release in releases" :key="release.version"><h2>{{ release.version }} <small class="sub">{{ release.date }}</small></h2><p>{{ release.intro }}</p>
          <template v-for="section in release.sections" :key="section.name"><h3>{{ section.name }}</h3><ul><li v-for="item in section.items" :key="item">{{ item }}</li></ul></template></section></template>
        <template v-else-if="tab === 'pytania'"><details v-for="([question, answer], index) in QUESTIONS" :key="question" :open="index === 0"><summary>{{ t(question) }}</summary><p>{{ t(answer) }}</p></details></template>
        <template v-else-if="tab === 'autor'">
          <h2>Beziworld</h2><p>Vhostel tworzy Kamil Ćwiertnia w ramach Beziworld. Kod jest otwarty, a zgłoszenia błędów i propozycje zmian przyjmuje repozytorium na GitHubie.</p>
          <div class="row"><button class="btn" @click="visit(LINKS.site)"><icon name="globe"/>beziworld.eu</button><button class="btn" @click="visit(LINKS.repository)"><icon name="open"/>Kod źródłowy</button></div>
        </template>
        <template v-else-if="tab === 'wsparcie'">
          <h2>Wesprzyj rozwój Vhostela</h2><p>Program jest bezpłatny, bez reklam i bez płatnej wersji. Jeśli oszczędza Ci czas, możesz pomóc go rozwijać.</p>
          <template v-if="LINKS.donate"><h3>Wpłata</h3><p>Dowolna kwota, dobrowolnie. Nie odblokowuje żadnych funkcji, bo wszystkie są dostępne dla każdego.</p>
            <div class="row"><button class="btn main-btn" @click="visit(LINKS.donate)"><icon name="heart"/>Wesprzyj autora</button></div></template>
          <h3>Bez wpłaty też pomagasz</h3><ul><li>daj gwiazdkę projektowi na GitHubie, dzięki temu łatwiej go znaleźć</li><li>zgłoś błąd albo pomysł</li><li>poleć program komuś, kto pracuje z PHP na Windows</li></ul>
          <div class="row"><button class="btn" @click="visit(LINKS.repository)"><icon name="star"/>Daj gwiazdkę</button><button class="btn" @click="visit(LINKS.issues)"><icon name="warn"/>Zgłoś problem</button></div>
        </template>
        <template v-else>
          <h2>Vhostel</h2><pre class="license">{{ info.license }}</pre>
          <template v-for="group in components" :key="group.name"><h2>{{ t(group.name) }}</h2><p v-if="group.note">{{ t(group.note) }}</p>
            <div class="list"><div v-for="[name, license, url] in group.items" :key="name" class="item"><b class="grow">{{ name }}</b><span class="sub">{{ t(license) }}</span><button class="btn icon ghost sm" :aria-label="'Strona ' + name" title="Strona" @click="visit(url)"><icon name="open"/></button></div></div></template>
        </template>
      </div>
      <dl class="card facts"><div><dt>Wersja</dt><dd>{{ info.version }}</dd></div><div><dt>Wydano</dt><dd>{{ releases[0].date }}</dd></div><div><dt>Autor</dt><dd>Beziworld</dd></div><div><dt>Licencja</dt><dd>MIT</dd></div><div><dt>System</dt><dd>Windows 10 i 11, x64</dd></div><div><dt>PHP</dt><dd>5.6 do 8.6</dd></div></dl>
    </div>
  </div>`,
};

const AddDialog = {
  components: { DocrootField }, mixins: [common],
  data: () => ({ path: '', domain: '', profile: '', php: '', docroot: '.', hosts: true }),
  methods: {
    /** Public directory typical for the given kind of application. */
    usual(profile) { return ['laravel', 'symfony'].includes(profile) ? 'public' : '.'; },
    async pick() {
      try {
        const path = await host.call('pickFolder');
        if (!path) return;
        const site = await host.call('prepareSite', { path });
        Object.assign(this, { path, domain: site.domain, profile: site.profile, docroot: site.docroot || this.usual(site.profile) });
      } catch (error) { toast(error.message, true); }
    },
    async add() {
      if (await act('add', 'addSite', { path: this.path, domain: this.domain, profile: this.profile, php: this.php, docroot: this.docroot }, t`Dodano ${this.domain}.`)) {
        if (this.hosts) act('hosts', 'hosts', {}, 'Domena zapisana w pliku hosts.');
        store.site = this.domain; store.page = 'sites'; store.adding = false;
      }
    },
  },
  template: `
  <div class="modal" @click.self="store.adding = false" @keydown.esc="store.adding = false"><div class="dialog" role="dialog" aria-label="Dodaj stronę">
    <div><div class="eyebrow">Nowa strona</div><h1 style="font-size:21px">Dodaj stronę</h1></div>
    <div class="field"><span>Katalog strony</span><div class="row"><input class="input mono" :value="path" readonly placeholder="Nie wybrano katalogu" aria-label="Katalog strony"><button class="btn" :class="{ 'main-btn': !path }" @click="pick"><icon name="folder"/>Wybierz</button></div></div>
    <template v-if="path">
      <label class="field"><span>Domena</span><input class="input" v-model.trim="domain" spellcheck="false"></label>
      <div class="field"><span>Rodzaj aplikacji</span><div class="chips"><button v-for="id in store.state.common.profiles" class="chip" :class="{ on: profile === id }" @click="profile = id">{{ id }}</button></div></div>
      <docroot-field :path="path" v-model="docroot"/>
      <div class="field"><span>Wersja PHP</span><div class="chips"><button class="chip" :class="{ on: !php }" @click="php = ''">domyślna</button><button v-for="version in lines" class="chip" :class="{ on: php === version }" @click="php = version">{{ version }}</button></div></div>
      <div class="setting" style="border:0;padding:0"><div><b>Dopisz domenę do pliku hosts</b><span class="sub">Windows zapyta o zgodę. Bez wpisu strona otworzy się pod adresem IP.</span></div><toggle label="Dopisz domenę do pliku hosts" v-model="hosts"/></div>
    </template>
    <div class="row" style="justify-content:flex-end"><button class="btn ghost" @click="store.adding = false">Anuluj</button><button class="btn main-btn" :disabled="!path || !domain || store.busy.add" @click="add"><span v-if="store.busy.add" class="spin"></span>Dodaj stronę</button></div>
  </div></div>`,
};

/** Offers a missing Windows package and repeats the interrupted operation afterwards. */
const PackageDialog = {
  computed: {
    item() { return store.state.common.packages.find((entry) => entry.id === store.need.id); },
    busy() { return store.busy['package' + store.need.id]; },
  },
  methods: {
    async install() {
      const { id, retry } = store.need;
      if (!await act('package' + id, 'installPackage', { id }, t`Zainstalowano: ${this.item.name}.`)) return;
      store.need = null;
      retry?.();
    },
  },
  template: `
  <div class="modal"><div class="dialog" role="dialog" aria-label="Brakujący pakiet">
    <div><div class="eyebrow">Brakujący pakiet Windows</div><h1 style="font-size:21px">{{ item.name }}</h1></div>
    <p class="sub">Wymagany przez: {{ item.purpose }}. Vhostel pobierze go od Microsoft, sprawdzi podpis i uruchomi instalację. Windows zapyta o zgodę administratora.</p>
    <div class="row" style="justify-content:flex-end"><button class="btn ghost" :disabled="busy" @click="store.need = null">Nie teraz</button>
      <button class="btn main-btn" :disabled="busy" @click="install"><span v-if="busy" class="spin"></span>{{ busy ? (store.progress[store.need.id] ?? 0) + '%' : 'Pobierz i zainstaluj' }}</button></div>
  </div></div>`,
};

const ServiceDialog = {
  data: () => ({ text: '', saved: '', removing: false }),
  async mounted() { this.text = this.saved = await host.call('serviceText', { name: store.editing }); },
  methods: {
    async save() { if (await act('saveService', 'saveService', { name: store.editing, text: this.text }, 'Zapisano ustawienia usługi.')) store.editing = null; },
    async remove() { if (await act('removeService', 'removeService', { name: store.editing }, 'Usunięto usługę. Jej dane pozostały na dysku.')) store.editing = null; },
  },
  template: `
  <div class="modal" @click.self="store.editing = null" @keydown.esc="store.editing = null"><div class="dialog" style="width:min(680px, calc(100vw - 60px))" role="dialog" aria-label="Ustawienia usługi">
    <div><div class="eyebrow">Ustawienia usługi</div><h1 style="font-size:21px">{{ store.editing }}</h1></div>
    <textarea class="code" style="min-height:280px" v-model="text" spellcheck="false" aria-label="Ustawienia usługi" @keydown.ctrl.s.prevent="save"></textarea>
    <div class="row"><span class="grow"><button class="btn ghost bad" @click="removing ? remove() : removing = true"><icon name="trash"/>{{ removing ? 'Na pewno usuń, dane zostaną' : 'Usuń usługę' }}</button></span>
      <button class="btn ghost" @click="store.editing = null">Anuluj</button><button class="btn main-btn" :disabled="text === saved || store.busy.saveService" @click="save">Sprawdź i zapisz</button></div>
  </div></div>`,
};

/** Databases of one running server; for Redis also its memory and keys. */
const ManageDialog = {
  mixins: [common],
  data: () => ({ list: null, name: store.managing.name, confirming: '', status: null, database: null, keys: null, pattern: '' }),
  computed: {
    service() { return store.managing.service; },
    endpoint() { return this.processes.find((item) => item.name === this.service)?.endpoint; },
    redis() { return this.endpoint?.scheme === 'redis'; },
    panels() { return this.endpoint ? panelsOf(this.endpoint) : []; },
    /** Panels that could manage this server but are not installed yet. */
    missing() {
      const fitting = { mysql: ['phpmyadmin', 'adminer'], postgres: ['adminer'] }[this.endpoint?.scheme] ?? [];
      return store.state.common.components.filter((item) => fitting.includes(item.id) && !store.state.common.runtimes.some((runtime) => runtime.component === item.id));
    },
  },
  mounted() { this.load(); },
  methods: {
    panelsOf,
    installPanel(item) { return act('panel' + item.id, 'install', { component: item.id, version: '' }, t`Zainstalowano: ${item.name}.`); },
    size(bytes) { return bytes < 1048576 ? `${Math.ceil(bytes / 1024)} KB` : `${(bytes / 1048576).toFixed(1)} MB`; },
    async load() {
      try {
        this.list = await host.call('databases', { service: this.service });
        if (this.redis) this.status = await host.call('redisStatus', { service: this.service });
      } catch (error) { toast(error.message, true); store.managing = null; }
    },
    async create() {
      if (await act('database', 'createDatabase', { service: this.service, name: this.name }, t`Utworzono bazę ${this.name}.`)) { this.name = ''; this.load(); }
    },
    async drop(name) {
      if (this.confirming !== name) { this.confirming = name; return; }
      this.confirming = '';
      if (await act('database', 'dropDatabase', { service: this.service, name }, this.redis ? t`Wyczyszczono bazę ${name}.` : t`Usunięto bazę ${name}.`)) { this.load(); if (this.database === name) this.browse(name); }
    },
    async browse(name) {
      this.database = name;
      try { this.keys = await host.call('redisKeys', { service: this.service, database: name, pattern: this.pattern }); } catch (error) { toast(error.message, true); }
    },
    async removeKey(key) { if (await act('database', 'removeRedisKey', { service: this.service, database: this.database, key })) { this.load(); this.browse(this.database); } },
    /** Copies connection details, including the name of the database where the server uses names. */
    async copy(name) {
      const extra = this.redis ? `REDIS_DB=${name}` : `DB_DATABASE=${name}`;
      await navigator.clipboard.writeText(`${connection(this.endpoint)}\n${extra}`);
      toast('Skopiowano dane połączenia do pliku .env.');
    },
  },
  template: `
  <div class="modal" @mousedown.self="store.managing = null" @keydown.esc="store.managing = null"><div class="dialog wide" role="dialog" aria-modal="true" :aria-label="service">
    <div><div class="eyebrow">{{ redis ? 'Zarządzanie serwerem' : 'Bazy danych' }}</div><h1 style="font-size:21px">{{ service }}</h1><div v-if="endpoint" class="sub mono sel">{{ endpoint.address }}:{{ endpoint.port }}</div></div>
    <div v-if="status" class="figures"><span><b>{{ size(status.usedMemory) }}</b><small>pamięć</small></span><span><b>{{ status.maxMemory ? size(status.maxMemory) : 'brak' }}</b><small>limit pamięci</small></span><span><b>{{ status.clients }}</b><small>połączenia</small></span><span><b>{{ status.version }}</b><small>zgodność z Redis</small></span></div>
    <div v-if="panels.length || missing.length" class="row" style="flex-wrap:wrap">
      <button v-for="panel in panels" :key="panel.label" class="btn" @click="act('open', 'openSite', { url: panel.url })"><icon name="open"/>{{ panel.label }}</button>
      <button v-for="item in missing" :key="item.id" class="btn ghost" :disabled="store.busy['panel' + item.id]" @click="installPanel(item)"><span v-if="store.busy['panel' + item.id]" class="spin"></span><icon v-else name="down"/>{{ 'Pobierz ' }}{{ item.name }}</button></div>
    <form v-if="!redis" class="field" @submit.prevent="create"><span>Nowa baza</span><div class="row"><input class="input mono" v-model.trim="name" maxlength="63" spellcheck="false" placeholder="np. sklep" aria-label="Nowa baza"><button class="btn main-btn" :disabled="!name || store.busy.database"><icon name="plus"/>Utwórz</button></div></form>
    <span v-if="!list" class="spin"></span>
    <p v-else-if="!list.length" class="sub">Na tym serwerze nie ma jeszcze żadnej bazy.</p>
    <div v-else class="list scroll"><div v-for="item in list" :key="item.name" class="item">
      <div class="grow"><b class="mono ell sel">{{ item.name }}</b><div class="sub">{{ redis ? t\`klucze: \${item.items}\` : size(item.bytes) }}</div></div>
      <button v-if="redis" class="btn sm" @click="browse(item.name)">Klucze</button>
      <button v-else v-for="panel in panelsOf(endpoint, item.name)" :key="panel.label" class="btn sm" @click="act('open', 'openSite', { url: panel.url })"><icon name="open"/>{{ panel.label }}</button>
      <button class="btn icon ghost" title="Kopiuj dane do .env" aria-label="Kopiuj dane do .env" @click="copy(item.name)"><icon name="copy"/></button>
      <button class="btn sm ghost bad" :disabled="store.busy.database" @click="drop(item.name)">{{ confirming === item.name ? 'Na pewno, skasuj dane' : redis ? 'Wyczyść' : 'Usuń' }}</button></div></div>
    <div v-if="keys" class="field"><span>Klucze w bazie {{ database }}</span>
      <form class="row" @submit.prevent="browse(database)"><input class="input mono" v-model.trim="pattern" spellcheck="false" placeholder="wzorzec, np. cache:*" aria-label="Wzorzec kluczy"><button class="btn">Szukaj</button></form>
      <p v-if="!keys.length" class="sub">Brak kluczy.</p>
      <div v-else class="list scroll"><div v-for="key in keys" :key="key.name" class="item"><span class="mono grow ell sel" :title="key.name">{{ key.name }}</span><span class="sub">{{ key.type }}{{ key.ttl < 0 ? '' : ', ' + key.ttl + ' s' }}</span>
        <button class="btn icon ghost sm bad" title="Usuń" :aria-label="'Usuń ' + key.name" @click="removeKey(key.name)"><icon name="trash" style="width:15px;height:15px"/></button></div></div></div>
    <div class="row"><span class="grow sub">{{ redis ? 'Limit pamięci, hasło i liczbę baz ustawisz w ustawieniach usługi.' : 'Usunięcia bazy nie można cofnąć.' }}</span><button v-if="redis" class="btn ghost" @click="store.editing = service; store.managing = null">Ustawienia</button><button class="btn" @click="store.managing = null">Zamknij</button></div>
  </div></div>`,
};

const PAGES = [
  ['home', 'Pulpit', 'home'], ['sites', 'Strony', 'globe'], ['services', 'Usługi', 'pulse'], ['versions', 'Wersje', 'box'],
  ['logs', 'Dzienniki', 'file'], ['settings', 'Ustawienia', 'cog'], ['about', 'O programie', 'info'],
];

const Root = {
  components: { HomePage, SitesPage, VersionsPage, ServicesPage, LogsPage, SettingsPage, AboutPage, AddDialog, PackageDialog, ServiceDialog, ManageDialog },
  setup() {
    const position = computed(() => PAGES.findIndex(([id]) => id === store.page));
    watch(() => store.theme, (theme) => { document.documentElement.dataset.theme = theme; localStorage.setItem('theme', theme); }, { immediate: true });
    const failure = ref('');
    let timer = 0;
    onMounted(async () => {
      host.listen((message) => { if (message.event === 'progress') store.progress[message.key] = message.percent; });
      const tick = async () => {
        try { await refresh(); failure.value = ''; } catch (error) { failure.value = error.message; }
        timer = setTimeout(tick, document.hidden ? 15000 : document.hasFocus() ? 2500 : 6000);
      };
      await tick();
    });
    onUnmounted(() => clearTimeout(timer));
    return { store, PAGES, position, failure };
  },
  template: `
  <div class="shell">
    <aside class="side">
      <div class="brand"><svg viewBox="0 0 48 48" aria-hidden="true"><defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop stop-color="#27cecf"/><stop offset="1" stop-color="#2ac78d"/></linearGradient></defs><rect width="48" height="48" rx="14" fill="url(#g)"/><path d="M13 14l11 21 11-21" fill="none" stroke="#042019" stroke-width="5.5" stroke-linecap="round" stroke-linejoin="round"/><circle cx="24" cy="15.5" r="3.4" fill="#042019"/></svg>
        <div><b>Vhostel</b><small>lokalne strony PHP</small></div></div>
      <nav class="nav"><span class="pill" :style="{ transform: 'translateY(' + position * 42 + 'px)' }"></span>
        <button v-for="[id, name, icon] in PAGES" :key="id" :class="{ on: store.page === id }" @click="store.page = id"><icon :name="icon"/>{{ t(name) }}<span v-if="id === 'sites' && store.ready" class="count">{{ store.state.sites.length }}</span></button></nav>
      <div class="side-foot">
        <span v-if="store.ready" class="badge" :class="{ ok: store.state.common.running }" style="justify-self:start"><span class="dot" :class="{ running: store.state.common.running }"></span>{{ store.state.common.running ? 'Działa' : 'Zatrzymany' }}</span>
        <div class="seg"><button :class="{ on: store.theme === 'dark' }" @click="store.theme = 'dark'">Ciemny</button><button :class="{ on: store.theme === 'light' }" @click="store.theme = 'light'">Jasny</button></div></div>
    </aside>
    <main class="main">
      <div v-if="failure" class="notice bad" style="margin-bottom:16px">{{ failure }}</div>
      <transition v-if="store.ready" name="page" mode="out-in"><component :is="store.page + '-page'" :key="store.page"/></transition>
    </main>
    <transition name="modal"><add-dialog v-if="store.adding"/></transition>
    <transition name="modal"><service-dialog v-if="store.editing"/></transition>
    <transition name="modal"><manage-dialog v-if="store.managing"/></transition>
    <transition name="modal"><package-dialog v-if="store.need"/></transition>
    <transition-group name="toast" tag="div" class="toasts" aria-live="polite"><div v-for="item in store.toasts" :key="item.id" class="toast" :class="{ bad: item.bad }"><icon :name="item.bad ? 'warn' : 'check'"/><span class="sel">{{ item.text }}</span></div></transition-group>
  </div>`,
};

(async () => {
  const { language, texts: dictionary } = await host.call('texts');
  texts = dictionary;
  document.documentElement.lang = language;
  sessionStorage.removeItem('page');
  [Root, ...Object.values(Root.components), ServiceRow, ServiceList, DocrootField, Toggle].forEach((component) => { component.template = localize(component.template); });
  const app = createApp(Root);
  Object.assign(app.config.globalProperties, { store, act, line, t });
  app.component('icon', Icon).component('toggle', Toggle).mount('#app');
})();

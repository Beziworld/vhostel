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
  shield: 'M12 3l8 3v6c0 5-4 8-8 9-4-1-8-4-8-9V6zM9 12l2 2 4-4',
  star: 'M12 4l2.4 5.2 5.6.7-4.1 3.9 1 5.6L12 16.6l-4.9 2.8 1-5.6L4 9.9l5.6-.7z',
  share: 'M4 13v7h16v-7M12 15V3M7 8l5-5 5 5',
  agent: 'M6 9h12v10H6zM12 9V5M12 4v.1M9.5 13v2M14.5 13v2M3 13v3M21 13v3',
  info: 'M12 3a9 9 0 100 18 9 9 0 000-18zM12 11v5M12 8v.1',
  db: 'M5 6c0-4 14-4 14 0v12c0 4-14 4-14 0zM5 6c0 4 14 4 14 0M5 12c0 4 14 4 14 0',
};

const store = reactive({
  ready: false, state: null, page: sessionStorage.getItem('page') ?? 'home', site: null, busy: {}, progress: {}, toasts: [], adding: '', upgrading: null, updates: null, logs: {}, need: null, editing: null, managing: null, sharing: '', tab: 'general', log: '',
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

/** Reads the stored result, or asks vendors when it is old or when the user wants it. */
async function checkUpdates(force, program = false) {
  try { store.updates = await host.call('updates', { force, program }); return true; } catch (error) { if (force || program) toast(error.message, true); return false; }
}

/** Asks only for a newer version of the program, which the user wants to know now. */
async function checkProgram() {
  if (store.busy.check) return;
  store.busy.check = true;
  try {
    if (!await checkUpdates(false, true)) return;
    const { program, programFailure } = store.updates;
    if (programFailure) toast(t`Nie sprawdzono: ${programFailure}`, true);
    else toast(program ? t`Jest nowa wersja Vhostela: ${program.version}.` : t('Masz najnowszą wersję Vhostela.'));
  } finally { delete store.busy.check; }
}

/** Address that opens in a browser right now: the domain, or the site's own IP while the hosts file lacks an entry. */
function addressOf(site) {
  // Web panels are opened without HTTPS until the certificate is trusted, so that no warning of the browser stands in the way.
  const isPanel = !store.state.sites.some((item) => item.domain === site.domain);
  const ownPort = isPanel && store.state.ports[site.domain.split('.')[0]] > 0;
  return store.state.missingHosts.includes(site.domain) || (isPanel && !store.state.trusted) || ownPort ? site.directUrl : site.url;
}

/** Web panel of databases installed next to the sites, or undefined when it does not work now. */
function panelSite(id) { return store.state.common.snapshot?.sites.find((item) => item.domain.startsWith(id + '.')); }

/** Tools chosen separately for every site, in versions downloaded by Vhostel. */
const TOOLS = {
  node: { name: 'Node.js', first: '24', hint: 'Każda strona może mieć inną wersję, bez przełączania całego systemu. Plik .nvmrc w projekcie wybiera ją sam.' },
  python: { name: 'Python', first: '3.14', hint: 'Każda strona może mieć inną wersję, a jej pakiety trafiają do katalogu .venv projektu. Plik .python-version wybiera wersję sam.' },
};

/** Release line: 24 for Node.js, 3.14 for Python. */
const toolLine = (tool, version) => version.split('.').slice(0, tool === 'node' ? 1 : 2).join('.');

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
    t, addressOf, panelSite, toolLine,
    /** Progress of a download; unpacking follows it and reports nothing. */
    stage(key) { const percent = store.progress[key] ?? 0; return percent < 100 ? `${percent}%` : t('rozpakowywanie'); },
    /** What serves a site: PHP with its version or a server of the project. */
    engineOf(site) { return site.proxy ? t('przekierowanie') : site.command ? { node: 'Node.js', python: 'Python' }[site.profile] ?? t('własny serwer') : 'PHP ' + (this.live(site.domain)?.php || site.php || t('domyślne')); },
    live(domain) { return store.state.common.snapshot?.sites.find((site) => site.domain === domain); },
    /** Opens a site; services that do not start with the program are started first. */
    async openSite(site) {
      if (!site.autostart) {
        const idle = this.processes.filter((item) => ['stopped', 'failed'].includes(item.state) && ([site.databaseServer, site.redisServer].includes(item.name) || item.name.startsWith(site.domain + '/')));
        for (const { name } of idle) await act('control' + name, 'control', { action: 'start', name });
      }
      if (this.live(site.domain)) act('open', 'openSite', { url: addressOf(this.live(site.domain)) });
    },
    problem(domain) { return store.state.common.snapshot?.problems.find((text) => text.startsWith(domain + ':')); },
    stateName(state) { return t({ sleeping: 'uśpiony, ruszy przy pierwszym wejściu', running: 'działa', starting: 'startuje', waiting: 'wznawianie', stopped: 'zatrzymany', failed: 'błąd' }[state]); },
  },
};

const Icon = { props: ['name'], setup: (props) => () => Vue.h('svg', { class: 'i', viewBox: '0 0 24 24', 'aria-hidden': 'true' }, [Vue.h('path', { d: ICONS[props.name] })]) };
const Toggle = {
  props: ['modelValue', 'label'], emits: ['update:modelValue'],
  template: `<button class="switch" :class="{ on: modelValue }" role="switch" :aria-checked="modelValue" :aria-label="label" @click="$emit('update:modelValue', !modelValue)"></button>`,
};

/** Connection details in the form expected by the configuration file of the application. */
function connection(endpoint, database = '', profile = '') {
  const { scheme, address, port, webPort, password } = endpoint;
  if (profile === 'wordpress' && ['mysql', 'redis'].includes(scheme)) {
    const values = scheme === 'mysql'
      ? { DB_NAME: database, DB_USER: 'root', DB_PASSWORD: password, DB_HOST: `${address}:${port}` }
      : { WP_REDIS_HOST: address, WP_REDIS_PORT: port, WP_REDIS_DATABASE: +database, ...password && { WP_REDIS_PASSWORD: password } };
    return Object.entries(values).map(([key, value]) => `define( '${key}', ${typeof value === 'number' ? value : `'${value.replace(/[\\']/g, '\\$&')}'`} );`).join('\n');
  }
  const name = database && (scheme === 'redis' ? `\nREDIS_DB=${database}` : `\nDB_DATABASE=${database}`);
  return {
    mysql: `DB_CONNECTION=mysql\nDB_HOST=${address}\nDB_PORT=${port}${name}\nDB_USERNAME=root\nDB_PASSWORD=${password}`,
    postgres: `DB_CONNECTION=pgsql\nDB_HOST=${address}\nDB_PORT=${port}${name}\nDB_USERNAME=postgres\nDB_PASSWORD=${password}`,
    mongodb: `MONGODB_URI=mongodb://${address}:${port}`,
    redis: `REDIS_HOST=${address}\nREDIS_PORT=${port}${name}${password && `\nREDIS_PASSWORD=${password}`}`,
    smtp: `MAIL_MAILER=smtp\nMAIL_HOST=${address}\nMAIL_PORT=${port}`,
  }[scheme] ?? `${address}:${port}${webPort ? ` ${webPort}` : ''}`;
}

/** Address of an installed web panel that manages the given server, or one of its databases. */
function panelsOf(endpoint, database = '') {
  const { common } = store.state;
  const tool = (id) => { const site = panelSite(id); return site && addressOf(site); };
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
    /** Explains why a stopped service with its own autostart turned on did not start. */
    waiting() { return this.state === 'stopped' && this.service?.autostart && !this.service.starts ? t`nie startuje sama, autostart wyłączony w: ${this.service.users.join(', ')}` : ''; },
    endpoint() { return this.process?.endpoint; },
    login() {
      const user = { mysql: 'root', postgres: 'postgres' }[this.endpoint?.scheme];
      if (!user) return '';
      return this.endpoint.password ? t`login: ${user}, hasło: ${this.endpoint.password}` : t`login: ${user}, hasło puste`;
    },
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
      <div v-else-if="endpoint" class="sub mono sel">{{ endpoint.address }}:{{ endpoint.port }}<template v-if="login">, {{ login }}</template></div>
      <div v-else-if="waiting" class="sub">{{ waiting }}</div>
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

/** A newer release of the program itself, shown where it is hard to miss. */
const ProgramNotice = {
  mixins: [common],
  computed: { program() { return store.updates?.program; } },
  methods: { self() { act('program', 'updateProgram'); } },
  template: `
  <div v-if="program" class="notice"><icon name="down"/><span class="grow">Jest nowa wersja Vhostela: <b>{{ program.version }}</b>. Strony i bazy zostają na miejscu.</span>
    <button class="btn sm main-btn" :disabled="store.busy.program" @click="self"><span v-if="store.busy.program" class="spin"></span>{{ store.busy.program ? (store.progress.program ?? 0) + '%' : 'Zainstaluj' }}</button></div>`,
};

/** A database panel without any database server has nothing to show. */
const PanelNotice = {
  mixins: [common],
  computed: {
    needed() {
      const { runtimes, components } = store.state.common;
      return runtimes.some((r) => ['phpmyadmin', 'adminer'].includes(r.component))
        && !store.state.services.some((service) => ['mysql', 'postgres'].includes(components.find((item) => item.id === service.component)?.scheme));
    },
  },
  methods: { install() { act('database', 'install', { component: 'mariadb', version: '' }, 'Zainstalowano MariaDB.'); } },
  template: `
  <div v-if="needed" class="notice warn"><icon name="db"/><div class="grow"><b>Brakuje serwera baz danych</b><div class="sub">phpMyAdmin i Adminer tylko pokazują bazy. Zainstaluj MariaDB, a zalogują się same: login root, hasło puste.</div></div>
    <button class="btn main-btn" :disabled="store.busy.database" @click="install"><span v-if="store.busy.database" class="spin"></span>{{ store.busy.database ? stage('mariadb') : t('Zainstaluj MariaDB') }}</button></div>`,
};

const HomePage = {
  components: { ProgramNotice, PanelNotice, ServiceList }, mixins: [common],
  computed: {
    untrusted() { return !store.state.trusted && (this.sites.some((s) => s.https) || store.state.common.snapshot?.sites.some((s) => s.url.startsWith('https:'))); },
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
    <program-notice/>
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
      <icon name="down"/><div class="grow"><b>{{ php.length ? 'Brakuje serwera nginx' : 'Pierwsze uruchomienie' }}</b><div class="sub">{{ php.length ? 'PHP jest gotowe, ale bez nginx strony się nie otworzą. Plik pochodzi z nginx.org.' : 'Potrzebne są nginx i co najmniej jedna wersja PHP. Pliki pochodzą z nginx.org i php.net.' }}</div></div>
      <button class="btn main-btn" :disabled="store.busy.setup" @click="prepare"><span v-if="store.busy.setup" class="spin"></span>{{ php.length ? 'Pobierz nginx' : 'Pobierz nginx i PHP 8.5' }}</button>
    </div>
    <panel-notice v-else/>
    <div v-for="item in missingPackages.filter((p) => p.id === 'vc14')" :key="item.id" class="notice warn">
      <icon name="down"/><div class="grow"><b>Brakuje pakietu {{ item.name }}</b><div class="sub">Potrzebują go: {{ item.purpose }}.</div></div>
      <button class="btn" @click="store.need = { id: item.id }">Pobierz i zainstaluj</button>
    </div>
    <div v-if="store.state.missingHosts.length" class="notice warn">
      <icon name="globe"/><div class="grow"><b>Domeny nie są jeszcze w pliku hosts</b><div class="sub ell">{{ store.state.missingHosts.join(', ') }}</div><div class="sub">Do tego czasu otwierają się pod własnymi adresami IP.</div></div>
      <button class="btn" :disabled="store.busy.hosts" @click="act('hosts', 'hosts', {}, 'Domeny zapisane.')">Dopisz domeny</button>
      <button v-if="!store.state.dns" class="btn ghost" :disabled="store.busy.dns" title="Lokalny DNS, jedna zgoda dla wszystkich domen" @click="act('dns', 'dns', { value: true }, 'Nowe domeny działają bez pytania o zgodę.')">Nie pytaj więcej</button>
    </div>
    <div v-if="store.state.staleHosts.length" class="notice warn">
      <icon name="globe"/><div class="grow"><b>W pliku hosts są wpisy usuniętych stron</b><div class="sub ell">{{ store.state.staleHosts.join(', ') }}</div></div>
      <button class="btn" :disabled="store.busy.hosts" @click="act('hosts', 'hosts', {}, 'Usunięto zbędne wpisy.')">Usuń wpisy</button>
    </div>
    <div v-if="untrusted" class="notice warn">
      <icon name="warn"/><div class="grow"><b>Przeglądarka nie ufa jeszcze lokalnemu HTTPS</b><div class="sub">Windows zapyta o zgodę na dodanie certyfikatu utworzonego na tym komputerze.</div></div>
      <button class="btn" :disabled="store.busy.trust" @click="act('trust', 'trust', {}, 'Certyfikat jest zaufany.')">Zaufaj certyfikatowi</button>
    </div>

    <div class="duo"><div class="card">
      <div class="head"><h2>Usługi</h2><button class="btn sm" @click="store.page = 'services'"><icon name="plus"/>Dodaj usługę</button></div>
      <service-list style="margin-top:10px"/>
    </div>

    <div class="card">
      <div class="head"><h2>Twoje strony</h2><button class="btn sm" @click="store.adding = 'project'" :disabled="setupNeeded"><icon name="plus"/>Dodaj stronę</button></div>
      <div class="list" style="margin-top:10px">
        <div v-for="site in sites" :key="site.domain" class="item">
          <span class="dot" :class="{ running: live(site.domain) }"></span>
          <div class="grow"><b>{{ site.domain }}</b><div class="sub ell mono">{{ site.proxy || site.path }}</div></div>
          <span v-if="!site.proxy" class="badge">{{ site.profile }}</span>
          <span class="badge info">{{ engineOf(site) }}</span>
          <button class="btn icon ghost" title="Ustawienia strony" aria-label="Ustawienia strony" @click="store.site = site.domain; store.page = 'sites'"><icon name="cog"/></button>
          <button class="btn sm" :disabled="!live(site.domain)" @click="openSite(site)"><icon name="open"/>Otwórz</button>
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

/** Choice of the web server of a site, with a download of Apache when it is missing. */
const ServerField = {
  mixins: [common],
  props: ['modelValue', 'recommended'], emits: ['update:modelValue'],
  computed: {
    apache() { return store.state.common.runtimes.some((runtime) => runtime.component === 'apache'); },
    options() { return [['nginx', 'nginx', t('Najszybszy. Nie czyta plików .htaccess.')], ['apache', 'Apache', t('Wszystko obsługuje Apache, więc działają wszystkie reguły .htaccess.')], ['nginx+apache', 'nginx + Apache', t('nginx wydaje obrazy, CSS i JS, resztę Apache. Reguły .htaccess nie obejmują tych plików.')]]; },
  },
  methods: {
    async choose(id) {
      if (id === this.modelValue) return;
      if (id !== 'nginx' && !this.apache && !await act('apache', 'install', { component: 'apache', version: '' }, 'Zainstalowano Apache.')) return;
      this.$emit('update:modelValue', id);
    },
  },
  template: `
  <div class="field"><span>Serwer WWW</span><div class="choices three">
    <button v-for="[id, name, note] in options" :key="id" class="choice" :class="{ on: modelValue === id }" :disabled="store.busy.apache" @click="choose(id)">
      <b>{{ name }}</b><small class="sub">{{ note }}</small>
      <span class="row state"><span v-if="recommended === id" class="badge ok">zalecany</span><span v-if="id !== 'nginx' && !apache" class="badge"><template v-if="store.busy.apache"><span class="spin"></span>{{ stage('apache') }}</template><template v-else>do pobrania</template></span></span></button></div></div>`,
};

/** Output of a long operation, kept in view while new lines arrive. */
const LogView = {
  props: ['channel'],
  computed: { lines() { return store.logs[this.channel] ?? []; } },
  watch: { 'lines.length': { flush: 'post', handler() { if (this.$refs.view) this.$refs.view.scrollTop = this.$refs.view.scrollHeight; } } },
  template: `<pre v-if="lines.length" ref="view" class="code output sel">{{ lines.join('\\n') }}</pre>`,
};

/** Stored copies of one database with export, import and restoring. */
const BackupList = {
  mixins: [common],
  props: ['service', 'name'], emits: ['changed'],
  data: () => ({ list: [], confirming: '' }),
  computed: { key() { return `${this.service}/${this.name}`; } },
  watch: { key: { immediate: true, handler() { this.confirming = ''; this.load(); } } },
  methods: {
    size(bytes) { return bytes < 1048576 ? `${Math.ceil(bytes / 1024)} KB` : `${(bytes / 1048576).toFixed(1)} MB`; },
    when(date) { return new Date(date).toLocaleString(document.documentElement.lang); },
    async load() {
      const { key } = this;
      try { const list = await host.call('backups', { service: this.service, name: this.name }); if (key === this.key) this.list = list; } catch (error) { toast(error.message, true); }
    },
    async run(method, success, args = {}) {
      this.confirming = '';
      const answer = await act('backup', method, { service: this.service, name: this.name, ...args });
      // File dialogs return nothing when they are cancelled.
      if (answer && (answer.result || !['exportDatabase', 'importDatabase'].includes(method))) toast(success);
      await this.load();
      this.$emit('changed');
    },
    confirm(action, file) { const id = action + file; if (this.confirming === id) return true; this.confirming = id; return false; },
    restore(file) { if (this.confirm('restore', file)) this.run('restoreDatabase', 'Przywrócono bazę z kopii.', { file }); },
    remove(file) { if (this.confirm('remove', file)) this.run('removeBackup', 'Usunięto kopię.', { file }); },
  },
  template: `
  <div class="field roomy"><span>Kopie bazy {{ name }}</span>
    <div class="row wrap"><button class="btn sm" :disabled="store.busy.backup" @click="run('backupDatabase', 'Utworzono kopię bazy.')"><span v-if="store.busy.backup" class="spin"></span><icon v-else name="plus"/>Utwórz kopię</button>
      <button class="btn sm" :disabled="store.busy.backup" @click="run('exportDatabase', 'Zapisano bazę do pliku.')"><icon name="share"/>Eksportuj do pliku</button>
      <button class="btn sm" :disabled="store.busy.backup" @click="run('importDatabase', 'Zaimportowano plik do bazy.')"><icon name="down"/>Importuj z pliku</button></div>
    <small class="sub">Przed importem, przywróceniem i usunięciem bazy Vhostel sam tworzy kopię. Import przyjmuje pliki .sql, .sql.gz i .zip. Plik SQL ma pełny dostęp do serwera baz, więc importuj tylko pliki z zaufanego źródła.</small>
    <div v-if="list.length" class="list scroll"><div v-for="item in list" :key="item.file" class="item"><div class="grow"><b>{{ when(item.created) }}</b><div class="sub">{{ size(item.bytes) }}{{ item.automatic ? ', automatyczna' : '' }}</div></div>
      <button class="btn sm" :disabled="store.busy.backup" @click="restore(item.file)">{{ confirming === 'restore' + item.file ? 'Na pewno, zastąp dane' : 'Przywróć' }}</button>
      <button class="btn sm ghost bad" :disabled="store.busy.backup" @click="remove(item.file)">{{ confirming === 'remove' + item.file ? 'Na pewno usuń' : 'Usuń' }}</button></div></div></div>`,
};

/** Everyday Composer commands for the project of a site. */
const ComposerBox = {
  components: { LogView }, mixins: [common],
  props: ['site'],
  data: () => ({ name: '' }),
  watch: { 'site.domain'() { this.name = ''; store.logs.composer = []; } },
  methods: {
    async run(command, success) {
      store.logs.composer = [];
      if (await act('composer', 'composer', { domain: this.site.domain, command, package: command === 'require' ? this.name : '' }, success) && command === 'require') this.name = '';
    },
  },
  template: `
  <div class="field"><span>Composer</span>
    <div class="row wrap"><button class="btn sm" :class="{ 'main-btn': !site.vendor }" :disabled="store.busy.composer" @click="run('install', 'Zainstalowano zależności projektu.')"><icon name="down"/>Zainstaluj zależności</button>
      <button class="btn sm" :disabled="store.busy.composer" @click="run('update', 'Zaktualizowano zależności projektu.')"><icon name="refresh"/>Aktualizuj zależności</button><span v-if="store.busy.composer" class="spin"></span></div>
    <form class="row" @submit.prevent="run('require', 'Dodano pakiet do projektu.')"><input class="input mono" v-model.trim="name" spellcheck="false" aria-label="Pakiet do dodania" placeholder="np. monolog/monolog"><button class="btn" :disabled="!name || store.busy.composer">Dodaj pakiet</button></form>
    <small class="sub">Działa z wersją PHP tej strony. W jej terminalu jest też zwykłe polecenie composer.</small>
    <log-view channel="composer"/></div>`,
};

/** Version of Node.js or Python used by one site. */
const ToolField = {
  mixins: [common], props: ['site', 'tool'],
  computed: {
    name() { return TOOLS[this.tool].name; },
    first() { return TOOLS[this.tool].first; },
    choice() { return this.site.tools[this.tool]; },
    own() { return this.site[this.tool]; },
    busy() { return store.busy[this.tool]; },
    versions() { return [...new Set(store.state.common.runtimes.filter((r) => r.component === this.tool).map((r) => toolLine(this.tool, r.version)))]; },
    missing() { return t`Projekt wymaga ${this.name} ${this.choice.missing}, ale tej wersji nie ma.`; },
    offer() { return t`pobierz wersję ${this.first}`; },
    info() {
      const { source, version, file, environment } = this.choice;
      if (environment) return t`Projekt ma środowisko .venv z wersją ${environment} i to ona jest używana.`;
      if (source === 'project') return t`Używana: ${version}, z pliku ${file}.`;
      if (source === 'default') return t`Używana: ${version}, domyślna.`;
      return source === 'system' ? t('Używana jest wersja z Windows.') : t`Używana: ${version}.`;
    },
  },
  methods: {
    set(version) { if (version !== this.own) return act(this.tool, 'setTool', { domain: this.site.domain, tool: this.tool, version }, t`Zmieniono wersję ${this.name}.`); },
    /** A version downloaded from here is meant for this site. */
    async install(version, select) { if (await act(this.tool, 'install', { component: this.tool, version }, t`Pobrano ${this.name}.`) && select) await this.set(version); },
  },
  template: `
  <div class="field"><span>{{ name }}</span>
    <div class="chips"><button class="chip" :class="{ on: !own }" :disabled="busy" @click="set('')">automatycznie</button><button class="chip" :class="{ on: own === 'system' }" :disabled="busy" @click="set('system')">z Windows</button><button v-for="version in versions" :key="version" class="chip" :class="{ on: own && own !== 'system' && toolLine(tool, own) === version }" :disabled="busy" @click="set(version)">{{ version }}</button>
      <button v-if="!versions.length && !choice.missing" class="chip" :disabled="busy" @click="install(first, true)">{{ busy ? stage(tool) : offer }}</button></div>
    <div v-if="choice.missing" class="row wrap"><span class="grow">{{ missing }}</span><button class="btn sm main-btn" :disabled="busy" @click="install(choice.missing, false)"><span v-if="busy" class="spin"></span><icon v-else name="down"/>{{ busy ? stage(tool) : t('Pobierz') }}</button></div>
    <small class="sub">{{ info }}</small>
    <small class="sub">Dotyczy serwera projektu, terminala i procesów w tle tej strony. Inne wersje pobierzesz w zakładce Wersje.</small></div>`,
};

/** Start command of a site with its own server, such as Node.js or Python. */
const CommandBox = {
  components: { LogView }, mixins: [common],
  props: ['site'],
  data: () => ({ command: '', port: 0 }),
  watch: { site: { immediate: true, handler(now, before) { if (now.domain !== before?.domain) store.logs.npm = []; if (now.domain !== before?.domain || now.command !== before?.command || now.port !== before?.port) { this.command = now.command; this.port = now.port || ''; } } } },
  computed: {
    process() { return this.processes.find((item) => item.name === this.site.domain + '/server'); },
    python() { return this.site.profile === 'python'; },
    changed() { return this.command !== this.site.command || (Number(this.port) || 0) !== this.site.port; },
  },
  methods: {
    save() { act('command', 'setCommand', { domain: this.site.domain, command: this.command, port: Number(this.port) || 0 }, 'Zapisano polecenie startowe.'); },
    install() { store.logs.npm = []; act('npm', this.python ? 'pipInstall' : 'npmInstall', { domain: this.site.domain }, 'Zainstalowano pakiety projektu.'); },
  },
  template: `
  <div class="field"><span>Serwer projektu</span>
    <form class="row" @submit.prevent="save"><input class="input mono" v-model.trim="command" spellcheck="false" aria-label="Polecenie startowe" placeholder="npm run dev"><input class="input mono" style="width:110px;flex:none" v-model.trim="port" inputmode="numeric" aria-label="Port" placeholder="port: auto"><button class="btn" :disabled="!changed || !command || store.busy.command">Zapisz</button></form>
    <small class="sub">Vhostel pilnuje tego polecenia, a nginx przekazuje do niego ruch z domeny. Port podaje zmienna PORT, w poleceniu można użyć %PORT%. Wpisz własny tylko wtedy, gdy projekt ma go na stałe.</small>
    <div v-if="process" class="row wrap"><span class="dot" :class="process.state"></span><span class="grow">{{ stateName(process.state) }}<template v-if="process.error">: {{ process.error }}</template></span>
      <button class="btn sm" :disabled="store.busy['control' + process.name]" @click="act('control' + process.name, 'control', { action: 'restart', name: process.name })"><icon name="refresh"/>Uruchom ponownie</button></div>
    <div v-if="site.npm || python" class="row wrap"><button class="btn sm" :class="{ 'main-btn': site.packages }" :disabled="store.busy.npm" @click="install"><span v-if="store.busy.npm" class="spin"></span><icon v-else name="down"/>{{ python ? 'Zainstaluj pakiety z requirements.txt' : 'Zainstaluj pakiety npm' }}</button></div>
    <log-view v-if="site.npm || python" channel="npm"/></div>`,
};

/** Switches between the ways of adding a site. */
const SourceSwitch = {
  template: `
  <div class="seg"><button :class="{ on: store.adding === 'project' }" @click="store.adding = 'project'">Mam projekt</button><button :class="{ on: store.adding === 'proxy' }" @click="store.adding = 'proxy'">Docker lub adres</button><button :class="{ on: store.adding === 'app' }" @click="store.adding = 'app'">Nowa aplikacja</button><button :class="{ on: store.adding === 'import' }" @click="store.adding = 'import'">Z XAMPP lub Laragon</button></div>`,
};

/** Address of a program that already runs, typed in or taken from a published port of a container. */
const TargetField = {
  mixins: [common], props: ['modelValue', 'own'], emits: ['update:modelValue', 'picked'],
  data: () => ({ docker: null, loading: false }),
  mounted() { this.load(); },
  methods: {
    async load() {
      this.loading = true;
      try { this.docker = await host.call('docker'); } catch (error) { toast(error.message, true); }
      this.loading = false;
    },
    /** Another site that already leads to the same address. */
    user(target) { return this.sites.find((site) => site.proxy === target && site.domain !== this.own)?.domain; },
    pick(container, port) { this.$emit('update:modelValue', port.target); this.$emit('picked', container.name); },
  },
  template: `
  <div class="grid">
    <label class="field"><span>Adres docelowy</span><input class="input mono" :value="modelValue" @input="$emit('update:modelValue', $event.target.value.trim())" spellcheck="false" placeholder="http://127.0.0.1:3000"><small class="sub">Sam port, np. 3000, albo adres bez ścieżki. Program pod tym adresem uruchamiasz poza Vhostelem.</small></label>
    <div class="field"><div class="row"><span class="grow">Działające kontenery Dockera</span><button class="btn icon ghost" type="button" title="Odśwież listę" aria-label="Odśwież listę" :disabled="loading" @click="load"><span v-if="loading" class="spin"></span><icon v-else name="refresh"/></button></div>
      <small v-if="docker?.state === 'missing'" class="sub">Nie znaleziono Dockera na tym komputerze.</small>
      <small v-else-if="docker?.state === 'stopped'" class="sub">Docker jest zainstalowany, ale nie działa. Uruchom Docker Desktop i odśwież listę.</small>
      <small v-else-if="docker && !docker.containers.length" class="sub">Nie działa żaden kontener.</small>
      <div v-else-if="docker" class="list scroll"><div v-for="container in docker.containers" :key="container.name" class="item"><div class="grow"><b class="ell">{{ container.name }}</b><div class="sub ell mono">{{ container.image }}</div></div>
        <small v-if="!container.ports.length" class="sub">bez opublikowanych portów</small>
        <div v-else class="chips"><button v-for="port in container.ports" :key="port.port" type="button" class="chip" :class="{ on: modelValue === port.target }" :title="user(port.target) ? t('Używa go już strona') + ' ' + user(port.target) : port.target" @click="pick(container, port)">{{ port.port }}<template v-if="port.port !== port.internal"> → {{ port.internal }}</template></button></div></div></div></div>
  </div>`,
};

/** Creates a site without a directory. */
const ProxyDialog = {
  components: { SourceSwitch, TargetField }, mixins: [common],
  data: () => ({ target: '', domain: '', typed: false, hosts: true }),
  methods: {
    /** Names of containers may hold characters that are not allowed in a domain. */
    suggest(name) { if (!this.typed) this.domain = `${name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '')}.${store.state.tld}`; },
    async add() {
      const domain = this.domain.toLowerCase();
      if (!await act('add', 'addProxy', { domain, address: this.target }, t`Dodano ${domain}.`)) return;
      if (this.hosts) act('hosts', 'hosts', {}, 'Domena zapisana w pliku hosts.');
      store.site = domain; store.page = 'sites'; store.tab = 'general'; store.adding = '';
    },
  },
  template: `
  <div class="modal" @mousedown.self="!target && (store.adding = '')" @keydown.esc="store.adding = ''"><div class="dialog wide" role="dialog" aria-modal="true" aria-label="Dodaj stronę">
    <div><div class="eyebrow">Nowa strona</div><h1 style="font-size:21px">Docker lub dowolny adres</h1><p class="sub">Domena i HTTPS dla programu, który już działa: kontenera, usługi z Kubernetesa albo serwera w sieci.</p></div>
    <source-switch/>
    <target-field v-model="target" @picked="suggest"/>
    <label class="field"><span>Domena</span><input class="input" v-model.trim="domain" spellcheck="false" :placeholder="'sklep.' + store.state.tld" @input="typed = true"></label>
    <div class="setting" style="border:0;padding:0"><div><b>Dopisz domenę do pliku hosts</b><span class="sub">Windows zapyta o zgodę. Bez wpisu strona otworzy się pod adresem IP.</span></div><toggle label="Dopisz domenę do pliku hosts" v-model="hosts"/></div>
    <div class="row"><span class="grow"><button class="btn ghost" type="button" @click="store.adding = ''">Anuluj</button></span>
      <button class="btn main-btn" :disabled="!target || !domain || store.busy.add" @click="add"><span v-if="store.busy.add" class="spin"></span>Dodaj stronę</button></div>
  </div></div>`,
};

/** Target of an existing site. */
const ProxyBox = {
  components: { TargetField }, mixins: [common], props: ['site'],
  data: () => ({ target: '' }),
  watch: { site: { immediate: true, handler(now, before) { if (now.domain !== before?.domain || now.proxy !== before?.proxy) this.target = now.proxy; } } },
  template: `
  <div class="grid"><target-field v-model="target" :own="site.domain"/>
    <div class="row"><button class="btn" :class="{ 'main-btn': target !== site.proxy }" :disabled="!target || target === site.proxy || store.busy.proxy" @click="act('proxy', 'setProxy', { domain: site.domain, address: target }, 'Zmieniono adres docelowy.')">Zapisz</button></div></div>`,
};

/** Gallery of applications that are downloaded and set up as a new site. */
const AppDialog = {
  components: { SourceSwitch, LogView }, mixins: [common],
  data: () => ({ apps: [], query: '', category: '', chosen: null, package: '', domain: '', path: '', version: '', database: '', busy: false, result: null }),
  async mounted() { store.logs.app = []; try { this.apps = await host.call('apps'); } catch (error) { toast(error.message, true); } },
  computed: {
    categories() { return [...new Set(this.apps.map((app) => app.category))]; },
    shown() {
      const query = this.query.toLowerCase();
      return this.apps.filter((app) => (!this.category || app.category === this.category) && `${app.name} ${app.description}`.toLowerCase().includes(query));
    },
    title() { return this.chosen?.name ?? this.package; },
    servers() { return store.state.services.filter((item) => ['mysql', 'postgres'].includes(store.state.common.components.find((component) => component.id === item.component)?.scheme)); },
    versions() { const minimum = this.chosen?.php ?? '0.0'; return this.lines.filter((item) => line(item).localeCompare(minimum, 'en', { numeric: true }) >= 0); },
    access() {
      const { database: server, databaseName } = this.result;
      return server && [[t('Host'), `${server.address}:${server.port}`], [t('Baza'), databaseName], [t('Użytkownik'), server.scheme === 'mysql' ? 'root' : 'postgres'], [t('Hasło'), server.password || t('puste')]];
    },
  },
  watch: { async domain(domain) { try { const path = await host.call('suggestApp', { domain }); if (domain === this.domain) this.path = path; } catch { this.path = ''; } } },
  methods: {
    categoryName(id) { return t({ cms: 'Strony i CMS', shop: 'Sklepy', forum: 'Fora', wiki: 'Wiki i nauka', tool: 'Narzędzia', framework: 'Frameworki' }[id] ?? id); },
    free(name) {
      const base = name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
      for (let number = 1; ; number++) { const domain = `${base}${number > 1 ? `-${number}` : ''}.${store.state.tld}`; if (!this.sites.some((site) => site.domain === domain)) return domain; }
    },
    choose(app) { this.chosen = app; this.package = ''; this.domain = this.free(app.id); },
    choosePackage() { this.chosen = null; this.domain = this.free(this.package.split(/[/:]/)[1]); },
    back() { this.chosen = null; this.package = ''; this.domain = ''; store.logs.app = []; },
    async pick() { const path = await host.call('pickFolder').catch((error) => toast(error.message, true)); if (path) this.path = `${path.replace(/\\$/, '')}\\${this.domain}`; },
    async install() {
      this.busy = true; store.logs.app = [];
      const answer = await act('app', 'installApp', { app: this.chosen?.id ?? '', package: this.chosen ? '' : this.package, domain: this.domain, path: this.path, php: this.version, database: this.database });
      this.busy = false;
      if (answer) this.result = answer.result;
    },
    async copy() { await navigator.clipboard.writeText(connection(this.result.database, this.result.databaseName)); toast('Skopiowano dane połączenia do pliku .env.'); },
    finish() { store.site = this.result.domain; store.page = 'sites'; store.adding = ''; },
    close() { if (!this.busy) store.adding = ''; },
  },
  template: `
  <div class="modal" @keydown.esc="close"><div class="dialog wide" role="dialog" aria-modal="true" aria-label="Nowa aplikacja">
    <template v-if="result">
      <div><div class="eyebrow">Gotowe</div><h1 style="font-size:21px">{{ title }}</h1><p class="sub">{{ result.domain }}, PHP {{ result.php }}</p></div>
      <div v-for="text in result.warnings" :key="text" class="notice warn"><icon name="warn"/><span class="grow sel">{{ text }}</span></div>
      <template v-if="access"><p class="sub">{{ result.configured ? 'Dane bazy są już wpisane w konfiguracji aplikacji.' : 'Instalator aplikacji zapyta o te dane:' }}</p>
        <dl class="facts access"><div v-for="[name, value] in access" :key="name"><dt>{{ name }}</dt><dd class="mono sel">{{ value }}</dd></div></dl></template>
      <div class="row"><span class="grow"><button v-if="access" class="btn ghost" @click="copy"><icon name="copy"/>Kopiuj dane</button></span><button class="btn" @click="finish">Ustawienia strony</button><button class="btn main-btn" :disabled="!live(result.domain)" @click="openSite(sites.find((site) => site.domain === result.domain))"><icon name="open"/>Otwórz</button></div></template>

    <template v-else-if="domain">
      <div><div class="eyebrow">Nowa aplikacja</div><h1 style="font-size:21px">{{ title }}</h1><p v-if="chosen" class="sub">{{ chosen.description }} <button class="link" @click="act('open', 'openSite', { url: chosen.homepage })">Strona projektu</button></p></div>
      <fieldset class="grid plain" :disabled="busy">
        <label class="field"><span>Domena</span><input class="input" v-model.trim="domain" spellcheck="false"></label>
        <div class="field"><span>Katalog strony</span><div class="row"><input class="input mono" v-model.trim="path" spellcheck="false" aria-label="Katalog strony"><button class="btn" @click="pick"><icon name="folder"/>Wybierz</button></div><small class="sub">Katalog musi być nowy albo pusty.</small></div>
        <div class="field"><span>Wersja PHP</span><div class="chips"><button class="chip" :class="{ on: !version }" @click="version = ''">automatycznie</button><button v-for="item in versions" :key="item" class="chip" :class="{ on: version === item }" @click="version = item">{{ item }}</button></div></div>
        <div v-if="!chosen || chosen.database" class="field"><span>Baza danych</span><div class="chips"><button class="chip" :class="{ on: !database }" @click="database = ''">automatycznie</button><button v-for="item in servers" :key="item.name" class="chip" :class="{ on: database === item.name }" @click="database = item.name">{{ item.name }}</button><button class="chip" :class="{ on: database === '-' }" @click="database = '-'">bez bazy</button></div>
          <small class="sub">Automatycznie: gdy aplikacja wymaga bazy, powstanie nowa. Brakujący serwer i wersję PHP Vhostel pobierze sam.</small></div>
      </fieldset>
      <log-view channel="app"/>
      <div class="row"><span class="grow"><button class="btn ghost" :disabled="busy" @click="back">Wstecz</button></span><button class="btn ghost" :disabled="busy" @click="close">Anuluj</button>
        <button class="btn main-btn" :disabled="busy || !path" @click="install"><span v-if="busy" class="spin"></span>{{ busy ? 'Instaluję' : 'Zainstaluj' }}</button></div></template>

    <template v-else>
      <div><div class="eyebrow">Nowa strona</div><h1 style="font-size:21px">Wybierz aplikację</h1></div><source-switch/>
      <div class="row"><input class="input" v-model="query" type="search" placeholder="Szukaj aplikacji" aria-label="Szukaj aplikacji"></div>
      <div class="chips"><button class="chip" :class="{ on: !category }" @click="category = ''">wszystkie</button><button v-for="id in categories" :key="id" class="chip" :class="{ on: category === id }" @click="category = id">{{ categoryName(id) }}</button></div>
      <div class="gallery"><button v-for="app in shown" :key="app.id" class="choice" @click="choose(app)"><b>{{ app.name }}</b><small class="sub">{{ app.description }}</small></button></div>
      <p v-if="apps.length && !shown.length" class="sub">Nie ma takiej aplikacji w katalogu. Możesz podać pakiet Composera.</p>
      <form class="field" @submit.prevent="choosePackage"><span>Dowolny pakiet Composera</span><div class="row"><input class="input mono" v-model.trim="package" spellcheck="false" placeholder="np. laravel/laravel" aria-label="Dowolny pakiet Composera"><button class="btn" :disabled="!/^[\\w.-]+\\/[\\w.-]+/.test(package)">Dalej</button></div></form>
      <div class="row" style="justify-content:flex-end"><button class="btn ghost" @click="close">Anuluj</button></div></template>
  </div></div>`,
};

/** Adds sites of other local environments; their files stay where they are. */
const ImportDialog = {
  components: { SourceSwitch }, mixins: [common],
  data: () => ({ found: null, chosen: [] }),
  async mounted() { this.show(await host.call('foundSites').catch((error) => { toast(error.message, true); return []; })); },
  methods: {
    show(found) { this.found = found; this.chosen = found.map((site) => site.domain); },
    async pick() { const answer = await act('scan', 'foundSitesIn'); if (answer?.result) this.show(answer.result); },
    async add() {
      const sites = this.found.filter((site) => this.chosen.includes(site.domain));
      if (sites.some((site) => site.server === 'apache') && !store.state.common.runtimes.some((runtime) => runtime.component === 'apache')
        && !await act('scan', 'install', { component: 'apache', version: '' }, 'Zainstalowano Apache.')) return;
      if (await act('scan', 'importSites', { sites }, t`Dodano strony: ${sites.length}.`)) { store.adding = ''; store.page = 'sites'; }
    },
  },
  template: `
  <div class="modal" @keydown.esc="store.adding = ''"><div class="dialog wide" role="dialog" aria-modal="true" aria-label="Import stron">
    <div><div class="eyebrow">Nowa strona</div><h1 style="font-size:21px">Strony z innych programów</h1></div><source-switch/>
    <p class="sub">Vhostel tylko odczytuje konfigurację XAMPP, Laragon i WampServer. Pliki stron zostają na miejscu, a baz nie przenosi: wyeksportuj je w starym programie i zaimportuj w zakładce „Baza i Redis”.</p>
    <span v-if="!found" class="spin"></span>
    <p v-else-if="!found.length">Nie znaleziono stron, których tu jeszcze nie ma.</p>
    <div v-else class="list scroll"><label v-for="site in found" :key="site.domain" class="item"><input type="checkbox" :value="site.domain" v-model="chosen"><div class="grow"><b>{{ site.domain }}</b><div class="sub mono ell">{{ site.path }}{{ site.docroot === '.' ? '' : '\\\\' + site.docroot }}</div></div><span v-if="site.server === 'apache'" class="badge">Apache</span><span class="badge">{{ site.source }}</span></label></div>
    <small v-if="found?.some((site) => site.server === 'apache')" class="sub">Strony z plikiem .htaccess będą działać na Apache. Jeśli go brakuje, Vhostel pobierze go przy dodawaniu.</small>
    <div class="row"><span class="grow"><button class="btn ghost" :disabled="store.busy.scan" @click="pick"><icon name="folder"/>Wskaż katalog programu</button></span><button class="btn ghost" @click="store.adding = ''">Anuluj</button>
      <button class="btn main-btn" :disabled="!chosen.length || store.busy.scan" @click="add"><span v-if="store.busy.scan" class="spin"></span>Dodaj zaznaczone</button></div>
  </div></div>`,
};

/** Moves a site or a database server to a newer release line, one verified step at a time. */
const UpgradeDialog = {
  components: { LogView }, mixins: [common],
  data: () => ({ paths: null, line: '', busy: false, result: null }),
  async mounted() {
    store.logs.upgrade = [];
    try { this.paths = await host.call('upgradePaths', { ...store.upgrading }); this.line = this.paths[0]?.line ?? ''; } catch (error) { toast(error.message, true); store.upgrading = null; }
  },
  computed: { steps() { return this.paths?.find((path) => path.line === this.line)?.steps ?? []; }, site() { return store.upgrading.kind === 'site'; } },
  methods: {
    async run() {
      this.busy = true; store.logs.upgrade = [];
      const answer = await act('upgrade', 'upgrade', { ...store.upgrading, line: this.line });
      this.busy = false;
      if (answer) this.result = answer.result;
    },
    close() { if (!this.busy) store.upgrading = null; },
  },
  template: `
  <div class="modal" @keydown.esc="close"><div class="dialog wide" role="dialog" aria-modal="true" aria-label="Przejście na nowszą wersję">
    <div><div class="eyebrow">Przejście na nowszą wersję</div><h1 style="font-size:21px">{{ store.upgrading.name }}</h1></div>
    <template v-if="result">
      <div class="notice" :class="result.failure ? 'bad' : 'good'"><icon :name="result.failure ? 'warn' : 'check'"/><span class="grow sel">{{ result.failure ? t('Zatrzymano na ostatniej działającej wersji:') + ' ' + result.reached + '. ' + result.failure : t('Działa wersja') + ' ' + result.reached + '.' }}</span></div>
      <p v-for="text in result.notes" :key="text" class="sub sel">{{ text }}</p></template>
    <template v-else>
      <p class="sub">{{ site ? 'Vhostel zmienia PHP po jednej linii i po każdej zmianie otwiera stronę główną. Gdy pojawi się błąd, wraca do ostatniej działającej wersji. Podstron i panelu nie sprawdza, więc przejrzyj je potem.' : 'Vhostel kopiuje wszystkie bazy, uruchamia nową wersję z pustym katalogiem danych i wczytuje je tam. Stary katalog danych zostaje na dysku. Strony nie mają w tym czasie dostępu do bazy.' }}</p>
      <span v-if="!paths" class="spin"></span>
      <p v-else-if="!paths.length">To już najnowsza linia.</p>
      <template v-else><div class="field"><span>Wersja docelowa</span><div class="chips"><button v-for="path in paths" :key="path.line" class="chip" :class="{ on: line === path.line }" :disabled="busy" @click="line = path.line">{{ path.line }}</button></div></div>
        <div class="field"><span>Kolejne kroki</span><div class="chips"><span v-for="step in steps" :key="step" class="badge info">{{ step }}</span></div></div></template></template>
    <log-view channel="upgrade"/>
    <div class="row" style="justify-content:flex-end"><button class="btn" :class="{ ghost: !result }" :disabled="busy" @click="close">Zamknij</button>
      <button v-if="!result && line" class="btn main-btn" :disabled="busy" @click="run"><span v-if="busy" class="spin"></span>Zacznij</button></div>
  </div></div>`,
};

/** Newer versions of downloaded components and of the program. */
const UpdateCard = {
  mixins: [common],
  data: () => ({ checking: false }),
  computed: { report() { return store.updates; }, items() { return this.report?.components ?? []; }, program() { return this.report?.program; } },
  methods: {
    key(item) { return item.component + item.installed; },
    async check() { this.checking = true; await checkUpdates(true); this.checking = false; },
    async apply(item) {
      const answer = await act(this.key(item), 'applyUpdate', { component: item.component, installed: item.installed }, t`Zaktualizowano: ${item.name} ${item.available}.`);
      delete store.progress[this.key(item)];
      await checkUpdates(false);
      return answer;
    },
    async all() { for (const item of [...this.items]) if (!await this.apply(item)) return; },
    self() { act('program', 'updateProgram'); },
  },
  template: `
  <div class="card"><div class="head"><div><h2>Aktualizacje</h2><p class="sub">{{ !report ? 'Jeszcze nie sprawdzano.' : items.length || program ? 'Są nowsze wydania w używanych liniach.' : 'Wszystko jest aktualne.' }} Strona na PHP 7.4 nie zobaczy tu 8.6: na nowszą linię przechodzisz tylko sam, w ustawieniach strony.</p></div>
      <div class="row"><button class="btn" :disabled="checking" @click="check"><span v-if="checking" class="spin"></span><icon v-else name="refresh"/>Sprawdź teraz</button><button v-if="items.length > 1" class="btn main-btn" :disabled="items.some((item) => store.busy[key(item)])" @click="all">Aktualizuj wszystko</button></div></div>
    <div v-if="items.length || program" class="list" style="margin-top:8px">
      <div v-if="program" class="item"><div class="grow"><b>Vhostel {{ program.version }}</b><div class="sub">Pobierze instalator, sprawdzi jego sumę SHA-256 i go uruchomi. Strony i bazy zostają.</div></div>
        <button class="btn sm main-btn" :disabled="store.busy.program" @click="self"><span v-if="store.busy.program" class="spin"></span>{{ store.busy.program ? (store.progress.program ?? 0) + '%' : 'Zainstaluj' }}</button></div>
      <div v-for="item in items" :key="key(item)" class="item"><div class="grow"><b>{{ item.name }}</b><div class="sub mono">{{ item.installed }} → {{ item.available }}</div><div v-if="item.users" class="sub ell">Używa: {{ item.users }}</div></div>
        <button class="btn sm" :disabled="store.busy[key(item)]" @click="apply(item)"><span v-if="store.busy[key(item)]" class="spin"></span>{{ store.busy[key(item)] ? stage(key(item)) : 'Aktualizuj' }}</button></div></div>
    <div v-if="report?.programFailure" class="sub sel" style="margin-top:8px">Nie sprawdzono: Vhostel: {{ report.programFailure }}</div>
    <div v-for="text in report?.failures" :key="text" class="sub sel" style="margin-top:8px">Nie sprawdzono: {{ text }}</div></div>`,
};

/** Checks of the computer with repairs that need a single click. */
const ChecksPage = {
  mixins: [common],
  data: () => ({ items: null, paths: null }),
  mounted() { this.load(); },
  methods: {
    async load() { this.items = null; try { this.items = await host.call('diagnose'); } catch (error) { toast(error.message, true); this.items = []; } },
    badge(status) { return { ok: 'ok', info: 'info', warning: 'warn', error: 'bad' }[status]; },
    label(status) { return t({ ok: 'w porządku', info: 'wskazówka', warning: 'uwaga', error: 'błąd' }[status]); },
    action(fix) { return t({ start: 'Uruchom', hosts: 'Dopisz domeny', trust: 'Zaufaj certyfikatowi', versions: 'Przejdź do wersji', defender: 'Pokaż katalogi' }[fix.split(':')[0]] ?? 'Pobierz i zainstaluj'); },
    async fix(item) {
      const [name, id] = item.fix.split(':');
      if (name === 'versions') { store.page = 'versions'; return; }
      if (name === 'package') { store.need = { id, retry: () => this.load() }; return; }
      if (name === 'defender') { this.paths = await host.call('defenderPaths'); return; }
      if (await act('fix', name, {})) this.load();
    },
    async defender(value) { if (await act('defender', 'defender', { value }, value ? 'Wyłączono katalogi ze skanowania.' : 'Przywrócono skanowanie katalogów.')) { this.paths = null; this.load(); } },
    async dns(value) { if (await act('dns', 'dns', { value }, value ? 'Nowe domeny działają bez pytania o zgodę.' : 'Domeny wróciły do pliku hosts.')) this.load(); },
    async copy() { await navigator.clipboard.writeText(this.items.map((item) => `[${item.status}] ${item.title}: ${item.detail}`).join('\n')); toast('Skopiowano raport.'); },
  },
  template: `
  <div class="page">
    <div class="head"><div><h1>Diagnostyka</h1><p class="sub">Najczęstsze powody, dla których lokalne strony nie działają.</p></div>
      <div class="row"><button class="btn" :disabled="!items?.length" @click="copy"><icon name="copy"/>Kopiuj raport</button><button class="btn" :disabled="!items" @click="load"><icon name="refresh"/>Sprawdź ponownie</button></div></div>
    <div class="card"><div class="setting"><div><b>Domeny bez pytania o zgodę</b><span class="sub">Lokalny DNS obsłuży każdą domenę .{{ store.state.tld }}. Windows zapyta o zgodę raz, a plik hosts nie będzie już potrzebny. Domeny działają, gdy Vhostel jest uruchomiony.</span></div>
      <span v-if="store.busy.dns" class="spin"></span><toggle v-else label="Domeny bez pytania o zgodę" :model-value="store.state.dns" @update:model-value="dns"/></div></div>
    <div v-if="!items" class="card empty"><span class="spin"></span><span class="sub">Sprawdzam</span></div>
    <div v-else class="card"><div class="list"><div v-for="(item, index) in items" :key="index" class="item"><div class="grow"><b>{{ item.title }}</b><div class="sub sel">{{ item.detail }}</div></div>
      <button v-if="item.fix" class="btn sm" :disabled="store.busy.fix" @click="fix(item)">{{ action(item.fix) }}</button>
      <button v-if="item.id === 'defender' && !item.fix" class="btn sm ghost" :disabled="store.busy.defender" @click="defender(false)">Przywróć skanowanie</button>
      <span class="badge" :class="badge(item.status)">{{ label(item.status) }}</span></div></div></div>
    <teleport to="body"><transition name="modal"><div v-if="paths" class="modal" @keydown.esc="paths = null"><div class="dialog" role="dialog" aria-modal="true" aria-label="Windows Defender">
      <div><div class="eyebrow">Windows Defender</div><h1 style="font-size:21px">Wyłączyć te katalogi ze skanowania?</h1></div>
      <p class="sub">Strony przyspieszą, ale Defender nie wykryje w tych katalogach złośliwych plików. Nie rób tego, jeśli trzymasz tam kod z niepewnych źródeł.</p>
      <div class="list scroll"><div v-for="path in paths" :key="path" class="item mono sel">{{ path }}</div></div>
      <div class="row" style="justify-content:flex-end"><button class="btn ghost" @click="paths = null">Anuluj</button><button class="btn main-btn" :disabled="store.busy.defender" @click="defender(true)"><span v-if="store.busy.defender" class="spin"></span>Wyłącz skanowanie</button></div>
    </div></div></transition></teleport>
  </div>`,
};

/** Database and Redis assigned to one site, with everything needed to connect to them. */
const SiteData = {
  components: { BackupList }, mixins: [common],
  props: ['site'],
  data: () => ({ server: '', name: '', list: null, detected: null, confirming: false, redis: '', number: 0, redisList: null }),
  computed: {
    services() { return store.state.services.map((service) => ({ ...service, scheme: store.state.common.components.find((item) => item.id === service.component)?.scheme, endpoint: this.processes.find((item) => item.name === service.name && item.state === 'running')?.endpoint })); },
    servers() { return this.services.filter((service) => ['mysql', 'postgres'].includes(service.scheme)); },
    redisServers() { return this.services.filter((service) => service.scheme === 'redis'); },
    offered() { return store.state.common.components.filter((item) => ['mysql', 'postgres'].includes(item.scheme)); },
    redisOffer() { return store.state.common.components.find((item) => item.scheme === 'redis'); },
    endpoint() { return this.servers.find((item) => item.name === this.server)?.endpoint; },
    redisEndpoint() { return this.redisServers.find((item) => item.name === this.redis)?.endpoint; },
    database() { return this.list?.find((item) => item.name === this.name); },
    linked() { return this.site.databaseServer === this.server && this.site.database === this.name; },
    redisLinked() { return this.site.redisServer === this.redis && this.site.redisDatabase === this.number; },
    keys() { return this.redisList?.find((item) => item.name === String(this.number))?.items ?? 0; },
    /** Other sites that keep their keys in the same numbered database. */
    sharing() { return this.sites.filter((other) => other.domain !== this.site.domain && other.redisServer === this.redis && other.redisDatabase === this.number).map((other) => other.domain).join(', '); },
    mismatch() { return this.detected && this.endpoint && !(this.detected.host === this.endpoint.address && this.detected.port === this.endpoint.port && this.detected.name === this.name); },
  },
  watch: {
    'site.domain': { immediate: true, handler() { this.open(); } },
    server() { this.confirming = false; this.load(); },
    endpoint(now, before) { if (now?.port !== before?.port) this.load(); },
    redis() { this.loadRedis(); },
    redisEndpoint(now, before) { if (now?.port !== before?.port) this.loadRedis(); },
    name() { this.confirming = false; },
  },
  methods: {
    panelsOf,
    size(bytes) { return bytes < 1048576 ? `${Math.ceil(bytes / 1024)} KB` : `${(bytes / 1048576).toFixed(1)} MB`; },
    async open() {
      const { domain } = this.site;
      const { detected, suggestion } = await host.call('siteData', { domain });
      if (domain !== this.site.domain) return;
      this.detected = detected;
      const matching = detected && this.servers.find((item) => item.endpoint?.address === detected.host && item.endpoint.port === detected.port);
      this.server = this.site.databaseServer || matching?.name || (this.servers.find((item) => item.endpoint) ?? this.servers[0])?.name || '';
      this.name = this.site.database || matching && detected.name || suggestion;
      this.redis = this.site.redisServer || (this.redisServers.find((item) => item.endpoint) ?? this.redisServers[0])?.name || '';
      this.number = this.site.redisServer ? this.site.redisDatabase : this.unused();
      this.load(); this.loadRedis();
    },
    /** First numbered database that no other site uses; the default configuration offers sixteen. */
    unused() {
      const taken = this.sites.filter((other) => other.domain !== this.site.domain && other.redisServer === this.redis).map((other) => other.redisDatabase);
      return Array.from({ length: 16 }, (_, index) => index).find((index) => !taken.includes(index)) ?? 0;
    },
    async load() {
      this.list = null;
      if (!this.endpoint) return;
      const { server } = this;
      let list = [];
      try { list = await host.call('databases', { service: server }); } catch (error) { if (server === this.server) toast(error.message, true); }
      // An answer of a server that is no longer selected would describe the wrong databases.
      if (server === this.server) this.list = list;
    },
    async loadRedis() {
      this.redisList = null;
      if (!this.redisEndpoint) return;
      const { redis } = this;
      let list = null;
      try { list = await host.call('databases', { service: redis }); } catch (error) { if (redis === this.redis) toast(error.message, true); }
      if (redis === this.redis) this.redisList = list;
    },
    start(name) { return act('control' + name, 'control', { action: 'start', name }, t`Uruchomiono: ${name}.`); },
    async install(component) {
      const key = component.id;
      if (!await act(key, 'install', { component: component.id, version: '' }, t`Zainstalowano: ${component.name}.`)) return;
      if (component.scheme === 'redis') this.redis = component.id; else this.server = component.id;
    },
    link() { return act('database', 'linkDatabase', { domain: this.site.domain, service: this.server, name: this.name }, 'Przypisano bazę do strony.'); },
    async create() {
      // The selection may change while the server works.
      const { server: service, name, site: { domain } } = this;
      if (await act('database', 'createDatabase', { service, name })) { await act('database', 'linkDatabase', { domain, service, name }, 'Przypisano bazę do strony.'); this.load(); }
    },
    async drop() {
      if (!this.confirming) { this.confirming = true; return; }
      this.confirming = false;
      if (await act('database', 'dropDatabase', { service: this.server, name: this.name }, t`Usunięto bazę ${this.name}.`)) this.load();
    },
    linkRedis() { return act('redis', 'linkRedis', { domain: this.site.domain, service: this.redis, database: this.number }, 'Przypisano bazę Redis do strony.'); },
    /** Creates a Redis server used by this site only. */
    async ownRedis() {
      const component = this.redisServers[0].component;
      const suggestion = await host.call('suggestService', { component });
      const name = `redis-${this.site.domain.replaceAll('.', '-')}`.slice(0, 41);
      if (!await act('ownRedis', 'addService', { component, name, version: '', port: suggestion.port }, t`Dodano usługę ${name}.`)) return;
      this.redis = name; this.number = 0;
      await this.linkRedis();
    },
    manageRedis() { store.managing = { service: this.redis, name: '', database: String(this.number) }; },
    async copy(endpoint, database) {
      await navigator.clipboard.writeText(connection(endpoint, database, this.site.profile));
      toast(this.site.profile === 'wordpress' ? 'Skopiowano wiersze do pliku wp-config.php.' : 'Skopiowano dane połączenia do pliku .env.');
    },
  },
  template: `
  <div class="grid" style="gap:22px">
    <section class="field roomy"><span>Baza danych</span>
      <div v-if="servers.length" class="chips"><button v-for="item in servers" :key="item.name" class="chip" :class="{ on: server === item.name }" @click="server = item.name">{{ item.name }}</button></div>
      <template v-else><small class="sub">Nie ma jeszcze żadnego serwera baz danych. Pobierz jeden z nich:</small>
        <div class="chips"><button v-for="item in offered" :key="item.id" class="chip" :disabled="store.busy[item.id]" @click="install(item)"><span v-if="store.busy[item.id]">{{ item.name }} {{ stage(item.id) }}</span><span v-else>{{ item.name }}</span></button></div></template>
      <div v-if="server && !endpoint" class="notice warn"><icon name="warn"/><span class="grow">Serwer {{ server }} nie działa.</span><button class="btn sm" :disabled="store.busy['control' + server]" @click="start(server)"><icon name="play"/>Uruchom</button></div>
      <template v-if="endpoint">
        <div class="row"><input class="input mono" v-model.trim="name" list="site-databases" maxlength="63" spellcheck="false" aria-label="Nazwa bazy"><datalist id="site-databases"><option v-for="item in list" :value="item.name"></option></datalist>
          <span v-if="!list" class="spin"></span>
          <button v-else-if="!database" class="btn main-btn" :disabled="!name || store.busy.database" @click="create"><icon name="plus"/>Utwórz bazę</button>
          <button v-else-if="!linked" class="btn main-btn" :disabled="store.busy.database" @click="link">Przypisz do strony</button>
          <span v-else class="badge ok"><icon name="check" style="width:13px;height:13px"/>przypisana</span></div>
        <dl class="facts access">
          <div><dt>Host</dt><dd class="mono sel">{{ endpoint.address }}</dd></div><div><dt>Port</dt><dd class="mono sel">{{ endpoint.port }}</dd></div>
          <div><dt>Użytkownik</dt><dd class="mono sel">{{ endpoint.scheme === 'mysql' ? 'root' : 'postgres' }}</dd></div><div><dt>Hasło</dt><dd class="mono sel">{{ endpoint.password || t('puste') }}</dd></div>
          <div><dt>Baza</dt><dd class="mono sel">{{ name }}</dd></div><div><dt>Rozmiar</dt><dd>{{ database ? size(database.bytes) : t('jeszcze nie istnieje') }}</dd></div></dl>
        <div class="row wrap">
          <button class="btn sm" @click="copy(endpoint, name)"><icon name="copy"/>Kopiuj dane</button>
          <button v-for="panel in panelsOf(endpoint, database ? name : '')" :key="panel.label" class="btn sm" @click="act('open', 'openSite', { url: panel.url })"><icon name="open"/>{{ panel.label }}</button>
          <button class="btn sm" @click="store.managing = { service: server, name: '' }"><icon name="db"/>Wszystkie bazy</button>
          <button v-if="database" class="btn sm ghost bad" :disabled="store.busy.database" @click="drop"><icon name="trash"/>{{ confirming ? 'Na pewno, skasuj dane' : 'Usuń bazę' }}</button></div>
        <div v-if="mismatch" class="notice warn"><icon name="warn"/><span class="grow">W pliku {{ detected.file }} strona ma teraz inną bazę: <b class="mono sel">{{ detected.host }}:{{ detected.port }}, {{ detected.name }}</b>. Aby używała tej, wklej tam skopiowane dane.</span></div>
        <backup-list v-if="list && name" :service="server" :name="name" @changed="load"/>
      </template></section>

    <section class="field roomy"><span>Redis</span>
      <div v-if="redisServers.length" class="chips"><button v-for="item in redisServers" :key="item.name" class="chip" :class="{ on: redis === item.name }" @click="redis = item.name">{{ item.name }}</button></div>
      <div v-else-if="redisOffer" class="row wrap"><button class="btn sm" :disabled="store.busy.redis" @click="install(redisOffer)"><span v-if="store.busy.redis" class="spin"></span><icon v-else name="down"/>Pobierz {{ redisOffer.name }}</button><small class="sub grow">{{ redisOffer.notice }}</small></div>
      <div v-if="redis && !redisEndpoint" class="notice warn"><icon name="warn"/><span class="grow">Serwer {{ redis }} nie działa.</span><button class="btn sm" :disabled="store.busy['control' + redis]" @click="start(redis)"><icon name="play"/>Uruchom</button></div>
      <template v-if="redisEndpoint">
        <div class="row"><label class="row">Numer bazy<input class="input mono" style="width:80px" type="number" min="0" max="15" v-model.number="number"></label><span class="sub grow">klucze: {{ keys }}</span>
          <button v-if="!redisLinked" class="btn main-btn" :disabled="store.busy.redis" @click="linkRedis">Przypisz do strony</button><span v-else class="badge ok"><icon name="check" style="width:13px;height:13px"/>przypisana</span></div>
        <small v-if="sharing" class="sub">Tej samej bazy używa też: {{ sharing }}. Wyczyszczenie kluczy dotknie obu stron.</small>
        <dl class="facts access"><div><dt>Host</dt><dd class="mono sel">{{ redisEndpoint.address }}</dd></div><div><dt>Port</dt><dd class="mono sel">{{ redisEndpoint.port }}</dd></div></dl>
        <div class="row wrap"><button class="btn sm" @click="copy(redisEndpoint, String(number))"><icon name="copy"/>Kopiuj dane</button>
          <button class="btn sm" @click="manageRedis"><icon name="db"/>Klucze i czyszczenie</button>
          <button class="btn sm" :disabled="store.busy.ownRedis" @click="ownRedis"><icon name="plus"/>Osobny Redis dla tej strony</button></div>
      </template></section>
  </div>`,
};

/** Makes a site available on the internet through ngrok. */
const ShareDialog = {
  mixins: [common],
  data: () => ({ token: '', changing: false }),
  computed: {
    installed() { return store.state.common.runtimes.some((runtime) => runtime.component === 'ngrok'); },
    component() { return store.state.common.components.find((item) => item.id === 'ngrok'); },
    share() { return store.state.common.snapshot?.share; },
    active() { return this.share?.domain === store.sharing; },
  },
  methods: {
    async save() { if (await act('token', 'ngrokToken', { token: this.token }, 'Zapisano token.')) { this.token = ''; this.changing = false; } },
    async copy() { await navigator.clipboard.writeText(this.share.url); toast('Skopiowano adres.'); },
    visit(url) { act('open', 'openSite', { url }); },
  },
  template: `
  <div class="modal" @mousedown.self="store.sharing = ''" @keydown.esc="store.sharing = ''"><div class="dialog" role="dialog" aria-modal="true" aria-label="Udostępnij stronę">
    <div><div class="eyebrow">Udostępnij stronę</div><h1 style="font-size:21px">{{ store.sharing }}</h1></div>
    <template v-if="!installed"><p class="sub">Strona będzie dostępna w internecie pod adresem HTTPS od ngrok, dopóki jej nie wyłączysz.</p><p class="sub">{{ component.notice }}</p>
      <button class="btn main-btn" :disabled="store.busy.ngrok" @click="act('ngrok', 'install', { component: 'ngrok', version: '' }, 'Zainstalowano ngrok.')"><span v-if="store.busy.ngrok" class="spin"></span><icon v-else name="down"/>{{ store.busy.ngrok ? stage('ngrok') : t('Pobierz ngrok') }}</button></template>
    <template v-else-if="!store.state.ngrokToken || changing"><p class="sub">Wklej token swojego konta ngrok. Zostanie zaszyfrowany na tym komputerze.</p>
      <form class="row" @submit.prevent="save"><input class="input mono" type="password" v-model.trim="token" autocomplete="off" aria-label="Token ngrok" placeholder="Authtoken"><button class="btn main-btn" :disabled="!token || store.busy.token">Zapisz</button></form>
      <button class="btn ghost" @click="visit('https://dashboard.ngrok.com/get-started/your-authtoken')"><icon name="open"/>Otwórz stronę z tokenem</button></template>
    <template v-else-if="active"><div class="row"><input class="input mono" :value="share.url" readonly aria-label="Adres publiczny"><button class="btn" @click="copy"><icon name="copy"/>Kopiuj</button><button class="btn" @click="visit(share.url)"><icon name="open"/>Otwórz</button></div>
      <p class="sub">Każdy, kto zna ten adres, widzi stronę i może się na niej logować. Wyłącz udostępnianie, gdy nie jest już potrzebne.</p></template>
    <template v-else><p class="sub">Każdy, kto dostanie adres, zobaczy stronę i będzie mógł się na niej logować. Panele baz danych pozostają niedostępne.</p>
      <p v-if="share" class="sub">Teraz udostępniana jest {{ share.domain }}. Jej udostępnianie się zakończy.</p></template>
    <div class="row"><span class="grow"><button v-if="installed && store.state.ngrokToken && !changing && !active" class="btn ghost" @click="changing = true">Zmień token</button></span>
      <button class="btn ghost" @click="store.sharing = ''">Zamknij</button>
      <button v-if="active" class="btn bad" :disabled="store.busy.share" @click="act('share', 'unshare', {}, 'Zakończono udostępnianie.')">Wyłącz</button>
      <button v-else-if="installed && store.state.ngrokToken && !changing" class="btn main-btn" :disabled="store.busy.share" @click="act('share', 'share', { domain: store.sharing }, 'Strona jest dostępna w internecie.')"><span v-if="store.busy.share" class="spin"></span>Udostępnij</button></div>
  </div></div>`,
};

/** Access for AI agents through the Model Context Protocol. */
const AgentPage = {
  mixins: [common],
  data: () => ({ client: 'claude' }),
  computed: {
    access() { return store.state.mcp; },
    levels() {
      return [
        ['off', t('Wyłączony'), t('Agent nie ma dostępu.')],
        ['read', t('Odczyt'), t('Stan usług, konfiguracja, dzienniki, lista baz i kluczy Redis.')],
        ['manage', t('Zarządzanie'), t('Także dodawanie stron, konfiguracja, instalowanie wersji, sterowanie usługami i tworzenie baz. Przez konfigurację procesów agent może uruchamiać polecenia.')],
        ['full', t('Pełny'), t('Także usuwanie stron, usług i baz oraz udostępnianie strony w internecie.')],
      ];
    },
    command() {
      const { tool, common: { home } } = store.state;
      const args = ['--home', home, 'mcp'];
      const server = { command: tool, args };
      return {
        claude: `claude mcp add vhostel --scope user -- "${tool}" --home "${home}" mcp`,
        codex: `[mcp_servers.vhostel]\ncommand = '${tool}'\nargs = ['--home', '${home}', 'mcp']`,
        json: JSON.stringify({ mcpServers: { vhostel: server } }, null, 2),
        vscode: JSON.stringify({ servers: { vhostel: { type: 'stdio', ...server } } }, null, 2),
      }[this.client];
    },
    note() {
      return {
        claude: t('Wpisz w terminalu.'), codex: t('Dopisz do pliku ~/.codex/config.toml.'),
        json: t('Claude Desktop: claude_desktop_config.json. Cursor: ~/.cursor/mcp.json.'), vscode: t('Dopisz do pliku .vscode/mcp.json w projekcie.'),
      }[this.client];
    },
  },
  methods: { async copy() { await navigator.clipboard.writeText(this.command); toast('Skopiowano konfigurację.'); } },
  template: `
  <div class="page">
    <div class="head"><div><h1>Agent AI</h1><p class="sub">Asystent obsługujący MCP może zarządzać Vhostelem za Ciebie.</p></div></div>
    <div class="card grid"><h2>Dostęp</h2><div class="choices four">
      <button v-for="[id, name, note] in levels" :key="id" class="choice" :class="{ on: access === id }" :disabled="store.busy.mcp" @click="act('mcp', 'setMcp', { access: id }, 'Zmieniono dostęp agenta.')"><b>{{ name }}</b><small class="sub">{{ note }}</small></button></div>
      <p class="sub">Zmiana działa od razu. Od poziomu „Zarządzanie” agent może uruchamiać polecenia na tym komputerze, więc dawaj go tylko agentowi, któremu ufasz. Treść dzienników i konfiguracji trafia do dostawcy modelu, z którego korzystasz.</p></div>
    <div class="card grid"><h2>Podłączenie</h2>
      <div class="seg" style="justify-self:start"><button v-for="[id, name] in [['claude', 'Claude Code'], ['codex', 'Codex'], ['json', 'Claude Desktop, Cursor'], ['vscode', 'VS Code']]" :key="id" :class="{ on: client === id }" @click="client = id">{{ name }}</button></div>
      <p class="sub">{{ note }}</p><pre class="code sel" style="min-height:0">{{ command }}</pre>
      <div class="row"><button class="btn main-btn" @click="copy"><icon name="copy"/>Kopiuj</button><span class="sub">Serwer uruchamia sam agent. Nie otwiera żadnego portu w sieci.</span></div></div>
  </div>`,
};

const SitesPage = {
  components: { DocrootField, ServerField, SiteData, ComposerBox, CommandBox, ProxyBox, ToolField }, mixins: [common],
  data: () => ({ search: '', part: 'ini', tab: store.tab, text: '', saved: '', effective: null, removing: false }),
  computed: {
    shown() { return this.sites.filter((site) => (site.domain + site.path + site.proxy).toLowerCase().includes(this.search.toLowerCase())); },
    current() { return this.sites.find((site) => site.domain === store.site) ?? this.sites[0]; },
    shared() { const share = store.state.common.snapshot?.share; return share?.domain === this.current.domain && share; },
    inHosts() { return !store.state.missingHosts.includes(this.current.domain); },
    active() { return this.current.php || (store.state.defaultPhp || ''); },
    missingPhp() { const wanted = this.current.php; return wanted && !this.php.some((r) => r.version === wanted || r.version.startsWith(wanted + '.')); },
  },
  watch: {
    'current.domain': { immediate: true, handler(now, before) { if (before) this.tab = store.tab; store.tab = 'general'; this.removing = false; } },
    async tab(tab) {
      if (tab === 'config') await this.open(this.current.proxy ? 'all' : this.part);
      if (tab === 'effective') {
        this.effective = null;
        try { this.effective = await host.call('effective', { domain: this.current.domain }); } catch (error) { toast(error.message, true); this.tab = 'general'; }
      }
    },
  },
  methods: {
    setServer(server) { act('server', 'setServer', { domain: this.current.domain, server }, t`${this.current.domain} używa teraz serwera ${server}.`); },
    setPhp(version) { if (version !== this.active) act('php', 'setPhp', { domain: this.current.domain, version }, t`${this.current.domain} używa PHP ${version}.`); },
    setDocroot(docroot) { act('docroot', 'setDocroot', { domain: this.current.domain, docroot }, 'Zmieniono root folder.'); },
    flag(key, value) { act(key, 'setFlag', { domain: this.current.domain, key, value }); },
    async open(part) { this.part = part; this.text = this.saved = await host.call(part === 'ini' ? 'siteIni' : 'siteText', { domain: this.current.domain }); },
    async save() { if (await act('save', this.part === 'ini' ? 'saveSiteIni' : 'saveSite', { domain: this.current.domain, text: this.text }, 'Zapisano ustawienia.')) this.saved = this.text; },
    async remove() { if (await act('remove', 'removeSite', { domain: this.current.domain }, this.current.proxy ? 'Usunięto stronę.' : 'Usunięto stronę. Pliki projektu pozostały.')) { store.site = null; cleanHosts(); } },
  },
  template: `
  <div class="page">
    <div class="head"><div><h1>Strony</h1><p class="sub">Każda ma własną wersję PHP, Node.js lub Pythona i własne ustawienia.</p></div>
      <button class="btn main-btn" @click="store.adding = 'project'" :disabled="!php.length"><icon name="plus"/>Dodaj stronę</button></div>
    <div v-if="!sites.length" class="card empty"><icon name="globe"/><h2>Dodaj pierwszą stronę</h2><p class="sub">Wystarczy wskazać katalog. Vhostel rozpozna WordPressa, Joomlę, Laravela i Symfony oraz projekty Node.js i Python.</p></div>
    <div v-else class="split">
      <div class="card site-list">
        <input class="input" v-model="search" placeholder="Szukaj strony" aria-label="Szukaj strony" style="margin-bottom:6px">
        <button v-for="site in shown" :key="site.domain" class="site" :class="{ on: site === current }" @click="store.site = site.domain">
          <span class="avatar">{{ site.domain.slice(0, 2) }}</span>
          <span class="grow"><b class="ell">{{ site.domain }}</b><small>{{ site.command || site.proxy ? engineOf(site) : site.profile + ' · ' + engineOf(site) }}</small></span>
          <span class="dot" :class="{ running: live(site.domain), failed: problem(site.domain) }"></span>
        </button>
      </div>
      <div class="card grid" style="gap:18px">
        <div class="row">
          <div class="grow"><h2 class="ell" style="font-size:20px">{{ current.domain }}</h2><div class="sub mono ell sel">{{ current.proxy || current.path }}</div></div>
          <button v-if="!current.proxy" class="btn icon" title="Otwórz katalog" aria-label="Otwórz katalog" @click="act('dir', 'openFolder', { domain: current.domain })"><icon name="folder"/></button>
          <button v-if="!current.proxy" class="btn icon" title="Terminal z PHP tej strony" aria-label="Terminal z PHP tej strony" @click="act('term', 'terminal', { domain: current.domain })"><icon name="term"/></button>
          <button class="btn" :disabled="!live(current.domain)" @click="store.sharing = current.domain"><icon name="share"/>Udostępnij</button>
          <button class="btn main-btn" :disabled="!live(current.domain)" @click="openSite(current)"><icon name="open"/>Otwórz</button>
        </div>
        <div v-if="problem(current.domain)" class="notice bad"><icon name="warn"/><span class="grow sel">{{ problem(current.domain) }}</span></div>
        <div v-if="current.withoutIndex" class="notice warn"><icon name="warn"/><div class="grow"><b>Brakuje strony startowej</b><div class="sub">W root folderze nie ma pliku index.html ani index.php, więc przeglądarka pokaże błąd 403.<template v-if="current.withoutIndex.length"> Są za to: <span class="mono sel">{{ current.withoutIndex.join(', ') }}</span>. Zmień nazwę właściwego pliku na index.</template></div></div><button class="btn sm" @click="act('dir', 'openFolder', { domain: current.domain })"><icon name="folder"/>Otwórz katalog</button></div>
        <div v-if="shared" class="notice warn"><icon name="globe"/><span class="grow">Strona jest dostępna w internecie: <b class="mono sel">{{ shared.url }}</b></span><button class="btn sm" @click="store.sharing = current.domain">Pokaż</button></div>
        <div v-if="missingPhp" class="notice warn"><icon name="down"/><span class="grow">Ta strona używa PHP {{ current.php }}, którego nie ma na tym komputerze.</span>
          <button class="btn sm" :disabled="store.busy['php' + current.php]" @click="act('php' + current.php, 'install', { component: 'php', version: current.php }, 'Pobrano PHP ' + current.php + '.')"><span v-if="store.busy['php' + current.php]" class="spin"></span>Pobierz PHP {{ current.php }}</button></div>
        <div class="seg" style="justify-self:start">
          <button v-for="[id, name] in [['general', 'Ogólne'], ...(current.proxy ? [] : [['data', 'Baza i Redis']]), ['config', 'Konfiguracja'], ['effective', 'Wynik']]" :class="{ on: tab === id }" @click="tab = id">{{ name }}</button>
        </div>

        <div v-if="tab === 'general'" class="grid">
          <proxy-box v-if="current.proxy" :site="current"/>
          <command-box v-else-if="current.command" :site="current"/>
          <div v-else class="field"><span>Wersja PHP</span>
            <div class="chips"><button v-for="version in lines" class="chip" :class="{ on: active === version || line(active || '0.0') === version }" :disabled="store.busy.php" @click="setPhp(version)">{{ version }}</button></div>
            <span v-if="!active">Używana jest domyślna: {{ live(current.domain)?.php ?? php[0]?.version }}</span>
            <div class="row wrap"><button class="btn sm" :disabled="!live(current.domain)" @click="store.upgrading = { kind: 'site', name: current.domain }"><icon name="refresh"/>Przejdź na nowszą, krok po kroku</button></div></div>
          <tool-field v-if="current.profile === 'python' || current.python" :site="current" tool="python"/>
          <tool-field v-if="current.profile !== 'python' && !current.proxy" :site="current" tool="node"/>
          <composer-box v-if="current.composer" :site="current"/>
          <div v-if="!current.proxy" class="field"><span>Katalog strony</span>
            <div class="row"><input class="input mono" :value="current.path" readonly aria-label="Katalog strony"><button class="btn" :disabled="store.busy.path" @click="act('path', 'pickPath', { domain: current.domain })"><icon name="folder"/>Zmień</button></div>
            <small class="sub">Tu leżą wszystkie pliki projektu.</small></div>
          <docroot-field v-if="!current.command && !current.proxy" :path="current.path" :model-value="current.docroot" @update:model-value="setDocroot"/>
          <server-field v-if="!current.command && !current.proxy" :model-value="current.server" @update:model-value="setServer"/>
          <div><div class="setting"><div><b>Adres</b><span class="sub">{{ inHosts ? store.state.dns ? 'Domenę obsługuje lokalny DNS.' : 'Domena jest w pliku hosts.' : t('Domeny nie ma w pliku hosts, więc strona otwiera się pod adresem:') + ' ' + (live(current.domain)?.directUrl ?? 'IP') }}</span></div>
              <span v-if="inHosts" class="badge ok">{{ current.domain }}</span><button v-else class="btn sm" :disabled="store.busy.hosts" @click="act('hosts', 'hosts', {}, 'Domeny zapisane.')">Dopisz domenę</button></div>
            <div class="setting"><div><b>HTTPS</b><span class="sub">Zwykłe adresy http są przekierowywane.</span></div><toggle label="HTTPS" :model-value="current.https" @update:model-value="flag('https', $event)"/></div>
            <div v-if="!current.command && !current.proxy" class="setting"><div><b>Izolacja strony</b><span class="sub">PHP tej strony ma własne procesy, sesje i pliki tymczasowe, a pliki czyta i zapisuje tylko w katalogu strony.</span></div><toggle label="Izolacja strony" :model-value="current.isolate" @update:model-value="flag('isolate', $event)"/></div>
            <div v-if="!current.proxy" class="setting"><div><b>Autostart strony</b><span class="sub">Przypisana baza, Redis i procesy w tle startują razem z Vhostelem. Po wyłączeniu uruchomi je dopiero przycisk Otwórz lub Uruchom.</span></div><toggle label="Autostart strony" :model-value="current.autostart" @update:model-value="flag('autostart', $event)"/></div>
            <div v-if="!current.command && !current.proxy" class="setting"><div><b>Xdebug</b><span class="sub">Debugowanie w edytorze na porcie 9003. Zaczyna się po włączeniu go w rozszerzeniu przeglądarki, pozostałe strony działają bez zmian.</span></div><span v-if="store.busy.xdebug" class="spin"></span><toggle v-else label="Xdebug" :model-value="current.xdebug" @update:model-value="act('xdebug', 'setXdebug', { domain: current.domain, value: $event })"/></div>
            <div class="setting"><div><b>Strona włączona</b><span class="sub">Wyłączona nie zużywa zasobów i zachowuje ustawienia.</span></div><toggle label="Strona włączona" :model-value="current.enabled" @update:model-value="flag('enabled', $event)"/></div>
            <div class="setting"><div><b>Usuń z Vhostela</b><span class="sub">{{ current.proxy ? 'Zniknie też wpis w pliku hosts. Program pod adresem docelowym działa dalej.' : 'Zniknie też wpis w pliku hosts. Pliki projektu pozostaną na dysku.' }}</span></div>
              <span v-if="removing" class="row"><button class="btn sm ghost" @click="removing = false">Anuluj</button><button class="btn sm bad" @click="remove">Usuń {{ current.domain }}</button></span>
              <button v-else class="btn sm bad" @click="removing = true"><icon name="trash"/>Usuń</button></div></div>
        </div>

        <site-data v-else-if="tab === 'data'" :site="current"/>

        <div v-else-if="tab === 'config'" class="grid">
          <div v-if="!current.proxy" class="chips"><button v-for="[id, name] in [['ini', 'php.ini tej strony'], ['all', 'Pozostałe ustawienia']]" :key="id" class="chip" :class="{ on: part === id }" :disabled="text !== saved" @click="open(id)">{{ name }}</button></div>
          <p v-if="part === 'ini'" class="sub">Dotyczy tylko tej strony i ma pierwszeństwo przed ustawieniami globalnymi. Wpisz wyłącznie to, co ma być inne. Pełny wynik pokazuje zakładka „Wynik”.</p>
          <p v-else-if="current.proxy" class="sub">Ta strona tylko przekazuje ruch. Działają pola proxy, aliases, https, enabled oraz nginx.</p>
          <p v-else class="sub">Rozszerzenia, zmienne, dowolne dyrektywy <b>php.ini</b>, <b>nginx</b> i <b>Apache</b> oraz procesy w tle. Przykłady są na dole pliku.</p>
          <textarea class="code" v-model="text" spellcheck="false" :placeholder="part === 'ini' ? 'memory_limit = 1G\\nupload_max_filesize = 256M\\npost_max_size = 256M\\nmax_execution_time = 300' : ''" aria-label="Ustawienia strony" @keydown.ctrl.s.prevent="save"></textarea>
          <div class="row" style="justify-content:flex-end"><button class="btn ghost" :disabled="text === saved" @click="text = saved">Cofnij</button>
            <button class="btn main-btn" :disabled="text === saved || store.busy.save" @click="save"><span v-if="store.busy.save" class="spin"></span>Sprawdź i zapisz</button></div>
        </div>

        <div v-else class="grid">
          <p class="sub">Dokładnie to, co dostają PHP i serwer po złożeniu wszystkich warstw.</p>
          <div v-if="!effective" class="empty"><span class="spin"></span></div>
          <template v-else><template v-if="effective.ini"><div class="eyebrow">php.ini</div><pre class="code">{{ effective.ini }}</pre></template><div class="eyebrow">nginx</div><pre class="code">{{ effective.nginx }}</pre><template v-if="effective.apache"><div class="eyebrow">Apache</div><pre class="code">{{ effective.apache }}</pre></template></template>
        </div>
      </div>
    </div>
  </div>`,
};

/** Lines of Node.js or Python kept side by side, with the default one for sites without their own choice. */
const ToolCard = {
  mixins: [common], props: ['tool'],
  data: () => ({ offers: [], loading: true, failed: '', all: false }),
  computed: {
    name() { return TOOLS[this.tool].name; },
    hint() { return TOOLS[this.tool].hint; },
    standard() { return store.state.defaults[this.tool]; },
    removeLabel() { return t`Usuń ${this.name}`; },
    installed() { return store.state.common.runtimes.filter((r) => r.component === this.tool); },
    majors() { return [...new Set(this.installed.map((r) => toolLine(this.tool, r.version)))]; },
    rows() {
      const known = this.offers.map((item) => ({ ...item, have: this.installed.filter((r) => toolLine(this.tool, r.version) === item.line) }));
      const other = this.majors.filter((id) => !this.offers.some((item) => item.line === id)).map((id) => ({ line: id, version: '', lts: false, have: this.installed.filter((r) => toolLine(this.tool, r.version) === id) }));
      return [...known, ...other];
    },
    shown() { let recent = 0; return this.rows.filter((row, index) => this.all || row.have.length || index === 0 || ((row.lts || this.tool === 'python') && recent++ < 3)); },
  },
  async mounted() {
    try { this.offers = await host.call('toolLines', { tool: this.tool }); } catch (error) { this.failed = error.message; }
    this.loading = false;
  },
  methods: {
    async install(version) { await act(this.tool + version, 'install', { component: this.tool, version }, t`Zainstalowano ${this.name} ${version}.`); delete store.progress[this.tool + version]; },
    remove(runtime) { act(runtime.store, 'uninstall', { store: runtime.store }, runtime.linked ? 'Odłączono wersję. Jej katalog pozostał.' : 'Usunięto wersję.'); },
    setDefault(version) { act('default' + this.tool, 'setDefaultTool', { tool: this.tool, version }, 'Zmieniono domyślną wersję.'); },
  },
  template: `
  <div class="card"><h2>{{ name }}</h2><p class="sub">{{ t(hint) }}</p>
    <div v-if="majors.length" class="setting"><div><b>Wersja domyślna</b><span class="sub">Dla stron, które nie wybierają własnej.</span></div>
      <div class="chips"><button class="chip" :class="{ on: !standard }" :disabled="store.busy['default' + tool]" @click="setDefault('')">z Windows</button><button v-for="id in majors" :key="id" class="chip" :class="{ on: (standard && toolLine(tool, standard)) === id }" :disabled="store.busy['default' + tool]" @click="setDefault(id)">{{ id }}</button></div></div>
    <div v-if="failed" class="notice bad"><icon name="warn"/><span class="grow sel">{{ failed }}</span></div>
    <div class="list" style="margin-top:8px"><template v-for="row in shown" :key="row.line">
      <div v-for="runtime in row.have" :key="runtime.store" class="item"><span class="mono grow">{{ runtime.version }}</span><span v-if="row.lts" class="badge">LTS</span><span class="badge ok">gotowa</span>
        <button class="btn icon ghost sm bad" :aria-label="removeLabel + ' ' + runtime.version" title="Usuń" @click="remove(runtime)"><icon name="trash" style="width:15px;height:15px"/></button></div>
      <div v-if="row.version && !row.have.some((r) => r.version === row.version)" class="item"><span class="mono grow">{{ row.version }}</span><span v-if="row.lts" class="badge">LTS</span>
        <button class="btn sm" :disabled="store.busy[tool + row.version]" @click="install(row.version)"><template v-if="store.busy[tool + row.version]"><span class="spin"></span>{{ stage(tool + row.version) }}</template><template v-else><icon name="down"/>Pobierz</template></button></div></template>
      <div v-if="loading" class="item"><span class="spin"></span><span class="sub">Sprawdzam oficjalną listę</span></div></div>
    <button v-if="!all && shown.length < rows.length" class="btn sm ghost" @click="all = true">Pokaż starsze wersje</button></div>`,
};

const VersionsPage = {
  components: { UpdateCard, ToolCard }, mixins: [common],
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
    <div class="head"><div><h1>Wersje</h1><p class="sub">Wiele wersji działa obok siebie. Pobieranie tylko z oficjalnych stron.</p></div>
      <div class="row"><button class="btn" :disabled="store.busy.import" @click="add('importFolder')"><icon name="folder"/>Dodaj katalog</button><button class="btn" :disabled="store.busy.import" @click="add('importZip')"><icon name="box"/>Dodaj ZIP</button></div></div>
    <div v-if="failed" class="notice bad"><icon name="warn"/><span class="grow sel">{{ failed }}</span></div>
    <update-card/>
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
    <div class="card"><h2>Composer</h2><p class="sub">Instalator pakietów PHP, część Vhostela. Pobiera się razem z PHP z getcomposer.org.</p><div class="list" style="margin-top:8px">
      <div v-for="version in store.state.common.composer" :key="version" class="item"><span class="mono grow">{{ version }}</span><span class="badge ok">gotowa</span></div>
      <div v-if="!store.state.common.composer.length" class="item"><span class="grow sub">Nie jest jeszcze pobrany.</span><button class="btn sm" :disabled="store.busy.composerTool || !php.length" @click="act('composerTool', 'installComposer', {}, 'Pobrano Composera.')"><span v-if="store.busy.composerTool" class="spin"></span><icon v-else name="down"/>Pobierz</button></div></div></div>
    <tool-card tool="node"/>
    <tool-card tool="python"/>
    <div class="card"><h2>nginx</h2><div class="list" style="margin-top:8px">
      <div v-for="runtime in nginx" class="item"><span class="mono grow">{{ runtime.version }}</span><span class="badge ok">gotowa</span></div>
      <div v-if="nginxOffers[0] && !nginx.some((r) => r.version === nginxOffers[0])" class="item"><span class="mono grow">{{ nginxOffers[0] }}</span>
        <button class="btn sm" :disabled="store.busy['nginx' + nginxOffers[0]]" @click="install('nginx', nginxOffers[0])"><icon name="down"/>Pobierz</button></div></div></div>
  </div>`,
};

const ServicesPage = {
  components: { PanelNotice, ServiceRow, ServiceList }, mixins: [common],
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
    <panel-notice/>
    <div class="card"><service-list/></div>
    <div v-if="workers.length" class="card"><h2>Procesy stron</h2><div class="list" style="margin-top:8px"><service-row v-for="item in workers" :key="item.name" :name="item.name" :title="item.name" :process="item"/></div></div>

    <div><h2>Dodaj usługę</h2><p class="sub">Pliki pochodzą od producentów. Kilka wersji tej samej bazy działa obok siebie, każda z własnymi danymi.</p></div>
    <div class="grid versions">
      <div v-for="component in store.state.common.components.filter((item) => !TOOLS[item.id])" :key="component.id" class="card version" :class="{ have: installed(component.id).length }">
        <div class="row"><span class="avatar"><icon :name="component.perLine ? 'db' : 'box'"/></span><b class="grow">{{ component.name }}</b><span v-if="installed(component.id).length" class="badge ok">jest</span></div>
        <p class="sub">{{ component.description }}</p>
        <div v-for="runtime in installed(component.id)" :key="runtime.store" class="row"><span class="mono grow">{{ runtime.version }}</span>
          <button class="btn icon ghost sm bad" title="Usuń" :aria-label="'Usuń ' + component.name + ' ' + runtime.version" @click="remove(runtime, component)"><icon name="trash" style="width:15px;height:15px"/></button></div>
        <button v-if="component.service && installed(component.id).length" class="btn sm" @click="newInstance(component)"><icon name="plus"/>Nowa instancja</button>
        <button v-if="panelSite(component.id)" class="btn sm main-btn" @click="act('open', 'openSite', { url: addressOf(panelSite(component.id)) })"><icon name="open"/>Otwórz</button>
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
  data: () => ({ files: [], name: store.log, text: '', timer: 0, confirming: '', query: '', onlyProblems: false }),
  async mounted() { store.log = ''; await this.load(); this.timer = setInterval(() => { if (!document.hidden) this.load(); }, 2000); },
  unmounted() { clearInterval(this.timer); },
  watch: { name() { this.text = ''; this.confirming = ''; this.load(); } },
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
    /** The second click confirms, because entries cannot be restored. */
    async clear(name) {
      const id = name || 'all';
      if (this.confirming !== id) { this.confirming = id; return; }
      this.confirming = '';
      await act('logs', 'clearLogs', { name }, name ? 'Wyczyszczono dziennik.' : 'Wyczyszczono wszystkie dzienniki.');
      this.text = '';
      await this.load();
    },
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
        <button class="chip" :class="{ on: onlyProblems }" :aria-pressed="onlyProblems" @click="onlyProblems = !onlyProblems">tylko problemy</button>
        <button class="btn sm" :disabled="store.busy.logs || !name" @click="clear(name)"><icon name="trash"/>{{ confirming && confirming === name ? 'Na pewno wyczyść' : 'Wyczyść ten' }}</button>
        <button class="btn sm" :disabled="store.busy.logs" @click="clear('')"><icon name="trash"/>{{ confirming === 'all' ? 'Na pewno wszystkie' : 'Wyczyść wszystkie' }}</button></div></div>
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

/** Ports shared by all sites and additional ones of web panels. */
const PortsCard = {
  mixins: [common], emits: ['saved'],
  data: () => ({ ports: { ...store.state.ports } }),
  computed: {
    changed() { return Object.keys(this.ports).some((key) => (Number(this.ports[key]) || 0) !== store.state.ports[key]); },
    /** Ports in use differ from the chosen ones when another program occupies them. */
    actual() {
      const site = store.state.common.snapshot?.sites.find((item) => item.url);
      if (!site) return '';
      const url = new URL(site.url);
      const wanted = store.state.ports[url.protocol === 'https:' ? 'https' : 'http'];
      const used = Number(url.port) || (url.protocol === 'https:' ? 443 : 80);
      return used === wanted ? '' : t`Port ${wanted} jest zajęty przez inny program, więc strony działają teraz na ${used}.`;
    },
    panels() { return [['phpmyadmin', 'phpMyAdmin'], ['adminer', 'Adminer']]; },
  },
  watch: { 'store.state.ports'(now, before) { if (JSON.stringify(now) !== JSON.stringify(before)) this.ports = { ...now }; } },
  methods: {
    async save() {
      const ports = Object.fromEntries(Object.entries(this.ports).map(([key, value]) => [key, Number(value) || 0]));
      if (await act('ports', 'setPorts', ports, 'Zapisano porty.')) this.$emit('saved');
    },
  },
  template: `
  <form class="card grid" @submit.prevent="save"><div><h2>Porty</h2><p class="sub">Zmień je, gdy 80 i 443 potrzebuje Docker, IIS albo inny serwer, na przykład na 8080 i 8443. Numer pojawi się wtedy w adresach stron. Strony wystartują ponownie.</p></div>
    <div v-if="actual" class="notice warn"><icon name="warn"/><span class="grow">{{ actual }}</span></div>
    <div class="row wrap ports">
      <label class="field"><span>HTTP</span><input class="input mono" type="number" min="1" max="65535" required v-model="ports.http"></label>
      <label class="field"><span>HTTPS</span><input class="input mono" type="number" min="1" max="65535" required v-model="ports.https"></label>
      <label v-for="[id, name] in panels" :key="id" class="field"><span>{{ name }}</span><input class="input mono" type="number" min="0" max="65535" v-model="ports[id]"></label>
      <button class="btn main-btn" :disabled="!changed || store.busy.ports"><span v-if="store.busy.ports" class="spin"></span>Zapisz</button></div>
    <small class="sub">phpMyAdmin i Adminer mogą mieć dodatkowo własny port, na przykład 8081: działają wtedy też pod adresem {{ store.state.address }}:8081, bez domeny. Zero go wyłącza. Port bazy lub Redisa zmienisz w jego ustawieniach, w zakładce Usługi.</small></form>`,
};

const SettingsPage = {
  components: { PortsCard }, mixins: [common],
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
    async setDefaultPhp(version) { if (await act('defaultPhp', 'setDefaultPhp', { version }, t`Domyślna wersja PHP: ${version}.`)) this.text = this.saved = await host.call('settingsText'); },
    async setTld(tld) { if (tld !== store.state.tld && await act('tld', 'setTld', { tld }, t`Nowe strony dostaną końcówkę .${tld}.`)) this.text = this.saved = await host.call('settingsText'); },
    async setUpdateCheck(value) { if (await act('updateCheck', 'setUpdateCheck', { value })) this.text = this.saved = await host.call('settingsText'); },
    async reload() { this.text = this.saved = await host.call('settingsText'); },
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
    <div class="card"><div class="setting"><div><b>Sprawdzaj aktualizacje</b><span class="sub">Raz dziennie pyta producentów o nowsze wersje, a o Vhostela co godzinę. Nic nie instaluje się samo.</span></div><toggle label="Sprawdzaj aktualizacje" :model-value="store.state.updateCheck" @update:model-value="setUpdateCheck"/></div></div>
    <div v-if="lines.length" class="card"><div class="setting"><div><b>Domyślna wersja PHP</b><span class="sub">Dla stron, które nie mają własnej. Dodanie nowszej wersji jej nie zmienia.</span></div>
      <div class="chips"><button v-for="version in lines" :key="version" class="chip" :class="{ on: store.state.defaultPhp ? line(store.state.defaultPhp) === version : version === lines[0] }" :disabled="store.busy.defaultPhp" @click="setDefaultPhp(version)">{{ version }}</button></div></div></div>
    <ports-card @saved="reload"/>
    <div class="card"><div class="setting"><div><b>Końcówka adresów</b><span class="sub">Dla nowych stron oraz phpMyAdmina i Adminera. Istniejące strony zachowują swoje adresy. Końcówki .local używają też drukarki i inne urządzenia w sieci, więc może działać wolniej.</span></div>
      <div class="chips"><button v-for="tld in store.state.tlds" :key="tld" class="chip" :class="{ on: store.state.tld === tld }" :disabled="store.busy.tld" @click="setTld(tld)">.{{ tld }}</button></div></div></div>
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
  ['Gdzie są wersje PHP, bazy i ustawienia?', 'W podkatalogu environment katalogu, w którym zainstalowano program. Przy odinstalowaniu Vhostel pyta, co z nimi zrobić.'],
  ['Dlaczego PHP jest „uśpiony”?', 'Tak oszczędza pamięć. Zasypia po 10 minutach bez ruchu na stronach i startuje sam przy następnym wejściu. W Ustawieniach można zmienić ten czas albo wyłączyć usypianie. Zamknięcie okna programu nie ma na to wpływu.'],
  ['Jak połączyć aplikację z bazą?', 'Przy działającej usłudze kliknij ikonę kopiowania. Skopiują się adres, port i dane logowania w formacie pliku .env.'],
  ['Gdzie trafia poczta wysłana ze strony?', 'Gdy działa Mailpit, wiadomości z funkcji mail() zatrzymują się w nim i nie wychodzą do internetu. Aplikacja z własnym SMTP wymaga wpisania adresu Mailpita.'],
  ['Dlaczego katalog programu nie może mieć polskich znaków?', 'PHP dla Windows nie wczytuje rozszerzeń z takich ścieżek. Same projekty mogą leżeć w dowolnym katalogu.'],
];

const AboutPage = {
  components: { ProgramNotice },
  mixins: [common],
  data: () => ({ info: null, tab: 'opis', LINKS, QUESTIONS, TABS: [['opis', 'Opis'], ['zmiany', 'Dziennik zmian'], ['pytania', 'Pytania'], ['autor', 'Autor'], ['wsparcie', 'Wsparcie'], ['licencje', 'Licencje']] }),
  async mounted() { this.info = await host.call('about'); checkUpdates(false); },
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
    checkProgram,
    visit(url) { act('visit', 'openSite', { url }); },
  },
  template: `
  <div class="page" v-if="info">
    <program-notice/>
    <div class="card about-head"><img src="logo.svg" alt="" width="84" height="84"><div class="grow"><h1>Vhostel</h1><p class="sub">Wersja {{ info.version }}{{ store.updates && !store.updates.program && !store.updates.programFailure ? t(' (najnowsza)') : '' }}, autor: <button class="link" @click="visit(LINKS.site)">Beziworld</button></p></div>
      <div class="row wrap"><button class="btn main-btn" :disabled="store.busy.check" @click="checkProgram"><span v-if="store.busy.check" class="spin"></span><icon v-else name="refresh"/>Sprawdź aktualizacje</button><button class="btn" @click="visit(LINKS.releases)"><icon name="down"/>Wydania</button><button class="btn" @click="tab = 'wsparcie'"><icon name="heart"/>Wesprzyj</button><button class="btn" @click="visit(LINKS.issues)"><icon name="warn"/>Zgłoś problem</button></div></div>
    <div class="tabs" role="tablist"><button v-for="[id, name] in TABS" :key="id" role="tab" :aria-selected="tab === id" :class="{ on: tab === id }" @click="tab = id">{{ t(name) }}</button></div>
    <div class="about">
      <div class="card prose sel" role="tabpanel">
        <template v-if="tab === 'opis'">
          <h2>Lokalny serwer WWW gotowy bez konfigurowania</h2>
          <p>Wskazujesz katalog projektu, a Vhostel daje mu adres, HTTPS i wybraną wersję PHP. WordPress, Joomla, Laravel i dowolna inna aplikacja PHP działają obok siebie, każda z własnymi ustawieniami.</p>
          <h3>Co zawiera</h3>
          <ul><li>PHP od 5.6 do 8.6, wiele wersji jednocześnie</li><li>Node.js i Python, w wersji wybranej dla każdej strony</li><li>MariaDB, MySQL, PostgreSQL, MongoDB i Redis</li><li>ponad 40 gotowych aplikacji, np. WordPress, Drupal, PrestaShop i Laravel</li><li>phpMyAdmin i Adminer</li><li>Mailpit, czyli lokalną skrzynkę na pocztę wysyłaną ze stron</li><li>nadzór nad procesami w tle i autostart z Windows</li></ul>
          <h3>Jak działa</h3>
          <p>Strony, bazy i ustawienia pozostają na tym komputerze. Program łączy się z internetem, gdy coś pobierasz lub udostępniasz stronę, a raz dziennie pyta producentów o nowsze wersje. To sprawdzanie można wyłączyć w Ustawieniach.</p>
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

/** Guides through adding a site: project, server with PHP, data and a summary. */
const AddDialog = {
  components: { SourceSwitch, DocrootField, ServerField }, mixins: [common],
  data: () => ({ step: 0, path: '', domain: '', profile: '', version: '', docroot: '.', server: 'nginx', recommended: 'nginx', database: '', databaseServer: '', redisServer: '', command: '', hosts: true, adding: false }),
  computed: {
    steps() { return [t('Projekt'), this.isApp ? t('Serwer projektu') : t('Serwer i PHP'), t('Baza i Redis'), t('Podsumowanie')]; },
    isApp() { return ['node', 'python'].includes(this.profile); },
    running() { return this.processes.filter((item) => item.kind === 'service' && item.state === 'running'); },
    databases() { return this.running.filter((item) => ['mysql', 'postgres'].includes(item.endpoint?.scheme)); },
    redis() { return this.running.filter((item) => item.endpoint?.scheme === 'redis'); },
    ready() { return this.path && this.domain && (!this.isApp || this.command || !this.step) && (!this.databaseServer || this.database); },
    summary() {
      return [
        [t('Adres'), this.domain], [t('Katalog strony'), this.path], ...(this.isApp ? [] : [[t('Root folder'), this.docroot === '.' ? t('cały katalog strony') : this.docroot]]), [t('Rodzaj aplikacji'), this.profile],
        ...(this.isApp ? [[t('Polecenie startowe'), this.command]] : [[t('Serwer WWW'), { nginx: 'nginx', apache: 'Apache', 'nginx+apache': 'nginx + Apache' }[this.server]], [t('Wersja PHP'), this.version || t('domyślna')]]),
        [t('Baza danych'), this.databaseServer ? `${this.databaseServer}: ${this.database}` : t('bez bazy')], ['Redis', this.redisServer || t('bez Redis')],
      ];
    },
  },
  methods: {
    /** Public directory typical for the given kind of application. */
    usual(profile) { return ['laravel', 'symfony'].includes(profile) ? 'public' : '.'; },
    async pick() {
      try {
        const path = await host.call('pickFolder');
        if (!path) return;
        const site = await host.call('prepareSite', { path });
        Object.assign(this, { path, domain: site.domain, profile: site.profile, docroot: site.docroot || this.usual(site.profile), server: 'nginx', recommended: site.server, database: site.database, command: site.command });
        if (site.server === 'apache' && store.state.common.runtimes.some((runtime) => runtime.component === 'apache')) this.server = 'apache';
      } catch (error) { toast(error.message, true); }
    },
    async add() {
      this.adding = true;
      try { await this.create(); } finally { this.adding = false; }
    },
    async create() {
      const domain = this.domain.toLowerCase();
      const known = this.sites.some((site) => site.domain === domain);
      // The site may have been saved even though the servers rejected something else afterwards.
      if (!await act('add', 'addSite', { path: this.path, domain, profile: this.profile, php: this.version, docroot: this.isApp ? '.' : this.docroot, server: this.isApp ? 'nginx' : this.server, command: this.isApp ? this.command : '' }, t`Dodano ${domain}.`) && (known || !this.sites.some((site) => site.domain === domain))) return;
      if (this.databaseServer && await act('database', 'createDatabase', { service: this.databaseServer, name: this.database })) await act('database', 'linkDatabase', { domain, service: this.databaseServer, name: this.database }, t`Utworzono bazę ${this.database}.`);
      if (this.redisServer) {
        const taken = this.sites.filter((site) => site.redisServer === this.redisServer).map((site) => site.redisDatabase);
        const database = Array.from({ length: 16 }, (_, index) => index).find((index) => !taken.includes(index));
        if (database === undefined) toast('Wszystkie bazy tego serwera Redis są przypisane do innych stron. Wybierz bazę w zakładce „Baza i Redis”.', true);
        else await act('redis', 'linkRedis', { domain, service: this.redisServer, database });
      }
      if (this.hosts) act('hosts', 'hosts', {}, 'Domena zapisana w pliku hosts.');
      store.site = domain; store.page = 'sites'; store.tab = this.databaseServer ? 'data' : 'general'; store.adding = '';
    },
  },
  template: `
  <div class="modal" @mousedown.self="!path && (store.adding = '')" @keydown.esc="store.adding = ''"><div class="dialog wide" role="dialog" aria-modal="true" aria-label="Dodaj stronę">
    <div><div class="eyebrow">Nowa strona</div><h1 style="font-size:21px">{{ steps[step] }}</h1></div>
    <source-switch v-if="!path"/>
    <ol v-else class="steps"><li v-for="(name, index) in steps" :key="name" :class="{ on: index === step, done: index < step }"><button :disabled="!ready" @click="step = index"><span>{{ index + 1 }}</span>{{ name }}</button></li></ol>

    <div v-if="step === 0" class="grid">
      <div class="field"><span>Katalog strony</span><div class="row"><input class="input mono" :value="path" readonly placeholder="Nie wybrano katalogu" aria-label="Katalog strony"><button class="btn" :class="{ 'main-btn': !path }" @click="pick"><icon name="folder"/>Wybierz</button></div><small class="sub">Tu leżą wszystkie pliki projektu.</small></div>
      <template v-if="path"><docroot-field v-if="!isApp" :path="path" v-model="docroot"/>
        <label class="field"><span>Domena</span><input class="input" v-model.trim="domain" spellcheck="false"></label>
        <div class="field"><span>Rodzaj aplikacji</span><div class="chips"><button v-for="id in store.state.common.profiles" class="chip" :class="{ on: profile === id }" @click="profile = id">{{ id }}</button></div></div></template></div>

    <div v-else-if="step === 1 && isApp" class="grid">
      <label class="field"><span>Polecenie startowe</span><input class="input mono" v-model.trim="command" spellcheck="false" :placeholder="profile === 'node' ? 'npm run dev' : 'python manage.py runserver 127.0.0.1:%PORT%'"><small class="sub">Uruchamia serwer projektu. Port wybiera Vhostel i podaje go w zmiennej PORT, w poleceniu można użyć %PORT%.</small></label>
      <small v-if="profile === 'node'" class="sub">Wersję Node.js wybiera plik .nvmrc albo ustawienia strony. Brakujące pakiety npm zainstalujesz po dodaniu strony.</small>
      <small v-else class="sub">Wersję Pythona pobierzesz i wybierzesz po dodaniu strony, w jej ustawieniach. Tam też zainstalujesz pakiety z requirements.txt.</small></div>

    <div v-else-if="step === 1" class="grid">
      <server-field v-model="server" :recommended="recommended"/>
      <small v-if="recommended === 'apache'" class="sub">W projekcie jest plik .htaccess, a jego reguły działają tylko w Apache.</small>
      <div class="field"><span>Wersja PHP</span><div class="chips"><button class="chip" :class="{ on: !version }" @click="version = ''">domyślna</button><button v-for="line in lines" class="chip" :class="{ on: version === line }" @click="version = line">{{ line }}</button></div></div></div>

    <div v-else-if="step === 2" class="grid">
      <div class="field"><span>Baza danych</span><div class="chips"><button class="chip" :class="{ on: !databaseServer }" @click="databaseServer = ''">bez bazy</button><button v-for="item in databases" :key="item.name" class="chip" :class="{ on: databaseServer === item.name }" @click="databaseServer = item.name">{{ item.name }}</button></div>
        <small v-if="!databases.length" class="sub">Żaden serwer baz danych nie działa. Bazę dodasz później w zakładce strony „Baza i Redis”.</small></div>
      <label v-if="databaseServer" class="field"><span>Nazwa nowej bazy</span><input class="input mono" v-model.trim="database" maxlength="63" spellcheck="false"></label>
      <div class="field"><span>Redis</span><div class="chips"><button class="chip" :class="{ on: !redisServer }" @click="redisServer = ''">bez Redis</button><button v-for="item in redis" :key="item.name" class="chip" :class="{ on: redisServer === item.name }" @click="redisServer = item.name">{{ item.name }}</button></div></div></div>

    <div v-else class="grid"><dl class="facts"><div v-for="[name, value] in summary" :key="name"><dt>{{ name }}</dt><dd class="ell sel">{{ value }}</dd></div></dl>
      <div class="setting" style="border:0;padding:0"><div><b>Dopisz domenę do pliku hosts</b><span class="sub">Windows zapyta o zgodę. Bez wpisu strona otworzy się pod adresem IP.</span></div><toggle label="Dopisz domenę do pliku hosts" v-model="hosts"/></div></div>

    <div class="row"><span class="grow"><button class="btn ghost" @click="store.adding = ''">Anuluj</button></span>
      <button v-if="step" class="btn" @click="step--">Wstecz</button>
      <button v-if="step < 3" class="btn main-btn" :disabled="!ready" @click="step++">Dalej</button>
      <button v-else class="btn main-btn" :disabled="!ready || adding" @click="add"><span v-if="adding" class="spin"></span>Dodaj stronę</button></div>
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
  computed: {
    movable() {
      const service = store.state.services.find((item) => item.name === store.editing);
      return ['mysql', 'postgres'].includes(store.state.common.components.find((item) => item.id === service?.component)?.scheme);
    },
  },
  async mounted() { this.text = this.saved = await host.call('serviceText', { name: store.editing }); },
  methods: {
    async save() { if (await act('saveService', 'saveService', { name: store.editing, text: this.text }, 'Zapisano ustawienia usługi.')) store.editing = null; },
    async remove() { if (await act('removeService', 'removeService', { name: store.editing }, 'Usunięto usługę. Jej dane pozostały na dysku.')) store.editing = null; },
  },
  template: `
  <div class="modal" @click.self="store.editing = null" @keydown.esc="store.editing = null"><div class="dialog" style="width:min(680px, calc(100vw - 60px))" role="dialog" aria-label="Ustawienia usługi">
    <div><div class="eyebrow">Ustawienia usługi</div><h1 style="font-size:21px">{{ store.editing }}</h1></div>
    <textarea class="code" style="min-height:280px" v-model="text" spellcheck="false" aria-label="Ustawienia usługi" @keydown.ctrl.s.prevent="save"></textarea>
    <div v-if="movable" class="row"><span class="grow sub">Nowsza linia serwera z przeniesieniem wszystkich baz.</span><button class="btn sm" @click="store.upgrading = { kind: 'service', name: store.editing }; store.editing = null"><icon name="refresh"/>Przejdź na nowszą</button></div>
    <div class="row"><span class="grow"><button class="btn ghost bad" @click="removing ? remove() : removing = true"><icon name="trash"/>{{ removing ? 'Na pewno usuń, dane zostaną' : 'Usuń usługę' }}</button></span>
      <button class="btn ghost" @click="store.editing = null">Anuluj</button><button class="btn main-btn" :disabled="text === saved || store.busy.saveService" @click="save">Sprawdź i zapisz</button></div>
  </div></div>`,
};

/** Databases of one running server; for Redis also its memory and keys. */
const ManageDialog = {
  components: { BackupList }, mixins: [common],
  data: () => ({ list: null, name: store.managing.name, confirming: '', status: null, database: null, keys: null, pattern: '', copies: '' }),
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
  async mounted() { await this.load(); if (store.managing?.database) this.browse(store.managing.database); },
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
      await navigator.clipboard.writeText(connection(this.endpoint, name));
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
      <button v-if="!redis" class="btn sm" @click="copies = copies === item.name ? '' : item.name">Kopie</button>
      <button class="btn icon ghost" title="Kopiuj dane do .env" aria-label="Kopiuj dane do .env" @click="copy(item.name)"><icon name="copy"/></button>
      <button class="btn sm ghost bad" :disabled="store.busy.database" @click="drop(item.name)">{{ confirming === item.name ? 'Na pewno, skasuj dane' : redis ? 'Wyczyść' : 'Usuń' }}</button></div></div>
    <backup-list v-if="copies" :service="service" :name="copies" @changed="load"/>
    <div v-if="keys" class="field"><span>Klucze w bazie {{ database }}</span>
      <form class="row" @submit.prevent="browse(database)"><input class="input mono" v-model.trim="pattern" spellcheck="false" placeholder="wzorzec, np. cache:*" aria-label="Wzorzec kluczy"><button class="btn">Szukaj</button></form>
      <p v-if="!keys.length" class="sub">Brak kluczy.</p>
      <div v-else class="list scroll"><div v-for="key in keys" :key="key.name" class="item"><span class="mono grow ell sel" :title="key.name">{{ key.name }}</span><span class="sub">{{ key.type }}{{ key.ttl < 0 ? '' : ', ' + key.ttl + ' s' }}</span>
        <button class="btn icon ghost sm bad" title="Usuń" :aria-label="'Usuń ' + key.name" @click="removeKey(key.name)"><icon name="trash" style="width:15px;height:15px"/></button></div></div></div>
    <div class="row"><span class="grow sub">{{ redis ? 'Limit pamięci, hasło i liczbę baz ustawisz w ustawieniach usługi.' : 'Przed usunięciem bazy powstaje jej kopia.' }}</span><button v-if="redis" class="btn ghost" @click="store.editing = service; store.managing = null">Ustawienia</button><button class="btn" @click="store.managing = null">Zamknij</button></div>
  </div></div>`,
};

const PAGES = [
  ['home', 'Pulpit', 'home'], ['sites', 'Strony', 'globe'], ['services', 'Usługi', 'pulse'], ['versions', 'Wersje', 'box'],
  ['logs', 'Dzienniki', 'file'], ['checks', 'Diagnostyka', 'shield'], ['agent', 'Agent AI', 'agent'], ['settings', 'Ustawienia', 'cog'], ['about', 'O programie', 'info'],
];

const Root = {
  components: { HomePage, SitesPage, VersionsPage, ServicesPage, LogsPage, SettingsPage, AboutPage, AgentPage, ChecksPage, AppDialog, ImportDialog, UpgradeDialog, ShareDialog, AddDialog, ProxyDialog, PackageDialog, ServiceDialog, ManageDialog },
  setup() {
    const position = computed(() => PAGES.findIndex(([id]) => id === store.page));
    watch(() => store.theme, (theme) => { document.documentElement.dataset.theme = theme; localStorage.setItem('theme', theme); }, { immediate: true });
    const failure = ref('');
    let timer = 0;
    let checks = 0;
    onMounted(async () => {
      host.listen((message) => { 
        if (message.event === 'progress') store.progress[message.key] = message.percent;
        if (message.event === 'log') (store.logs[message.key] ??= []).push(message.text);
      });
      const tick = async () => {
        try { await refresh(); failure.value = ''; } catch (error) { failure.value = error.message; }
        timer = setTimeout(tick, document.hidden ? 15000 : document.hasFocus() ? 2500 : 6000);
      };
      await tick();
      // The state is read at once when the page changes or the window comes back, instead of at the next interval.
      const renew = () => { refresh().catch(() => {}); };
      watch(() => store.page, renew);
      window.addEventListener('focus', renew);
      const check = () => { if (store.state?.updateCheck) checkUpdates(false); };
      check();
      checks = setInterval(check, 3600 * 1000);
    });
    onUnmounted(() => { clearTimeout(timer); clearInterval(checks); });
    const updates = computed(() => (store.updates?.components.length ?? 0) + (store.updates?.program ? 1 : 0));
    return { store, PAGES, position, failure, updates, checkProgram };
  },
  template: `
  <div class="shell">
    <aside class="side">
      <div class="brand"><svg viewBox="0 0 48 48" aria-hidden="true"><defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop stop-color="#27cecf"/><stop offset="1" stop-color="#2ac78d"/></linearGradient></defs><rect width="48" height="48" rx="14" fill="url(#g)"/><path d="M13 14l11 21 11-21" fill="none" stroke="#042019" stroke-width="5.5" stroke-linecap="round" stroke-linejoin="round"/><circle cx="24" cy="15.5" r="3.4" fill="#042019"/></svg>
        <div><b>Vhostel</b><small>lokalny serwer WWW</small></div></div>
      <nav class="nav"><span class="pill" :style="{ transform: 'translateY(' + position * 42 + 'px)' }"></span>
        <button v-for="[id, name, icon] in PAGES" :key="id" :class="{ on: store.page === id }" @click="store.page = id"><icon :name="icon"/>{{ t(name) }}<span v-if="id === 'sites' && store.ready" class="count">{{ store.state.sites.length }}</span><span v-if="id === 'versions' && updates" class="count" title="Dostępne aktualizacje">{{ updates }}</span></button></nav>
      <div class="side-foot">
        <span v-if="store.ready" class="badge" :class="{ ok: store.state.common.running }" style="justify-self:start"><span class="dot" :class="{ running: store.state.common.running }"></span>{{ store.state.common.running ? 'Działa' : 'Zatrzymany' }}</span>
        <div v-if="store.ready" class="side-version"><span>Vhostel {{ store.state.common.version }}</span>
          <button v-if="store.updates?.program" class="btn sm main-btn" :disabled="store.busy.program" title="Zainstaluj" @click="act('program', 'updateProgram')"><span v-if="store.busy.program" class="spin"></span><icon v-else name="down"/>{{ store.busy.program ? (store.progress.program ?? 0) + '%' : store.updates.program.version }}</button>
          <button v-else class="btn icon ghost sm" :disabled="store.busy.check" title="Sprawdź aktualizacje" aria-label="Sprawdź aktualizacje" @click="checkProgram"><span v-if="store.busy.check" class="spin"></span><icon v-else name="refresh"/></button></div>
        <div class="seg"><button :class="{ on: store.theme === 'dark' }" @click="store.theme = 'dark'">Ciemny</button><button :class="{ on: store.theme === 'light' }" @click="store.theme = 'light'">Jasny</button></div></div>
    </aside>
    <main class="main">
      <div v-if="failure" class="notice bad" style="margin-bottom:16px">{{ failure }}</div>
      <transition v-if="store.ready" name="page" mode="out-in"><component :is="store.page + '-page'" :key="store.page"/></transition>
    </main>
    <transition name="modal"><add-dialog v-if="store.adding === 'project'"/></transition>
    <transition name="modal"><proxy-dialog v-if="store.adding === 'proxy'"/></transition>
    <transition name="modal"><app-dialog v-if="store.adding === 'app'"/></transition>
    <transition name="modal"><import-dialog v-if="store.adding === 'import'"/></transition>
    <transition name="modal"><upgrade-dialog v-if="store.upgrading"/></transition>
    <transition name="modal"><service-dialog v-if="store.editing"/></transition>
    <transition name="modal"><manage-dialog v-if="store.managing"/></transition>
    <transition name="modal"><share-dialog v-if="store.sharing"/></transition>
    <transition name="modal"><package-dialog v-if="store.need"/></transition>
    <transition-group name="toast" tag="div" class="toasts" aria-live="polite"><div v-for="item in store.toasts" :key="item.id" class="toast" :class="{ bad: item.bad }"><icon :name="item.bad ? 'warn' : 'check'"/><span class="sel">{{ item.text }}</span></div></transition-group>
  </div>`,
};

(async () => {
  const { language, texts: dictionary } = await host.call('texts');
  texts = dictionary;
  document.documentElement.lang = language;
  sessionStorage.removeItem('page');
  const translated = new Set();
  const translate = (component) => {
    if (translated.has(component)) return;
    translated.add(component);
    if (component.template) component.template = localize(component.template);
    Object.values(component.components ?? {}).forEach(translate);
  };
  [Root, ServiceRow, ServiceList, Toggle].forEach(translate);
  const app = createApp(Root);
  Object.assign(app.config.globalProperties, { store, act, line, t, TOOLS });
  app.component('icon', Icon).component('toggle', Toggle).mount('#app');
})();

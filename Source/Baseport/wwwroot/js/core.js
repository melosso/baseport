/* shared state, the router, and table loading. */
let currentTablePublicId = null;
let currentTableProxyUrl = '';
let currentTables = [];
let currentSection = 'tables';
let currentAccount = null; // the signed-in operator, from the bootstrap payload
let lastRenderedUrl = location.href; // where popstate falls back to if the user cancels leaving unsaved changes
let proxyOps = [];
let editingFieldId = null;
let tableDirty = false;
let recordPage = 1;
let recordSearchTimer = null;

let fieldDraft = [];
let fieldOriginal = {};
let fieldSeq = 0;
let fieldsDirty = false;

function splitOptions(str) {
    return (str || '')
        .split(/(?<!\\),/)
        .map((s) => s.trim().replace(/\\(.)/g, '$1'))
        .filter(Boolean);
}

function joinOptions(list) {
    return (list || []).map((s) => String(s).replace(/([\\,])/g, '\\$1')).join(', ');
}

// Stored as {"Pending":["Confirmed"]}, edited as one "Pending > Confirmed" per line.
function parseTransitions(text) {
    const changes = {};
    for (const line of (text || '').split('\n').filter((l) => l.trim())) {
        const at = line.indexOf('>');
        const from = line.slice(0, at).trim();
        const to = splitOptions(line.slice(at + 1));
        if (at < 1 || !from || !to.length || Object.hasOwn(changes, from)) return null;
        changes[from] = to;
    }
    return Object.keys(changes).length ? JSON.stringify(changes) : '';
}

function formatTransitions(json) {
    return Object.entries(JSON.parse(json || '{}'))
        .map(([from, to]) => `${from} > ${joinOptions(to)}`)
        .join('\n');
}

function sortState(listKey, defaultKey, defaultDir = 'asc') {
    try {
        return (
            JSON.parse(localStorage.getItem('bp.sort.' + listKey)) || {
                key: defaultKey,
                dir: defaultDir
            }
        );
    } catch (e) {
        return {
            key: defaultKey,
            dir: defaultDir
        };
    }
}

function initSortableHeaders(headRowId, listKey, defaultKey, onChange, defaultDir) {
    const headRow = document.getElementById(headRowId);
    if (!headRow) return;
    const state = sortState(listKey, defaultKey, defaultDir);
    headRow.querySelectorAll('th[data-sort]').forEach((th) => {
        th.classList.add('sortable');
        if (!th.dataset.baseLabel) th.dataset.baseLabel = th.textContent;
        const active = th.dataset.sort === state.key;
        th.classList.toggle('sort-active', active);
        if (active) th.setAttribute('aria-sort', state.dir === 'desc' ? 'descending' : 'ascending');
        else th.removeAttribute('aria-sort');
        if (!th.querySelector('button')) {
            const button = ui.el('button', null, { type: 'button', textContent: th.dataset.baseLabel });
            if (th.dataset.icon) button.insertAdjacentHTML('afterbegin', ui.icon(th.dataset.icon));
            th.replaceChildren(button);
        }
        th.onclick = () => {
            const key = th.dataset.sort;
            const dir = state.key === key && state.dir === 'asc' ? 'desc' : 'asc';
            localStorage.setItem(
                'bp.sort.' + listKey,
                JSON.stringify({
                    key,
                    dir
                })
            );
            onChange(key, dir);
        };
    });
}

function cloneField(f) {
    return {
        id: f.id || null,
        key: f.key || f.id || 'tmp-' + ++fieldSeq,
        name: f.name,
        dataType: f.dataType || 'text',
        expression: f.expression || '',
        optionsJson: f.optionsJson || '[]',
        label: f.label || '',
        helpText: f.helpText || '',
        defaultValue: f.defaultValue || '',
        currency: f.currency || '',
        min: f.min === undefined ? null : f.min,
        max: f.max === undefined ? null : f.max,
        scale: f.scale === undefined ? null : f.scale,
        position: f.position || 0,
        isRequired: !!f.isRequired,
        pattern: f.pattern || '',
        validationExpr: f.validationExpr || '',
        validationMessage: f.validationMessage || '',
        isHidden: !!f.isHidden,
        isSensitive: !!f.isSensitive,
        isUnique: !!f.isUnique,
        isIdentifier: !!f.isIdentifier,
        readRule: f.readRule || '',
        writeRule: f.writeRule || '',
        transitions: f.transitions || ''
    };
}

function fieldKey(f) {
    return f.key || f.id;
}

function markFieldsDirty() {
    fieldsDirty = true;
    updateSaveButtons();
}

function markTableDirty() {
    tableDirty = true;
    updateSaveButtons();
}

function updateSaveButtons() {
    const fb = document.getElementById('saveFieldsBtn');
    if (fb) fb.disabled = !fieldsDirty;
    const tb = document.getElementById('saveTableBtn');
    if (tb) tb.disabled = !tableDirty;
}

function setView(v) {
    if (!currentTablePublicId) return;
    navigate(v === 'builder' ? `/tables/${currentTablePublicId}` : `/tables/${currentTablePublicId}/${v}`);
}

function applyView(v) {
    document.getElementById('builderView').classList.toggle('hidden', v !== 'builder');
    document.getElementById('recordsView').classList.toggle('hidden', v !== 'records');
    document.getElementById('tableSchema').classList.toggle('hidden', v !== 'schema');
    document.getElementById('tableDetail').classList.toggle('grid-view', v === 'records');
    const tools = v === 'records' && currentTableProxyUrl ? '' : v;
    document
        .querySelectorAll('#tableDetail [data-view-only]')
        .forEach((el) => el.classList.toggle('hidden', el.dataset.viewOnly !== tools));
    document.querySelectorAll('#viewToggle .seg-btn').forEach((b) => {
        const active = b.dataset.view === v;
        b.classList.toggle('active', active);
        b.setAttribute('aria-pressed', String(active));
    });
    if (v === 'records') loadRecords();
    if (v === 'schema') loadTableSchema();
}

const BASE = '/_/admin';

function routePath() {
    const p = location.pathname;
    return (p.startsWith(BASE) ? p.slice(BASE.length) : p).replace(/\/+$/, '') || '/';
}

const ROUTES = [
    [
        /^\/(?:tables)?$/,
        () => ({
            section: 'tables'
        })
    ],
    [
        /^\/tables\/([\w-]+)(?:\/(records|schema|builder))?$/,
        (m) => ({
            section: 'tables',
            id: m[1],
            view: m[2] || 'builder'
        })
    ],
    [
        /^\/forms(?:\/([\w-]+))?$/,
        (m) => ({
            section: 'forms',
            id: m[1]
        })
    ],
    [
        /^\/apps(?:\/([\w-]+))?$/,
        (m) => ({
            section: 'apps',
            id: m[1]
        })
    ],
    [
        /^\/actions(?:\/([\w-]+))?$/,
        (m) => ({
            section: 'actions',
            id: m[1]
        })
    ],
    [
        /^\/sql(?:\/([\w-]+))?$/,
        (m) => ({
            section: 'sql',
            id: m[1]
        })
    ],
    [
        /^\/settings(?:\/([\w-]+))?$/,
        (m) => ({
            section: 'settings',
            id: m[1] || 'host'
        })
    ],
    [
        /^\/api(?:\/([\w:-]+))?$/,
        (m) => ({
            section: 'api',
            id: m[1]
        })
    ],
    [
        /^\/(schema|auth|logs)$/,
        (m) => ({
            section: m[1]
        })
    ]
];

function parseRoute() {
    const path = routePath();
    for (const [pattern, build] of ROUTES) {
        const m = path.match(pattern);
        if (m) return build(m);
    }
    return {
        section: 'tables'
    };
}

function hasUnsavedChanges() {
    if (tableDirty || fieldsDirty) return true;
    if (typeof appChanged === 'function' && appChanged()) return true;
    if (typeof actionChanged === 'function' && actionChanged()) return true;
    return typeof hasUnsavedFormChanges === 'function' && hasUnsavedFormChanges();
}

async function navigate(path, { replace = false } = {}) {
    if (hasUnsavedChanges()) {
        const leave = await ui.confirm({
            title: 'Discard changes?',
            message: 'You have unsaved changes here. Leave without saving?',
            confirmLabel: 'Discard',
            danger: true
        });
        if (!leave) return;
    }
    const url = BASE + (path === '/' ? '' : path);
    if (location.pathname !== url) {
        history[replace ? 'replaceState' : 'pushState']({}, '', url);
    }
    return render();
}

const SECTION_ROUTES = {
    tables: async (id) => {
        if (!currentTables.length) await loadTables();
        else renderSidebar('tables');
        const overview = !id;
        document.getElementById('tablesOverview').classList.toggle('hidden', !overview);
        document.getElementById('tableDetail').classList.toggle('hidden', overview);
        if (overview) {
            currentTablePublicId = null;
            updateSummary(currentTables);
            renderTablesOverview();
            return;
        }

        const table = currentTables.find((t) => t.id === id);
        if (!table)
            return navigate('/tables', {
                replace: true
            });
        selectTable(table);
        applyView(parseRoute().view || 'builder');
    },
    forms: async (id) => {
        if (!id || !formsAll.length) await loadForms();
        if (currentSection !== 'forms' || parseRoute().id !== id) return;
        const overview = !id;
        document.getElementById('formsOverview').classList.toggle('hidden', !overview);
        document.getElementById('formEditor').classList.toggle('hidden', overview);
        if (overview) {
            closeFormEditor();
            return;
        }
        if (id === 'new') {
            newForm();
            return;
        }
        await editForm(id);
    },
    apps: async (id) => {
        document.getElementById('appsOverview').classList.toggle('hidden', !!id);
        document.getElementById('appEditor').classList.toggle('hidden', !id);
        if (!id) return loadApps();
        if (!appsAll.length) await loadApps();
        await editApp(id);
    },
    actions: async (id) => {
        if (!currentTables.length) await loadTables(); // the table picker needs the catalogue loaded
        if (!actionsAll.length) await loadActions();
        else renderActionsList();
        const overview = !id;
        document.getElementById('actionsOverview').classList.toggle('hidden', !overview);
        document.getElementById('actionEditor').classList.toggle('hidden', overview);
        if (overview) {
            closeActionEditor();
            return;
        }
        await editAction(id);
    },
    sql: async (id) => {
        await initSqlEditor();
        document
            .getElementById('sqlSensitive')
            .classList.toggle('hidden', !currentTables.some((t) => (t.fields || []).some((f) => f.isSensitive)));
        if (!savedQueries.length) await loadSavedQueries();
        else refreshSidebar('sql');
        const query = savedQueries.find((q) => q.id === id);
        if (query) applyQuery(query);
        else clearQuery();
        if (sqlEditor) requestAnimationFrame(() => sqlEditor.refresh());
    },
    settings: async (page) => {
        await loadSettings();
        applySettingsPage(page);
    },
    api: (id) => loadApi(id),
    schema: () => loadSchema(),
    auth: () => loadAccounts(),
    logs: () => loadLogs()
};

function reloadTables() {
    return loadTables().then(() => render());
}

async function render() {
    closeNavDrawer();
    const route = parseRoute();
    if (currentSection === 'forms') closeFormEditor();
    closeAppEditor();
    closeActionEditor();
    currentSection = route.section;

    const isTables = route.section === 'tables';
    document.getElementById('tablesArea').classList.toggle('hidden', !isTables);
    ['forms', 'apps', 'actions', 'sql', 'api', 'schema', 'auth', 'logs', 'settings'].forEach((v) =>
        document.getElementById(v + 'View').classList.toggle('active', v === route.section)
    );

    renderSidebar(route.section);
    renderBreadcrumb(route);
    try {
        await SECTION_ROUTES[route.section](route.id);
    } catch (e) {
        if (connectionOk) ui.toast('Could not load this section. Try again.', 'error');
        lastRenderedUrl = location.href;
        return;
    }
    renderSidebar(route.section); // the loader may have changed what is listed or active
    renderBreadcrumb(route);
    lastRenderedUrl = location.href;
}

function goSection(section) {
    return navigate('/' + section);
}

function clearTableSelection() {
    currentTablePublicId = null;
    currentTableProxyUrl = '';
}

async function loadTables() {
    const tables = await ui.send('/api/_admin/tables', { failure: 'Could not load tables.' });
    if (!tables) return;
    currentTables = tables;
    renderSidebar(currentSection);
    updateSummary(currentTables);
}

function updateSummary(tables) {
    const records = tables.reduce((n, table) => n + (table.recordCount || 0), 0);
    document.getElementById('tablesSummary').textContent =
        `${ui.count(tables.length, 'table')}, ${ui.count(records, 'record')}`;
}

async function newTable() {
    const name = await ui.ask({
        title: 'New table',
        label: 'Table name',
        placeholder: 'e.g. Customers',
        confirmLabel: 'Create'
    });
    if (!name) return;
    const res = await fetch('/api/_admin/tables', {
        method: 'POST',
        headers: {
            'Content-Type': 'application/json'
        },
        body: JSON.stringify({
            name
        })
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) {
        ui.toast(data.errors || ['Could not create the table.'], 'error');
        return;
    }
    await loadTables();
    navigate(`/tables/${data.id}`);
}

function attachFieldExprAutocomplete(input, getFieldNames) {
    let list = null;
    let items = [];
    let active = -1;

    function close() {
        if (list) {
            list.remove();
            list = null;
        }
        active = -1;
    }

    function currentToken() {
        const pos = input.selectionStart || 0;
        const before = input.value.slice(0, pos);
        const m = /data\.(\w*)$/.exec(before);
        return m
            ? {
                  start: pos - m[1].length,
                  query: m[1]
              }
            : null;
    }

    function refreshActive() {
        list.querySelectorAll('.combobox-option').forEach((el, i) => el.classList.toggle('active', i === active));
    }

    function complete(token, name) {
        const before = input.value.slice(0, token.start);
        const after = input.value.slice(input.selectionStart || token.start);
        input.value = before + name + after;
        const caret = before.length + name.length;
        input.setSelectionRange(caret, caret);
        input.dispatchEvent(
            new Event('input', {
                bubbles: true
            })
        );
        close();
        input.focus();
    }

    function open(token) {
        const names = getFieldNames().filter((n) => n.toLowerCase().startsWith(token.query.toLowerCase()));
        if (!names.length) {
            close();
            return;
        }
        items = names;
        if (!list) {
            list = document.createElement('ul');
            list.className = 'combobox-list';
            const parent = input.parentElement || document.body;
            if (!parent.style.position) parent.style.position = 'relative';
            parent.appendChild(list);
        }
        list.innerHTML = names
            .map((n, i) => `<li class="combobox-option${i === active ? ' active' : ''}" data-i="${i}">${n}</li>`)
            .join('');
        list.querySelectorAll('.combobox-option').forEach((el) => {
            el.addEventListener('mousedown', (ev) => {
                ev.preventDefault(); // keeps focus on input, so blur's close() doesn't beat this click
                const token2 = currentToken();
                if (token2) complete(token2, names[Number(el.dataset.i)]);
            });
        });
    }

    input.addEventListener('input', () => {
        const token = currentToken();
        active = -1;
        if (token) open(token);
        else close();
    });
    input.addEventListener('keydown', (ev) => {
        if (!list) return;
        if (ev.key === 'ArrowDown') {
            ev.preventDefault();
            active = Math.min(active + 1, items.length - 1);
            refreshActive();
        } else if (ev.key === 'ArrowUp') {
            ev.preventDefault();
            active = Math.max(active - 1, 0);
            refreshActive();
        } else if ((ev.key === 'Enter' || ev.key === 'Tab') && active >= 0) {
            ev.preventDefault();
            const token = currentToken();
            if (token) complete(token, items[active]);
        } else if (ev.key === 'Escape') close();
    });
    input.addEventListener('blur', () => setTimeout(close, 150));
}

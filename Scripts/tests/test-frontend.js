const assert = require('assert');
const fs = require('fs');
const path = require('path');
const { install, element } = require('./dom-stub');

const SRC = path.join(__dirname, '..', '..', 'Source', 'Baseport');
const wwwroot = path.join(SRC, 'wwwroot');
const readSource = (...parts) => {
    const file = path.join(SRC, ...parts);
    if (!fs.existsSync(file)) throw new Error(`missing ${path.relative(SRC, file)}; update the path in this test`);
    return fs.readFileSync(file, 'utf8');
};
const ADMIN_SCRIPTS = [
    'ui.js',
    'js/core.js',
    'js/proxy.js',
    'js/tables.js',
    'js/records.js',
    'js/import.js',
    'js/remote.js',
    'js/sidebar.js',
    'js/schema.js',
    'js/sql.js',
    'js/api.js',
    'js/accounts.js',
    'js/flow.js',
    'js/actions.js',
    'js/settings.js',
    'forms.js',
    'js/form-pricing.js',
    'js/form-releases.js',
    'js/apps.js',
    'js/auth.js'
];
const readAll = () => ADMIN_SCRIPTS.map(read).join('\n');

const HTML_PARTS = [
    'admin/_shell.html',
    'admin/views/tables.html',
    'admin/views/forms.html',
    'admin/views/sql.html',
    'admin/views/api.html',
    'admin/views/schema.html',
    'admin/views/auth.html',
    'admin/views/logs.html',
    'admin/views/settings.html',
    'admin/views/apps.html',
    'admin/views/actions.html',
    'admin/_footer.html'
];
const AUTH_PART = ['admin/_auth.html'];
const readHtml = () => [...HTML_PARTS, ...AUTH_PART].map(read).join('\n');
const read = (f) => {
    const source = fs.readFileSync(path.join(wwwroot, f), 'utf8');
    if (!f.endsWith('.html')) return source;
    return source
        .replace(/(\s[\w-]+)="([^"']*)"/g, "$1='$2'")
        .replace(/\s*\n\s*/g, ' ')
        .replace(/ +>/g, '>')
        .replace(/> +/g, '>');
};

const icon = (name) => `<i class="ph ph-${name}" aria-hidden="true"></i>`;

let passed = 0,
    failed = 0;

const queue = [];

function test(name, fn) {
    queue.push([name, fn]);
}

/* forms.js: which panel the editor shows */

function loadFormsModule() {
    const ids = [
        'formEditor',
        'formHistoryTools',
        'formTools',
        'formOptions',
        'formPanel',
        'formWorkspace',
        'formStage',
        'formCanvas',
        'formAdd',
        'formOptionsBtn',
        'formStructure',
        'builderViewport',
        'builderUndo',
        'builderRedo',
        'formAudienceHint',
        'formEditorTitle',
        'formTitle',
        'formDescription',
        'formDescriptionRow',
        'discardFormBtn',
        'formEditorHint',
        'formSettings',
        'formLive',
        'formHistoryBtn',
        'formReviewBtn',
        'formConflict',
        'formSaveState',
        'formPreviewBtn',
        'formDeleteBtn',
        'saveFormBtn',
        'kindSubmit',
        'kindLookup',
        'kindList',
        'formKinds',
        'formActions',
        'formAccess',
        'formPricing',
        'formKindHint',
        'formKindBadge',
        'formProxyNote',
        'listSortField',
        'listSortDir',
        'listPageSize',
        'lookupNotFound',
        'listFilters',
        'listColumns',
        'formTable',
        'formLayout',
        'layoutCanvas',
        'paletteFields',
        'lookupMatchFields',
        'listSearchFields',
        'lookupResults',
        'formSuccessRedirect',
        'formSubmitLabel',
        'formHourlyLimit',
        'formLimits',
        'formPricingSection',
        'listMore',
        'listButtons',
        'listFilterSection',
        'formSuccessMessage',
        'formNoTables',
        'formSetup'
    ];
    const dom = install(ids);
    global.window.Baseport = { previewForm: async () => {} };
    global.ui = {
        icon,
        toast() {},
        button(label, handler) {
            const button = dom.element('button');
            button.textContent = label;
            button.onclick = handler;
            return button;
        },
        field(label, { id, value }) {
            const input = dom.element('input');
            input.value = value || '';
            input.ctrl = input;
            dom.byId[id] = input;
            return input;
        },
        section: (title, open, ...children) => {
            const e = dom.element('details');
            e.open = !!open;
            e.append(...children);
            return e;
        },
        el: (t, c) => {
            const e = dom.element(t);
            if (c) e.className = c;
            return e;
        }
    };
    global.escapeHtml = (s) => String(s == null ? '' : s);
    global.currentTables = [];
    global.refreshSidebar = () => {};
    global.navigate = () => {};
    global.renderCanvas = () => {};
    global.renderPalette = () => {};

    const src = read('forms.js')
        .replace(/^\(function wireListCanvasDrop[\s\S]*?\}\)\(\);/m, '')
        .replace(/^\(function wireLookupResultCanvasDrop[\s\S]*?\}\)\(\);/m, '')
        .replace(/^document\.getElementById\('formLayout'\)[\s\S]*?\}\);/m, '')
        .replace(/^document\.querySelectorAll\('\.builder-palette[\s\S]*?\}\);/m, '')
        .replace(/^\(function wireSuccessRedirectTest[\s\S]*?\}\)\(\);/m, '');
    const module = {
        applyFormShape: null,
        normalizeActions: null
    };
    eval(
        src +
            '\n' +
            read('js/form-pricing.js') +
            '\n' +
            read('js/form-releases.js') +
            `
;module.paletteChoice = paletteChoice;
module.simpleCondition = simpleCondition;
module.moveControls = moveControls;
module.editForm = editForm;
module.saveForm = saveForm;
module.formChanged = formChanged;
module.changed = hasUnsavedFormChanges;
module.newForm = newForm;
module.preview = previewCurrentForm;
module.deleteCurrentForm = deleteCurrentForm;
module.applyFormShape = applyFormShape;
module.normalizeActions = normalizeActions;
module.applyKindConfig = applyKindConfig;
module.filterRow = filterRow;
module.collectListFilters = collectListFilters;
module.setTableFields = (f) => { formTableFields = f; };
module.insertLookupResultField = insertLookupResultField;
module.getLookupResultOrder = () => lookupResultOrder;
module.checkedValues = checkedValues;
module.insertColumn = insertColumn;
module.getListColumns = () => listColumns;
module.undoLayout = undoLayout;
module.redoLayout = redoLayout;
module.showDraft = showDraft;
module.close = closeFormEditor;
module.remember = rememberFormEdit;
`
    );
    return {
        dom,
        module
    };
}

test('PagesHaveNoInlineScriptOrHandler', () => {
    const files = [];
    const walk = (dir) => {
        for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
            const full = path.join(dir, entry.name);
            if (entry.isDirectory()) {
                if (entry.name !== 'vendor') walk(full);
            } else if (/\.(html|js)$/.test(entry.name)) files.push(full);
        }
    };
    walk(wwwroot);
    const hits = [];
    for (const file of files) {
        const text = fs.readFileSync(file, 'utf8');
        const rel = path.relative(wwwroot, file);
        for (const m of text.matchAll(/\son[a-z]+\s*=\s*\\?["']/g)) hits.push(`${rel}: ${m[0].trim()}`);
        if (file.endsWith('.html'))
            for (const m of text.matchAll(/<script(?![^>]*\bsrc=)[^>]*>([\s\S]*?)<\/script>/g))
                if (m[1].trim()) hits.push(`${rel}: inline script`);
    }
    assert.deepStrictEqual(hits, []);
});

test('CreatedTableIsOpenedByRoute', () => {
    const hits = ADMIN_SCRIPTS.filter(
        (f) =>
            f !== 'js/core.js' && /\bselectTable\(/.test(readSource('wwwroot', f).replace(/function selectTable\(/, ''))
    );
    assert.deepStrictEqual(hits, [], 'open a table with navigate(), or /tables keeps its stale list');
});

test('TrustedTypesPolicyLoadsBeforeUi', () => {
    for (const page of [
        'admin/_footer.html',
        'admin/_auth.html',
        'auth/login.html',
        'auth/register.html',
        'auth/profile.html'
    ]) {
        const html = read(page);
        const at = (src) => html.indexOf(`<script src='${src}'></script>`);
        assert.ok(at('/js/vendor/purify.min.js') >= 0, `${page} does not load DOMPurify`);
        assert.ok(
            at('/js/vendor/purify.min.js') < at('/js/trusted-types.js'),
            `${page} loads the policy before DOMPurify`
        );
        assert.ok(at('/js/trusted-types.js') < at('/ui.js'), `${page} runs ui.js before the policy exists`);
    }
    assert.ok(!read('docs.html').includes('trusted-types.js'), 'the reference page runs Scalar without Trusted Types');
});

test('MarkupContainsNoEmbedCode', () => {
    const fragment = readSource('Api', 'Endpoints', 'FragmentEndpoints.cs');
    assert.ok(fragment.includes('"copyEmbed"'), 'the forms row no longer offers the embed code');
    assert.ok(
        !/embed\.js\?id=[^"]*\\"><\/script>/.test(fragment),
        'the forms row puts a script tag in markup the sanitizer strips'
    );
    assert.ok(
        read('forms.js').includes('ui.copyValue(`<script src="${src}"></script>`)'),
        'the copy button no longer builds the embed code'
    );
});

test('DelegatedHandlersNameGlobalFunctions', () => {
    const scripts = [...ADMIN_SCRIPTS.map(read), read('js/userauth.js'), read('js/sso.js')].join('\n');
    const names = new Set();
    for (const file of [
        ...HTML_PARTS,
        ...AUTH_PART,
        'auth/login.html',
        'auth/register.html',
        'auth/profile.html',
        ...ADMIN_SCRIPTS
    ])
        for (const m of read(file).matchAll(/data-(?:click|change|input|submit)=["']([A-Za-z_]\w*)["']/g))
            names.add(m[1]);
    const missing = [...names].filter((n) => !new RegExp(`\\bfunction ${n}\\(`).test(scripts));
    assert.deepStrictEqual(missing, []);
});

test('FormWritesUseTheLatestEditorTagAndConfirmDeletion', async () => {
    const { dom, module } = loadFormsModule();
    const previous = { fetch: global.fetch, openModal: global.openModal, loadTables: global.loadTables };
    const calls = [];
    let confirm;
    try {
        global.openModal = (dialog) => (confirm = dialog.onConfirm);
        global.loadTables = async () => {};
        global.ui.busy = (button, fn) => fn();
        global.ui.handle = async (response) => response.body;
        const config = {
            audience: 'authenticated',
            ownerField: 'Owner',
            statusField: 'Status',
            editableStatuses: ['Pending']
        };
        const form = {
            id: 'contact12345',
            tableId: 'contacts',
            kind: 'form',
            hasDraft: true,
            document: { title: 'Contact', actions: ['view', 'update'], config, layout: { rows: [] }, isReadOnly: false }
        };
        global.currentTables = [{ id: 'contacts', name: 'Contacts', fields: [] }];
        global.fetch = async (url, init) => {
            calls.push({ url, init });
            return { headers: new Headers({ ETag: '"v' + calls.length + '"' }), body: form };
        };
        await module.editForm(form.id);
        dom.byId.formTitle.value = 'New title';
        await module.saveForm(dom.byId.saveFormBtn);
        const body = JSON.parse(calls[1].init.body);
        assert.equal(calls[0].url, '/api/_admin/forms/contact12345/draft');
        assert.equal(calls[1].url, calls[0].url);
        assert.equal(body.version, 1);
        assert.deepEqual(body.actions, form.document.actions);
        assert.deepEqual(body.config, config);
        assert.equal(calls[1].init.method, 'PUT');
        assert.equal(calls[1].init.headers['If-Match'], '"v1"');
        module.deleteCurrentForm();
        assert.equal(calls.length, 2);
        await confirm();
        assert.equal(calls[2].url, '/api/_admin/forms/contact12345?confirm=true');
        assert.equal(calls[2].init.method, 'DELETE');
        assert.equal(calls[2].init.headers['If-Match'], '"v2"');
    } finally {
        Object.assign(global, previous);
    }
});

test('NewFormsUseGeneratedDraftsAndPreviewUsesUnsavedInputs', async () => {
    const { dom, module } = loadFormsModule();
    const previous = global.fetch;
    try {
        const calls = [];
        global.currentTables = [{ id: 'contacts', name: 'Contacts', fields: [] }];
        global.ui.send = async (url, init) => {
            calls.push([url, init]);
            return null;
        };
        module.newForm();
        dom.byId.formTitle.value = 'Enquiry';
        dom.byId.formTable.value = 'contacts';
        await module.saveForm();
        assert.equal(calls[0][0], '/api/_admin/forms/drafts');
        assert.deepEqual(calls[0][1].body, { tableId: 'contacts', title: 'Enquiry', kind: 'form' });
        const form = {
            id: 'contact12345',
            tableId: 'contacts',
            kind: 'form',
            hasDraft: true,
            document: { title: 'Saved', actions: ['submit'], config: {}, layout: { rows: [] }, isReadOnly: false }
        };
        global.ui.handle = async () => form;
        global.fetch = async () => ({ headers: new Headers({ ETag: 'one' }) });
        await module.editForm(form.id);
        dom.byId.formTitle.value = 'Unsaved';
        await module.preview();
        assert.equal(calls.length, 2);
        assert.equal(calls[1][0], '/api/_admin/forms/contact12345/preview');
        assert.equal(calls[1][1].body.title, 'Unsaved');
        assert.ok(module.changed());
    } finally {
        global.fetch = previous;
    }
});

test('DraftSavesRunInOrderKeepFailedEditsAndStopOnConflict', async () => {
    const { dom, module } = loadFormsModule();
    const previous = global.fetch;
    try {
        const form = {
            id: 'contact12345',
            tableId: 'contacts',
            kind: 'form',
            hasDraft: true,
            document: { title: 'A', actions: ['lookup'], config: {}, layout: { rows: [] }, isReadOnly: true }
        };
        global.currentTables = [{ id: 'contacts', name: 'Contacts', fields: [] }];
        const calls = [];
        const response = (tag, status = 200) => ({
            headers: new Headers({ ETag: tag }),
            status,
            body: status === 200 ? form : null
        });
        global.ui.handle = async (res) => res.body;
        global.fetch = async () => response('one');
        await module.editForm(form.id);
        let release;
        global.fetch = async (url, init) => {
            calls.push([init.headers['If-Match'], JSON.parse(init.body)]);
            if (calls.length === 1) return new Promise((resolve) => (release = resolve));
            return response('three');
        };
        dom.byId.formTitle.value = 'B';
        const first = module.saveForm();
        dom.byId.formTitle.value = 'C';
        const second = module.saveForm();
        assert.equal(calls.length, 1);
        release(response('two'));
        await Promise.all([first, second]);
        assert.deepEqual(
            calls.map(([tag, d]) => [tag, d.title, d.isReadOnly]),
            [
                ['one', 'B', true],
                ['two', 'C', true]
            ]
        );
        assert.equal(module.changed(), false);
        dom.byId.formTitle.value = 'Keep this';
        module.formChanged();
        assert.equal(dom.byId.saveFormBtn.classList.contains('hidden'), false);
        assert.equal(dom.byId.discardFormBtn.classList.contains('hidden'), false);
        assert.equal(calls.length, 2, 'an edit must not save by itself');
        global.fetch = async () => {
            throw new Error('offline');
        };
        await module.saveForm();
        assert.ok(module.changed());
        let attempts = 0;
        global.fetch = async () => {
            attempts++;
            return response('stale', 412);
        };
        await module.saveForm();
        await module.saveForm();
        assert.equal(attempts, 1);
        assert.ok(module.changed());
        assert.equal(dom.byId.formTitle.value, 'Keep this');
        assert.equal(dom.byId.formConflict.classList.contains('hidden'), false);
    } finally {
        global.fetch = previous;
    }
});

test('PaletteButtonsAcceptEnterAndSpaceOnly', () => {
    const { module } = loadFormsModule();
    const item = element('li');
    const events = {};
    let activations = 0;
    item.addEventListener = (name, handler) => (events[name] = handler);
    item.click = () => events.click();
    module.paletteChoice(item, () => activations++);
    assert.equal(item.tabIndex, 0);
    assert.equal(item.getAttribute('role'), 'button');
    for (const key of ['Enter', ' ', 'Tab']) {
        let prevented = false;
        events.keydown({
            key,
            preventDefault() {
                prevented = true;
            }
        });
        assert.equal(prevented, key !== 'Tab');
    }
    assert.equal(activations, 2);
});

test('ResultColumnMovesKeepTheSelectedColumnAndRespectBounds', () => {
    const { module } = loadFormsModule();
    const items = ['First', 'Second', 'Third'];
    const actions = element();
    let focused;
    module.moveControls(actions, items, 0, (to) => (focused = to));
    assert.ok(actions.children[0].disabled);
    actions.children[1].onclick();
    assert.deepEqual(items, ['Second', 'First', 'Third']);
    assert.equal(focused, 1);
});

test('ConditionPickerRoundTripsQuotedTextAndPreservesAdvancedExpressions', () => {
    const { module } = loadFormsModule();
    const value = 'She said "yes"';
    assert.deepEqual(module.simpleCondition('data.Answer === ' + JSON.stringify(value)), { name: 'Answer', value });
    assert.equal(module.simpleCondition('data.Answer === "Yes" || data.Answer === "Maybe"'), null);
    assert.equal(module.simpleCondition('data.Number >= 10'), null);
});

test('LookupOnlyFormHidesFieldLayout', () => {
    const { dom, module } = loadFormsModule();
    module.applyFormShape('form', ['lookup']);
    assert.ok(dom.byId.kindLookup.classList.contains('hidden') === false, 'lookup panel hidden');
    assert.ok(dom.byId.kindSubmit.classList.contains('hidden'), 'a lookup shows settings it does not use');
    assert.ok(dom.byId.kindList.classList.contains('hidden'), 'list panel shown');
});

test('EnumFilterReadsSelectValue', () => {
    const { module } = loadFormsModule();
    const row = global.document.createElement('div');
    row.className = 'filter-row';
    const field = global.document.createElement('select');
    field.value = 'status';
    const op = global.document.createElement('select');
    op.value = 'eq';
    const val = global.document.createElement('select');
    val.className = 'filter-value';
    val.value = 'open';
    row.append(field, op, val);
    row.querySelector = (sel) => (sel === '.filter-value' ? val : null);
    row.querySelectorAll = () => [field, op];
    global.document.querySelectorAll = (sel) => (sel === '#listFilters .filter-row' ? [row] : []);
    assert.deepStrictEqual(
        module.collectListFilters(),
        [{ field: 'status', op: 'eq', value: 'open' }],
        'an enum filter value select was not collected'
    );
});

test('FilterValueInputHasClass', () => {
    const { module } = loadFormsModule();
    module.setTableFields([{ name: 'note', dataType: 'text' }]);
    const row = module.filterRow({ field: 'note', op: 'contains', value: '' }, 0);
    assert.ok(
        row.children.some((c) => (c.className || '').split(/\s+/).includes('filter-value')),
        'the text value input lacks the filter-value class'
    );
});

test('FilterValueInputFollowsTheChosenField', () => {
    const { module } = loadFormsModule();
    global.parseFieldOptions = JSON.parse;
    module.setTableFields([
        { name: 'status', dataType: 'select', optionsJson: '["Open","Closed"]' },
        { name: 'amount', dataType: 'number' }
    ]);
    const row = module.filterRow({ field: 'status', op: 'eq', value: 'Open' }, 0);
    const [field] = row.children;
    const value = () => row.children.find((c) => (c.className || '').includes('filter-value'));
    field.value = 'status';
    field.onchange();
    assert.equal(value().tagName, 'SELECT');
    field.value = 'amount';
    field.onchange();
    assert.equal(value().tagName, 'INPUT');
    assert.equal(value().type, 'number');
});

test('BothActionsDisplayBothPanels', () => {
    const { dom, module } = loadFormsModule();
    module.applyFormShape('form', ['submit', 'lookup']);
    assert.ok(!dom.byId.kindSubmit.classList.contains('hidden'), 'submit panel hidden');
    assert.ok(!dom.byId.kindLookup.classList.contains('hidden'), 'lookup panel hidden');
});

test('ChosenFieldsHaveOneLineAndAnAddMenu', () => {
    const { dom, module } = loadFormsModule();
    module.setTableFields([
        { name: 'Sku', label: 'Code', dataType: 'text' },
        { name: 'Name', dataType: 'text' }
    ]);
    module.applyFormShape('list');
    module.applyKindConfig({ columns: ['Sku'] });
    const rows = dom.byId.listColumns.children;
    assert.equal(rows.length, 2, 'expected one column and the add menu');
    const menu = rows[1].children[0];
    assert.equal(menu.children.length, 2, 'the menu offers a field that is already chosen');
    menu.value = 'Name';
    dom.byId.listColumns.querySelector = () => ({ focus() {} });
    menu.onchange();
    assert.deepEqual(
        module.getListColumns().map((c) => c.name),
        ['Sku', 'Name']
    );
});

test('ListDisplaysOnlyListPanel', () => {
    const { dom, module } = loadFormsModule();
    module.applyFormShape('list', []);
    assert.ok(!dom.byId.kindList.classList.contains('hidden'));
    assert.ok(dom.byId.kindSubmit.classList.contains('hidden'));
    assert.ok(dom.byId.formActions.classList.contains('hidden'), 'a list has no actions to pick');
});

test('SecondActionFillsPanel', () => {
    const { dom, module } = loadFormsModule();
    module.applyFormShape('form', ['submit']);
    module.applyFormShape('form', ['submit', 'lookup']);
    assert.ok(!dom.byId.kindSubmit.classList.contains('hidden'), 'submit panel hidden');
    assert.ok(!dom.byId.kindLookup.classList.contains('hidden'), 'lookup panel hidden');
    assert.ok(dom.byId.lookupMatchFields.innerHTML !== undefined, 'lookup pickers never rendered');
});

test('FormKeepsOneAction', () => {
    const { module } = loadFormsModule();
    assert.deepStrictEqual(module.normalizeActions([]), ['submit']);
    assert.deepStrictEqual(module.normalizeActions(['nonsense']), ['submit']);
    assert.deepStrictEqual(module.normalizeActions(['lookup']), ['lookup']);
});

/* embed.js: which renderer a schema selects */

function chooseRenderer(form) {
    if (form.kind === 'list') return 'list';
    const actions = form.actions || ['submit'];
    return [actions.includes('lookup') ? 'lookup' : null, actions.includes('submit') ? 'form' : null]
        .filter(Boolean)
        .join('+');
}

test('EmbedSelectsRendererByKindThenActions', () => {
    assert.strictEqual(
        chooseRenderer({
            kind: 'list'
        }),
        'list'
    );
    assert.strictEqual(
        chooseRenderer({
            kind: 'form',
            actions: ['lookup']
        }),
        'lookup'
    );
    assert.strictEqual(
        chooseRenderer({
            kind: 'form',
            actions: ['submit']
        }),
        'form'
    );
    assert.strictEqual(
        chooseRenderer({
            kind: 'form',
            actions: ['submit', 'lookup']
        }),
        'lookup+form'
    );
    assert.strictEqual(
        chooseRenderer({
            kind: 'form'
        }),
        'form'
    );
});

const loadFunction = (file, name) => {
    const src = read(file);
    const start = src.indexOf(`function ${name}(`);
    assert.ok(start >= 0, `${name} missing from ${file}`);
    let depth = 0;
    for (let i = src.indexOf('{', start); i < src.length; i++) {
        if (src[i] === '{') depth++;
        else if (src[i] === '}' && --depth === 0) return new Function(`${src.slice(start, i + 1)}; return ${name};`)();
    }
    throw new Error(`${name} has no closing brace`);
};

test('EmbedDropsScriptAndUnlistedSchemes', () => {
    const isUnsafeUrl = loadFunction('embed.js', 'isUnsafeUrl');
    for (const v of [
        'javascript:alert(1)',
        ' JaVa\tScRiPt:1',
        'vbscript:x',
        'data:text/html,x',
        'data:application/xml,x',
        'data:image/svg+xml,<svg onload=alert(1)>'
    ])
        assert.ok(isUnsafeUrl(v), `${v} passes`);
    for (const v of [
        'https://example.com',
        '/path',
        '#top',
        'mailto:a@b.c',
        'data:image/png;base64,AA',
        'plain text',
        'note: kept'
    ])
        assert.ok(!isUnsafeUrl(v), `${v} is dropped`);
});

test('EmbedIgnoresOldModeField', () => {
    const src = read('embed.js');
    assert.ok(src.includes("data.form.kind === 'list'"), 'list dispatch missing');
    assert.ok(src.includes("actions.includes('lookup')"), 'lookup dispatch missing');
    assert.ok(!/form\.mode\s*===/.test(src), 'embed still reads the removed mode field');
});

test('EmbedToastsStackUpToLimit', () => {
    const src = read('embed.js');
    assert.ok(src.includes('host.children.length >= 8'), 'no eight-toast cap');
    assert.ok(src.includes('host.firstChild.remove()'), 'oldest toast is not trimmed');
    assert.ok(src.includes('host.appendChild(el)'), 'newest toast is not appended last');
    assert.ok(src.includes("kind === 'error' ? 8000 : 4500"), 'dismissal is not per-kind');
    assert.ok(src.includes('window.isSecureContext'), 'https clipboard path missing');
    assert.ok(src.includes("document.execCommand('copy')"), 'plain-http copy fallback missing');
});

test('EmbedMarksInvalidFields', () => {
    const src = read('embed.js');
    assert.ok(src.includes('markInvalid(result.invalid)'), 'client-side invalid fields are not marked');
    assert.ok(src.includes('markInvalid(res.invalid, res.errors)'), 'server invalid fields are not marked');
    assert.ok(src.includes("el.classList.add('baseport-invalid')"), 'invalid class is never added');
    assert.ok(src.includes("classList.remove('baseport-invalid')"), 'invalid class is never cleared on input');
    const css = read('embed.js');
    assert.ok(/\.baseport-embed \.baseport-invalid/.test(css), 'no styled invalid input');
});

/* ui.js: theme persistence */

test('ThemeChoicePersists', () => {
    const dom = install([]);
    let systemDark = true;
    global.window.matchMedia = () => ({
        matches: systemDark,
        addEventListener() {},
        addListener() {}
    });

    const boot = () => {
        const stored = localStorage.getItem('baseport.theme');
        const dark = stored ? stored === 'dark' : window.matchMedia().matches;
        document.documentElement.dataset.theme = dark ? 'dark' : 'light';
    };
    const quiet = { ...console, error() {} };
    const ui = eval(
        '(function (console) {' + read('ui.js').replace(/if \(typeof window[^\n]*\n/g, '') + '; return ui; })'
    )(quiet);

    boot();
    assert.strictEqual(document.documentElement.dataset.theme, 'dark', 'should follow the system');
    ui.toggleTheme();
    assert.strictEqual(dom.store['baseport.theme'], 'light', 'choice not stored');
    boot();
    assert.strictEqual(document.documentElement.dataset.theme, 'light', 'choice lost on reload');
    systemDark = false;
    boot();
    assert.strictEqual(document.documentElement.dataset.theme, 'light', 'system overrode an explicit choice');
});

/* markup and script agree */

test('IdsReadByScriptsExist', () => {
    const html = readHtml();
    const js = readAll();
    const runtime = new Set([
        'toasts',
        'sheetOverlay',
        'pwCurrent',
        'pwNew',
        'fieldEditError',
        'formAudience',
        'formOwner',
        'formParentField',
        'formPricingLines',
        'formStatus',
        'formStatuses',
        'bootstrap',
        'fieldType'
    ]);
    const present = new Set([...html.matchAll(/id=['"]([\w-]+)['"]/g)].map((m) => m[1]));
    const missing = [...new Set([...js.matchAll(/getElementById\('([\w-]+)'\)/g)].map((m) => m[1]))].filter(
        (id) => !present.has(id) && !runtime.has(id) && !/^(fe|px|acc)/.test(id)
    );
    assert.deepStrictEqual(missing, [], `ids read but never rendered: ${missing.join(', ')}`);
});

test('InlineHandlersAreDefined', () => {
    const html = readHtml();
    const js = readAll();

    const inline = [...html.matchAll(/<script(?![^>]*\bsrc=)[^>]*>([\s\S]*?)<\/script>/g)].map((m) => m[1]).join('\n');
    const defined = new Set([...(js + inline).matchAll(/function\s+([A-Za-z_$][\w$]*)/g)].map((m) => m[1]));
    defined.add('toggleTheme');
    const missing = [...new Set([...html.matchAll(/on\w+='([A-Za-z_$][\w$]*)\(/g)].map((m) => m[1]))].filter(
        (fn) => !defined.has(fn)
    );
    assert.deepStrictEqual(missing, [], `handlers referenced but not defined: ${missing.join(', ')}`);
});

test('LoadedScriptsExist', () => {
    const html = readHtml();
    const missing = [...html.matchAll(/<script src='([^']+)'/g)]
        .map((m) => m[1].replace(/^\//, ''))
        .filter((src) => !fs.existsSync(path.join(wwwroot, src)));
    assert.deepStrictEqual(missing, [], `index.html loads scripts that do not exist: ${missing.join(', ')}`);
});

test('ScriptsLoadInRequiredOrder', () => {
    const consoleHtml = HTML_PARTS.map(read).join('\n');
    const order = [...consoleHtml.matchAll(/<script src='\/([^']+)'/g)].map((m) => m[1]);
    assert.deepStrictEqual(
        order.slice(0, 3),
        ['js/theme-init.js', 'js/vendor/purify.min.js', 'js/trusted-types.js'],
        'the theme and the Trusted Types policy must load before any script writes markup'
    );
    order.splice(0, 3);
    assert.ok(order.indexOf('ui.js') === 0, 'ui.js must load first: every other file calls it');
    assert.ok(order.indexOf('js/auth.js') === order.length - 1, 'auth.js must load last: it boots the app');
    assert.ok(order.indexOf('forms.js') < order.indexOf('js/auth.js'), 'forms.js must precede auth.js');
    assert.ok(order.indexOf('js/core.js') < order.indexOf('js/tables.js'), 'core.js defines the router the rest calls');
});

test('ScriptsReadApiIds', () => {
    const js = readAll() + read('embed.js');
    const stale = [...js.matchAll(/\.(publicId|PublicId)\b/g)].map((m) => m[0]);
    assert.deepStrictEqual(stale, [], `scripts still read a property the API no longer returns: ${stale.join(', ')}`);
});

test('EmbedClassOutranksElementRule', () => {
    const css = read('embed.js');
    const componentClasses = [
        ...new Set([...read('embed.js').matchAll(/className = '(baseport-[\w-]+)'/g)].map((m) => m[1]))
    ];

    const hasElementRule = /\.baseport-embed (button|input|table)\s*\{/.test(css);
    if (!hasElementRule) return;

    const unscoped = componentClasses.filter(
        (c) =>
            (c === 'baseport-btn' || c === 'baseport-search') &&
            !new RegExp(`\\.baseport-embed \\.${c}(?![\\w-])`).test(css)
    );
    assert.deepStrictEqual(unscoped, [], `component classes an element rule outranks: ${unscoped.join(', ')}`);
});

test('FeatureCssDoesNotRedefinePrimitives', () => {
    const primitives = [...read('ui.css').matchAll(/^\.([\w-]+)\s*\{/gm)].map((m) => m[1]);
    const appRules = new Set([...read('app.css').matchAll(/^\s*\.([\w-]+)\s*\{/gm)].map((m) => m[1]));
    const clashes = primitives.filter((p) => appRules.has(p));
    assert.deepStrictEqual(clashes, [], `app.css redefines ui.css primitives: ${clashes.join(', ')}`);
});

/* the router's mount prefix */

function loadRouter(pathname) {
    const core = read('js/core.js');
    const slice = core.slice(core.indexOf('const BASE = '), core.indexOf('const SECTION_ROUTES'));
    const module = {};
    const written = [];
    global.location = {
        pathname
    };
    global.history = {
        pushState: (s, t, u) => written.push(u),
        replaceState: (s, t, u) => written.push(u)
    };
    global.render = () => {};
    global.tableDirty = false;
    global.fieldsDirty = false;
    global.document = {
        getElementById: () => null
    };
    eval(slice + '\n;module.parseRoute = parseRoute; module.navigate = navigate;');
    return {
        module,
        written
    };
}

test('ConsoleIsMountedUnderAdmin', () => {
    assert.deepStrictEqual(loadRouter('/_/admin').module.parseRoute(), {
        section: 'tables'
    });
    assert.deepStrictEqual(loadRouter('/_/admin/tables/abc/records').module.parseRoute(), {
        section: 'tables',
        id: 'abc',
        view: 'records'
    });
    assert.strictEqual(loadRouter('/_/admin/tables/abc/schema').module.parseRoute().view, 'schema');
    assert.strictEqual(loadRouter('/_/admin/tables/abc').module.parseRoute().view, 'builder');
    assert.strictEqual(loadRouter('/_/admin/api/api:transactions').module.parseRoute().id, 'api:transactions');
    assert.deepStrictEqual(loadRouter('/_/admin/settings').module.parseRoute(), {
        section: 'settings',
        id: 'host'
    });

    const nav = loadRouter('/_/admin');
    nav.module.navigate('/forms/xyz');
    assert.deepStrictEqual(nav.written, ['/_/admin/forms/xyz'], 'navigate dropped the mount prefix');
});

/* the API name guard */

test('ScopePickerMatchesServer', () => {
    const js = read('js/tables.js').match(/const SCOPE_FIELD_TYPES = \[([^\]]*)\]/)[1];
    const cs = readSource('Engine', 'RecordAccess.cs').match(/NormalizeType\(field\.DataType\) is ([^\n?]*)/)[1];
    const list = (s) => [...s.matchAll(/["']([a-z]+)["']/g)].map((m) => m[1]).sort();
    assert.deepStrictEqual(list(js), list(cs), 'console and server disagree on which fields may scope an endpoint');
});

test('SqlProtocolsMatchServer', () => {
    const js = read('js/remote.js').match(/const SQL_PROTOCOLS = \[([^\]]*)\]/)[1];
    const models = readSource('Data', 'Models.cs');
    const cs = models
        .match(/IsSql\(string protocol\) => protocol is ([^;]*);/)[1]
        .split(' or ')
        .map((name) => models.match(new RegExp(`const string ${name.trim()} = "([a-z]+)"`))[1]);
    const choices = read('js/remote.js').match(/const COLUMN_CHOICES = \[([^;]*)\];/)[1];
    const list = (s) => [...s.matchAll(/'([a-z]+)'/g)].map((m) => m[1]).sort();
    assert.deepStrictEqual(list(js), cs.sort(), 'console and server disagree on which protocols are SQL sources');
    const enumNames = [
        ...readSource('Engine', 'SqlSource.cs').matchAll(/JsonStringEnumMemberName\("([a-z]+)"\)\] (Text|Skip)/g)
    ]
        .map((m) => m[1])
        .sort();
    assert.deepStrictEqual(
        list(choices).filter((c) => c !== 'choose'),
        enumNames,
        'column choices offered do not match the server names'
    );
});

test('SchemaLayoutReducesLinkCrossings', () => {
    const schema = read('js/schema.js');
    const slice = schema.slice(
        schema.indexOf('// referencing tables left of'),
        schema.indexOf('function renderSchemaLinks')
    );
    const layout = (schemaRefs) =>
        new Function('schemaRefs', 'tables', slice + '; return layoutSchema(tables, () => 100);')(
            schemaRefs,
            Object.keys(schemaRefs).map((id) => ({ id, name: id }))
        );

    const refs = { l1: { A: 'a', D: 'd' }, l2: { B: 'b', C: 'c' }, a: {}, b: {}, c: {}, d: {}, aLoose: {} };
    const nodes = layout(refs);
    const links = Object.entries(refs).flatMap(([id, r]) => Object.values(r).map((to) => [nodes[id].y, nodes[to].y]));
    const crossed = links.some(([a, b]) => links.some(([c, d]) => a < c && b > d));
    assert.ok(!crossed, 'links cross although an order without crossings exists');
    assert.ok(
        ['a', 'b', 'c', 'd'].every((id) => nodes[id].y < nodes.aLoose.y),
        'an unlinked table sits between linked ones'
    );

    const star = layout({ a: {}, hub: {}, z: {}, p: { H: 'hub', A: 'a' }, q: { H: 'hub' }, r: { H: 'hub', Z: 'z' } });
    const [low, high] = [star.a.y, star.z.y].sort((m, n) => m - n);
    assert.ok(low < star.hub.y && star.hub.y < high, 'the most linked table is not in the middle');

    assert.strictEqual(Object.keys(layout({ a: {}, b: {} })).length, 2, 'a schema without links lost tables');
});

test('SchemaLinksSurviveSanitizer', () => {
    let policy;
    const parsed = [];
    const DOMPurify = {
        sanitize: (html) => {
            parsed.push(html);
            return { querySelector: (tag) => ({ innerHTML: tag }) };
        }
    };
    const window = { DOMPurify, trustedTypes: true };
    const trustedTypes = { createPolicy: (_, rules) => (policy = rules) };
    new Function('window', 'trustedTypes', 'DOMPurify', read('js/trusted-types.js'))(window, trustedTypes, DOMPurify);

    assert.strictEqual(policy.createHTML('<path d="M 0 0"/>'), 'svg');
    assert.deepStrictEqual(parsed, ['<svg><path d="M 0 0"/></svg>'], 'a bare path parsed as html is stripped');
});

test('SchemaLayoutPlacesReferencingTablesLeft', () => {
    const schema = read('js/schema.js');
    const slice = schema.slice(
        schema.indexOf('// referencing tables left of'),
        schema.indexOf('function renderSchemaLinks')
    );
    const module = {};
    let schemaRefs = {
        lines: { Order: 'orders', Product: 'products' },
        orders: { Customer: 'customers', Self: 'orders' },
        customers: {},
        products: {},
        a: { B: 'b' },
        b: { A: 'a' }
    };
    eval(slice + '\n;module.layoutSchema = layoutSchema;');
    const tables = ['lines', 'orders', 'customers', 'products', 'a', 'b'].map((id) => ({ id, name: id }));
    const nodes = module.layoutSchema(tables, () => 100);
    assert.ok(
        nodes.lines.x < nodes.orders.x && nodes.orders.x < nodes.customers.x,
        'a reference does not point to the right'
    );
    assert.ok(nodes.lines.x < nodes.products.x, 'a referenced table sits left of the table referencing it');
    assert.strictEqual(
        nodes.customers.x,
        nodes.products.x,
        'tables that reference nothing do not share the rightmost column'
    );
    assert.ok(Number.isFinite(nodes.a.x) && Number.isFinite(nodes.b.x), 'a reference cycle broke the layout');
    const column = Object.values(nodes)
        .filter((n) => n.x === nodes.customers.x)
        .map((n) => n.y)
        .sort((x, y) => x - y);
    assert.ok(
        column.every((y, i) => i === 0 || y - column[i - 1] >= 100),
        'cards in one column overlap'
    );
});

function loadApiNameGuard() {
    const tables = read('js/tables.js');
    const slice = tables.slice(
        tables.indexOf('const API_NAME_PATTERN'),
        tables.indexOf('function tableSettingsPayload')
    );
    const module = {};
    global.markTableDirty = () => assert.fail('the endpoint sheet marks the table page as unsaved');
    eval(slice + '\n;module.apiNameIsValid = apiNameIsValid; module.normalizeApiName = normalizeApiName;');
    return module;
}

test('PublishedTableRequiresApiName', () => {
    const module = loadApiNameGuard();
    assert.strictEqual(module.apiNameIsValid('', true), false, 'a published table with no API name was accepted');
});

test('ValidApiNameIsAccepted', () => {
    const module = loadApiNameGuard();
    assert.strictEqual(module.apiNameIsValid('sales-orders', true), true, 'a valid API name was still refused');
});

test('UnpublishedTableRequiresNoApiName', () => {
    const module = loadApiNameGuard();
    assert.strictEqual(module.apiNameIsValid('', false), true, 'clearing the name of an unpublished table was blocked');
});

test('EndpointSheetBlocksInvalidSave', () => {
    const tables = read('js/tables.js');
    const fn = tables.slice(tables.indexOf('function openEndpointSheet'), tables.indexOf('const OPTIONS_SHOWN'));
    assert.ok(
        /apiNameIsValid\(name, exposed\.ctrl\.checked\)/.test(fn),
        'openEndpointSheet no longer checks apiNameIsValid'
    );
    assert.ok(/saveBtn\.disabled = !valid/.test(fn), 'openEndpointSheet no longer disables Save on an invalid name');
});

test('InputIsNormalizedToApiName', () => {
    const module = loadApiNameGuard();
    const input = {
        value: 'Sales Orders_2024!',
        selectionStart: 0,
        setSelectionRange() {}
    };
    module.normalizeApiName(input);

    assert.strictEqual(input.value, 'sales-orders-2024');
});

test('OptionListKeepsCommas', () => {
    const core = read('js/core.js');
    const slice = core.slice(core.indexOf('function splitOptions'), core.indexOf('function sortState'));
    const module = {};
    eval(slice + '\n;module.splitOptions = splitOptions; module.joinOptions = joinOptions;');

    assert.deepStrictEqual(module.splitOptions('red, blue, green'), ['red', 'blue', 'green']);
    assert.deepStrictEqual(module.splitOptions('Rotterdam\\, Zuid-Holland, Utrecht'), [
        'Rotterdam, Zuid-Holland',
        'Utrecht'
    ]);
    assert.deepStrictEqual(module.splitOptions(''), []);
    const withCommas = ['Rotterdam, Zuid-Holland', 'a\\b', 'plain'];
    assert.deepStrictEqual(module.splitOptions(module.joinOptions(withCommas)), withCommas);
});

test('ApiNamePatternMatchesServer', () => {
    const server = readSource('Engine', 'Validation', 'FieldValidation.cs');
    const serverPattern = /new\(@"\^\[a-z\]\[a-z0-9-\]\{1,62\}\$"/.test(server);
    const clientPattern = /\/\^\[a-z\]\[a-z0-9-\]\{1,62\}\$\//.test(read('js/tables.js'));
    assert.ok(serverPattern, 'the server pattern changed; update the console to match');
    assert.ok(clientPattern, 'the console pattern changed; update the server to match');
});

function loadRemoteHeaders() {
    const remote = read('js/remote.js');
    const slice =
        remote.slice(remote.indexOf('const SECRET_REF'), remote.indexOf('let connectionData')) +
        remote.slice(remote.indexOf('function headersToText'), remote.indexOf('async function openConnectionSheet'));
    const module = {};
    eval(slice + '\n;module.headersToText = headersToText; module.headersFromText = headersFromText;');
    return module;
}

test('SecretHeaderSendsId', () => {
    const module = loadRemoteHeaders();
    const secrets = [{ id: 's1', name: 'crm-key' }];
    const parsed = module.headersFromText('X-Api-Key: {{crm-key}}\nAccept-Language: nl', secrets);
    assert.deepStrictEqual(parsed.headers, [
        { name: 'X-Api-Key', secretId: 's1' },
        { name: 'Accept-Language', value: 'nl' }
    ]);
    assert.strictEqual(module.headersToText(parsed.headers, secrets), 'X-Api-Key: {{crm-key}}\nAccept-Language: nl');
});

test('UnknownSecretHeaderIsRefused', () => {
    const module = loadRemoteHeaders();
    assert.ok(
        module.headersFromText('X-Api-Key: {{missing}}', []).error,
        'an unknown secret was sent as a literal value'
    );
    assert.ok(module.headersFromText('no colon here', []).error, 'a line without a name was accepted');
});

test('BracesInHeaderAreKept', () => {
    const module = loadRemoteHeaders();
    assert.deepStrictEqual(module.headersFromText('X-Tag: a {{b}} c', []).headers, [
        { name: 'X-Tag', value: 'a {{b}} c' }
    ]);
});

test('TablesMenuOffersApiImport', () => {
    assert.ok(
        read('admin/views/tables.html').includes("data-click='openRemoteImport'>Import from API"),
        'the tables menu lost Import from API'
    );
    assert.ok(
        read('admin/views/settings.html').includes("data-pane='connections'"),
        'Settings lost the connections pane'
    );
    assert.ok(read('admin/views/settings.html').includes("id='cloneBody'"), 'the jobs pane lost its clones');
    assert.ok(
        !/type:\s*'password'/.test(read('js/remote.js')),
        'a connection sheet asks for a secret value instead of a stored secret'
    );
});

test('SettingsPagesHaveOnePaneEach', () => {
    const html = read('admin/views/settings.html');
    const panes = [...html.matchAll(/class='settings-pane[^']*' data-pane='(\w+)'/g)].map((m) => m[1]);
    const nav = read('js/sidebar.js').match(/settings: \{\s*items:[\s\S]*?\]\s*\.map/)[0];
    const pages = [...nav.matchAll(/\['(\w+)', '/g)].map((m) => m[1]);
    assert.deepStrictEqual(panes, pages);

    const buckets = html.split("data-pane='buckets'")[1].split("data-pane='")[0];
    assert.ok(buckets.includes("id='bucketBody'"), 'the buckets list left its own page');
});

/* the OTP login flow */

function loadAuthModule() {
    const dom = install([
        'curPass',
        'newPass',
        'newPass2',
        'changeHint',
        'loginScreen',
        'loginForm',
        'forgotCard',
        'changeCard',
        'tabPassword',
        'tabOtp',
        'passwordContainer',
        'otpContainer',
        'loginUser',
        'loginPass',
        'otpCode',
        'otpCodeRow',
        'loginBtn',
        'totpContainer',
        'totpCode'
    ]);
    global.ui = {
        toast() {},
        handle: async () => null,
        busy: (btn, fn) => fn(),
        signInExit: async () => {}
    };
    global.ssoInit = () => {};
    global.ssoProviders = () => [];
    const module = {};
    eval(
        read('js/auth.js').replace(/\bboot\(\);\s*$/, '') +
            '\n;module.changeProblem = changeProblem; module.refreshChangeState = refreshChangeState; module.signIn = signIn; module.signOut = signOut;'
    );
    return {
        dom,
        module
    };
}

test('TwoFactorSignInRequestsCode', async () => {
    const { dom, module } = loadAuthModule();
    dom.byId.totpContainer.hidden = true;
    const sent = [];
    global.fetch = async (url, init) => {
        sent.push(JSON.parse(init.body));
        const reply = { errors: ['Enter the code from your authenticator app.'], totp: true };
        return { ok: false, status: 401, clone: () => ({ json: async () => reply }), json: async () => reply };
    };
    await module.signIn({ preventDefault() {} });
    assert.strictEqual(dom.byId.totpContainer.hidden, false, 'the code field stayed hidden');
    assert.ok('code' in sent[0], 'the sign-in does not send the code');
    assert.ok(
        read('admin/_auth.html').includes("id='totpContainer' hidden"),
        'the code field is visible before it is asked for'
    );
});

test('RefusedPasswordMarksField', async () => {
    const { dom, module } = loadAuthModule();
    dom.byId.totpContainer.hidden = true;
    global.fetch = async () => {
        const reply = { errors: ['Invalid credentials.'] };
        return { ok: false, status: 401, clone: () => ({ json: async () => reply }), json: async () => reply };
    };
    await module.signIn({ preventDefault() {} });
    assert.ok(dom.byId.loginPass.classList.contains('input-invalid'), 'a wrong password leaves the field unmarked');
});

test('SignInPlaysExitBeforeRedirect', async () => {
    const { module } = loadAuthModule();
    const steps = [];
    const previous = global.location;
    global.location = { ...previous, replace: (url) => steps.push(url) };
    global.ui.signInExit = async () => steps.push('exit');
    global.fetch = async () => ({ ok: true, status: 200, clone: () => ({ json: async () => ({}) }) });

    global.ui.handle = async () => null;
    await module.signIn({ preventDefault() {} });
    assert.deepStrictEqual(steps, [], 'a refused sign-in played the exit');

    global.ui.handle = async () => ({});
    await module.signIn({ preventDefault() {} });
    global.location = previous;
    assert.deepStrictEqual(steps, ['exit', '/_/admin']);
});

test('SignOutTicksOnlyAfterSessionEnds', async () => {
    const { module } = loadAuthModule();
    const steps = [];
    const previous = global.location;
    global.location = { ...previous, reload: () => steps.push('reload') };
    global.ui.confirm = ({ onConfirm }) => onConfirm({});
    global.ui.tick = async () => steps.push('tick');
    global.SQL_DRAFT = 'draft';
    global.writeNavStore = () => {};

    global.ui.send = async () => null;
    await module.signOut();
    assert.deepStrictEqual(steps, [], 'a failed sign-out looked finished');

    global.ui.send = async () => ({ signedOut: true });
    await module.signOut();
    global.location = previous;
    assert.deepStrictEqual(steps, ['tick', 'reload']);
});

test('SignInBackdropIsStatic', () => {
    const css = read('app.css');
    for (const page of ['admin/_auth.html', 'auth/login.html', 'auth/register.html', 'auth/profile.html'])
        assert.ok(
            /class='signin-rows' aria-hidden='true'/.test(read(page)),
            `${page} has no backdrop hidden from assistive tech`
        );
    assert.ok(
        /prefers-reduced-motion: no-preference\) \{\s*\.signin-rows i/.test(css),
        'the rows animate under reduced motion'
    );
    assert.ok(/\.signin-theme\s*{[^}]*z-index:\s*[1-9]/.test(css), 'the theme toggle sits under the sign-in pane');
});

test('AccountMenuOffersTwoFactor', () => {
    const shell = read('admin/_shell.html');
    assert.ok(/id='accountMenu'[\s\S]*data-click='openTwoFactor'/.test(shell), 'the menu has no two-factor item');
    assert.ok(/function openTwoFactor/.test(read('js/auth.js')), 'the two-factor handler is not defined');
});

test('LoginHidesCodeDestination', () => {
    const page = read('admin/_auth.html');
    const auth = read('js/auth.js');
    assert.ok(!/server log/.test(page + auth), 'the login surface mentions the server log');
    assert.ok(!/read it from/.test(page + auth), 'the login surface tells the visitor to read something');
});

test('OtpTabHasTwoSteps', () => {
    const page = read('admin/_auth.html');
    const auth = read('js/auth.js');
    assert.ok(page.includes("id='otpCodeRow' hidden"), 'the code field is not hidden until a code is requested');
    assert.ok(!page.includes('Press Request Code'), 'the redundant step-one hint is back');
    assert.ok(/id='otpCode'[^>]*required/.test(page), 'the code field is not required');
    assert.ok(auth.includes("'Request code' : 'Sign in'"), 'the button never reverts to Request code');
    assert.ok(auth.includes('row.hidden = false'), 'requesting a code no longer reveals the field');
    assert.ok(auth.includes('code.disabled = true'), 'the hidden field is not barred from validation');
    assert.ok(!page.includes('otpHint'), 'a text line below the code field is back');
});

test('RequestedCodeExpiresOnClient', () => {
    const auth = read('js/auth.js');
    assert.ok(auth.includes('otpExpiryTimer'), 'the code has no expiry timer');
    assert.ok(auth.includes('clearTimeout(otpExpiryTimer)'), 'a stale timer outlives a reset');
    assert.ok(auth.includes('expiresInSeconds'), 'the expiry no longer counts down');
    assert.ok(
        auth.includes('placeholder = `Enter the code in ${seconds}s.`'),
        'the countdown is not in the placeholder'
    );
    assert.ok(auth.includes("placeholder = 'Expired'"), 'an expired code does not say so in the placeholder');
});

test('LoginFormHasButtonMargin', () => {
    const page = read('admin/_auth.html');
    const css = read('app.css');
    assert.ok(!/loginBtn'[^>]*margin-top:\s*-/.test(page), 'the negative-margin spacing hack is back');
    assert.ok(!/auth-tabs\s*{([^}]*margin-bottom:\s*1\.5rem)/s.test(page), 'the tabs gap was restored');
    assert.ok(/\.signin-submit\s*{[^}]*margin-top:\s*1\.25rem/.test(css), 'the button lost its breathing room');
});

test('ForgotLinkDisplaysForgotCard', () => {
    const page = read('admin/_auth.html');
    const auth = read('js/auth.js');
    assert.ok(page.includes("href='/forgot-password'"), 'the forgot link is gone');
    assert.ok(
        /data-click='showForgot' data-args='\["\$event"\]'/.test(page),
        'the link no longer swaps the card in place'
    );
    assert.ok(page.includes("id='forgotCard' hidden"), 'the forgot card is not hidden behind the login form');
    const forgot = page.slice(page.indexOf("id='forgotCard'"), page.indexOf("id='changeCard'"));
    assert.ok(/command line|shell|baseport accounts/i.test(forgot), 'the card no longer explains the only reset path');
    assert.ok(!/e-?mail|inbox|link will be sent/i.test(forgot), 'the card implies a reset email Baseport cannot send');
    assert.ok(auth.includes('function showForgot'), 'showForgot is gone');
    assert.ok(auth.includes('function backToLogin'), 'backToLogin is gone');
    assert.ok(
        /function backToLogin\(\) \{[\s\S]*resetOtpFlow\(\)/.test(auth),
        'returning no longer clears a pending code'
    );
});

test('PasswordFormHasExpectedTabOrder', () => {
    const page = read('admin/_auth.html');
    assert.ok(!/field-label-row/.test(page), 'the forgot link is back inside the password label');
    assert.ok(
        page.indexOf("id='loginBtn'") < page.indexOf('forgot-password'),
        'the forgot link tabs before the submit button'
    );
});

test('PasswordTabIsInitialized', () => {
    const auth = read('js/auth.js');
    assert.ok(/switchAuthMode\('password'\)/.test(auth), 'the active tab is never initialised');
});

test('OneTimePasswordRequiresChange', () => {
    const page = read('admin/_auth.html');
    const auth = read('js/auth.js');
    assert.ok(/id='changeCard'[^>]*hidden/.test(page), 'the change card is missing from the auth page');
    assert.ok(auth.includes('me.authenticated && me.mustChangePassword'), 'boot() does not branch to the change card');
    assert.ok(auth.includes('function showChangePassword'), 'showChangePassword is gone');
    assert.ok(auth.includes('function changePassword'), 'changePassword is gone');
    assert.ok(auth.includes("'/api/auth/password'"), 'the change flow does not call the password endpoint');
});

test('ChangeCardIsForm', () => {
    const page = read('admin/_auth.html');
    const card = page.slice(page.indexOf("id='changeCard'"));
    assert.ok(/<form[^>]*id='changeCard'/.test(page), 'the change card is not a form');
    assert.ok(
        /data-submit='changePassword' data-args='\["\$event"\]'/.test(page),
        'the change card has no submit handler'
    );
    assert.ok(
        /<button[^>]*type='submit'/.test(card.slice(0, card.indexOf('</form>'))),
        'the set-password button never submits'
    );
    assert.ok(/id='newPass2'/.test(page), 'the new password is confirmed only once');
    assert.ok(/data-click='signOut'>Cancel/.test(card), 'the change card has no way out');
});

test('ChangeCardValidatesInScript', () => {
    const page = read('admin/_auth.html');
    const auth = read('js/auth.js');
    assert.ok(
        !/id='changeCard'[^>]*(oninput|data-input)/.test(page),
        'the change card still validates from an inline handler'
    );
    assert.ok(auth.includes("card.addEventListener('input'"), 'the change card lost its live validation');
});

test('ToastIsCopyable', () => {
    const js = read('ui.js');
    const css = read('ui.css');
    assert.ok(js.includes('navigator.clipboard.writeText'), 'a toast cannot be copied');
    assert.ok(/el\.onclick = \(\) => copy\(el, text\)/.test(js), 'clicking a toast no longer copies it');
    assert.ok(/toastButton\('Copy message'/.test(js), 'copying is mouse-only again');
    assert.ok(/ev\.stopPropagation\(\)/.test(js), 'dismissing a toast also copies it');
    assert.ok(
        /\.toast-text\s*{[^}]*user-select:\s*text/.test(css),
        'the page-wide selection bar still applies to a toast'
    );
    assert.ok(/\.toast\s*{[^}]*cursor:\s*pointer/.test(css), 'a toast does not look clickable');
    assert.ok(/\.toast-btn:focus-visible\s*{[^}]*outline/.test(css), 'the toast buttons have no focus ring');
});

test('DoubleClickCopiesCell', () => {
    const js = read('ui.js');
    assert.ok(/addEventListener\('dblclick'/.test(js), 'table cells no longer copy on double click');
    assert.ok(
        /closest\('\.table td, \.field-hint\.invalid'\)/.test(js),
        'the copy shortcut is not scoped to table cells and error lines'
    );
    assert.ok(
        /querySelector\('button, input, select, textarea, a'\)/.test(js),
        'an action cell copies its button labels'
    );
});

test('FieldConfigDisplaysStructure', () => {
    const js = read('js/tables.js');
    const css = read('app.css');
    assert.ok(
        !/<code>\$\{escapeHtml\(fieldConfig\(f\)\)\}<\/code>/.test(js),
        'the config cell is a single code pill again'
    );
    assert.ok(/OPTIONS_SHOWN/.test(js), 'every select option is listed again');
    assert.ok(/title="\$\{escapeHtml\(o\.join/.test(js), 'the truncated options have no way to be read in full');
    assert.ok(/\.field-config\s*{[^}]*max-width/.test(css), 'the config column can stretch the table again');
    assert.ok(/\.field-expr\s*{[^}]*overflow-wrap/.test(css), 'a long expression cannot wrap');
});

test('ToastKindUsesColorTokens', () => {
    const css = read('ui.css');
    const app = read('app.css');
    assert.ok(!/border-left:\s*3px/.test(css), 'the alert stripe is back');
    assert.ok(
        !/#[0-9a-f]{6}/i.test(css.slice(css.indexOf('.toast'), css.indexOf('.field {'))),
        'a toast colour bypasses the tokens'
    );
    assert.ok(/--success:/.test(app), 'the success hue has no token');
});

test('ChangeCardMarksWrongField', () => {
    const { dom, module } = loadAuthModule();
    const set = (id, value) => {
        dom.byId[id].value = value;
    };

    set('curPass', 'one-time-pass');
    set('newPass', 'short');
    assert.strictEqual(module.changeProblem(false).field, 'newPass', 'a too-short password is accepted');

    set('newPass', 'one-time-pass');
    assert.strictEqual(module.changeProblem(false).field, 'newPass', 'reusing the current password is accepted');

    set('newPass', 'a-real-password');
    set('newPass2', 'a-real-passwerd');
    assert.strictEqual(module.changeProblem(false).field, 'newPass2', 'a mismatched confirmation is accepted');

    assert.strictEqual(module.refreshChangeState(false), false, 'a broken form reports as valid');
    assert.ok(dom.byId.newPass2.classList.contains('input-invalid'), 'the wrong field is not marked');
    assert.ok(!dom.byId.newPass.classList.contains('input-invalid'), 'a valid field is marked too');
    assert.ok(!dom.byId.changeHint.classList.contains('hidden'), 'the reason stays hidden');
    assert.ok(dom.byId.changeHint.innerText.length > 0, 'the hint says nothing');

    set('newPass2', 'a-real-password');
    assert.strictEqual(module.refreshChangeState(false), true, 'a good form still reports a problem');
    assert.ok(!dom.byId.newPass2.classList.contains('input-invalid'), 'the red mark outlives the fix');
    assert.ok(dom.byId.changeHint.classList.contains('hidden'), 'the hint outlives the fix');
});

test('TypingDoesNotMarkUnfinished', () => {
    const { dom, module } = loadAuthModule();
    dom.byId.curPass.value = 'one-time-pass';
    assert.strictEqual(module.changeProblem(true), null, 'an empty new password is called wrong while typing');
    dom.byId.newPass.value = 'a-real-password';
    assert.strictEqual(module.changeProblem(true), null, 'an empty confirmation is called wrong while typing');
    assert.ok(module.changeProblem(false), 'an empty confirmation passes on submit');
});

test('LoginHasSeparatePage', () => {
    const shell = read('admin/_shell.html');
    const footer = read('admin/_footer.html');
    const page = read('admin/_auth.html');
    assert.ok(!/id='loginScreen'/.test(shell), 'the shell still renders the login card');
    assert.ok(!/id='forgotCard'/.test(shell), 'the shell still renders the forgot card');
    assert.ok(!/switchAuthMode/.test(shell), 'the shell still defines the auth tabs');
    assert.ok(page.includes("id='loginScreen'"), 'the login page lost its card');
    assert.ok(page.includes("id='forgotCard'"), 'the login page lost the forgot card');
    assert.ok(!page.includes("id='appShell'"), 'the login page still renders the console shell');
    assert.ok(!page.includes("id='sheet'"), 'the login page still renders the sheet');
    assert.ok(!page.includes('vendor/codemirror'), 'the login page still loads the code editor');
    assert.ok(!footer.includes("id='loginScreen'"), 'the footer still includes the login card');
});

test('SwitchMarkupIsShared', () => {
    const css = read('app.css');
    assert.ok(!css.includes('.switch-track'), 'a second switch implementation crept back in');
    ['ui.js', 'js/tables.js', 'js/settings.js'].forEach((file) => {
        const js = read(file);
        assert.ok(/'track'/.test(js) && /'thumb'/.test(js), `${file} dropped the shared switch markup`);
    });
});

test('AuthPageIsLabelled', () => {
    const sidebar = read('js/sidebar.js');
    assert.ok(/\[\s*'auth',\s*'Authentication'/.test(sidebar), 'the sidebar still says Auth');
});

test('JobsPaneListsJobs', () => {
    const html = read('admin/views/settings.html');
    const settings = read('js/settings.js');
    assert.ok(/<tbody id='jobsBody'><\/tbody>/.test(html), 'the jobs table body is gone');
    assert.ok(html.includes('<th>Next run</th>'), 'the jobs table lost its next-run column');
    assert.ok(html.includes('<th>Last run</th>'), 'the jobs table lost its last-run column');
    assert.ok(html.includes('<th>Enabled</th>'), 'the jobs table lost its enabled column');
    assert.ok(settings.includes('function loadJobs()'), 'loadJobs is gone');
    assert.ok(settings.includes('function runJobNow('), 'runJobNow is gone');
    assert.ok(settings.includes('/api/_admin/jobs'), 'jobs no longer talk to the jobs API');
});

test('ScheduleSavesExplicitly', () => {
    const settings = read('js/settings.js');
    assert.ok(!settings.includes("addEventListener('change', () => saveJob"), 'schedule still auto-saves on blur');
    assert.ok(/ui\.button\(\s*'Save'/.test(settings), 'the jobs table has no explicit Save button');
    assert.ok(
        settings.includes('save.disabled = schedule.value === job.schedule'),
        'Save is not gated on an actual edit'
    );
    assert.ok(settings.includes("ev.key !== 'Enter'"), 'Enter no longer commits a schedule edit');
});

test('BackupsPaneHasRetentionAndArchives', () => {
    const html = read('admin/views/settings.html');
    const settings = read('js/settings.js');
    assert.ok(html.includes("id='settingsBackupRetention'"), 'the retention input is gone');
    assert.ok(html.includes("data-click='triggerBackup'>Trigger backup"), 'the trigger control is gone');
    assert.ok(/<tbody id='backupsBody'><\/tbody>/.test(html), 'the backups table body is gone');
    assert.ok(settings.includes("'/api/_admin/backups'"), 'backups no longer read the store');
    assert.ok(settings.includes('function deleteBackup('), 'deleteBackup is gone');
    assert.ok(settings.includes('function downloadBackup(name)'), 'downloadBackup no longer takes a name');
    assert.ok(!settings.includes("/api/_admin/backup'"), 'the one-off snapshot download endpoint is still called');
});

test('BackupsPaneHasSeparateSections', () => {
    const html = read('admin/views/settings.html');
    const css = read('app.css');
    const pane = html.slice(html.indexOf("data-pane='backups'"));
    assert.ok(pane.includes('<h2>Backup settings</h2>'), 'the retention form lost its own card');
    assert.ok(pane.includes('<h2>Archives</h2>'), 'the snapshot list lost its own card');
    assert.ok(
        pane.indexOf('<h2>Backup settings</h2>') < pane.indexOf('<h2>Archives</h2>'),
        'the settings card no longer leads'
    );
    assert.ok(pane.includes("data-click='triggerBackup'>Trigger backup"), 'the trigger control is gone');
    assert.ok(/\.toolbar\s*\{[^}]*gap:\s*0?\.5rem/.test(css), 'footer buttons can still touch');
});

test('TablesOverviewShowsInventoryTotals', () => {
    const dom = install(['tablesSummary']);
    const core = read('js/core.js');
    const summary = core.slice(core.indexOf('function updateSummary('), core.indexOf('async function newTable'));
    const uiSource = read('ui.js');
    const count = uiSource.slice(uiSource.indexOf('function count('), uiSource.indexOf('function escape('));
    const ui = eval(`(() => { ${count} return { count }; })()`);
    eval(summary + '\nupdateSummary([{recordCount: 1}, {recordCount: 3}]);');
    assert.strictEqual(dom.byId.tablesSummary.textContent, '2 tables, 4 records');
    eval(summary + '\nupdateSummary([{recordCount: 1}]);');
    assert.strictEqual(dom.byId.tablesSummary.textContent, '1 table, 1 record');
    const settings = read('js/settings.js');
    for (const key of ['dbSizeBytes', 'estimatedIndexBytes', 'usersEnabled']) assert.ok(settings.includes('s.' + key));
});

test('UsersPageHasHeaderActions', () => {
    const auth = read('admin/views/auth.html');
    assert.ok(/<div class='toolbar'>/.test(auth), 'the users header has no actions');
    assert.ok(
        /data-click='loadAccounts'>(<i[^>]*><\/i>)?Refresh/.test(auth),
        'the users header lost its refresh button'
    );
    assert.ok(/data-click='openAccountForm'>New user/.test(auth), 'the add-user control is no longer next to refresh');
    assert.ok(
        /<\/table>[\s\S]*?<div class='table-footer' id='accountsPager'>/.test(auth),
        'the pager is no longer the table footer'
    );
});

test('AccountShowsRole', () => {
    const accounts = read('js/accounts.js');
    assert.ok(/<th>Role<\/th>/.test(read('admin/views/auth.html')), 'the accounts list no longer shows a role column');
    assert.ok(/id: 'accRole'[\s\S]*?type: 'select'/.test(accounts), 'the role is no longer a two-option control');
    assert.ok(/\['admin',[\s\S]*?\['consumer',/.test(accounts), 'the role control lost admin or consumer');
    assert.ok(
        /body\.role = document\.getElementById\('accRole'\)\.value/.test(accounts),
        'the account editor no longer sends a role'
    );
    assert.ok(!/isAdmin/.test(accounts), 'the isAdmin flag came back');
});

test('CreateControlsAreInHeader', () => {
    const sidebar = read('js/sidebar.js');
    assert.ok(!/action: \(\) => ui\.button\('New'/.test(sidebar), 'a New button crept back into the sidebar');
    const sql = read('admin/views/sql.html');
    assert.ok(/<div class='toolbar'>/.test(sql), 'the sql header includes no actions');
    assert.ok(/data-click='newQuery'/.test(sql), 'the sql header lost its new-query button');
    assert.ok(/data-click='saveQuery'[\s\S]*>Save/.test(sql), 'the sql header lost its save button');
    assert.ok(/data-click='runSql'[\s\S]*>Execute/.test(sql), 'the sql header lost its execute button');
    assert.ok(!/class='sql-actions'/.test(sql), 'the sql actions still live in the card bar');
    assert.ok(/data-click='renameCurrentQuery'[\s\S]*>Rename/.test(sql), 'Rename is not in the sql header actions');
    assert.ok(
        /data-click='deleteCurrentQuery'>(<i[^>]*><\/i>)?Delete ?</.test(sql),
        'Delete is not a labelled action in the sql header'
    );
    assert.ok(!/actions: \[/.test(sidebar), 'the subbar still includes per-item action buttons');
});

test('ConsoleShellHasSidebarAndTopbar', () => {
    const shell = read('admin/_shell.html');
    const footer = read('admin/_footer.html');
    const sidebar = read('js/sidebar.js');
    assert.match(shell, /<div class='main-content'>\s*$/, 'the shell closes before the server appends the views');
    assert.ok(/id='appShell'[\s\S]*class='sidebar'/.test(shell), 'the shell lost the merged sidebar');
    assert.ok(shell.includes("class='topbar'"), 'the shell has no topbar');
    assert.ok(!shell.includes("class='rail'"), 'the icon rail survived the merge');
    assert.ok(!shell.includes('sidebarAdd'), 'the sidebar quick-add survived the merge');
    assert.ok(!shell.includes('sidebar-context'), 'the per-section list is still glued to the sidebar');
    assert.ok(
        /<main class='main'>[\s\S]*id='subbar'[\s\S]*class='main-content'/.test(shell),
        'the per-section list is not a left subbar inside main, ahead of the content'
    );
    assert.ok(
        /<\/div>\s*<\/main>\s*<\/div>\s*<\/div>/s.test(footer),
        'the footer no longer closes the main-content wrapper, the workspace and the shell'
    );
    assert.ok(
        !/createTable|toggleCreateMenu|closeCreateMenu/.test(readAll()),
        'a create-menu handler survived in a script'
    );
});

test('TablesOverviewHasNewTableAction', () => {
    const tables = read('admin/views/tables.html');
    const core = read('js/core.js');
    assert.ok(/data-click='newTable'/.test(tables), 'the tables overview lost its New table action');
    assert.ok(/function\s+newTable/.test(core), 'newTable is gone');
    assert.ok(!/createMenu/.test(read('js/sidebar.js')), 'the sidebar still builds a create menu');
});

test('SqlActionsRequireSavedQuery', () => {
    const { install } = require('./dom-stub');
    global.renderBreadcrumb = () => {};
    global.parseRoute = () => ({});
    install(['sqlQueryActions', 'sqlInput', 'sqlStatus', 'sqlResult', 'sqlNoData']);
    global.escapeHtml = (s) => String(s == null ? '' : s);
    global.readNavStore = () => ({});
    global.writeNavStore = () => {};
    const src = read('js/sql.js');
    eval(src + '\n;global.__sql = { applyQuery, clearQuery };');
    const actions = global.document.getElementById('sqlQueryActions');
    assert.ok(
        /id='sqlQueryActions'[\s\S]*class='hidden'/.test(read('admin/views/sql.html')),
        'query actions do not start hidden in the markup'
    );
    actions.classList.add('hidden');
    global.__sql.applyQuery({ id: 'q1', name: 'Counts', sql: 'select 1' });
    assert.ok(!actions.classList.contains('hidden'), 'query actions hidden while a query is open');
    global.__sql.clearQuery();
    assert.ok(actions.classList.contains('hidden'), 'query actions visible again after clearing');
});

test('AdminPagesShareOneTitle', () => {
    for (const page of ['admin/_shell.html', 'admin/_auth.html'])
        assert.strictEqual(read(page).match(/<title>(.*?)<\/title>/)[1], 'Baseport', page);
});

test('ConsoleIdsAreUnique', () => {
    const dir = path.join(__dirname, '..', '..', 'Source', 'Baseport', 'wwwroot', 'admin');
    const pages = ['_shell.html', '_footer.html', ...fs.readdirSync(path.join(dir, 'views')).map((f) => `views/${f}`)];
    const ids = pages.flatMap((f) => [...read(`admin/${f}`).matchAll(/\sid=['"]([^'"]+)['"]/g)].map((m) => m[1]));
    assert.deepStrictEqual(
        ids.filter((id, i) => ids.indexOf(id) !== i),
        [],
        'two views share an id, so one of them shows the other'
    );
});

test('ApiExplorerReadsPublishedDocument', () => {
    const module = {};
    global.location = { ...global.location, origin: 'https://base.example' };
    eval(
        read('js/api.js') +
            '\n;module.groupApi = groupApi; module.apiFields = apiFields; module.apiCurl = apiCurl; module.apiSample = apiSample; module.use = (s) => (apiSpec = s);'
    );
    const create = {
        tags: ['orders'],
        security: [{ ApiToken: [] }],
        requestBody: { content: { 'application/json': { schema: { $ref: '#/components/schemas/Orders' } } } }
    };
    const spec = {
        tags: [{ name: 'ns:sales', kind: 'nav' }, { name: 'orders' }, { name: 'empty' }],
        paths: { '/api/v1/orders/records': { post: create } },
        components: {
            schemas: {
                Orders: {
                    type: 'object',
                    required: ['Status'],
                    properties: {
                        Status: { type: 'string', enum: ["it's open"] },
                        Lines: { type: 'array', items: { type: 'object', properties: { Qty: { type: 'number' } } } },
                        Code: { type: 'string', readOnly: true }
                    }
                }
            }
        }
    };
    module.use(spec);
    const groups = module.groupApi(spec);
    assert.deepStrictEqual(
        groups.map((g) => g.name),
        ['orders']
    );

    const schema = create.requestBody.content['application/json'].schema;
    assert.deepStrictEqual(
        module.apiFields(schema).map((f) => f.slice(0, 3)),
        [
            ['Status', "it's open", true],
            ['Lines', 'object[]', false],
            ['Lines[].Qty', 'number', false],
            ['Code', 'string', false]
        ]
    );

    const curl = module.apiCurl(groups[0].operations[0], { type: 'application/json', schema });
    assert.ok(curl.startsWith("curl -X POST 'https://base.example/api/v1/orders/records'"));
    assert.ok(curl.includes("it'\\''s open"), 'a quote in a sample breaks the shell command');
    assert.ok(!curl.includes('Code'), 'the sample sends a field the server computes');

    const record = {
        type: 'object',
        required: ['createdAt', 'data'],
        properties: {
            createdAt: { type: 'string', format: 'date-time' },
            data: schema,
            expanded: { type: 'object', additionalProperties: { type: 'object' } }
        }
    };
    assert.deepStrictEqual(module.apiSample(record, true), {
        createdAt: '2026-01-31T09:00:00Z',
        data: { Status: "it's open", Lines: [{ Qty: 1 }], Code: 'text' }
    });
});

test('SqlDraftSurvivesOpeningSavedQuery', () => {
    const { install } = require('./dom-stub');
    global.renderBreadcrumb = () => {};
    global.parseRoute = () => ({});
    global.navigate = () => {};
    global.currentTables = [{ name: 'Orders' }, { name: 'sample-unicode', fields: [{ name: 'Title' }] }];
    install(['sqlQueryActions', 'sqlInput', 'sqlStatus', 'sqlResult', 'sqlNoData']);
    const store = {};
    global.writeNavStore = (key, value) => (store[key] = value);
    global.readNavStore = (key) => store[key] || {};
    eval(read('js/sql.js') + '\n;global.__sql = { applyQuery, clearQuery, newQuery, keepSqlDraft, sqlHintTables };');
    const input = global.document.getElementById('sqlInput');
    input.value = 'select draft';
    global.__sql.keepSqlDraft();
    global.__sql.applyQuery({ id: 'q1', name: 'Counts', sql: 'select saved' });
    global.__sql.keepSqlDraft();
    assert.strictEqual(input.value, 'select saved');
    global.__sql.newQuery();
    global.__sql.clearQuery();
    assert.strictEqual(input.value, 'select draft', 'the unsaved query is gone');
    global.__sql.newQuery();
    global.__sql.clearQuery();
    assert.strictEqual(input.value, '', 'New query on an unsaved query does not start over');
    assert.deepStrictEqual(global.__sql.sqlHintTables(), {
        Orders: ['_created_at', '_updated_at', '_id'],
        '"sample-unicode"': ['Title', '_created_at', '_updated_at', '_id']
    });
});

test('FormEditorHasDeleteAction', () => {
    const forms = read('admin/views/forms.html');
    assert.ok(
        /class='[^']*hidden[^']*' id='formDeleteBtn' data-click='deleteCurrentForm'[\s\S]*>Delete/.test(forms),
        'the form editor header lost its Delete button'
    );
    const formsJs = read('forms.js');
    assert.ok(/function\s+deleteCurrentForm/.test(formsJs), 'deleteCurrentForm is gone');
    assert.ok(
        /getElementById\('formDeleteBtn'\)\.classList\.remove\('hidden'\)/.test(formsJs),
        'Delete is not revealed when editing'
    );
    assert.ok(
        /getElementById\('formDeleteBtn'\)\.classList\.add\('hidden'\)/.test(formsJs),
        'Delete is not hidden for a new form'
    );
});

test('OverviewSortControlsMatchTables', () => {
    for (const [area, script, columns] of [
        ['forms', 'forms.js', ['title', 'kind', 'table', 'status']],
        ['actions', 'js/actions.js', ['name', 'table', 'trigger', 'status', 'problems']]
    ]) {
        const view = read(`admin/views/${area}.html`);
        const header = view.split(`id='${area}Head'`)[1].split('</tr>')[0];
        assert.deepStrictEqual(
            [...header.matchAll(/data-sort='(\w+)'/g)].map((m) => m[1]),
            columns
        );
        const source = read(script);
        assert.ok(source.includes(`initSortableHeaders('${area}Head', '${area}', '${columns[0]}'`));
        assert.ok(source.includes(`ui.fragment('${area}Rows', \`/api/_admin/fragments/${area}?`));
    }
});

test('TableSectionShowsOnlyTheOpenTable', async () => {
    const source = read('js/tables.js');
    const { byId } = install(['tableIndexesRows', 'tableIndexesEmpty']);
    const replies = [];
    global.currentTablePublicId = 'first';
    global.ui = {
        fragment: (target, url) =>
            new Promise((done) =>
                replies.push(() => {
                    byId[target].innerHTML = url;
                    done({ total: 0 });
                })
            )
    };
    const slice = source.slice(source.indexOf('const TABLE_SECTIONS'), source.indexOf('function newTableAction'));
    const load = new Function(slice + '; return loadTableSection;')();

    await load({ id: 'tableIndexes', open: false });
    assert.strictEqual(replies.length, 0, 'a closed section was loaded');

    const section = { id: 'tableIndexes', open: true };
    const loading = load(section);
    global.currentTablePublicId = 'second';
    replies[0]();
    await new Promise(setImmediate);
    replies[1]();
    await loading;
    assert.ok(byId.tableIndexesRows.innerHTML.endsWith('/second'), 'the rows of the previous table stayed');
});

test('ProxyTableHasNoApiSettings', () => {
    assert.ok(
        /getElementById\('apiSettings'\)\.classList\.toggle\('hidden', table\.isProxy\)/.test(read('js/tables.js'))
    );
    assert.ok(/id='apiSettings'/.test(read('admin/views/tables.html')), 'the hidden row has no id');
    assert.ok(
        /filter\(\(t\) => !t\.isProxy\)/.test(read('js/settings.js').split('function loadApiTables')[1]),
        'settings lists it'
    );
});

test('ProxyRecordsTabHasNoRecordTools', () => {
    const view = read('js/core.js').split('function applyView')[1].split('function routePath')[0];
    assert.ok(/v === 'records' && currentTableProxyUrl \? '' : v/.test(view), 'New record is offered on a proxy table');
    assert.ok(
        /!currentTableProxyUrl/.test(read('js/tables.js').split('function renderFields')[1].split('SYSTEM_COLUMNS')[0])
    );
});

test('ProxyMethodSelectOffersGet', () => {
    const select = read('admin/views/tables.html').split("id='proxyMethod'")[1].split('</select>')[0];
    assert.ok(/value='GET'/.test(select), 'a table made from a GET operation shows a blank method');
});

test('ProxyCreateOpensTheNewTable', () => {
    assert.ok(/navigate\(`\/tables\/\$\{data\.table\.id\}`\)/.test(read('js/proxy.js')));
});

test('TableSectionsAreHiddenForProxyTables', () => {
    assert.ok(
        /getElementById\('tableSections'\)\.classList\.toggle\('hidden', !!table\.isProxy\)/.test(read('js/tables.js'))
    );
    const view = read('admin/views/tables.html');
    for (const id of ['tableIndexes', 'tableActions'])
        assert.ok(view.includes(`id='${id}' data-toggle='loadTableSection'`), `${id} does not load when opened`);
    assert.ok(/'toggle'\]/.test(read('ui.js')), 'ui.js does not listen for toggle');
});

test('FormsRowHasOpenAction', () => {
    const fragments = readSource('Api', 'Endpoints', 'FragmentEndpoints.cs');
    const formsRow = fragments.slice(fragments.indexOf('fragments/forms'), fragments.indexOf('fragments/accounts'));
    assert.ok(
        /class=\\"row-link\\"\{Html\.Click\("navigate", \$"\/forms\//.test(formsRow),
        'the forms row is not a row-link that navigates to the editor'
    );
    assert.ok(/\.Append\(Open\(/.test(formsRow), 'the forms row no longer includes the single Open action');
    assert.ok(!/Html\.Button/.test(formsRow), 'Preview, Edit and Delete still sit in the forms row actions');
    const tablesRow = fragments.slice(fragments.indexOf('fragments/tables'), fragments.indexOf('fragments/records'));
    assert.ok(/\.Append\(Open\(/.test(tablesRow), 'the tables row Open action is not the same pattern');
    assert.ok(!/function\s+selectForm/.test(read('forms.js')), 'selectForm survived as a dead navigation alias');
});

test('HeaderActionsHaveExpectedOrder', () => {
    const tables = read('admin/views/tables.html');
    const sql = read('admin/views/sql.html');
    const actions = (src) => src.slice(src.indexOf("class='toolbar'"));
    const after = (src, a, b) => src.indexOf(a) > src.indexOf(b);
    assert.ok(after(actions(tables), 'New table', 'Refresh'), 'tables: Refresh must sit left of the primary New table');
    assert.ok(after(actions(sql), 'Save', 'New query'), 'sql: New query must sit left of Save');
    assert.ok(after(actions(sql), 'Execute', 'Save'), 'sql: Save must sit left of the primary Execute');
    const saved = actions(sql).slice(actions(sql).indexOf("id='sqlQueryActions'"));
    assert.ok(after(saved, 'Rename', 'Delete'), 'sql: Delete must sit left of Rename');
    assert.ok(after(saved, 'Save', 'Rename'), 'sql: Rename must sit left of Save');
});

test('FormsSubbarListsFormsWithoutGroups', () => {
    const { install } = require('./dom-stub');
    install([]);
    global.ui = {
        icon,
        el: (tag, c) => {
            const e = global.document.createElement(tag);
            if (c) e.className = c;
            return e;
        }
    };
    global.navigate = () => {};
    global.routePath = () => '/forms';
    global.formEditingId = 'form-search';
    global.formsAll = [
        { id: 'form-search', title: 'Customers - Search', kind: 'form', tableName: 'Customers' },
        { id: 'form-overview', title: 'Orders - Overview status open', kind: 'list', tableName: 'Orders' },
        { id: 'form-create', title: 'Customers - Create new', kind: 'form', tableName: 'Customers' },
        { id: 'form-worklist', title: 'Orders - Worklist', kind: 'list', tableName: 'Orders' }
    ];
    const src = read('js/sidebar.js');
    eval(src + '\n;global.__sidebar = { SIDEBARS, sidebarItem, OBJECT_ICONS };');
    const items = global.__sidebar.SIDEBARS.forms.items();
    const structure = items.map((i) => i.label);
    assert.deepStrictEqual(
        structure,
        [
            'Show all',
            'Customers - Create new',
            'Customers - Search',
            'Orders - Overview status open',
            'Orders - Worklist'
        ],
        'forms are not a flat, title-sorted list'
    );
    assert.ok(!items.some((i) => i.header), 'a group header came back');
    const builder = src.slice(src.indexOf('function sidebarItem'), src.indexOf('function filterBar'));
    assert.ok(!/subbar-group|subbar-sep/.test(builder), 'sidebarItem still builds group headers');
    assert.strictEqual(items[0].icon, global.__sidebar.OBJECT_ICONS.folder, 'Show all does not carry the folder icon');
    assert.strictEqual(
        items.find((i) => i.label === 'Orders - Overview status open').icon,
        global.__sidebar.OBJECT_ICONS.list,
        'a list form does not carry the list icon'
    );
    assert.strictEqual(
        items.find((i) => i.label === 'Customers - Search').icon,
        global.__sidebar.OBJECT_ICONS.form,
        'a submit form does not carry the form icon'
    );
});

test('SubbarPillHasTooltip', () => {
    const { install } = require('./dom-stub');
    install([]);
    global.ui = {
        icon,
        el: (tag, cls, attrs) => {
            const n = {
                tagName: tag,
                className: cls,
                ...attrs,
                children: [],
                append(c) {
                    this.children.push(c);
                }
            };
            return n;
        }
    };
    const src = read('js/sidebar.js');
    eval(src + '\n;global.__sidebar = { SIDEBARS, sidebarItem, OBJECT_ICONS };');
    const pill = global.__sidebar.sidebarItem({
        label: 'Orders - Overview status open',
        badge: 'List',
        onSelect: () => {}
    });
    assert.strictEqual(
        pill.title,
        'Orders - Overview status open',
        'the pill does not carry the original name as its tooltip'
    );
    assert.ok(!pill.onmouseenter, 'a hover handler still toasts the name');
});

test('TablesSubbarMarksProxyTables', () => {
    const { install } = require('./dom-stub');
    install([]);
    global.ui = {
        icon,
        el: (tag, c) => {
            const e = global.document.createElement(tag);
            if (c) e.className = c;
            return e;
        }
    };
    global.navigate = () => {};
    global.currentTablePublicId = 't-customers';
    global.currentTables = [
        { id: 't-orders', name: 'Orders', isProxy: false },
        { id: 't-customers', name: 'Customers', isProxy: false },
        { id: 't-portway', name: 'Portway', isProxy: true }
    ];
    const src = read('js/sidebar.js');
    eval(src + '\n;global.__sidebar = { SIDEBARS, OBJECT_ICONS };');
    const items = global.__sidebar.SIDEBARS.tables.items();
    assert.deepStrictEqual(
        items.map((i) => i.label),
        ['Show all', 'Customers', 'Orders', 'Portway'],
        'tables are not name-sorted'
    );
    assert.strictEqual(items[0].active, false, 'Show all is not inactive while a table is open');
    assert.strictEqual(items.find((i) => i.label === 'Customers').active, true, 'the open table is not marked active');
    assert.strictEqual(items.find((i) => i.label === 'Portway').badge, 'proxy', 'the proxy table is not badged');
    assert.strictEqual(items[0].icon, global.__sidebar.OBJECT_ICONS.folder, 'Show all does not carry the folder icon');
    assert.ok(
        items.slice(1).every((i) => i.icon === global.__sidebar.OBJECT_ICONS.table),
        'a table item lacks the table icon'
    );
});

test('TopbarLinksReference', () => {
    const shell = read('admin/_shell.html');
    assert.ok(
        /class='topbar-actions'[\s\S]*data-click='openDocs'/.test(shell) &&
            /window\.open\('\/docs'/.test(read('js/sidebar.js')),
        'the topbar no longer links the API reference'
    );
    const docs = shell.match(/<button[^>]*data-click='openDocs'[\s\S]*?<\/button>/)[0];
    assert.match(docs, /aria-label='API reference'/);
    assert.match(docs, /class='ph ph-book-open'/);
    assert.strictEqual(docs.replace(/<[^>]+>/g, '').trim(), '', 'the API reference should be icon-only');
    assert.ok(
        /data-click='toggleAccountMenu' data-args='\["\$event"\]'/.test(shell),
        'the account trigger drops the click event, the popout closes instantly'
    );
    assert.ok(/id='accountMenu'[\s\S]*data-click='signOut'/.test(shell), 'the account popout lost its Sign out action');
});

test('SidebarCollapsePersists', () => {
    const sidebar = read('js/sidebar.js');
    const core = read('js/core.js');
    assert.ok(/localStorage\.setItem\('baseport\.sidebar'/.test(sidebar), 'the collapse state is not persisted');
    assert.ok(/function\s+toggleSidebar/.test(sidebar), 'toggleSidebar is gone');
    assert.ok(/function\s+applySidebarState/.test(sidebar), 'applySidebarState is gone');
    assert.ok(/function\s+renderBreadcrumb/.test(sidebar), 'renderBreadcrumb is gone');
    assert.ok(core.includes('renderBreadcrumb(route)'), 'the router never paints the breadcrumb');
});

test('SqlEditorIsCodeMirror', () => {
    const sql = read('js/sql.js');
    assert.ok(/sqlEditor = CodeMirror\.fromTextArea/.test(sql), 'the editor is no longer a CodeMirror instance');
    assert.ok(/extraKeys:\s*\{\s*'Ctrl-Enter': \(\) => runSql\(\)/.test(sql), 'Ctrl+Enter no longer runs the query');
    assert.ok(/const sql = sqlValue\(\)/.test(sql), 'runSql reads a raw textarea value again');
    assert.ok(
        !/onkeydown='handleSqlKey\(event\)'/.test(read('admin/views/sql.html')),
        'keyboard handling is still a markup attribute'
    );
});

test('SchemaCanvasFillsViewport', () => {
    const css = read('app.css');
    const js = read('js/schema.js');
    assert.ok(/\.schema-canvas\s*\{[^}]*flex: 1/.test(css), 'the canvas no longer stretches to the viewport bottom');
    assert.ok(!/\.schema-canvas\s*\{[^}]*height: 62vh/.test(css), 'the half-screen 62vh height is back');
    assert.ok(/canvas\.addEventListener\('contextmenu'/.test(js), 'the right-click menu is gone');
    assert.ok(/function resetSchemaLayout\(\)/.test(js), 'reset layout is gone');
    assert.ok(/function exportSchemaWebp\(\)/.test(js), 'the webp export is gone');
    assert.ok(/ev\.button !== 0/.test(js), 'a right-click still starts a drag');
});

/* the public API reference */

test('ReferenceIsServedLocally', () => {
    const page = read('docs.html');
    assert.ok(
        page.indexOf("src='/js/docs-config.js'") >= 0 &&
            page.indexOf("src='/js/docs-config.js'") < page.indexOf("src='/js/vendor/scalar-api-reference.js'"),
        'the Scalar configuration must load before the Scalar bundle'
    );
    const docs = page + read('js/docs-config.js');
    const external = [...docs.matchAll(/(?:src|href)=['"](https?:)?\/\//g)].map((m) => m[0]);
    assert.deepStrictEqual(external, [], `docs.html loads something off-origin: ${external.join(', ')}`);
    assert.ok(docs.includes("src='/js/vendor/scalar-api-reference.js'"), 'the vendored Scalar bundle is not loaded');
    assert.ok(
        fs.existsSync(path.join(wwwroot, 'js/vendor/scalar-api-reference.js')),
        'the vendored bundle is missing; run Scripts/build/pull-vendors.sh'
    );
    assert.ok(/withDefaultFonts:\s*false/.test(docs), 'Scalar would fetch fonts from fonts.scalar.com');
    assert.ok(/proxyUrl:\s*''/.test(docs), 'Scalar would route try-it requests through proxy.scalar.com');
    assert.ok(
        /agent:\s*\{\s*disabled:\s*true\s*\}/.test(docs),
        'Scalar would offer Ask AI, which sends the document to scalar.com'
    );
    assert.ok(/mcp:\s*\{\s*disabled:\s*true\s*\}/.test(docs), 'Scalar would offer Generate MCP through scalar.com');
    assert.ok(/telemetry:\s*false/.test(docs), 'Scalar telemetry is on by default');
    assert.ok(/showDeveloperTools:\s*'never'/.test(docs), 'Scalar would show its hosted-service toolbar');
    assert.ok(/hideClientButton:\s*true/.test(docs), 'Scalar would link the document to client.scalar.com');
});

test('ApiMethodColorsMatchLogs', () => {
    const logs = fs.readFileSync(path.join(wwwroot, '../Api/Endpoints/FragmentEndpoints.cs'), 'utf8');
    const colors = read('js/api.js').match(/API_METHOD_COLORS = \{(.*)\}/)[1];
    for (const [, method, color] of colors.matchAll(/(\w+): .(badge-\w+)/g))
        assert.ok(new RegExp(`"${method}".*=> "${color}"`).test(logs), `${method} has another color in the logs`);
});

test('ApiDescriptionRendersMarkdownBlocks', () => {
    const api = read('js/api.js');
    const slice = api.slice(api.indexOf('function apiSummary'), api.indexOf('function apiTable'));
    const ui = {
        el: (tag, className, { textContent } = {}) => {
            const node = { tag, kids: textContent === undefined ? [] : [textContent] };
            node.append = (...kids) => node.kids.push(...kids.filter((k) => k !== ''));
            return node;
        }
    };
    const flat = (n) => (typeof n === 'string' ? n : `<${n.tag}>${n.kids.map(flat).join('')}</${n.tag}>`);
    const render = new Function('ui', `${slice}; return { apiMarkdown, apiSummary };`)(ui);
    const html = (text) => render.apiMarkdown('', text).map(flat).join('');

    assert.strictEqual(html('One `a`\nand **b**.'), '<p>One <code>a</code>\nand <strong>b</strong>.</p>');
    assert.strictEqual(html('Intro\n## Title\nBody'), '<p>Intro</p><h3>Title</h3><p>Body</p>');
    assert.strictEqual(html('- one\n- two'), '<ul><li>one</li><li>two</li></ul>');
    assert.deepStrictEqual(render.apiSummary('Short.').map(flat), ['<p>Short.</p>']);
    assert.deepStrictEqual(render.apiSummary('Short.\n\nLong.').map(flat), [
        '<p>Short.</p>',
        '<details><summary>Read more</summary><p>Long.</p></details>'
    ]);
});

test('ExecuteRunsShownExampleWhenEditorIsEmpty', async () => {
    const sql = read('js/sql.js');
    const run = async (value, queryId) => {
        let sent;
        const input = { value, placeholder: 'SELECT 1' };
        await new Function(
            'currentQueryId',
            'sqlValue',
            'setSqlValue',
            'clearSqlOutput',
            'document',
            'ui',
            'showSqlError',
            `${sql.slice(sql.indexOf('async function runSql'))}; return runSql();`
        )(
            queryId,
            () => input.value,
            (next) => (input.value = next),
            () => {},
            { getElementById: () => input },
            { fragment: async (id, url, { body }) => void (sent = body.sql) },
            () => {}
        );
        return sent;
    };

    assert.strictEqual(await run('', null), 'SELECT 1');
    assert.strictEqual(await run('SELECT 2', null), 'SELECT 2');
    assert.strictEqual(await run('', 'saved'), '');
});

test('EmbedCentersRowTextOnItsButtons', () => {
    const cells = read('embed.js').match(/\.baseport-table th, \.baseport-table td \{([^}]*)\}/)[1];
    assert.ok(/vertical-align: middle/.test(cells), 'row text sits above its buttons');
});

test('ReferenceDocumentsPublishedSpec', () => {
    const docs = read('docs.html');
    assert.ok(
        docs.includes("data-url='/api/openapi.json'"),
        'docs.html points somewhere other than the published spec'
    );
});

test('MicrocopyFollowsOneStandard', () => {
    const files = fs.readdirSync(path.join(wwwroot, 'js')).filter((f) => f.endsWith('.js'));
    for (const file of ['ui.js', 'forms.js', 'embed.js', ...files.map((f) => 'js/' + f)])
        for (const banned of [
            /[a-z]\(s\)[ .,;]/,
            /Leave empty/,
            /could(n't| not) be (saved|created|deleted|started|read|imported)/,
            /Something went wrong/
        ])
            for (const line of read(file)
                .split('\n')
                .filter((l) => /['"`]/.test(l) && !/=>/.test(l)))
                assert.ok(!banned.test(line), `${file}: ${line.trim()}`);
});

test('ConsoleLinksToReference', () => {
    const html = readHtml();
    assert.ok(
        html.includes("data-click='openDocs'") && read('js/sidebar.js').includes("window.open('/docs'"),
        'the rail no longer opens the API reference'
    );
    assert.ok(!read('js/sidebar.js').includes("window.open('/api/openapi.json'"), 'the rail still opens raw JSON');
});

test('RowHandlersAreDefined', () => {
    const fragments = readSource('Api', 'Endpoints', 'FragmentEndpoints.cs');
    const js = readAll();
    const defined = new Set([...js.matchAll(/function\s+([A-Za-z_$][\w$]*)/g)].map((m) => m[1]));

    const called = new Set([
        ...[...fragments.matchAll(/Html\.Button\("[^"]*",\s*"(\w+)"/g)].map((m) => m[1]),
        ...[...fragments.matchAll(/Html\.IconButton\([^,]+,\s*"[^"]*",\s*"(\w+)"/g)].map((m) => m[1]),
        ...[...fragments.matchAll(/Html\.Click\("(\w+)"/g)].map((m) => m[1])
    ]);

    const missing = [...called].filter((fn) => !defined.has(fn) && fn !== 'this');
    assert.deepStrictEqual(missing, [], `server-rendered rows call functions that do not exist: ${missing.join(', ')}`);
});

test('EndpointSheetIsShared', () => {
    assert.ok(
        read('admin/views/tables.html').includes("data-click='openEndpointSheet'"),
        "a table's own settings page has no endpoint button"
    );
    assert.ok(read('js/settings.js').includes('openEndpointSheet(t.id)'), 'Settings > API has no endpoint button');
    const definitions = [...readAll().matchAll(/function\s+openEndpointSheet\b/g)];
    assert.strictEqual(definitions.length, 1, 'openEndpointSheet is defined more than once');
});

test('RenderExpressionCannotInject', () => {
    const embed = fs.readFileSync(
        path.join(__dirname, '..', '..', 'Source', 'Baseport', 'wwwroot', 'embed.js'),
        'utf8'
    );

    assert.ok(!/innerHTML\s*=\s*renderCell/.test(embed), 'renderCell output is assigned straight to innerHTML again');
    assert.ok(
        /setSafeHtml\(td,\s*renderCell\(/.test(embed),
        'the render expression no longer goes through setSafeHtml'
    );
    assert.ok(
        /new DOMParser\(\)\.parseFromString/.test(embed),
        'sanitising no longer parses to an inert document first'
    );

    for (const guard of ['SCRIPT', 'IFRAME', 'OBJECT', "startsWith('on')", 'javascript:']) {
        assert.ok(embed.includes(guard), `sanitiser no longer guards ${guard}`);
    }
});

test('SqlEditorIsCreatedWhenVisible', () => {
    const sql = fs.readFileSync(
        path.join(__dirname, '..', '..', 'Source', 'Baseport', 'wwwroot', 'js', 'sql.js'),
        'utf8'
    );
    const core = fs.readFileSync(
        path.join(__dirname, '..', '..', 'Source', 'Baseport', 'wwwroot', 'js', 'core.js'),
        'utf8'
    );

    assert.ok(!/^initSqlEditor\(\);\s*$/m.test(sql), 'initSqlEditor runs at load again, before the view is visible');
    assert.ok(/sql:\s*async[^}]*initSqlEditor\(\)/s.test(core), 'the sql route no longer builds the editor');
    assert.ok(
        /function initSqlEditor\(\)\s*\{\s*if \(sqlEditor\) return;/.test(sql),
        'initSqlEditor is no longer idempotent, revisiting /sql would rebuild it'
    );
});

test('ButtonActionListsAllOptions', () => {
    const forms = read('forms.js');
    const btn = forms.slice(forms.indexOf('function rowFields('), forms.indexOf('function clientArrayColumns('));
    ['submit', 'reset', 'cancel', 'validate', 'link', 'run'].forEach((action) => {
        assert.ok(btn.includes(`'${action}'`), `button action dropdown is missing '${action}'`);
    });
});

test('ButtonActionDisplaysRelatedField', () => {
    const forms = read('forms.js');
    const btn = forms.slice(forms.indexOf('function rowFields('), forms.indexOf('function clientArrayColumns('));
    assert.ok(/row\.action === 'cancel'[\s\S]*?'href'/.test(btn), 'cancel never gets an href field');
    assert.ok(/row\.action === 'link'[\s\S]*?'hrefExpr'/.test(btn), 'link never gets an hrefExpr field');
    assert.ok(
        /actionSel\.onchange = \(\) => \{[\s\S]*?renderCanvas\(\)/.test(forms),
        'the action select does not re-render, switching to link/cancel would not reveal its field'
    );
});

test('ColumnWidthUpdatesLayout', () => {
    const forms = read('forms.js');
    assert.ok(
        /widthSel\.onchange = \(\) => \{\s*col\.w = Number\(widthSel\.value\)/.test(forms),
        'the width picker no longer writes col.w'
    );
    assert.ok(
        forms.includes('colEl.style.flexGrow = col.w || 12'),
        'the admin canvas no longer mirrors the ratio it will render'
    );
});

test('PaletteBlocksAreAddedByClick', () => {
    const forms = read('forms.js');
    const wiring = forms.slice(
        forms.indexOf("querySelectorAll('.builder-palette [data-block]')"),
        forms.indexOf('wireCanvasDrops')
    );
    assert.ok(wiring.includes("addEventListener('dragstart'"), 'drag-to-add is gone');
    assert.ok(
        wiring.includes('paletteChoice(li,') && wiring.includes('addRow('),
        'a palette block can only be dragged in, never clicked'
    );
});

test('RedirectFollowsSuccessOnly', () => {
    const embed = read('embed.js');
    const submitHandler = embed.slice(embed.indexOf('formEl.onsubmit'), embed.indexOf('parent.appendChild(formEl)'));
    const success = submitHandler.indexOf('if (ok) {');
    const failure = submitHandler.indexOf('} else {', success);
    const successBranch = submitHandler.slice(success, failure);
    const failureBranch = submitHandler.slice(failure);
    assert.ok(successBranch.includes('cfg.onSuccessRedirect'), 'a successful submit never checks onSuccessRedirect');
    assert.ok(!failureBranch.includes('onSuccessRedirect'), 'a failed submit can still redirect');
});

test('EmbedRejectsUnsafeHrefs', () => {
    const embed = read('embed.js');
    const guarded = [
        /row\.action === 'cancel'[\s\S]{0,200}isUnsafeUrl\(url\)/,
        /row\.action === 'link'[\s\S]{0,200}isUnsafeUrl\(url\)/,
        /b\.onclick = \(\) => \{[\s\S]{0,200}isUnsafeUrl\(url\)/,
        /cfg\.onSuccessRedirect[\s\S]{0,300}isUnsafeUrl\(url\)/
    ];
    guarded.forEach((re, i) => assert.ok(re.test(embed), `href call site ${i} is missing the isUnsafeUrl guard`));
});

test('LookupRunsFromQueryParameter', () => {
    const embed = read('embed.js');
    const lookup = embed.slice(embed.indexOf('function renderLookup'), embed.indexOf('function renderRecordTable'));
    assert.ok(lookup.includes('function runLookup'), 'the lookup logic was never extracted into a reusable function');
    assert.ok(lookup.includes('new URLSearchParams(window.location.search)'), 'the lookup never reads the URL');
    assert.ok(/if \(qs\) runLookup\(qs\)/.test(lookup), 'a ?q= in the URL does not trigger the lookup');
});

test('RowActionsReadRawData', () => {
    const embed = read('embed.js');
    const actionBlock = embed.slice(
        embed.indexOf('actions.forEach((a) => {'),
        embed.indexOf('tr.appendChild(td);', embed.indexOf('actions.forEach((a) => {'))
    );
    assert.ok(actionBlock.includes('safeEval(a.hrefExpr, row.data)'), 'list actions no longer read row.data directly');
});

test('FieldTypePickersReadServer', () => {
    const js = read('js/tables.js');
    assert.ok(!/\[['"]derived['"],\s*['"]/.test(js), 'the console hardcodes a field-type list again');
    assert.ok(/fieldTypeRows = types \|\| \[\]/.test(js), 'setFieldTypes keeps no server rows to offer');
    assert.ok(/setFieldTypes\(me\.fieldTypes/.test(read('js/auth.js')), 'the bootstrap never feeds the type list');
    assert.strictEqual(
        [...js.matchAll(/fetchOptions:\s*\(q\)\s*=>\s*fieldTypeOptions\(q\)/g)].length,
        2,
        'quick-add and the field editor no longer share one type list'
    );
});

function loadUserAuth(stored, statusAuthenticated) {
    const store = stored
        ? {
              'baseport.user.tokens': JSON.stringify(stored)
          }
        : {};
    global.localStorage = {
        getItem: (k) => (k in store ? store[k] : null),
        setItem: (k, v) => {
            store[k] = String(v);
        },
        removeItem: (k) => {
            delete store[k];
        }
    };
    const replaced = [];
    global.location = {
        replace: (u) => replaced.push(u),
        href: '/auth/login'
    };
    global.fetch = async () => ({
        ok: true,
        json: async () => ({
            authenticated: !!statusAuthenticated
        })
    });
    const module = {};
    eval(read('js/userauth.js') + '\n;module.bpGuestOnly = bpGuestOnly;module.formSignInQuery = formSignInQuery;');
    return {
        module,
        replaced
    };
}

test('FormSignInKeepsOnlyOpaqueIdsAndDoesNotRedirectToProfile', async () => {
    const { module, replaced } = loadUserAuth(null, true);
    global.location.pathname = '/auth/login';
    global.location.search = '?form=testForm1234&record=record123456&token=secret&next=https://other.example';
    assert.equal(module.formSignInQuery(), 'form=testForm1234&record=record123456');
    await module.bpGuestOnly();
    assert.deepEqual(replaced, []);
    global.location.search = '?form=//other.example';
    assert.equal(module.formSignInQuery(), '');
});

test('SignedInVisitorIsNotAskedToSignIn', async () => {
    const { module, replaced } = loadUserAuth(
        {
            auth_token: 't',
            refresh_token: 'r',
            expires_at: 9999999999
        },
        false
    );
    await module.bpGuestOnly();
    assert.deepStrictEqual(replaced, ['/auth/profile'], '/auth/login keeps a signed-in user on the login card');
});

test('CookieSessionIsRecognized', async () => {
    const { module, replaced } = loadUserAuth(null, true);
    await module.bpGuestOnly();
    assert.deepStrictEqual(replaced, ['/auth/profile'], 'a cookie session still gets the login card');
});

test('GuestRemainsOnLogin', async () => {
    const { module, replaced } = loadUserAuth(null, false);
    await module.bpGuestOnly();
    assert.deepStrictEqual(replaced, [], 'a visitor with no session is bounced to a profile they cannot load');
});

test('SignOutCallsServer', () => {
    const js = read('js/userauth.js');
    const block = js.slice(js.indexOf('async function bpSignOut'), js.indexOf('async function bpDeleteAccount'));
    assert.ok(!/if \(current\) \{/.test(block), 'sign-out is still conditional on stored tokens');
    assert.ok(block.includes("fetch('/api/auth/v1/logout'"), 'sign-out never calls logout');
});

test('GuestPagesCallGuard', () => {
    ['login', 'register'].forEach((page) => {
        assert.ok(
            read(`auth/${page}.html`).includes(`src='/js/page-${page}.js'`),
            `auth/${page}.html skips its page script`
        );
        assert.ok(read(`js/page-${page}.js`).includes('bpGuestOnly()'), `auth/${page}.html never calls bpGuestOnly`);
    });
});

test('AdminSheetDisablesRefusedFields', () => {
    const js = read('js/accounts.js');
    const open = js.slice(js.indexOf('function openAccountForm'), js.indexOf('function adminNotice'));
    assert.ok(/const locked = !!a && a\.role === 'admin'/.test(open), 'an admin is no longer detected');
    assert.ok(
        !/if \(a && a\.role === 'admin'\) return/.test(open),
        'the sheet returns early and hides the token panel'
    );
    assert.ok(open.includes('apiTokenPanel(a)'), 'the token panel is gone');
    assert.ok(/input\.disabled = true/.test(open), 'the refused fields are not greyed out');
    assert.ok(open.includes('adminNotice(a)'), 'nothing points an operator at the CLI');
});

test('AdminSheetDisablesOnlyProtectedFields', () => {
    const js = read('js/accounts.js');
    const open = js.slice(js.indexOf('function openAccountForm'), js.indexOf('function adminNotice'));
    const greyed = open.match(/\[([^\]]*)\]\s*\.forEach\(\(id\) => \{/);
    assert.ok(greyed, 'the greyed list is gone');
    assert.ok(!/accUsername|accEmail/.test(greyed[1]), 'the name or the address is greyed again');
    for (const id of ['accRole', 'accPassword', 'accDisabled'])
        assert.ok(greyed[1].includes(id), `${id} is no longer greyed on an admin`);

    const submit = js.slice(js.indexOf('async function submitAccount'));
    assert.ok(
        /const locked =[\s\S]{0,120}role === 'admin'/.test(submit),
        'the save no longer knows it is editing an admin'
    );
    assert.ok(/if \(!locked\) \{[\s\S]*?body\.role/.test(submit), 'a refused role is sent anyway');
    assert.ok(/if \(!locked\) \{[\s\S]*?body\.isDisabled/.test(submit), 'a refused disabled switch is sent anyway');
    assert.ok(/if \(!locked\) \{[\s\S]*?body\.password/.test(submit), 'a refused password is sent anyway');

    assert.ok(!/if \(!locked\) \{\s*const saveBtn/.test(open), 'an admin sheet still has no way to save');
});

test('AdminRoleIsOfferedOnlyOnCreate', () => {
    const js = read('js/accounts.js');
    const roleField = js.slice(js.indexOf("id: 'accRole'"), js.indexOf('if (a) {'));
    const adminOption = roleField.indexOf("['admin',");
    const branch = roleField.indexOf('options: a');
    assert.ok(branch >= 0 && adminOption > branch, 'admin is offered unconditionally on the role select');
});

test('BlankPasswordIsNotSent', () => {
    const js = read('js/accounts.js');
    const submit = js.slice(js.indexOf('async function submitAccount'), js.indexOf('async function deleteAccount'));
    assert.ok(
        /if \(password(?: && password\.value|\?\.value)\) body\.password/.test(submit),
        'an empty password field is submitted'
    );
});

test('GeneratedPasswordMeetsMinimum', () => {
    const js = read('js/accounts.js');
    const fn = js.slice(js.indexOf('function randomPassword'), js.indexOf('function adminNotice'));
    const module = {};
    let seed = 0;
    global.crypto = {
        getRandomValues: (a) => {
            for (let i = 0; i < a.length; i++) a[i] = (seed * 53 + i * 37 + 11) % 256;
            seed++;
            return a;
        }
    };
    eval(fn + '\n;module.randomPassword = randomPassword;');
    const lengths = new Set();
    for (let i = 0; i < 60; i++) {
        const pw = module.randomPassword();
        assert.ok(pw.length >= 10 && pw.length <= 12, `generated ${pw.length} characters: ${pw}`);
        assert.ok(/^[A-Za-z0-9]+$/.test(pw), `generated something unquotable: ${pw}`);
        lengths.add(pw.length);
    }
    assert.ok(lengths.size > 1, 'the length never varies, the range is decorative');
});

test('ShellCommandsAreCopyable', () => {
    const accounts = read('js/accounts.js');
    assert.ok(/ui\.copyable\(commands/.test(accounts), 'the command block has no copy affordance');
    const ui_ = read('ui.js');
    assert.ok(ui_.includes('function copyable('), 'ui.js has no copyable primitive');
    assert.ok(/copyable,/.test(ui_.slice(ui_.lastIndexOf('return {'))), 'copyable is not exported');
    assert.ok(read('ui.css').includes('.copy-btn'), 'the copy button has no primitive styling');
    assert.ok(!read('app.css').includes('.copy-btn'), 'app.css redefines the copy button');
});

test('SwitchIsStyledInUiCss', () => {
    const uiCss = read('ui.css');
    const appCss = read('app.css');
    const count = (css) => (css.match(/^\.switch[^{]*\{/gm) || []).length;
    assert.strictEqual(count(appCss), 0, 'app.css still styles .switch');
    assert.ok(count(uiCss) > 0, 'ui.css does not style .switch');
    assert.strictEqual((uiCss.match(/^\.switch \{/gm) || []).length, 1, '.switch is declared more than once');
    assert.ok(uiCss.includes('input:disabled'), 'a disabled switch still looks operable');
});

test('AccountsSheetUsesSwitch', () => {
    const js = read('js/accounts.js');
    assert.ok(js.includes("ui.switchRow('Disabled'"), 'the disabled toggle is not the primitive');
    assert.ok(!/type="checkbox" id="accDisabled"/.test(js), 'hand-written checkbox markup is still there');
    assert.ok(read('ui.js').includes('function switchRow('), 'ui.js has no switchRow primitive');
});

/* container / line_items / button_bar builder blocks */

test('PaletteOffersBlocks', () => {
    const html = read('admin/views/forms.html');
    ['container', 'line_items', 'button_bar'].forEach((block) => {
        assert.ok(new RegExp(`data-block=['"]${block}['"]`).test(html), `no palette entry for '${block}'`);
    });
});

test('AddRowCreatesBlocks', () => {
    const forms = read('forms.js');
    const addRow = forms.slice(forms.indexOf('function newBlock('), forms.indexOf('function moveRowIn('));
    assert.ok(
        /type === 'container'[\s\S]*?rows:\s*\[/.test(addRow),
        "container is not created with a nested 'rows' array"
    );
    assert.ok(/type === 'line_items'[\s\S]*?field:/.test(addRow), "line_items is not created with a 'field' property");
    assert.ok(
        /type === 'button_bar'[\s\S]*?buttons:\s*\[/.test(addRow),
        "button_bar is not created with a 'buttons' array"
    );
});

test('LineItemsOfferArrayFields', () => {
    const forms = read('forms.js');
    assert.ok(
        /function lineItemFieldCandidates\(\)\s*\{\s*return formTableFields\.filter\(\(f\) => f\.dataType === 'array' && clientArrayColumns\(f\.optionsJson\)\)/.test(
            forms
        ),
        'lineItemFieldCandidates no longer filters on array type + configured columns'
    );
});

/* child_table builder block  */
test('PaletteOffersChildTable', () => {
    const html = read('admin/views/forms.html');
    assert.ok(/data-block=['"]child_table['"]/.test(html), "no palette entry for 'child_table'");
});

test('AddRowCreatesChildTable', () => {
    const forms = read('forms.js');
    const addRow = forms.slice(forms.indexOf('function newBlock('), forms.indexOf('function moveRowIn('));
    assert.ok(
        /type === 'child_table'[\s\S]*?table:\s*''[\s\S]*?refField:\s*''[\s\S]*?columns:\s*\[\]/.test(addRow),
        "child_table is not created with 'table', 'refField' and 'columns'"
    );
});

test('ChildTableOffersBackReferences', () => {
    const forms = read('forms.js');
    assert.ok(/function childTableCandidates\(\)\s*\{/.test(forms), 'childTableCandidates is missing');
    assert.ok(
        /f\.dataType === 'reference' && refTargetId\(f\.optionsJson\) === formTableId/.test(forms),
        'childTableCandidates no longer filters on a reference field pointing back at this table'
    );
});

test('EmbedRendersChildTable', () => {
    const embed = read('embed.js');
    assert.ok(embed.includes("row.t === 'child_table'"), 'embed.js does not render child_table blocks');
    assert.ok(embed.includes('function renderChildTable('), 'renderChildTable is missing');
    assert.ok(!embed.includes('flushChildTables'), 'a submission can still save the parent before the rows');
    assert.ok(embed.includes('block.markInvalid(res.rowIndex'));
});

test('StepBreakMovesToNextRowWithoutOverwritingStep', () => {
    const remove = loadFunction('forms.js', 'removeLayoutRow');
    const order = { id: 'order1234567', title: 'Order' };
    const contact = { id: 'phone1234567', title: 'Phone' };
    const rows = [{ step: order }, {}, { step: contact }];
    remove(rows, 0);
    assert.strictEqual(rows[0].step, order);
    remove(rows, 0);
    assert.strictEqual(rows[0].step, contact);
    remove(rows, 0);
    assert.deepEqual(rows, []);
});

test('StepValidationUsesActiveControlsAndArraySchema', () => {
    const makeValidator = new Function(
        'tableSchema',
        'arrayColumns',
        'fieldLabel',
        'return ' + loadFunction('embed.js', 'validate').toString()
    );
    const items = { name: 'Items', dataType: 'array', max: 2, optionsJson: '{"fields":[{"name":"Quantity"}]}' };
    const validate = makeValidator(
        { fields: [items, { name: 'Email', dataType: 'text', isRequired: true }] },
        loadFunction('embed.js', 'arrayColumns'),
        loadFunction('embed.js', 'fieldLabel')
    );
    const control = (name, value, hidden = false) => ({ dataset: { name }, value, closest: () => hidden });
    const check = (rows, ...other) =>
        validate({ querySelectorAll: () => [control('Items', JSON.stringify(rows)), ...other] }).invalid;
    assert.deepEqual(check([{ Quantity: 2 }]), []);
    assert.deepEqual(check([{}], control('Email', '', true)), []);
    assert.deepEqual(check([{}], control('Email', '')), ['Email']);
    assert.deepEqual(check([{}, {}, {}]), ['Items']);
    assert.deepEqual(check([1]), ['Items']);
    assert.deepEqual(check([null]), ['Items']);
    items.optionsJson = '[]';
    assert.deepEqual(check([{ Quantity: 2 }]), ['Items']);
    assert.deepEqual(check(['Chair', 2]), []);
});

for (const portal of [null, { app: 'app1', screen: 'screen1', revision: 'release1' }])
    test(portal ? 'PortalSubmissionSendsAppRevision' : 'LinkedSubmissionRetriesAfterLostResponse', async () => {
        const src = read('embed.js');
        const handler = src.slice(src.indexOf('let pending = false;'), src.indexOf('parent.appendChild(formEl)'));
        let resets = 0;
        const calls = [];
        const control = { disabled: false };
        const formEl = {
            querySelectorAll: (selector) =>
                selector.includes('[hidden]') ? [{ dataset: { name: 'Hidden' } }] : [control],
            setAttribute() {},
            removeAttribute() {},
            before() {},
            reset: () => resets++
        };
        const fetch = async (url, options) => {
            calls.push({ url, ...options });
            assert.ok(control.disabled);
            if (calls.length === 1) throw new Error('lost response');
            return { ok: true, json: async () => ({ success: true, receiptId: 'receipt' }) };
        };
        const submit = new Function(
            'formEl',
            'fetch',
            'File',
            'portal',
            'document',
            'heading',
            `const formId = 'orders', api = ${src.slice(src.indexOf('apiBase +\n'), src.indexOf(';', src.indexOf('apiBase +\n'))).replace('apiBase', "''")};
        const navigation = null, preview = null, editing = null, formIsReadOnly = false, cfg = {}, table = {childTables:[{}]},
        formConfig = {publishedRevision:'revision'}, randomUuid = () => crypto.randomUUID(),
        pendingChildTables = [{id:'lines', rows:()=>[{Sku:'A'}], reset() {}}],
        checkAnswers = () => true, extractFormData = () => ({Reference:'X',Hidden:'inactive'}),
        toast = () => {}, triggerReactiveUpdate = () => {}, window = new EventTarget();
        let validationMessage;
        ${handler}
        return () => formEl.onsubmit({preventDefault(){}});`
        )(
            formEl,
            fetch,
            class {},
            portal,
            { createElement: () => Object.assign(element(), { focus() {}, after() {} }) },
            element
        );
        await Promise.all([submit(), submit()]);
        assert.equal(calls.length, 1);
        assert.equal(resets, 0);
        assert.equal(control.disabled, false);
        await submit();
        assert.equal(resets, 1);
        assert.deepStrictEqual(calls[0], calls[1]);
        assert.ok(calls[0].headers['Idempotency-Key']);
        assert.ok(calls[0].headers['X-Form-Session']);
        assert.equal(calls[0].headers['X-App-Revision'], portal?.revision);
        assert.equal(
            calls[0].url,
            portal
                ? '/api/portal/apps/app1/screens/screen1/placements/orders/submissions'
                : '/api/forms/orders/submissions'
        );
        assert.deepStrictEqual(JSON.parse(calls[0].body), {
            publishedRevision: 'revision',
            parent: { Reference: 'X' },
            children: { lines: [{ Sku: 'A' }] }
        });
        await submit();
        assert.notEqual(calls[2].headers['Idempotency-Key'], calls[1].headers['Idempotency-Key']);
    });

test('PricedOrderIsReviewedBeforeSubmission', async () => {
    const src = read('embed.js');
    const handler = src.slice(src.indexOf('let pending = false;'), src.indexOf('parent.appendChild(formEl)'));
    const calls = [];
    const values = { Reference: 'X' };
    const formEl = {
        classList: { add() {}, remove() {} },
        querySelectorAll: () => [],
        setAttribute() {},
        removeAttribute() {},
        append() {},
        reset() {}
    };
    const replies = [
        { ok: true, body: { quote: 'q1', order: {} } },
        { ok: false, body: { quoteRequired: true, errors: ['Changed'] } },
        { ok: true, body: { quote: 'q2', order: {} } },
        { ok: true, body: { quote: 'q3', order: {} } },
        { ok: true, body: { success: true, receiptId: 'receipt' } }
    ];
    const fetch = async (url, options) => {
        calls.push({ url, ...options });
        const { ok, body } = replies[calls.length - 1];
        return { ok, json: async () => body };
    };
    const document = { createElement: () => ({}) };
    const submit = new Function(
        'formEl',
        'fetch',
        'File',
        'document',
        'values',
        `const navigation = null, preview = null, editing = null, portal = null, api = '/api/forms/orders', formId = 'orders', cfg = {}, table = {childTables:[]},
        formConfig = {publishedRevision:'revision', requiresQuote:true, requiresSubmission:true}, randomUuid = () => crypto.randomUUID(),
        pendingChildTables = [], checkAnswers = () => true, extractFormData = () => ({...values}),
        orderSummary = () => ({ dataset: {}, append() {}, remove() {} }), toast = () => {}, triggerReactiveUpdate = () => {};
        let validationMessage;
        ${handler}
        return () => formEl.onsubmit({preventDefault(){}});`
    )(formEl, fetch, class {}, document, values);
    const routes = () => calls.map((c) => c.url.split('/').at(-1));

    await submit();
    assert.deepStrictEqual(routes(), ['quote']);
    await submit();
    assert.deepStrictEqual(routes(), ['quote', 'submissions', 'quote'], 'a changed total must be shown again');
    assert.equal(calls[1].headers['X-Order-Quote'], 'q1');
    values.Reference = 'Y';
    await submit();
    assert.equal(routes().at(-1), 'quote', 'changed answers need a new quote');
    await submit();
    assert.equal(routes().at(-1), 'submissions');
    assert.equal(calls.at(-1).headers['X-Order-Quote'], 'q3');
});

test('AppEditorTracksChangesAndVersions', () => {
    const apps = new Function(
        'window',
        read('js/apps.js') +
            `;return { readableOn, newerSource, appChanged, appPlacements, openAppDocument,
                set: (s) => { appSession = s; }, doc: () => appSession.doc };`
    )({ addEventListener() {} });
    const block = { id: 'b1', type: 'form', form: 'f1', release: 'r1' };
    const document = { title: 'App', screens: [{ id: 's1', title: 'Home', columns: [[block]] }] };
    const session = { id: 'a1', sources: [{ formId: 'f1', releaseId: 'r2', version: 2 }] };
    apps.set(session);
    apps.openAppDocument(session, { document }, 'tag');

    assert.equal(session.screen, 's1');
    assert.equal(apps.appChanged(), false);
    assert.equal(apps.newerSource(apps.appPlacements(apps.doc())[0]).version, 2);

    apps.doc().screens[0].title = 'Start';
    assert.equal(apps.appChanged(), true);
    assert.equal(document.screens[0].title, 'Home', 'editing must not change the saved draft');
    assert.deepStrictEqual(['#ffffff', '#1a1a1a', '#ffd400'].map(apps.readableOn), ['#000000', '#ffffff', '#000000']);
});

test('StatusChangesRoundTrip', () => {
    const core = read('js/core.js');
    const { parseTransitions, formatTransitions } = new Function(
        core.slice(core.indexOf('function splitOptions'), core.indexOf('function sortState')) +
            ';return { parseTransitions, formatTransitions };'
    )();
    const text = 'Pending > Confirmed, On hold\\, later\nConfirmed > Shipped';
    const json = parseTransitions(text);
    assert.deepStrictEqual(JSON.parse(json), { Pending: ['Confirmed', 'On hold, later'], Confirmed: ['Shipped'] });
    assert.equal(formatTransitions(json), text);
    assert.equal(parseTransitions(''), '');
    for (const bad of ['Pending', '> Confirmed', 'Pending >']) assert.equal(parseTransitions(bad), null);
});

test('LookupShowsChildRows', () => {
    const embed = read('embed.js');
    assert.ok(
        /if \(!body\.proxy && body\.id\) renderChildRows\(table, body\.id, body\.childToken, result\)/.test(embed),
        'a found lookup no longer lists the rows of its child tables'
    );
    const rows = embed.slice(embed.indexOf('function renderChildRows('), embed.indexOf('function renderRecordTable('));
    assert.ok(
        /\/child\/\$\{encodeURIComponent\(child\.id\)\}\?refId=\$\{encodeURIComponent\(headerId\)\}/.test(rows),
        'the read view does not ask the per-form child route for the found record'
    );
    assert.ok(rows.includes("'X-Form-Parent': childToken"), 'lookup must send the proof in a header');
    assert.ok(!rows.includes('innerHTML'), 'child row values must be written as text, never as markup');
    assert.ok(rows.includes('cellText(c, row[c.name])'), 'child cells skip the shared value formatting');
});

test('EmbedSkipsEmptyGroups', () => {
    const node = () => ({
        childNodes: [],
        style: {},
        appendChild(child) {
            this.childNodes.push(child);
        }
    });
    const render = new Function(
        'document',
        'preview',
        'renderField',
        `const renderLayoutRow = ${loadFunction('embed.js', 'renderLayoutRowInner')}; return renderLayoutRow;`
    )({ createElement: node }, null, (name, table, parent) => parent.appendChild(name));
    const group = (...items) => ({ t: 'group', title: 'Group', cols: [{ items }] });
    assert.strictEqual(render(group(), {}), null);
    assert.strictEqual(render({ t: 'container', title: 'Section', rows: [group()] }, {}), null);
    assert.ok(render({ t: 'container', title: 'Section', rows: [group('Name')] }, {}));
});

test('FormCanvasUsesLightTokens', () => {
    assert.ok(/:root,\s*#formCanvas \{/.test(read('app.css')), 'canvas text is unreadable in the dark theme');
});

test('ConsoleHelpIsShorterThanFifteenWords', () => {
    const views = fs.readdirSync(path.join(wwwroot, 'admin/views')).map((name) => read('admin/views/' + name));
    const texts = views.flatMap((view) =>
        [...view.matchAll(/<p[^>]*>([\s\S]*?)<\/p>/g)].map((m) => m[1].replace(/<[^>]+>/g, '').trim())
    );
    for (const name of [...fs.readdirSync(path.join(wwwroot, 'js')).filter((n) => n.endsWith('.js')), '../forms.js'])
        for (const m of read('js/' + name).matchAll(/'([A-Z](?:[^'\\\n]|\\.)* (?:[^'\\\n]|\\.)*)'/g)) texts.push(m[1]);
    assert.deepStrictEqual(
        texts.filter((text) => text.split(/\s+/).length >= 15),
        []
    );
});

test('ReconnectKeepsUnsavedEdits', () => {
    const js = read('js/connection.js');
    const start = js.indexOf('function resumeAfterConnection');
    const source = js.slice(start, js.indexOf('window.addEventListener', start));
    const renders = (unsaved) => {
        let count = 0;
        new Function('document', 'render', 'hasUnsavedChanges', source + 'resumeAfterConnection();')(
            { getElementById: () => ({ hidden: false }) },
            () => count++,
            () => unsaved
        );
        return count;
    };
    assert.equal(renders(true), 0);
    assert.equal(renders(false), 1);
});

test('FieldNameIsMadeFromItsLabel', () => {
    const js = read('js/tables.js');
    const start = js.indexOf('function fieldNameFrom');
    const name = new Function(js.slice(start, js.indexOf('async function addField')) + 'return fieldNameFrom;')();
    assert.deepStrictEqual(['E-mail', 'Internal status', 'Café', '2nd line', '_ok', '!?'].map(name), [
        'E_mail',
        'Internal_status',
        'Cafe',
        '_2nd_line',
        '_ok',
        ''
    ]);
});

test('EmbedInHeadRendersInBody', () => {
    const embed = read('embed.js');
    const from = embed.indexOf("const container = document.createElement('div');\n        // Content in the head");
    const place = new Function('document', 'script', embed.slice(from, embed.indexOf('const { app, screen', from)));
    const placed = [];
    const page = {
        createElement: () => 'form',
        addEventListener: (event, run) => run(),
        body: { append: (el) => placed.push('body ' + el) }
    };
    place(page, { closest: () => ({}) });
    place(page, { closest: () => null, after: (el) => placed.push('script ' + el) });
    assert.deepStrictEqual(placed, ['body form', 'script form']);
});

test('EmbedReportsFailedList', () => {
    const embed = read('embed.js');
    const load = embed.slice(
        embed.indexOf('const url = `${api}/list?page='),
        embed.indexOf('function buildListTable(')
    );
    assert.ok(load.includes('r.ok ? r.json() : Promise.reject'), 'a failed list request displays as an empty list');
});

test('EmbedLoadsPreact', () => {
    const embed = read('embed.js');
    assert.ok(embed.includes('function ensurePreactHtm('), 'ensurePreactHtm is missing');
    assert.ok(embed.includes('function loadVendorScript('), 'loadVendorScript is missing');
    assert.ok(
        /js\/vendor\/preact\.min\.js/.test(embed) && /js\/vendor\/htm\.js/.test(embed),
        'embed.js no longer points at the vendored preact/htm files'
    );
    assert.ok(embed.includes('function usesPreact('), 'usesPreact is missing');
    assert.ok(/line_items\|child_table/.test(embed), 'usesPreact no longer checks for both Preact-based block types');
    assert.ok(
        /usesPreact\(data\.form\.layoutJson\)[\s\S]{0,200}\? ensurePreactHtm\(apiBase\)/.test(embed),
        'the schema fetch no longer waits for ensurePreactHtm before rendering'
    );
});

test('EveryLayoutEditAddsUndoSnapshot', () => {
    const forms = read('forms.js');
    for (const entry of ['saveLayoutSnapshot', 'insertColumn', 'insertLookupResultField']) {
        const code = forms.slice(forms.indexOf('function ' + entry + '(')).split('\n}')[0];
        assert.ok(code.includes('rememberFormEdit()'), entry + ' bypassed form history');
    }
});

test('EmbedRendersBlocks', () => {
    const embed = read('embed.js');
    assert.ok(embed.includes("row.t === 'container'"), 'embed.js does not render container blocks');
    assert.ok(embed.includes("row.t === 'line_items'"), 'embed.js does not render line_items blocks');
    assert.ok(embed.includes("row.t === 'button_bar'"), 'embed.js does not render button_bar blocks');
    const definitions = [...embed.matchAll(/function\s+buildActionButton\b/g)];
    assert.strictEqual(definitions.length, 1, 'buildActionButton is defined more than once');
    assert.ok(
        /row\.t === 'button'\)\s*return buildActionButton\(row\)/.test(embed),
        'the standalone button no longer reuses buildActionButton'
    );
    assert.ok(
        /\(row\.buttons \|\| \[\]\)\.forEach\(\(btnCfg\) => bar\.appendChild\(buildActionButton\(btnCfg\)\)\)/.test(
            embed
        ),
        'button_bar no longer reuses buildActionButton for each of its buttons'
    );
});

test('ButtonBarReplacesDefaultSubmit', () => {
    const embed = read('embed.js');
    const loop = embed.slice(embed.indexOf('layout.rows.forEach((row) => {'), embed.indexOf('if (!hasSubmitButton)'));
    assert.ok(
        /row\.t === 'button_bar'[\s\S]*?some\(\(b\) => b\.action === 'submit'\)/.test(loop),
        "hasSubmitButton does not look inside a button_bar's buttons"
    );
});

test('SumIsRewrittenToPropertyAccess', () => {
    const embed = read('embed.js');
    assert.ok(embed.includes('function sumOverColumn('), 'sumOverColumn helper is missing');
    assert.ok(/replace\(\/\\bSUM\\\(/.test(embed), 'safeEval no longer rewrites bare-identifier SUM(...) calls');
    assert.ok(
        /new Function\('data', 'SUM',/.test(embed),
        'SUM is no longer injected into the evaluated function scope'
    );
});

test('UndoButtonsDisplayDisabledState', () => {
    const html = read('admin/views/forms.html');
    for (const id of ['builderUndo', 'builderRedo']) {
        assert.ok(new RegExp(`id='${id}'[^>]*disabled`).test(html), `${id} does not start disabled`);
    }
    const appCss = read('app.css');
    assert.ok(
        /\.seg-btn:disabled\s*\{/.test(appCss),
        'a disabled seg-btn (Undo/Redo, viewport toggle) has no visual treatment'
    );
});

test('BlocksHeadingHasTopMargin', () => {
    const appCss = read('app.css');
    assert.ok(!/\.builder-palette h4\+h4/.test(appCss), 'the dead h4+h4 selector is still there');
    assert.ok(
        /\.builder-palette h4:not\(:first-child\)\s*\{\s*margin-top:\s*1rem;/.test(appCss),
        'Blocks has no rule giving it top spacing away from the Fields list above it'
    );
});

test('RawJsonIsInsideBuilder', () => {
    const html = read('admin/views/forms.html');
    const builderMain = html.slice(html.indexOf("class='builder-main'"), html.indexOf('Redirect on success'));
    assert.ok(builderMain.includes("id='layoutCanvas'"), 'sanity: builder-main no longer contains the canvas');
    assert.ok(builderMain.includes("id='formLayout'"), 'the raw layout JSON textarea moved out of builder-main');
    assert.ok(builderMain.includes("class='builder-raw-json'"), 'the raw JSON details lost its container class');
    const appCss = read('app.css');
    assert.ok(/\.builder-raw-json\s*\{/.test(appCss), 'builder-raw-json has no spacing/border of its own');
});

test('FormsSidebarHasIconPerKind', () => {
    const sidebar = read('js/sidebar.js');
    const formsSpec = sidebar.slice(sidebar.indexOf('forms: {'), sidebar.indexOf('sql: {'));
    assert.ok(!/badge:/.test(formsSpec), 'a redundant Form/List text tag is still built for every forms sidebar item');
    assert.ok(
        /icon: f\.kind === 'list' \? OBJECT_ICONS\.list : OBJECT_ICONS\.form/.test(formsSpec),
        'the sidebar item no longer picks a kind-specific icon'
    );
    const formIcon = /form: SECTION_ICONS\.forms/.test(sidebar);
    assert.ok(formIcon, 'sanity: form icon definition moved');
    assert.ok(
        !sidebar.includes(
            "list: \"<svg fill='none' stroke='currentColor' stroke-linecap='round' stroke-linejoin='round' stroke-width='2' viewBox='0 0 24 24' width='18' height='18'><rect x='3' y='3' width='18' height='18' rx='2'/><path d='M8 9h8M8 13h8M8 17h4'/></svg>\""
        ),
        'the list icon is still a near-duplicate of the form icon (rect + 3 lines)'
    );
});

test('SaveKeepsLayout', async () => {
    const { dom, module } = loadFormsModule();
    const previous = global.fetch;
    try {
        const config = { legacyFlag: 'preserve' };
        const form = {
            id: 'contact12345',
            tableId: 'contacts',
            kind: 'form',
            hasDraft: true,
            document: { title: 'Original', description: '', actions: ['submit'], isReadOnly: false, config }
        };
        global.ui.handle = async (res) => res.body;
        global.currentTables = [
            { id: 'contacts', name: 'Contacts', fields: [{ id: 'name12345678', name: 'Name', dataType: 'text' }] }
        ];
        for (const layout of [
            [['Name', 'spacer']],
            {
                rows: [
                    {
                        id: 'legacyRow001',
                        t: 'group',
                        title: 'Profile',
                        cols: [
                            { items: ['Name'], w: 6 },
                            { items: [], w: 6 }
                        ]
                    }
                ],
                legacyOptions: { keep: true }
            },
            {
                rows: [
                    { id: 'missingLine1', t: 'line_items', field: 'Unavailable' },
                    { id: 'missingChild', t: 'child_table', table: 'Unavailable' }
                ]
            }
        ]) {
            form.document.layout = layout;
            const expected = structuredClone(layout);
            const writes = [];
            global.fetch = async (url, options) => {
                if (options?.body) writes.push(JSON.parse(options.body));
                return { body: form, headers: new Headers({ ETag: 'tag' }) };
            };
            await module.editForm(form.id);
            assert.equal(module.changed(), false);
            await module.saveForm();
            assert.equal(writes.length, 0);
            dom.byId.formTitle.value = 'Edited';
            await module.saveForm();
            assert.equal(writes.length, 1);
            assert.deepEqual(writes[0].layout, expected);
            assert.deepEqual(writes[0].config, config);
        }
    } finally {
        global.fetch = previous;
    }
});

test('ShowFieldOrderRoundTrips', () => {
    const { module } = loadFormsModule();
    module.setTableFields([
        {
            name: 'Sku',
            dataType: 'text'
        },
        {
            name: 'Name',
            dataType: 'text'
        },
        {
            name: 'Category',
            dataType: 'text'
        }
    ]);
    module.applyFormShape('form', ['lookup']);
    module.applyKindConfig({
        matchFields: ['Sku'],
        resultFields: ['Category', 'Name']
    });
    assert.deepStrictEqual(
        module.getLookupResultOrder(),
        ['Category', 'Name'],
        'the saved Show order was not preserved on load'
    );
});

test('ChipDropReorders', () => {
    const forms = read('forms.js');
    assert.ok(
        forms.includes('function dropFieldAt(ev, targetIndex)'),
        'the shared reorder-aware drop handler is missing'
    );
    assert.ok(/col\.items\.forEach\(\(item, itemIdx\) => \{/.test(forms), "each chip's own index is no longer tracked");
    assert.ok(
        /chip\.addEventListener\('drop', \(ev\) => \{[\s\S]{0,250}dropFieldAt\(ev, itemIdx\)/.test(forms),
        'a chip no longer has its own drop handler inserting before itself'
    );
    assert.ok(
        /colEl\.addEventListener\('drop', \(ev\) => \{[\s\S]{0,150}dropFieldAt\(ev, undefined\)/.test(forms),
        'the column background no longer appends to the end'
    );
    assert.ok(
        !/JSON\.stringify\(moved\.path\) === JSON\.stringify\(path\)\)\s*\{\s*renderCanvas\(\);\s*return;\s*\}/.test(
            forms
        ),
        'a same-column drop still just re-renders without reordering'
    );
});

test('DragDisplaysIndicator', () => {
    const forms = read('forms.js');
    assert.ok(
        /chip\.addEventListener\('dragover', \(ev\) => \{[\s\S]{0,80}chip\.classList\.add\('drop-before'\)/.test(forms),
        'a chip no longer marks itself as a drop target while dragged over'
    );
    assert.ok(
        /chip\.addEventListener\('dragleave'[\s\S]{0,300}chip\.classList\.remove\('drop-before'\)/.test(forms),
        'the drop indicator is never cleared on dragleave'
    );
    assert.ok(
        /chip\.addEventListener\('dragend', \(\) => \{[\s\S]{0,120}drop-before/.test(forms),
        'a cancelled drag has no cleanup sweep for a stuck drop indicator'
    );
    const appCss = read('app.css');
    assert.ok(/\.chip\.drop-before\s*\{/.test(appCss), 'the drop-before marker has no visual style');
});

test('DropBorderDoesNotFlicker', () => {
    const forms = read('forms.js');
    assert.ok(
        /colEl\.addEventListener\('dragleave', \(ev\) => \{[\s\S]{0,400}colEl\.contains\(ev\.relatedTarget\)[\s\S]{0,150}colEl\.classList\.remove\('drop-hover'\)/.test(
            forms
        ),
        "the column's dragleave still clears drop-hover on every child-boundary crossing"
    );
    assert.ok(
        /chip\.addEventListener\('dragleave', \(ev\) => \{[\s\S]{0,400}chip\.contains\(ev\.relatedTarget\)[\s\S]{0,150}chip\.classList\.remove\('drop-before'\)/.test(
            forms
        ),
        "a chip's dragleave still clears drop-before on every child-boundary crossing (e.g. its own x button)"
    );
    assert.ok(
        /chip\.addEventListener\('dragend', \(\) => \{[\s\S]{0,300}bcol\.drop-hover/.test(forms),
        'the dragend safety sweep no longer clears a stuck column border too'
    );
});

test('RunButtonDisplaysExpressionField', () => {
    const forms = read('forms.js');
    ["row.action === 'run'", "btn.action === 'run'"].forEach((needle) => {
        assert.ok(forms.includes(needle), `${needle} editor branch is missing`);
    });
    const btnEditor = forms.slice(forms.indexOf('function rowFields('), forms.indexOf('function clientArrayColumns('));
    assert.ok(
        /row\.action === 'run'\)[\s\S]{0,150}labeledInput\('Expression', row, 'expr'/.test(btnEditor),
        "the standalone button's run action has no expression input"
    );
    const barEditor = forms.slice(forms.indexOf('function buttonBarEditor'), forms.indexOf('function renderCanvas('));
    assert.ok(
        /btn\.action === 'run'\)[\s\S]{0,150}labeledInput\('Expression', btn, 'expr'/.test(barEditor),
        "a button_bar button's run action has no expression input"
    );
});

test('RunButtonDisplaysToast', () => {
    const embed = read('embed.js');
    assert.ok(
        /row\.action === 'run'\)[\s\S]{0,350}toast\(String\(result\), 'info'\)/.test(embed),
        "the run action does not surface its expression's result as a toast"
    );
    assert.ok(
        !/row\.action === 'run'\)[\s\S]{0,350}window\.location\.href/.test(embed),
        'the run action forces navigation like a link, defeating the point of a blank button'
    );
});

for (const kind of ['list', 'lookup']) {
    test('FormHistoryIsSharedBy_' + kind, () => {
        const { dom, module } = loadFormsModule();
        const list = kind === 'list';
        global.currentTables = [
            { id: 'contacts', name: 'Contacts', fields: [{ id: 'name12345678', name: 'Name', dataType: 'text' }] }
        ];
        module.showDraft(
            {
                id: 'contact12345',
                tableId: 'contacts',
                kind: list ? 'list' : 'form',
                hasDraft: true,
                document: {
                    title: 'Original',
                    description: '',
                    actions: list ? [] : ['lookup'],
                    isReadOnly: list,
                    layout: { rows: [] },
                    config: list ? { columns: [] } : { resultFields: [] }
                }
            },
            'tag'
        );
        const fields = () => (list ? module.getListColumns().map((c) => c.name) : module.getLookupResultOrder());
        assert.equal(dom.byId.builderUndo.disabled, true);
        (list ? module.insertColumn : module.insertLookupResultField)('Name');
        assert.deepEqual(fields(), ['Name']);
        assert.equal(dom.byId.builderUndo.disabled, false);
        dom.byId.formTitle.value = 'Edited';
        module.remember();
        module.undoLayout();
        assert.equal(dom.byId.formTitle.value, 'Original');
        assert.deepEqual(fields(), ['Name']);
        module.undoLayout();
        assert.deepEqual(fields(), []);
        assert.equal(dom.byId.builderRedo.disabled, false);
        module.redoLayout();
        assert.deepEqual(fields(), ['Name']);
        dom.byId.formTitle.value = 'Replacement';
        module.remember();
        assert.equal(dom.byId.builderRedo.disabled, true);
        module.close();
    });
}

/* single sign-on and the redesigned sign-in screens */

test('SignInPagesUseColumnLayout', () => {
    const css = read('app.css');
    for (const page of ['admin/_auth.html', 'auth/login.html', 'auth/register.html', 'auth/profile.html'])
        assert.ok(!/login-card|login-screen/.test(read(page)), `${page} still renders the login card`);
    assert.ok(!/\.login-card\s*{/.test(css), 'the login card styles are back');
    assert.ok(/\.signin-panel\s*{[^}]*max-width/.test(css), 'the sign-in column has no measure');
    assert.ok(!/\.signin-panel\s*{[^}]*border:/.test(css), 'the sign-in column drew a border again');
});

test('WordmarkIsMasked', () => {
    const css = read('app.css');
    const svg = read('baseport.svg');
    assert.ok(
        /\.signin-mark\s*{[\s\S]*?mask:\s*url\('\/baseport\.svg'\)/.test(css),
        'the wordmark is not painted through a mask'
    );
    assert.ok(
        /\.signin-mark\s*{[\s\S]*?background-color:\s*hsl\(var\(--foreground\)\)/.test(css),
        'the wordmark ignores the foreground token'
    );
    assert.ok(!/<text/.test(svg), 'the wordmark is text again, not paths');
    assert.ok(!/#000155/.test(svg), 'the wordmark includes a hard-coded colour');
});

test('SignInProvidersAreShared', () => {
    const consolePage = read('admin/_auth.html');
    const publicPage = read('auth/login.html');
    for (const page of [consolePage, publicPage]) {
        assert.ok(
            /id='ssoBlock' hidden/.test(page),
            'the provider block is shown before it is known to have anything in it'
        );
        assert.ok(page.includes("id='ssoProviders'"), 'the provider block has nowhere to render into');
        assert.ok(page.includes("src='/js/sso.js'"), 'the page does not load the provider script');
        assert.ok(
            page.includes('<!--__BOOTSTRAP__-->'),
            'the page has no server-rendered payload to read the providers from'
        );
    }
    assert.ok(
        /ssoInit\('public'\)/.test(read('js/page-login.js')),
        'the end-user screen does not say which door it is'
    );
    assert.ok(/ssoInit\('console'\)/.test(read('js/auth.js')), 'the console screen does not say which door it is');
});

test('ProvidersAreReadFromPayload', () => {
    const sso = read('js/sso.js');
    assert.ok(!/fetch\(/.test(sso), 'the sign-in screen asks the server for its providers');
    assert.ok(/getElementById\('bootstrap'\)/.test(sso), 'the providers are not read from the rendered payload');
    assert.ok(
        /\/api\/auth\/oidc\/\$\{encodeURIComponent\(provider\.slug\)\}\/start\?surface=/.test(sso),
        'a button does not point at the start route for its surface'
    );
    assert.ok(
        /textContent = `Continue with/.test(sso),
        'a provider name is interpolated as HTML instead of set as text'
    );
});

test('FailedSignInClearsCode', () => {
    const sso = read('js/sso.js');
    for (const code of ['failed', 'denied', 'no_account', 'disabled', 'no_console'])
        assert.ok(new RegExp(`\\b${code}:`).test(sso), `the ${code} outcome has no wording`);
    assert.ok(/searchParams\.delete\('sso'\)/.test(sso), 'the outcome stays in the address bar');
    assert.ok(/history\.replaceState/.test(sso), 'clearing the outcome adds a history entry');
    assert.ok(/ui\.toast\(/.test(sso), 'the outcome is not reported through the one feedback surface');
});

test('SignInDisplaysOnePanel', () => {
    const auth = read('js/auth.js');
    assert.ok(/function showPanel/.test(auth), 'the panels are toggled ad hoc again');
    assert.ok(/ssoBlock[\s\S]{0,120}name !== 'login'/.test(auth), 'the provider block outlives the sign-in panel');
    for (const panel of ['loginForm', 'forgotCard', 'changeCard'])
        assert.ok(
            new RegExp(`getElementById\\('${panel}'\\).hidden`).test(auth),
            `${panel} is not part of the panel switch`
        );
});

test('UsernameLocksAfterCode', () => {
    const auth = read('js/auth.js');
    assert.ok(/function lockUsername/.test(auth), 'nothing locks the username field');
    assert.ok(
        /otpRequested = true;\s*\n\s*lockUsername\(true\)/.test(auth),
        'the field stays editable while a code is pending'
    );
    for (const flow of ['resetOtpFlow', 'expireOtpFlow']) {
        const body = auth.slice(auth.indexOf(`function ${flow}`), auth.indexOf('}', auth.indexOf(`function ${flow}`)));
        assert.ok(/lockUsername\(false\)/.test(body), `${flow} leaves the username locked with no code to use`);
    }
    assert.ok(/\.input\[readonly\]/.test(read('app.css')), 'a locked field looks exactly like an editable one');
});

test('ConfirmIsModal', () => {
    const ui = read('ui.js');
    const confirm = ui.slice(ui.indexOf('function confirm('), ui.indexOf('return {', ui.indexOf('function confirm(')));
    assert.ok(/renderModal\(title, body, actions\)/.test(confirm), 'a confirmation does not render as a modal');
    assert.ok(!/sheet\(title, body, actions\)/.test(confirm), 'a confirmation still renders as a sheet');
    assert.ok(!/modal = false/.test(confirm), 'the sheet path is still reachable through an option');
    assert.ok(
        /function sheet\([\s\S]{0,80}closeSheet\(\)/.test(ui),
        'sheet() no longer closes the open sheet, which was the reason'
    );
    const css = read('ui.css');
    const z = (sel) => Number(css.slice(css.indexOf(sel)).match(/z-index:\s*(\d+)/)[1]);
    assert.ok(z('.modal-overlay {') > z('.sheet {'), 'a confirmation renders behind the sheet that asked for it');
    assert.ok(z('.modal-overlay {') < z('.toasts {'), 'a confirmation covers the toasts that report its outcome');
});

test('CurrencyAndZonesAreReadFromBrowser', () => {
    const settings = read('js/settings.js');
    const html = read('admin/views/settings.html');
    assert.ok(/<select class='input' id='settingsCurrency'>/.test(html), 'the currency is typed in again');
    assert.ok(/<select class='input' id='settingsTimeZone'>/.test(html), 'there is nowhere to set the instance zone');
    assert.ok(
        /ui\.fillOptions\(document\.getElementById\('settingsCurrency'\), ui\.currencyOptions\(\)/.test(settings),
        'the currency list is not filled from the browser'
    );
    assert.ok(
        /ui\.fillOptions\(document\.getElementById\('settingsTimeZone'\), ui\.timeZoneOptions\(\)/.test(settings),
        'the zone list is not filled from the browser'
    );
    assert.ok(
        /timeZone: document\.getElementById\('settingsTimeZone'\)\.value/.test(settings),
        'the zone is never saved'
    );
    assert.ok(/supportedValuesOf/.test(read('ui.js')), 'the lists are carried in our own source');
    assert.ok(/function when\(iso\)/.test(read('ui.js')), 'there is no shared timestamp formatter');
    for (const file of ['js/settings.js', 'js/sql.js', 'js/accounts.js'])
        assert.ok(
            !/new Date\([^)]*\)\.toLocale/.test(read(file)),
            `${file} formats a timestamp in the reader's own zone`
        );
});

test('NewProviderIsOffered', () => {
    const settings = read('js/settings.js');
    const sheet = settings.slice(settings.indexOf('function openOidcSheet'), settings.indexOf('function callbackFor'));
    assert.ok(
        /oidcIsEnabled'[\s\S]{0,80}checked: p \? p\.isEnabled : true/.test(sheet),
        'a new provider is added switched off'
    );
    assert.ok(
        /oidcConsoleEnabled'[\s\S]{0,80}checked: p \? p\.consoleEnabled : true/.test(sheet),
        'a new provider is offered nowhere'
    );
    assert.ok(/!p\.isEnabled \? 'Off'/.test(settings), 'a parked provider still reads as misconfigured');
});

test('ProviderSheetNeverReadsSecret', () => {
    const settings = read('js/settings.js');
    assert.ok(/hasClientSecret/.test(settings), 'the sheet cannot tell whether a secret is set');
    assert.ok(!/value: p \? p\.clientSecret/.test(settings), 'the sheet renders the stored secret');
    assert.ok(
        /clientSecret\.ctrl\.value \? \{ clientSecret/.test(settings),
        'an untouched secret field is sent, which would clear the stored one'
    );
});

/* the account menu behind the avatar */

function loadAccountMenu(stored) {
    const dom = install(['accountMenu', 'appearanceMenu', 'appearanceTrigger']);
    dom.byId.accountMenu.classList.add('hidden');
    dom.byId.appearanceMenu.classList.add('hidden');
    if (stored) dom.store['baseport.theme'] = stored;

    global.window.matchMedia = () => ({
        matches: true,
        addEventListener() {},
        addListener() {}
    });

    const rows = ['light', 'dark', 'system'].map((name) => {
        const row = dom.element('button');
        row.dataset.appearance = name;
        return row;
    });
    global.document.querySelectorAll = (sel) => (sel.includes('data-appearance') ? rows : []);

    global.ui = eval(read('ui.js').replace(/if \(typeof window[^\n]*\n/g, '') + '; ui');
    const module = {};
    eval(
        read('js/sidebar.js') +
            '\n;module.toggleAccountMenu = toggleAccountMenu; module.closeAccountMenu = closeAccountMenu;' +
            'module.toggleAppearance = toggleAppearance; module.chooseAppearance = chooseAppearance;' +
            'module.markAppearance = markAppearance;'
    );
    return { dom, module, rows };
}

test('AvatarMenuDisplaysAccount', () => {
    const shell = read('admin/_shell.html');
    const auth = read('js/auth.js');
    assert.ok(/id='accountMenu'[^>]*role='menu'/.test(shell), 'the account menu is not a menu');
    assert.ok(shell.includes("id='accountMenuName'"), 'the menu does not name the account');
    assert.ok(shell.includes("id='accountMenuEmail'"), 'the menu does not show the address');
    assert.ok(/accountMenuName[\s\S]{0,120}textContent/.test(auth), 'the name is never filled in');
    assert.ok(/'No email address set'/.test(auth), 'an account without an address leaves a blank line');
});

test('AppearanceOffersSystem', () => {
    const { module, rows } = loadAccountMenu(null);
    const tick = () => rows.filter((r) => r.classList.contains('checked')).map((r) => r.dataset.appearance);

    module.markAppearance();
    assert.deepStrictEqual(tick(), ['system'], 'nothing stored is not System');

    module.chooseAppearance('dark');
    assert.deepStrictEqual(tick(), ['dark'], 'choosing Dark did not move the tick');
    assert.strictEqual(localStorage.getItem('baseport.theme'), 'dark', 'the choice was not remembered');

    module.chooseAppearance('system');
    assert.deepStrictEqual(tick(), ['system'], 'choosing System did not move the tick');
    assert.strictEqual(localStorage.getItem('baseport.theme'), null, 'System left an explicit choice behind');
    assert.strictEqual(document.documentElement.dataset.theme, 'dark', 'System did not apply the system theme');
});

test('SubmenuClosesWithMenu', () => {
    const { dom, module } = loadAccountMenu('light');
    const open = (el) => !el.classList.contains('hidden');

    module.toggleAccountMenu();
    module.toggleAppearance();
    assert.ok(open(dom.byId.accountMenu) && open(dom.byId.appearanceMenu), 'the submenu did not open');
    assert.strictEqual(
        dom.byId.appearanceTrigger.getAttribute('aria-expanded'),
        'true',
        'the trigger does not report its submenu'
    );

    module.closeAccountMenu();
    assert.ok(!open(dom.byId.appearanceMenu), 'the submenu survived its menu');
    assert.strictEqual(
        dom.byId.appearanceTrigger.getAttribute('aria-expanded'),
        'false',
        'the trigger still claims a submenu is open'
    );

    module.toggleAccountMenu();
    assert.ok(open(dom.byId.accountMenu) && !open(dom.byId.appearanceMenu), 'reopening restored a stale submenu');

    module.toggleAppearance();
    module.chooseAppearance('dark');
    assert.ok(!open(dom.byId.accountMenu) && !open(dom.byId.appearanceMenu), 'choosing left the menu open');
});

test('MenuHasKeyboardExit', () => {
    const sidebar = read('js/sidebar.js');
    assert.ok(
        /keydown[\s\S]{0,120}Escape[\s\S]{0,80}closeAccountMenu/.test(sidebar),
        'Escape does not close the account menu'
    );
});

/* uncaught script failures reach the server */

function loadReporter() {
    const dom = install([]);
    const sent = [];
    const listeners = {};
    global.navigator.sendBeacon = (url, blob) => {
        sent.push({ url, body: JSON.parse(blob.parts.join('')) });
        return true;
    };
    global.Blob = function (parts, opts) {
        this.parts = parts;
        this.type = opts && opts.type;
    };
    global.window.addEventListener = (name, fn) => {
        listeners[name] = fn;
    };
    global.window.location = { pathname: '/_/admin/settings/auth', search: '?token=secret' };
    global.location = global.window.location;
    global.document.createElement = (tag) => {
        const node = element(tag);
        node.querySelector = () => element('span');
        return node;
    };

    const quiet = { ...console, error() {} };
    const ui = eval(
        '(function (console) {' + read('ui.js').replace(/if \(typeof window[^\n]*\n/g, '') + '; return ui; })'
    )(quiet);
    return { ui, sent, listeners, dom };
}

test('UncaughtFailureIsReported', () => {
    const { sent, listeners } = loadReporter();
    const reason = new Error('ui.themeChoice is not a function');
    reason.stack =
        'TypeError: ui.themeChoice is not a function\n    at markAppearance (http://host/js/sidebar.js:251:26)';

    listeners.unhandledrejection({ reason });

    assert.strictEqual(sent.length, 1, 'the failure never left the browser');
    assert.strictEqual(sent[0].url, '/api/client-errors', 'the failure went somewhere else');
    assert.ok(/ui\.themeChoice is not a function/.test(sent[0].body.message), 'the message was not sent');
    assert.ok(/sidebar\.js:251/.test(sent[0].body.message), 'the throwing frame was dropped');
});

test('ReportOmitsQuery', () => {
    const { sent, listeners } = loadReporter();
    listeners.unhandledrejection({ reason: new Error('boom') });

    assert.strictEqual(sent[0].body.page, '/_/admin/settings/auth', 'the page is not the path');
    assert.ok(!/token=secret/.test(JSON.stringify(sent[0].body)), 'a query token reached the report');
});

test('RepeatedFailureIsReportedOnce', () => {
    const { sent, listeners } = loadReporter();
    for (let i = 0; i < 5; i++) listeners.unhandledrejection({ reason: new Error('boom') });
    assert.strictEqual(sent.length, 1, 'a throwing loop floods the server');
});

test('ReportUsesBeacon', () => {
    const js = read('ui.js');
    const reporter = js.slice(js.indexOf('function sendError'), js.indexOf('/* theme */'));
    assert.ok(/navigator\.sendBeacon/.test(reporter), 'the report is not fire-and-forget');
    assert.ok(!/fetch\(/.test(reporter), 'the report goes through fetch and can reject');
    assert.ok(/try \{/.test(reporter), 'a beacon that throws takes the handler with it');
});

/* the section subbar */

test('SubbarRowMatchesNavRow', () => {
    const css = read('app.css');
    const row = css.match(/\.side-nav-btn,\s*\.subbar-pill\s*\{([^}]*)\}/)?.[1];
    assert.ok(row, 'the two navigation lists should share their row style');
    assert.match(row, /border:\s*none/);
    assert.match(row, /background:\s*transparent/);
    for (const prop of ['padding', 'border-radius', 'gap']) assert.ok(row.includes(prop + ':'));
});

function loadSidebar() {
    const dom = install(['subbar']);
    global.ui = {
        el: (tag, className, props) => {
            const e = dom.element(tag);
            if (className) e.className = className;
            Object.assign(e, props || {});
            return e;
        },
        icon,
        escape: (s) => String(s == null ? '' : s)
    };
    global.navigate = () => {};
    global.routePath = () => '/';
    global.currentTables = [];
    global.currentTablePublicId = null;
    global.appSession = null;
    global.formsAll = [];
    global.formEditingId = null;
    global.actionsAll = [];
    global.actionSession = null;
    global.savedQueries = [];
    global.currentQueryId = null;
    global.apiGroupName = '';
    global.settingsCurrentPage = 'host';

    const js = read('js/sidebar.js');
    const src = js.slice(js.indexOf('const SECTION_ICONS'), js.indexOf('function refreshSidebar'));
    const module = {};
    eval(
        src +
            `
;module.renderSidebar = renderSidebar;
module.filters = subbarFilters;
module.sections = SIDEBARS;
`
    );
    return { dom, module, subbar: dom.byId.subbar };
}

const pills = (bar) => bar.children.filter((c) => c.classList.contains('subbar-pill'));

test('SectionRootIsSeparatedFromItems', () => {
    const { module, subbar } = loadSidebar();
    global.currentTables = [
        { id: 't1', name: 'Orders' },
        { id: 't2', name: 'Customers' }
    ];

    module.renderSidebar('tables');

    assert.strictEqual(subbar.children[0].className.includes('subbar-pill'), true, 'the root is not rendered first');
    assert.strictEqual(pills(subbar).length, 3, 'the root and both tables should each be a row');

    assert.ok(!subbar.children[1].classList.contains('subbar-pill'), 'the root and its list run together');
});

test('SectionsHaveGroups', () => {
    const { module } = loadSidebar();
    const rooted = Object.entries(module.sections)
        .filter(([, spec]) => (spec.items ? spec.items() : []).some((i) => i.root))
        .filter(([, spec]) => !spec.group)
        .map(([name]) => name);
    assert.deepStrictEqual(rooted, [], `rooted sections with no group: ${rooted.join(', ')}`);
});

test('ShortListHasFilter', () => {
    const { module, subbar } = loadSidebar();
    global.savedQueries = [{ id: 'q1', name: 'Revenue' }];

    module.renderSidebar('sql');

    assert.strictEqual(
        subbar.children.filter((c) => c.classList.contains('subbar-filter')).length,
        1,
        'a short list is left without the box its longer siblings get'
    );
});

test('EmptyFilterDisplaysMessage', () => {
    const { module, subbar } = loadSidebar();
    global.currentTables = [{ id: 't1', name: 'Orders' }];
    module.filters.tables = 'zzz';

    module.renderSidebar('tables');

    assert.strictEqual(pills(subbar).length, 1, 'a non-matching table is still listed');
    assert.ok(
        subbar.children.some((c) => c.classList.contains('subbar-empty')),
        'a filter that matches nothing leaves the list silently empty'
    );
});

test('FilterKeepsCaretPosition', () => {
    const js = read('js/sidebar.js');
    assert.ok(/next\.setSelectionRange/.test(js), 'typing in the filter loses the caret');
});

test('TablesSummaryUsesTablePayload', () => {
    assert.ok(read('js/auth.js').includes('if (me.tables) currentTables = me.tables'));
    const core = read('js/core.js');
    assert.ok(core.includes('updateSummary(currentTables)'));
    const load = core.slice(core.indexOf('async function loadTables'), core.indexOf('function updateSummary'));
    assert.ok(!load.includes('/api/_admin/settings'));
});

test('SectionListOnlyDocksBesideEditors', () => {
    const js = read('js/sidebar.js');
    const source = js.slice(js.indexOf('function dockSectionList'), js.indexOf('function renderBreadcrumb'));
    const dock = eval(source + '\ndockSectionList');
    for (const section of ['tables', 'forms', 'actions']) {
        assert.strictEqual(dock({ section }, true), false);
        assert.strictEqual(dock({ section, id: 'example' }, true), true);
        assert.strictEqual(dock({ section, id: 'example' }, false), false);
    }
    assert.strictEqual(dock({ section: 'sql' }, true), true);
    assert.strictEqual(dock({ section: 'api' }, true), true);
    assert.strictEqual(dock({ section: 'settings', id: 'host' }, false), false);
});

test('CollapsedRailKeepsItemNames', () => {
    const css = read('app.css');
    assert.ok(!/sidebar-collapsed\s+\.nav-label/.test(css));
    assert.ok(/sidebar-collapsed \.side-nav \.nav-label/.test(css));
});

test('MobileDrawerShowsOneListAtATime', () => {
    const { byId } = install(['sidebar', 'subbar', 'navDrawer', 'drawerTitle', 'drawerSwitch']);
    const { sidebar, subbar, navDrawer, drawerSwitch } = byId;
    subbar.setAttribute('aria-label', 'Tables');
    subbar.childElementCount = 3;
    navDrawer.contains = (node) => navDrawer.children.includes(node);
    navDrawer.showModal = () => {
        navDrawer.open = true;
    };
    const js = read('js/sidebar.js');
    const drawer = js.slice(js.indexOf('function openNavDrawer'), js.indexOf('function closeNavDrawer'));
    const isNarrowViewport = () => true;
    const updateSidebarToggle = () => {};
    const nav = eval(drawer + '\n({ openNavDrawer, switchNavDrawer })');
    nav.openNavDrawer(false);
    assert.ok(navDrawer.open && !sidebar.hidden && subbar.hidden);
    assert.strictEqual(drawerSwitch.textContent, 'Browse tables');
    nav.switchNavDrawer();
    assert.ok(sidebar.hidden && !subbar.hidden);
    nav.switchNavDrawer();
    assert.ok(!sidebar.hidden && subbar.hidden);
    assert.strictEqual(navDrawer.children.length, 2);
});

test('SettingsRowHasNoBorder', () => {
    const css = read('app.css');
    assert.ok(/\.setting-row \+ \.field \{[^}]*margin-top/.test(css), 'a field after a settings row has no top margin');

    const sheet = read('js/tables.js');
    assert.ok(
        /body\.append\(exposed, apiName, docsEnabled, displayName/.test(sheet),
        'the endpoint sheet no longer appends fields as siblings of its settings rows'
    );
});

test('ImportSheetStoresRows', () => {
    const src = read('js/import.js');
    assert.ok(!/parentElement/.test(src), 'the import sheet reaches a row through an input again');
    assert.ok(/importEls = \{/.test(src), 'the sheet no longer keeps references to its own rows');
    assert.ok(!/getElementById\('imp/.test(src), 'the sheet is re-querying its own elements by id');
});

test('RuntimeIdWhitelistExcludesMarkupIds', () => {
    const html = readHtml();
    const runtime = ['toasts', 'sheetOverlay', 'pwCurrent', 'pwNew', 'fieldEditError', 'bootstrap', 'fieldType'];
    const present = new Set([...html.matchAll(/id=['"]([\w-]+)['"]/g)].map((m) => m[1]));
    const clashes = runtime.filter((id) => present.has(id));
    assert.deepStrictEqual(clashes, [], `whitelisted as runtime but rendered in markup: ${clashes.join(', ')}`);
});

test('IdsAreUnique', () => {
    const ids = [...readHtml().matchAll(/id=['"]([\w-]+)['"]/g)].map((m) => m[1]);
    const seen = new Set();
    const dupes = [...new Set(ids.filter((id) => !seen.add(id)))];
    assert.deepStrictEqual(dupes, [], `id used more than once: ${dupes.join(', ')}`);
});

test('DirtyFlagsTrackUnsavedChanges', () => {
    const core = read('js/core.js');
    const fn = core.slice(core.indexOf('function hasUnsavedChanges'), core.indexOf('async function navigate'));
    assert.ok(!/getElementById/.test(fn), 'hasUnsavedChanges reads an element again');
    assert.ok(/tableDirty \|\| fieldsDirty/.test(fn), 'the dirty flags are no longer what it checks');

    const tables = read('js/tables.js');
    const open = tables.slice(tables.indexOf('function selectTable'), tables.indexOf('function applyProxySettings'));
    assert.ok(/tableDirty = false/.test(open), 'opening a table no longer clears the dirty flag');
});

test('ComputedTypeDisablesFields', () => {
    const src = read('js/tables.js');
    assert.ok(/function syncComputedGuards/.test(src), 'the editor no longer mirrors the computed guard');
    assert.ok(/syncComputedGuards\(t\)/.test(src), 'the guard never runs when the type changes');
    const fn = src.slice(src.indexOf('function syncComputedGuards'), src.indexOf('function setFieldTypes'));
    assert.ok(/feRequired/.test(fn) && /feIdentifier/.test(fn), 'both refused switches are not covered');
    assert.ok(/el\.checked = false/.test(fn), 'a ticked switch survives the change to a computed type');
});

test('FormSectionsOpenForStoredValues', () => {
    const { dom, module } = loadFormsModule();
    module.applyKindConfig({ hourlyLimit: 5, sortDir: 'asc' });
    assert.equal(dom.byId.formLimits.open, true);
    assert.equal(dom.byId.listMore.open, true);
    assert.ok(!dom.byId.formStructure.open && !dom.byId.listButtons.open, 'an unused section opened');
});

test('ValidationRuleAcceptsItsOwnField', () => {
    const src = read('js/tables.js');
    const save = src.slice(src.indexOf('    if (newValidationExpr) {'), src.indexOf('const newPattern ='));
    assert.ok(/fieldDraft\.map\(\(x\) => \(x === draft \? newName : x\.name\)\)/.test(save));
});

test('IdentifierSelectsRequired', () => {
    const src = read('js/tables.js');
    const editor = src.slice(src.indexOf('const identifierRow ='), src.indexOf("fieldInputRow('Read rule'"));
    assert.ok(/required\.checked = true/.test(editor), 'ticking Identifier no longer ticks Required');

    const body = src.slice(
        src.indexOf('async function validateFieldEditor'),
        src.indexOf("fetch('/api/_admin/validate-field'")
    );
    assert.ok(/isUnique: document\.getElementById\('feUnique'\)/.test(body), 'Validate never sends isUnique');
    assert.ok(
        /isIdentifier: document\.getElementById\('feIdentifier'\)/.test(body),
        'Validate never sends isIdentifier'
    );
});

test('OpenApiSwitchRequiresExposure', () => {
    const tables = read('js/tables.js');
    const sheet = tables.slice(tables.indexOf("'sheetApiDocsEnabled'"), tables.indexOf('const displayName'));
    assert.ok(!/Hides endpoint/.test(sheet), 'the help text still describes the off state as the action');
    assert.ok(
        /docsEnabled\.ctrl\.disabled = !exposed\.ctrl\.checked/.test(tables),
        'the sheet no longer greys the docs switch'
    );

    const settings = read('js/settings.js');
    assert.ok(
        /docsToggle\.querySelector\('input'\)\.disabled = !t\.apiEnabled/.test(settings),
        'the settings list no longer greys the docs switch'
    );
    assert.ok(
        /await loadApiTables\(\);\s*\n\s*await loadTables\(\);/.test(settings),
        'flipping the API switch never repaints the docs switch'
    );
});

test('ReferencePreselectsScheme', () => {
    const spec = readSource('Api', 'Support', 'OpenApiSpec.cs');
    const match = spec.match(/ApiTokenScheme\s*=\s*"([^"]+)"/);
    assert.ok(match, 'OpenApiSpec no longer defines ApiTokenScheme');

    const docs = read('js/docs-config.js');
    assert.ok(docs.includes(`preferredSecurityScheme: '${match[1]}'`), `docs.html does not preselect '${match[1]}'`);
});

test('ComputedTypesAreReadFromPayload', () => {
    const src = read('js/tables.js');
    assert.ok(
        /if \(t\.computed\) COMPUTED_TYPES\.push\(t\.name\)/.test(src),
        'the console no longer reads computed from the payload'
    );
    assert.ok(
        !/\['calculated', ?'derived', ?'systemid'\]/.test(src),
        'the console keeps its own list of computed types'
    );

    const console_ = readSource('Api', 'Endpoints', 'ConsoleEndpoints.cs');
    assert.ok(
        /fieldTypes = FieldTypes\.All\.Select[^\n]*t\.Computed/.test(console_),
        'the bootstrap payload no longer carries Computed'
    );
});

test('TableRenameUpdatesDisplay', () => {
    const html = readHtml();
    const tables = read('js/tables.js');
    const records = read('js/records.js');
    assert.ok(/id='tableName'/.test(html), 'the table name is not editable');
    assert.ok(/data-input='markTableDirty'/.test(html), 'renaming does not arm the save button');
    assert.ok(/name: document\.getElementById\('tableName'\)/.test(tables), 'the rename is never sent');
    assert.ok(
        /applyProxySettings\(table\);\s*renderBreadcrumb/.test(records),
        'a saved rename never repaints the heading'
    );
});

test('BreadcrumbNamesAreText', () => {
    const sidebar = read('js/sidebar.js');
    const crumb = sidebar.slice(sidebar.indexOf('function renderBreadcrumb'), sidebar.indexOf('function crumbName'));
    assert.match(crumb, /'h1', 'crumb', \{ textContent: name \|\| label \}/);
    assert.match(crumb, /'page-sub', \{ textContent: hint/);
    assert.deepStrictEqual(
        crumb.match(/innerHTML: [^,}]+/g).filter((sink) => !/SECTION_ICONS|ui\.icon/.test(sink)),
        [],
        'the top bar interprets a name as markup'
    );
});

test('LogsHeaderHasTheSharedSort', () => {
    const settings = read('js/settings.js');
    assert.match(settings, /initSortableHeaders\('logsHead', 'logs', 'createdAt', [^;]*'desc'\)/);
    assert.ok(!/th-sort|sortLogs/.test(readAll() + readHtml()), 'the logs header has its own sort control again');
});

test('PagerUsesTheCountItWasGiven', () => {
    install(['p']);
    const pages = [];
    const real = eval(read('ui.js').replace(/if \(typeof window[^\n]*\n/g, '') + '; ui');
    const host = global.document.createElement('div');
    const opts = { page: 2, pageSize: 25, total: 60, onPage: (n) => pages.push(n), onPageSize: () => {} };
    real.pager(host, opts);
    const steps = () => host.children.filter((c) => (c.className || '').includes('pager-btn'));
    assert.deepStrictEqual(
        steps().map((b) => !!b.disabled),
        [false, false, false, false]
    );
    steps().forEach((b) => b.onclick());
    assert.deepStrictEqual(pages, [1, 1, 3, 3]);

    real.pager(host, { ...opts, hasMore: true, countExact: false });
    assert.deepStrictEqual(
        steps().map((b) => !!b.disabled),
        [false, false, false, true],
        'a counted floor has a last page'
    );

    real.pager(host, { ...opts, total: 0 });
    assert.strictEqual(host.children.length, 0);
});

test('EveryIconIsInTheStylesheet', () => {
    const css = read('icons.css');
    const server = ['Api/Endpoints/FragmentEndpoints.cs', 'Api/Support/Html.cs']
        .map((f) => readSource(...f.split('/')))
        .join('');
    const pages = ['auth/login.html', 'auth/register.html', 'auth/profile.html'].map(read).join('');
    const source = readAll() + readHtml() + pages + read('js/sso.js') + server;
    const used = [
        ...[...source.matchAll(/\bph-([a-z]+(?:-[a-z]+)*)/g)].map((m) => m[1]),
        ...[...source.matchAll(/\bicon\('([a-z-]+)'\)/g)].map((m) => m[1]),
        ...[...server.matchAll(/IconButton\("([a-z-]+)"/g)].map((m) => m[1]),
        ...[...server.matchAll(/Html\.Object\("([a-z-]+)"/g)].map((m) => m[1])
    ];
    assert.deepStrictEqual(
        [...new Set(used)].filter((n) => !css.includes(`.ph-${n} {`)),
        [],
        'an icon renders as a solid box'
    );
});

test('ImportPostsFile', () => {
    const src = read('js/import.js');
    assert.ok(/new FormData\(\)/.test(src), 'the file is not posted as form data');
    assert.ok(!/Content-Type/.test(src), 'a hand-set content type would drop the multipart boundary');
});

test('PreviewAndCreateShareRoute', () => {
    const src = read('js/import.js');
    const posts = [...src.matchAll(/fetch\('\/api\/_admin\/tables\/import'/g)];
    assert.strictEqual(posts.length, 2, 'preview and create no longer post the same route');
    assert.ok(/preview: 'true'/.test(src), 'the preview call no longer asks for a preview');
    assert.ok(/importForm\(\{\s*name,/.test(src), 'the create call no longer re-sends the file');
});

test('ImportResultsUseUiHandle', () => {
    const src = read('js/import.js');
    assert.ok(!/res\.ok/.test(src), 'a fetch result is read by hand instead of through ui.handle');
    const fetches = (src.match(/await fetch\(/g) || []).length;
    const handled = (src.match(/await ui\.handle\(/g) || []).length;
    assert.strictEqual(fetches, handled, 'a fetch in the import flow is not handled');
});

test('ImportActionsAreImplemented', () => {
    const src = readAll();
    assert.ok(!/coming soon/i.test(src), 'the "coming soon" import stub is still shipping');
    assert.ok(/function openImportDefinition/.test(read('js/import.js')), 'the definition import is not defined');
    assert.ok(/function openImportRecords/.test(read('js/import.js')), 'the record import is not defined');
});

test('DropdownCaretMatchesMenuState', () => {
    const html = readHtml();
    const css = read('app.css');
    const triggers = (html.match(/data-click='toggleDropdown' data-args='\["\$event", "\$el"\]'/g) || []).length;
    const carets = (html.match(/class='[^']*\bdropdown-caret'/g) || []).length;
    assert.ok(triggers > 0, 'no dropdown triggers left to check');
    assert.strictEqual(carets, triggers, 'a dropdown trigger is missing its caret');
    assert.ok(
        /\.dropdown:has\(\.dropdown-menu:not\(\.hidden\)\) \.dropdown-caret/.test(css),
        'the caret never rotates'
    );
    assert.ok(!/dropdown-caret/.test(read('js/tables.js')), 'a handler took over rotating the caret');
});

test('NewRecordDropdownIsDefined', () => {
    const html = readHtml();
    assert.ok(/id='newRecordMenu'/.test(html), 'the record dropdown is gone');
    assert.ok(
        /id='newRecordMenu'[\s\S]*data-click='openNewRecordModal'/.test(html),
        'creating a record by hand is no longer offered'
    );
    assert.ok(/id='newRecordMenu'[\s\S]*data-click='openImportRecords'/.test(html), 'importing records is not offered');
});

/* httpRequest action step */
// runs embed.js functions by name
function embedFunctions(...names) {
    const src = read('embed.js');
    const bodies = names.map((name) => {
        const start = src.indexOf(`function ${name}(`);
        assert.ok(start >= 0, `embed.js no longer defines ${name}`);
        let depth = 0;
        for (let i = src.indexOf('{', start); i < src.length; i++) {
            if (src[i] === '{') depth++;
            if (src[i] === '}' && --depth === 0) return src.slice(start, i + 1);
        }
        throw new Error(`unbalanced braces in ${name}`);
    });
    return new Function(
        `const displayValue = (v) => String(v); ${bodies.join('\n')} return { ${names.join(', ')} };`
    )();
}

function flowModule() {
    install([]);
    return new Function(
        `${read('js/flow.js')}; return { flowScope, flowLists, flowCondition, quoteText, readText, flowRef };`
    )();
}

test('FlowOffersOnlyEarlierResults', () => {
    const flow = flowModule();
    global.currentTables = [
        { id: 't1', name: 'Orders', fields: [{ name: 'Total' }, { name: 'Pin', dataType: 'password' }] }
    ];
    const doc = {
        trigger: { type: 'onCreate' },
        steps: [
            { id: 'a', type: 'query', table: 't1' },
            {
                id: 'b',
                type: 'branch',
                branches: [{ id: 'p', when: '', steps: [{ id: 'inner', type: 'create' }] }],
                otherwise: [{ id: 'other', type: 'wait' }]
            },
            { id: 'each', type: 'forEach', source: 'a', steps: [{ id: 'body', type: 'wait' }] },
            { id: 'late', type: 'compute' }
        ]
    };
    const refs = (id) => flow.flowScope(doc, currentTables[0], id).map(([ref]) => ref);

    assert.deepEqual(refs('a'), ['data.Total', 'event.recordId']);
    assert.ok(!refs('other').includes('steps.inner.id'), 'a result of another path is offered');
    assert.ok(refs('body').includes('item.Total'));
    assert.ok(refs('late').includes('steps.each.count') && !refs('late').includes('item.Total'));
    assert.deepEqual(
        flow.flowLists(doc, 'each').map((s) => s.id),
        ['a']
    );
});

test('ReviewResultsReachLaterSteps', () => {
    const flow = flowModule();
    global.currentTables = [{ id: 't1', name: 'Orders', fields: [] }];
    const doc = {
        trigger: { type: 'onCreate' },
        steps: [
            { id: 'ask', type: 'review' },
            { id: 'next', type: 'compute' }
        ]
    };

    const refs = flow.flowScope(doc, currentTables[0], 'next').map(([ref]) => ref);

    for (const name of ['outcome', 'reason', 'reviewer']) assert.ok(refs.includes('steps.ask.' + name), name);
});

test('PortalDecisionKeepsKeyOnRetry', async () => {
    const reason = { value: 'Too high', setAttribute() {}, removeAttribute() {}, focus() {} };
    const status = { textContent: '' };
    let submit;
    const form = {
        dataset: { review: 'r', tag: '"t"' },
        querySelector: (s) => (s === 'textarea' ? reason : status),
        querySelectorAll: () => [],
        addEventListener: (_, f) => (submit = f)
    };
    const page = { querySelector: (s) => (s === 'form[data-review]' ? form : null), querySelectorAll: () => [] };
    const sent = [];
    const send = async (_, options) => {
        sent.push(options);
        throw new Error('offline');
    };
    new Function('document', 'fetch', 'location', 'addEventListener', read('js/portal.js'))(page, send, {}, () => {});
    const press = (value) => submit({ preventDefault() {}, submitter: { value } });

    await press('rejected');
    await press('rejected');
    reason.value = ' ';
    await press('returned');

    assert.equal(sent.length, 2);
    assert.match(sent[0].headers['Idempotency-Key'], /^[0-9a-f]{32}$/);
    assert.equal(sent[0].headers['Idempotency-Key'], sent[1].headers['Idempotency-Key']);
    assert.equal(sent[0].headers['If-Match'], '"t"');
    assert.equal(status.textContent, 'Enter a reason.');
});

test('FlowValuesRoundTrip', () => {
    const flow = flowModule();
    for (const text of ['', "it's", 'a\\b', 'x" y', '007']) assert.equal(flow.readText(flow.quoteText(text)), text);
    assert.equal(flow.readText("'a' + 'b'"), null);
    assert.equal(flow.flowRef(['data', 'Unit price']), 'data["Unit price"]');
    assert.deepEqual(flow.flowCondition('data["Unit price"] >= 5000'), ['data["Unit price"]', '>=', '5000']);
    assert.deepEqual(flow.flowCondition("item.sku !== ''"), ['item.sku', '!==', "''"]);
    assert.equal(flow.flowCondition('data.A > 1 && data.B > 2'), null);
});

test('MultiselectCannotInject', () => {
    const { renderCell } = embedFunctions('renderCell', 'escapeDeep', 'escapeHtml');
    const out = renderCell("'<td>' + data.tags + '</td>'", {
        tags: ['ok', '<a href=https://evil.example style=position:fixed>win</a>']
    });

    assert.ok(!out.includes('<a '), `array item reached the markup raw: ${out}`);
    assert.ok(out.includes('ok'), 'the harmless item was lost');
});

test('JsonValueIsEscaped', () => {
    const { renderCell } = embedFunctions('renderCell', 'escapeDeep', 'escapeHtml');
    const out = renderCell("'<b>' + data.meta.note + '</b>'", { meta: { note: '<img src=x onerror=alert(1)>' } });

    assert.ok(!out.includes('<img'), `object property reached the markup raw: ${out}`);
});

test('SafeHtmlStripsStyle', () => {
    const src = read('embed.js');
    const body = src.slice(src.indexOf('function setSafeHtml('), src.indexOf('function safeEval('));
    assert.ok(/name === 'style'/.test(body), 'setSafeHtml keeps style attributes');
});

test('BackClosesInnermostDialog', () => {
    const src = read('embed.js');
    const body = src.slice(src.indexOf('const sheets = [];'), src.indexOf('    function mountBaseportForm('));
    const window = new EventTarget();
    let entries = 0;
    window.location = { href: '/portal' };
    window.history = {
        pushState: () => entries++,
        back() {
            entries--;
            window.dispatchEvent(new Event('popstate'));
        }
    };
    const document = {
        createElement: () =>
            Object.assign(new EventTarget(), {
                open: true,
                setAttribute() {},
                append() {},
                remove() {},
                close() {
                    this.open = false;
                    this.dispatchEvent(new Event('close'));
                }
            })
    };
    const openSheet = new Function('window', 'document', `${body} return openSheet;`)(window, document);
    const host = { append() {} };
    const outer = openSheet('Feedback', host, true).dialog;
    const inner = openSheet('Asset', host, true).dialog;

    window.history.back();
    assert.deepStrictEqual([inner.open, outer.open, entries], [false, true, 1]);

    outer.close();
    assert.equal(entries, 0);
});

test('SidebarNameKeepsTheSpaceAtItsSplit', () => {
    const css = read('app.css');
    for (const part of ['head', 'tail'])
        assert.match(
            css,
            new RegExp(`\\.nav-label-${part} \\{[^}]*white-space: pre;`),
            `the ${part} drops an outer space`
        );
});

test('RecordLabelSkipsMaskedValue', () => {
    const js = read('js/records.js');
    const from = js.indexOf('function recordLabel');
    const label = new Function(`${js.slice(from, js.indexOf('const IDENTIFIER_ICON'))} return recordLabel;`)();
    assert.strictEqual(label({ data: { Address: { masked: true }, Name: 'Ann' } }), 'Ann');
});

test('ApiSidebarListsTablesBeforeBuiltInGroups', () => {
    const js = read('js/sidebar.js');
    const from = js.indexOf('    api: {', js.indexOf('const SIDEBARS'));
    const spec = js.slice(js.indexOf('items:', from), js.indexOf('    settings: {', from)).replace(/\},\s*$/, '');
    const items = new Function(
        'apiGroups',
        `const SECTION_ICONS = {}, OBJECT_ICONS = {}, apiGroupName = '';
        const withRoot = (section, mapped) => mapped.sort((a, b) => a.label.localeCompare(b.label));
        return ({ ${spec} }).items();`
    )([
        { name: 'visits', title: 'Visits' },
        { name: 'people', title: 'People' },
        { name: 'api:auth', title: 'Authentication' },
        { name: 'api:transactions', title: 'Transactions' }
    ]);
    assert.deepStrictEqual(
        items.map((i) => i.label),
        ['People', 'Visits', 'Authentication', 'Transactions']
    );
});

test('DraftIssueWrapsOnPhone', () => {
    assert.ok(read('js/form-releases.js').includes("ui.el('div', 'draft-issues')"), 'the issue list lost its class');
    assert.match(read('app.css'), /\.draft-issues \.btn,[^}]*white-space: normal;/, 'a long issue is cut off');
});

test('SchemaFitsCanvasOnLoad', () => {
    const js = read('js/schema.js');
    const fit = js.slice(js.indexOf('function fitSchema'), js.indexOf('function positionSchemaNodes'));
    const run = (nodes) =>
        new Function(
            'document',
            'schemaNodes',
            `const SCHEMA_ZOOM_MIN = 0.1; let schemaZoomLevel, schemaPan; const applySchemaTransform = () => {};
            ${fit} fitSchema(); return { zoom: schemaZoomLevel, ...schemaPan };`
        )({ getElementById: () => ({ clientWidth: 1096, clientHeight: 596 }) }, nodes);

    assert.deepStrictEqual(run({ a: { x: 0, y: 0, w: 240, h: 100 } }), { zoom: 1, x: 428, y: 248 });
    assert.deepStrictEqual(run({ a: { x: 1760, y: 0, w: 240, h: 1000 } }), { zoom: 0.5, x: 48, y: 48 });
    const load = js.slice(js.indexOf('async function loadSchema'), js.indexOf('// referencing tables left of'));
    assert.ok(load.includes('fitSchema()'), 'the first visit opens at 100% again');
    const reset = js.slice(js.indexOf('function resetSchemaLayout'), js.indexOf('function exportSchemaWebp'));
    assert.ok(reset.includes('fitSchema()'), 'a reset no longer fits the screen');
    assert.ok(read('admin/views/schema.html').includes("data-click='resetSchemaLayout'"), 'the reset button is gone');
});

test('SensitiveSwitchIsSaved', () => {
    const tables = read('js/tables.js');
    const payload = tables.slice(
        tables.indexOf('function fieldPayload'),
        tables.indexOf('async function commitFields')
    );
    assert.ok(read('js/core.js').includes('isSensitive: !!f.isSensitive'), 'the draft drops the stored flag');
    assert.ok(payload.includes('isSensitive: f.isSensitive'), 'the save leaves the flag out');
});

let stray = 0;
process.on('unhandledRejection', (reason) => {
    console.log(`  FAIL unhandled rejection outside a test\n       ${(reason && reason.message) || reason}`);
    stray++;
});

(async () => {
    for (const [name, fn] of queue) {
        try {
            await fn();
            console.log(`  ok   ${name}`);
            passed++;
        } catch (e) {
            console.log(`  FAIL ${name}\n       ${e.message}`);
            failed++;
        }
    }
    await new Promise((resolve) => setImmediate(resolve));
    failed += stray;
    console.log(`\n${passed} passed, ${failed} failed`);
    process.exit(failed ? 1 : 0);
})();

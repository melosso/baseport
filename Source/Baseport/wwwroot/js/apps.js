let appsAll = [];
let appSession = null; // { id, tag, editor, doc, saved, screen, block, settings, sources, schemas, busy }

const APP_OPERATIONS = { submit: 'Create', view: 'View a record', update: 'Edit', list: 'List records' };
const APP_BLOCKS = { heading: 'Heading', text: 'Text', button: 'Button', form: 'Form or list' };

async function loadApps() {
    const apps = await ui.send('/api/_admin/apps', { failure: 'Could not load apps.' });
    if (!apps) return;
    appsAll = apps;
    await renderAppsList();
    refreshSidebar('apps');
}

async function renderAppsList() {
    const sort = sortState('apps', 'title');
    initSortableHeaders('appsHead', 'apps', 'title', renderAppsList);
    await ui.fragment(
        'appsRows',
        `/api/_admin/fragments/apps?${new URLSearchParams({ sort: sort.key, order: sort.dir })}`
    );
    document.getElementById('appsEmpty').classList.toggle('hidden', appsAll.length > 0);
}

async function newApp() {
    if (!currentTables.length) await loadTables();
    const tables = currentTables.filter((t) => !t.isProxy);
    const title = ui.field('Title', { placeholder: 'e.g. Purchase requests' });
    const table = ui.field('Start from', {
        type: 'select',
        options: [['', 'An empty screen'], ...tables.map((t) => [t.id, t.name])],
        help: 'A table adds screens to list, create and edit its records.'
    });
    const owner = ui.field('Owner field', {
        type: 'select',
        help: 'Stores who created a record. People see and edit only their own records.'
    });
    const owners = () => {
        const fields = tables.find((t) => t.id === table.ctrl.value)?.fields || [];
        ui.fillOptions(
            owner.ctrl,
            [
                ['', 'None: everyone lists all records'],
                ...fields.filter((f) => f.dataType === 'text').map((f) => [f.name, f.label || f.name])
            ],
            fields.find((f) => /^(owner|requester|createdby|created_by)$/i.test(f.name))?.name || ''
        );
        owner.hidden = !table.ctrl.value;
    };
    table.ctrl.onchange = owners;
    owners();
    const body = ui.el('div');
    body.append(title, table, owner);
    const create = ui.button('Create', () =>
        ui.busy(create, async () => {
            const app = await ui.send('/api/_admin/apps', {
                method: 'POST',
                body: {
                    title: title.ctrl.value,
                    tableId: table.ctrl.value || null,
                    ownerField: (table.ctrl.value && owner.ctrl.value) || null
                },
                failure: 'Could not create the app.'
            });
            if (!app) return;
            ui.closeSheet();
            appsAll = [];
            formsAll = [];
            await navigate(`/apps/${app.id}`);
        })
    );
    ui.sheet('New app', body, create);
}

function closeAppEditor() {
    appSession = null;
}

function appChanged() {
    return !!appSession?.doc && JSON.stringify(appSession.doc) !== appSession.saved;
}

window.addEventListener('beforeunload', (event) => {
    if (!appChanged()) return;
    event.preventDefault();
    event.returnValue = true;
});

function openAppDocument(session, editor, tag) {
    session.tag = tag;
    session.editor = editor;
    session.doc = structuredClone(editor.document);
    session.saved = JSON.stringify(editor.document);
    if (!session.doc.screens.some((s) => s.id === session.screen)) session.screen = session.doc.screens[0]?.id;
    if (!appBlock()) session.block = null;
}

async function editApp(id) {
    const session = (appSession = { id, schemas: new Map() });
    if (!formsAll.length) await loadForms();
    await loadActions();
    if (session !== appSession) return;
    const [res, sources] = await Promise.all([
        fetch(`/api/_admin/apps/${encodeURIComponent(id)}`),
        ui.send('/api/_admin/apps/sources', { failure: 'Could not load forms.' })
    ]);
    const editor = await ui.handle(res, { failure: 'Could not open this app.' });
    if (session !== appSession) return;
    if (!editor || !sources) {
        appSession = null;
        return navigate('/apps', { replace: true });
    }
    session.sources = sources.rows;
    openAppDocument(session, editor, res.headers.get('ETag'));
    renderApp();
}

async function changeApp(path, method, success, body) {
    const session = appSession;
    if (!session || session.busy) return null;
    session.busy = true;
    renderAppState();
    try {
        const res = await fetch(`/api/_admin/apps/${session.id}${path}`, {
            method,
            body: body && JSON.stringify(body),
            headers: { 'If-Match': session.tag, ...(body ? { 'Content-Type': 'application/json' } : {}) }
        });
        const data = await ui.handle(res, { success, failure: 'Could not change the app.' });
        if (!data || session !== appSession) return null;
        if (data.document) {
            openAppDocument(session, data, res.headers.get('ETag'));
            const listed = appsAll.find((a) => a.id === session.id);
            if (listed) listed.title = data.title;
            refreshSidebar('apps');
            renderBreadcrumb(parseRoute());
        }
        return data;
    } catch {
        ui.toast('Could not reach the server. Check your connection and retry.', 'error');
        return null;
    } finally {
        session.busy = false;
        if (session === appSession && session.doc) renderApp();
    }
}

function saveApp() {
    return changeApp('/draft', 'PUT', 'App saved.', appSession.doc);
}

async function discardApp() {
    const session = appSession;
    const discard = await ui.confirm({
        title: 'Discard changes?',
        message: 'This returns to the last saved draft.',
        confirmLabel: 'Discard',
        danger: true
    });
    if (!discard || session !== appSession) return;
    openAppDocument(session, session.editor, session.tag);
    renderApp();
}

async function publishApp() {
    const session = appSession;
    if (appChanged() && !(await changeApp('/draft', 'PUT', null, session.doc))) return;
    if (session !== appSession) return;
    const issue = session.editor.issues[0];
    if (issue) {
        if (issue.screenId) session.screen = issue.screenId;
        session.block = issue.blockId || null;
        session.settings = false;
        renderApp();
        return ui.toast(issue.message, 'error');
    }
    const publish = await ui.confirm({
        title: 'Publish app?',
        message: session.editor.liveVersion
            ? 'Members get the new version when they open or reload a screen.'
            : 'Members can open the app right away. Add them under Members.',
        confirmLabel: 'Publish'
    });
    if (publish && session === appSession) await changeApp('/publish', 'POST', 'App published.');
}

function appMore(event) {
    const { editor, doc } = appSession;
    const live = editor.liveVersion;
    const outdated = appPlacements(doc).filter((b) => newerSource(b));
    ui.menu(event, [
        ['App settings', () => selectApp({ settings: true, block: null })],
        ['Open app', live && (() => window.open(`/portal/${appSession.id}`, '_blank', 'noopener'))],
        ['Copy link', live && (() => ui.copyValue(`${location.origin}/portal/${appSession.id}`))],
        ['Use latest form versions', outdated.length && (() => upgradeApp(outdated))],
        ['History', () => appHistory()],
        ['Withdraw', live && withdrawApp],
        ['Delete', deleteApp]
    ]);
}

function upgradeApp(blocks) {
    for (const block of blocks) block.release = newerSource(block).releaseId;
    renderApp();
}

async function withdrawApp() {
    const session = appSession;
    const withdraw = await ui.confirm({
        title: 'Withdraw app?',
        message: 'Members lose access immediately. The draft, members, history and records stay available.',
        confirmLabel: 'Withdraw',
        danger: true
    });
    // The response replaces the open draft, so unsaved edits are stored first.
    if (!withdraw || session !== appSession) return;
    if (appChanged() && !(await changeApp('/draft', 'PUT', null, session.doc))) return;
    await changeApp('/unpublish', 'POST', 'App withdrawn.');
}

async function deleteApp() {
    const session = appSession;
    const remove = await ui.confirm({
        title: 'Delete app?',
        message: 'This deletes the app, its history and its member list. Forms and records stay available.',
        confirmLabel: 'Delete',
        danger: true
    });
    if (!remove || session !== appSession || !(await changeApp('?confirm=true', 'DELETE', 'App deleted.'))) return;
    closeAppEditor();
    appsAll = [];
    await navigate('/apps');
}

async function appHistory(page = 1) {
    const session = appSession;
    const history = await ui.send(`/api/_admin/apps/${session.id}/releases?page=${page}`, {
        failure: 'Could not load history.'
    });
    if (!history || session !== appSession) return;
    const body = ui.el('div');
    if (!history.rows.length) body.append(ui.el('p', 'muted', { textContent: 'Not published yet.' }));
    for (const row of history.rows) {
        const live = row.version === session.editor.liveVersion;
        formProperty(
            body,
            `Version ${row.version}${live ? ' · Live' : ''}`,
            [ui.when(row.publishedAt), row.publisher].filter(Boolean).join(' · ')
        );
        body.lastElementChild.append(ui.button('Restore to draft', () => restoreApp(row), { variant: 'btn-outline' }));
    }
    const pages = ui.el('div', 'row');
    if (page > 1) pages.append(ui.button('Newer', () => appHistory(page - 1), { variant: 'btn-outline' }));
    if (page * history.pageSize < history.total)
        pages.append(ui.button('Older', () => appHistory(page + 1), { variant: 'btn-outline' }));
    ui.sheet('History', body, pages);
}

async function restoreApp(row) {
    const session = appSession;
    const restore = await ui.confirm({
        title: 'Replace draft?',
        message: `Replace the draft and any unsaved edits with version ${row.version}? The live app stays unchanged.`,
        confirmLabel: 'Replace draft',
        danger: true
    });
    if (!restore || session !== appSession) return;
    if (await changeApp(`/releases/${row.id}/restore`, 'POST', 'Version restored to draft.')) ui.closeSheet();
}

/* members */

async function appMembers(page = 1) {
    const session = appSession;
    if (typeof page !== 'number') page = 1;
    const members = await ui.send(`/api/_admin/apps/${session.id}/members?page=${page}`, {
        failure: 'Could not load members.'
    });
    if (!members || session !== appSession) return;
    const screens = session.editor.document.screens;
    const body = ui.el('div');
    body.append(ui.el('p', 'muted', { textContent: 'Changes to members apply immediately.' }));
    for (const member of members.rows) {
        const open = screens.filter((s) => member.screens.includes(s.id));
        const access = open.length === screens.length ? 'All screens' : open.map((s) => s.title).join(', ');
        formProperty(
            body,
            member.username,
            [access || 'No screens', member.isDisabled && 'Account disabled'].filter(Boolean).join(' · ')
        );
        body.lastElementChild.append(ui.button('Edit', () => editAppMember(member, page), { variant: 'btn-outline' }));
    }
    const actions = ui.el('div', 'row');
    if (page > 1) actions.append(ui.button('Previous', () => appMembers(page - 1), { variant: 'btn-outline' }));
    if (page * members.pageSize < members.total)
        actions.append(ui.button('Next', () => appMembers(page + 1), { variant: 'btn-outline' }));
    actions.append(ui.button('Add member', () => editAppMember(null, page)));
    ui.sheet('Members', body, actions);
}

async function editAppMember(member, page) {
    const session = appSession;
    const screens = session.editor.document.screens;
    const body = ui.el('div');
    let account = null;
    if (!member) {
        const accounts = await ui.send('/api/_admin/accounts', { failure: 'Could not load accounts.' });
        if (!accounts || session !== appSession) return;
        const choices = accounts.filter((a) => !a.isAnonymous && !a.isDisabled);
        account = ui.combobox('Account', {
            placeholder: 'Search by name or email',
            browseAll: true,
            fetchOptions: (q) =>
                choices
                    .filter((a) => `${a.username} ${a.email || ''}`.toLowerCase().includes(q.toLowerCase()))
                    .slice(0, 50)
                    .map((a) => ({ id: a.id, label: a.username }))
        });
        body.append(account);
    }
    const boxes = screens.map((screen) => {
        const box = ui.field(screen.title, {
            type: 'checkbox',
            value: !member || member.screens.includes(screen.id)
        });
        box.ctrl.value = screen.id;
        body.append(box);
        return box.ctrl;
    });
    const url = (id) => `/api/_admin/apps/${session.id}/members/${id}`;
    const actions = ui.el('div', 'row');
    if (member)
        actions.append(
            ui.button(
                'Remove',
                async () => {
                    const removed = await ui.send(url(member.userId), {
                        method: 'DELETE',
                        success: 'Member removed.',
                        failure: 'Could not remove this member.'
                    });
                    if (removed && session === appSession) await appMembers(page);
                },
                { variant: 'btn-outline btn-danger' }
            ),
            ui.el('span', 'spacer')
        );
    actions.append(
        ui.button('Back', () => appMembers(page), { variant: 'btn-outline' }),
        ui.button('Save', async () => {
            const user = member?.userId || account.querySelector('input[type=hidden]').value;
            if (!user) return ui.toast('Choose an account.', 'error');
            const saved = await ui.send(url(user), {
                method: 'PUT',
                body: { screens: boxes.filter((b) => b.checked).map((b) => b.value) },
                success: 'Member saved.',
                failure: 'Could not save this member.'
            });
            if (saved && session === appSession) await appMembers(page);
        })
    );
    ui.sheet(member ? member.username : 'Add member', body, actions);
}

/* document */

function appScreen() {
    return appSession.doc.screens.find((s) => s.id === appSession.screen);
}

function appBlock() {
    return appScreen()
        ?.columns.flat()
        .find((b) => b.id === appSession.block);
}

function appPlacements(doc) {
    return doc.screens.flatMap((s) => s.columns.flat()).filter((b) => b.type === 'form');
}

function appSource(block) {
    return appSession.sources.find((s) => s.formId === block.form);
}

function newerSource(block) {
    const source = appSource(block);
    return source && source.releaseId !== block.release ? source : null;
}

function selectApp(changes) {
    Object.assign(appSession, { settings: false }, changes);
    renderApp();
    if (changes.block || changes.settings) document.getElementById('appPanel').scrollIntoView({ block: 'nearest' });
}

function addAppScreen() {
    const { doc } = appSession;
    const screen = { id: newComponentId(), title: `Screen ${doc.screens.length + 1}`, inMenu: true, columns: [[]] };
    doc.screens.push(screen);
    selectApp({ screen: screen.id, block: null });
    document.querySelector('#appPanel input')?.select();
}

function moveItem(list, item, step) {
    const at = list.indexOf(item);
    const to = at + step;
    if (at < 0 || to < 0 || to >= list.length) return;
    list.splice(at, 1);
    list.splice(to, 0, item);
    renderApp();
}

async function removeAppScreen() {
    const { doc } = appSession;
    const screen = appScreen();
    const session = appSession;
    const remove = await ui.confirm({
        title: 'Delete screen?',
        message: `Delete "${screen.title}" from the draft? Members keep it until you publish.`,
        confirmLabel: 'Delete',
        danger: true
    });
    if (!remove || session !== appSession) return;
    doc.screens.splice(doc.screens.indexOf(screen), 1);
    for (const block of doc.screens.flatMap((s) => s.columns.flat()))
        if (block.target === screen.id) block.target = null;
    selectApp({ screen: doc.screens[0]?.id, block: null });
}

function addAppBlock(type) {
    const screen = appScreen();
    const block = { id: newComponentId(), type, text: { heading: 'Heading', button: 'Open' }[type] || '' };
    screen.columns[0].push(block);
    selectApp({ block: block.id });
    document.querySelector('#appPanel :is(input, textarea, select)')?.focus();
}

function appBlockActions() {
    const screen = appScreen();
    const block = appBlock();
    const column = screen.columns.find((c) => c.includes(block));
    const at = column.indexOf(block);
    const other = screen.columns.find((c) => c !== column);
    return [
        ['Move up', at > 0 && (() => moveItem(column, block, -1))],
        ['Move down', at < column.length - 1 && (() => moveItem(column, block, 1))],
        ...(other
            ? [
                  [
                      other === screen.columns[0] ? 'Move to left column' : 'Move to right column',
                      () => {
                          column.splice(at, 1);
                          other.push(block);
                          renderApp();
                      }
                  ]
              ]
            : []),
        [
            'Delete',
            () => {
                column.splice(at, 1);
                selectApp({ block: null });
            }
        ]
    ];
}

/* rendering */

// The desktop preview keeps a desktop width, so two columns stay visible beside the panel.
function resizeApp() {
    const stage = document.getElementById('appStage');
    const canvas = document.getElementById('appCanvas');
    stage.dataset.size = document.getElementById('appSize').value;
    const shrink = stage.dataset.size === 'desktop' && window.matchMedia('(min-width: 1024px)').matches;
    canvas.style.zoom = shrink ? Math.min(1, (stage.clientWidth - 48) / 900) : 1;
}
window.addEventListener('resize', () => appSession?.doc && resizeApp());

function renderAppState() {
    const { editor, busy, doc } = appSession;
    const changed = appChanged();
    const live = editor.liveVersion ? `Live v${editor.liveVersion}` : 'Not published';
    const issues = editor.issues.length;
    document.getElementById('appState').textContent = [
        live,
        changed ? 'Unsaved changes' : editor.liveVersion && editor.hasChanges ? 'Unpublished changes' : '',
        !changed && issues ? `${issues} issue${issues === 1 ? '' : 's'} to fix` : ''
    ]
        .filter(Boolean)
        .join(' · ');
    document.getElementById('appDiscardBtn').disabled = busy || !changed;
    document.getElementById('appSaveBtn').disabled = busy || !changed;
    document.getElementById('appPublishBtn').disabled =
        busy || (!changed && !!editor.liveVersion && !editor.hasChanges);
    document.getElementById('appMembersBtn').disabled = !doc.screens.length;
}

function renderApp() {
    renderAppState();
    const { doc, screen } = appSession;
    document.getElementById('appScreens').replaceChildren(
        ...doc.screens.map((s) => {
            const tab = ui.el('button', 'seg-btn' + (s.id === screen ? ' active' : ''), {
                type: 'button',
                textContent: s.title || 'Untitled'
            });
            tab.setAttribute('aria-pressed', String(s.id === screen));
            tab.onclick = () => selectApp({ screen: s.id, block: null });
            return tab;
        })
    );
    renderAppCanvas();
    renderAppPanel();
    resizeApp();
}

function appInput() {
    renderAppState();
    clearTimeout(appSession.timer);
    const session = appSession;
    session.timer = setTimeout(() => session === appSession && renderAppCanvas(), 200);
}

function renderAppCanvas() {
    const { doc, editor } = appSession;
    const canvas = document.getElementById('appCanvas');
    canvas.dataset.font = doc.theme.font;
    canvas.dataset.spacing = doc.theme.spacing;
    canvas.style.setProperty('--accent', doc.theme.accent);
    canvas.style.setProperty('--accent-fg', readableOn(doc.theme.accent));

    const header = ui.el('div', 'portal-header');
    const menu = ui.el('nav');
    header.append(ui.el('a', 'portal-title', { textContent: doc.title }), menu);
    for (const item of doc.screens.filter((s) => s.inMenu)) {
        const link = ui.el('a', '', { textContent: item.title });
        if (item.id === appSession.screen) link.setAttribute('aria-current', 'page');
        menu.append(link);
    }
    header.inert = true;

    const main = ui.el('main');
    const screen = appScreen();
    if (!screen) main.append(ui.el('p', 'app-hint', { textContent: 'Add a screen to start.' }));
    else {
        const columns = ui.el('div', 'portal-columns');
        columns.dataset.columns = screen.columns.length;
        for (const column of screen.columns) {
            const stack = ui.el('div');
            stack.append(...column.map(appBlockPreview));
            if (!column.length)
                stack.append(ui.el('p', 'app-hint', { textContent: 'Empty. Add a component from the panel.' }));
            columns.append(stack);
        }
        main.append(ui.el('h1', '', { textContent: screen.title }), columns);
        for (const issue of appChanged() ? [] : editor.issues.filter((i) => !i.blockId && i.screenId === screen.id))
            main.append(ui.el('p', 'app-issue', { textContent: issue.message }));
    }
    // Focus survives the redraw.
    const focused = canvas.contains(document.activeElement) && appSession.block;
    canvas.replaceChildren(header, main);
    if (focused) canvas.querySelector(`[data-app-block="${focused}"] > button`)?.focus();
}

function appBlockPreview(block) {
    const wrap = ui.el('div');
    wrap.dataset.appBlock = block.id;
    const content = ui.el('div');
    content.inert = true;
    if (block.type === 'heading') content.append(ui.el('h2', '', { textContent: block.text || 'Heading' }));
    else if (block.type === 'text') content.append(ui.el('p', 'portal-text', { textContent: block.text || 'Text' }));
    else if ((block.type === 'button' && !block.openFrom) || block.openFrom === 'button')
        content.append(ui.el('span', 'portal-button', { textContent: block.text || 'Button' }));
    else if (block.openFrom) {
        const list = appSource(appLists().find((b) => b.id === block.openFrom) || {});
        content.append(
            ui.el('p', 'app-hint', {
                textContent: `${block.text || 'Button'}: on each row of ${list?.title || 'a removed list'}`
            })
        );
    } else {
        const section = ui.el('section');
        content.append(section);
        paintPlacement(section, block);
    }
    const select = ui.el('button', '', { type: 'button' });
    const name = block.type === 'form' ? appSource(block)?.title || 'Form' : block.text;
    select.setAttribute('aria-label', `${APP_BLOCKS[block.type]}: ${name}`);
    select.setAttribute('aria-pressed', String(block.id === appSession.block));
    select.onclick = () => selectApp({ block: block.id });
    select.oncontextmenu = (event) => {
        event.preventDefault();
        selectApp({ block: block.id });
        document.querySelector(`[data-app-block="${block.id}"] > button`).focus();
        ui.menu(event, appBlockActions());
    };
    wrap.append(content, select);
    for (const issue of appChanged() ? [] : appSession.editor.issues.filter((i) => i.blockId === block.id))
        wrap.append(ui.el('p', 'app-issue', { textContent: issue.message }));
    return wrap;
}

async function paintPlacement(section, block) {
    const hint = (text) => section.replaceChildren(ui.el('p', 'app-hint', { textContent: text }));
    if (!block.form) return hint('Choose a form or list in the panel.');
    if (!block.release) return hint('This form is a draft. Publish it, then choose its version in the panel.');
    const { schemas } = appSession;
    const key = `${block.form}/${block.release}`;
    if (!schemas.has(key))
        schemas.set(
            key,
            fetch(`/api/_admin/apps/sources/${key}`).then(
                (res) => (res.ok ? res.json() : null),
                () => null
            )
        );
    const schema = structuredClone(await schemas.get(key));
    if (!schema) {
        schemas.delete(key);
        return hint('This form version cannot be shown. Choose another version in the panel.');
    }
    if (block.operations?.length && schema.form.kind !== 'list') schema.form.actions = block.operations;
    try {
        // Conditional fields stay visible in the builder.
        await window.Baseport.previewForm(section, schema, async () => ({ visible: true, sampleOutput: '' }));
    } catch {
        hint('This form cannot be shown.');
    }
}

// Same choice as the server makes for the live app.
function readableOn(accent) {
    const [r, g, b] = [1, 3, 5].map((at) => {
        const v = parseInt(accent.slice(at, at + 2), 16) / 255;
        return v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b > 0.179 ? '#000000' : '#ffffff';
}

function renderAppPanel() {
    const panel = document.getElementById('appPanel');
    const block = appBlock();
    const screen = appScreen();
    if (appSession.settings) return panel.replaceChildren(...appSettingsPanel());
    if (block) return panel.replaceChildren(...appBlockPanel(block));
    panel.replaceChildren(...(screen ? appScreenPanel(screen) : appSettingsPanel()));
}

function appField(label, object, key, options = {}) {
    const field = ui.field(label, { value: object[key], ...options });
    field.ctrl.addEventListener('input', () => {
        object[key] = options.type === 'checkbox' ? field.ctrl.checked : field.ctrl.value || (options.empty ?? '');
        if (options.type === 'select' || options.type === 'checkbox') renderApp();
        else appInput();
    });
    return field;
}

function appHeading(text) {
    return ui.el('h2', '', { textContent: text });
}

function appActions(items) {
    const row = ui.el('div', 'row');
    for (const [label, run] of items) {
        const button = ui.button(label, run || null, {
            variant: label.startsWith('Delete') ? 'btn-outline btn-danger' : 'btn-outline',
            size: 'btn-sm'
        });
        button.disabled = !run;
        row.append(button);
    }
    return row;
}

function appSettingsPanel() {
    const { doc } = appSession;
    return [
        appHeading('App settings'),
        appField('Title', doc, 'title'),
        appField('Accent color', doc.theme, 'accent', { type: 'color' }),
        appField('Font', doc.theme, 'font', {
            type: 'select',
            options: [
                ['sans', 'Sans serif'],
                ['serif', 'Serif']
            ]
        }),
        appField('Spacing', doc.theme, 'spacing', {
            type: 'select',
            options: [
                ['comfortable', 'Comfortable'],
                ['compact', 'Compact']
            ]
        })
    ];
}

function appScreenPanel(screen) {
    const { doc } = appSession;
    const at = doc.screens.indexOf(screen);
    const title = appField('Title', screen, 'title');
    title.ctrl.addEventListener('input', () => {
        document.querySelector('#appScreens .active').textContent = screen.title || 'Untitled';
    });
    const columns = ui.field('Columns', {
        type: 'select',
        value: String(screen.columns.length),
        options: [
            ['1', 'One column'],
            ['2', 'Two columns, stacked on phones']
        ]
    });
    columns.ctrl.onchange = () => {
        screen.columns = columns.ctrl.value === '2' ? [screen.columns[0], []] : [screen.columns.flat()];
        renderApp();
    };
    return [
        appHeading('Screen'),
        title,
        appField('Show in menu', screen, 'inMenu', { type: 'checkbox' }),
        columns,
        appHeading('Add component'),
        appActions(Object.entries(APP_BLOCKS).map(([type, label]) => [label, () => addAppBlock(type)])),
        appHeading('Arrange'),
        appActions([
            ['Move left', at > 0 && (() => moveItem(doc.screens, screen, -1))],
            ['Move right', at < doc.screens.length - 1 && (() => moveItem(doc.screens, screen, 1))],
            ['Delete screen', removeAppScreen]
        ])
    ];
}

function appTarget(block, label, help) {
    const others = appSession.doc.screens.filter((s) => s.id !== appSession.screen);
    return appField(label, block, 'target', {
        type: 'select',
        options: [['', 'None'], ...others.map((s) => [s.id, s.title])],
        empty: null,
        help
    });
}

function appBlockPanel(block) {
    const parts = [appHeading(APP_BLOCKS[block.type])];
    if (block.type === 'form') parts.push(...appPlacementPanel(block));
    else
        parts.push(
            appField(
                block.type === 'button' ? 'Label' : 'Text',
                block,
                'text',
                block.type === 'text' ? { type: 'textarea', rows: 6 } : {}
            )
        );
    if (block.type === 'button') parts.push(...appButtonPanel(block));
    parts.push(
        appActions(appBlockActions()),
        ui.button('Back to screen', () => selectApp({ block: null }), { variant: 'btn-ghost', size: 'btn-sm' })
    );
    return parts;
}

function appPlacementPanel(block) {
    const parts = [];
    const source = appSource(block);
    const usable = appSession.sources.filter((s) => !s.problem || s.formId === block.form);
    const choice = ui.field('Form', {
        type: 'select',
        value: block.form || '',
        options: [
            ['', 'Choose a form'],
            ...(block.form && !source ? [[block.form, formsTitle(block.form)]] : []),
            ...usable.map((s) => [s.formId, `${s.title} (${s.kind === 'list' ? 'list' : 'form'}, ${s.table})`])
        ],
        help: 'Lists published forms and lists that require sign-in.'
    });
    choice.ctrl.onchange = () => {
        const next = appSession.sources.find((s) => s.formId === choice.ctrl.value);
        Object.assign(block, {
            form: next?.formId || null,
            release: next?.releaseId || null,
            operations: next ? [next.operations[0]] : [],
            target: null,
            openFrom: null,
            subject: null
        });
        renderApp();
    };
    parts.push(choice);
    if (!block.form) return parts;

    const newer = newerSource(block);
    const edit = ui.button('Open form', () => navigate(`/forms/${block.form}`), {
        variant: 'btn-outline',
        size: 'btn-sm'
    });
    const row = ui.el('div', 'row');
    if (newer) row.append(ui.button(`Use version ${newer.version}`, () => upgradeApp([block]), { size: 'btn-sm' }));
    row.append(edit);
    parts.push(
        ui.el('p', 'muted', {
            textContent: !source
                ? 'This form is not published. Publish it, then return here.'
                : newer
                  ? `${block.release ? 'This app keeps an earlier version of the form.' : 'The form is published.'} Version ${newer.version} is available.`
                  : `Uses version ${source.version}, the latest.`
        }),
        row
    );
    if (!source) return parts;

    if (source.kind === 'list')
        return [...parts, appTarget(block, 'Rows open', 'The screen that shows the selected record.')];
    const allowed = block.operations || [];
    if (source.operations.includes('submit')) parts.push(...appOpenPanel(block, source));
    if (block.openFrom) return parts;
    for (const operation of source.operations) {
        const box = ui.field(APP_OPERATIONS[operation], { type: 'checkbox', value: allowed.includes(operation) });
        box.ctrl.onchange = () => {
            block.operations = source.operations.filter((o) =>
                o === operation ? box.ctrl.checked : allowed.includes(o)
            );
            renderApp();
        };
        parts.push(box);
    }
    if (allowed.includes('submit'))
        parts.push(appTarget(block, 'After saving, link to', 'The screen that shows the new record.'));
    return parts;
}

function appLists() {
    return appScreen()
        .columns.flat()
        .filter((b) => b.type === 'form' && b.operations?.includes('list'));
}

// A button opens a screen, or starts a published action for a row of a list.
function appButtonPanel(block) {
    const lists = appLists().map((b) => ({ id: b.id, source: appSource(b) }));
    const tableOf = (id) => lists.find((l) => l.id === id)?.source?.tableId;
    const actions = actionsAll.filter((a) => a.triggerKind === 'button' && a.isEnabled);
    const usable = lists.filter((l) => l.source && actions.some((a) => a.tableId === l.source.tableId));
    const kind = ui.field('When pressed', {
        type: 'select',
        value: block.openFrom || '',
        options: [
            ['', 'Open a screen'],
            ...usable.map((l) => [l.id, `Run an action for a row of ${l.source.title}`]),
            ...(block.openFrom && !usable.some((l) => l.id === block.openFrom)
                ? [[block.openFrom, 'Run an action that is not available']]
                : [])
        ],
        help: usable.length
            ? ''
            : 'To run an action, publish one that starts from a button and add its list to this screen.'
    });
    kind.ctrl.onchange = () => {
        block.openFrom = kind.ctrl.value || null;
        block.target = null;
        block.action = actions.find((a) => a.tableId === tableOf(block.openFrom))?.id || null;
        renderApp();
    };
    if (!block.openFrom) return [kind, appTarget(block, 'Opens screen')];
    return [
        kind,
        appField('Action', block, 'action', {
            type: 'select',
            options: actions.filter((a) => a.tableId === tableOf(block.openFrom)).map((a) => [a.id, a.name])
        })
    ];
}

// A dialog saves its own record. From a list, the server fills one reference field with the selected row.
function appOpenPanel(block, source) {
    const lists = appLists().map((b) => ({ id: b.id, source: appSource(b) }));
    const fits = (list) => source.subjects.filter((f) => f.tableId === list.source?.tableId);
    const usable = lists.filter((l) => l.source && (fits(l).length || l.id === block.openFrom));
    const open = ui.field('Open', {
        type: 'select',
        value: block.openFrom || '',
        options: [
            ['', 'On the screen'],
            ['button', 'In a dialog, from a button'],
            ...usable.map((l) => [l.id, `In a dialog, from a row of ${l.source.title}`]),
            ...(block.openFrom && block.openFrom !== 'button' && !usable.some((l) => l.id === block.openFrom)
                ? [[block.openFrom, 'In a dialog, from a removed list']]
                : [])
        ],
        help: block.openFrom ? 'Saves separately. Other answers on the screen stay unsaved.' : ''
    });
    open.ctrl.onchange = () => {
        const list = usable.find((l) => l.id === open.ctrl.value);
        block.openFrom = open.ctrl.value || null;
        block.subject = list ? fits(list)[0]?.id || null : null;
        if (block.openFrom)
            Object.assign(block, { operations: ['submit'], target: null, text: block.text || source.title });
        renderApp();
    };
    const parts = [open];
    if (!block.openFrom) return parts;
    parts.push(appField('Button label', block, 'text'));
    const list = usable.find((l) => l.id === block.openFrom);
    if (list)
        parts.push(
            appField('Selected row fills', block, 'subject', {
                type: 'select',
                options: fits(list).map((f) => [f.id, f.label]),
                help: 'Visitors see this field but cannot change it.'
            })
        );
    return parts;
}

function formsTitle(id) {
    return formsAll.find((f) => f.id === id)?.title || 'Unpublished form';
}

const SECTION_ICONS = {
    tables: ui.icon('table'),
    forms: ui.icon('clipboard-text'),
    apps: ui.icon('layout'),
    actions: ui.icon('lightning'),
    sql: ui.icon('terminal-window'),
    api: ui.icon('brackets-curly'),
    schema: ui.icon('tree-structure'),
    auth: ui.icon('users'),
    logs: ui.icon('pulse'),
    settings: ui.icon('gear')
};

const OBJECT_ICONS = {
    table: SECTION_ICONS.tables,
    form: SECTION_ICONS.forms,
    list: ui.icon('list-bullets'),
    query: SECTION_ICONS.sql,
    folder: ui.icon('folder-simple')
};

const SECTION_HINTS = {
    forms: 'Embed your data through forms, anywhere.',
    apps: 'Combine forms and lists into an app for signed-in people.',
    actions: 'Run steps after a change, on a schedule or on request.',
    sql: 'Run your read-only queries.',
    api: 'Browse every endpoint this server publishes.',
    schema: 'Shows your tables, fields and their relations.',
    auth: 'User accounts and authentication settings.',
    logs: 'API activity: writes and console reads.'
};

const SECTION_GROUPS = [
    [
        ['tables', 'Tables'],
        ['forms', 'Forms'],
        ['apps', 'Apps'],
        ['actions', 'Actions'],
        ['sql', 'SQL'],
        ['api', 'API']
    ],
    [
        ['schema', 'Schema'],
        ['auth', 'Users'],
        ['logs', 'Logs'],
        ['settings', 'Settings']
    ]
];

const SECTIONS = SECTION_GROUPS.flat();

const SORT_ICON = ui.icon('arrows-down-up');

const CLEAR = ui.icon('x');

const navSort = readNavStore('baseport.nav.sort');
const navOrder = readNavStore('baseport.nav.order');
const subbarFilters = {};

let sortMenuSection = null;
let dragging = null;

function readNavStore(key) {
    try {
        const v = JSON.parse(localStorage.getItem(key));
        return v && typeof v === 'object' && !Array.isArray(v) ? v : {};
    } catch (e) {
        return {};
    }
}

function writeNavStore(key, value) {
    try {
        localStorage.setItem(key, JSON.stringify(value));
    } catch (e) {}
}

function byName(a, b) {
    return a.label.localeCompare(b.label);
}

function sortsFor(objects) {
    const sorts = [
        ['name', 'Name A to Z'],
        ['created', 'Newest first']
    ];
    if (objects.some((i) => typeof i.count === 'number')) sorts.push(['records', 'Most records']);
    sorts.push(['manual', 'Manual']);
    return sorts;
}

function sortObjects(section, objects) {
    const mode = navSort[section] || 'name';
    const list = [...objects];
    if (mode === 'created')
        return list.sort((a, b) => String(b.createdAt || '').localeCompare(String(a.createdAt || '')) || byName(a, b));
    if (mode === 'records') return list.sort((a, b) => (b.count || 0) - (a.count || 0) || byName(a, b));
    if (mode !== 'manual') return list.sort(byName);

    const order = navOrder[section] || [];
    return list.sort((a, b) => {
        const ia = order.indexOf(a.id);
        const ib = order.indexOf(b.id);
        if (ia < 0 && ib < 0) return byName(a, b);
        if (ia < 0) return 1;
        if (ib < 0) return -1;
        return ia - ib;
    });
}

function withRoot(section, mapped, active, path) {
    return [
        {
            id: '__all',
            label: 'Show all',
            icon: OBJECT_ICONS.folder,
            root: true,
            active,
            onSelect: () => navigate(path)
        },
        ...sortObjects(section, mapped)
    ];
}

const SIDEBARS = {
    tables: {
        group: 'Tables',
        items: () =>
            withRoot(
                'tables',
                currentTables.map((t) => ({
                    id: t.id,
                    label: t.name,
                    icon: OBJECT_ICONS.table,
                    badge: t.isProxy ? 'proxy' : null,
                    createdAt: t.createdAt,
                    count: t.recordCount,
                    active: t.id === currentTablePublicId,
                    onSelect: () => navigate(`/tables/${t.id}` + (t.recordCount ? '/records' : ''))
                })),
                !currentTablePublicId,
                '/tables'
            )
    },

    forms: {
        group: 'Forms',
        items: () =>
            withRoot(
                'forms',
                (typeof formsAll === 'undefined' ? [] : formsAll).map((f) => ({
                    id: f.id,
                    label: f.title || 'Untitled form',
                    icon: f.kind === 'list' ? OBJECT_ICONS.list : OBJECT_ICONS.form,
                    createdAt: f.createdAt,
                    active: f.id === formEditingId,
                    onSelect: () => navigate(`/forms/${f.id}`)
                })),
                !formEditingId,
                '/forms'
            )
    },

    apps: {
        group: 'Apps',
        items: () =>
            withRoot(
                'apps',
                (typeof appsAll === 'undefined' ? [] : appsAll).map((a) => ({
                    id: a.id,
                    label: a.title,
                    icon: SECTION_ICONS.apps,
                    createdAt: a.createdAt,
                    active: a.id === appSession?.id,
                    onSelect: () => navigate(`/apps/${a.id}`)
                })),
                !appSession,
                '/apps'
            )
    },

    actions: {
        group: 'Actions',
        items: () =>
            withRoot(
                'actions',
                (typeof actionsAll === 'undefined' ? [] : actionsAll).map((a) => ({
                    id: a.id,
                    label: a.name || 'Untitled action',
                    icon: SECTION_ICONS.actions,
                    createdAt: a.createdAt,
                    active: a.id === actionSession?.id,
                    onSelect: () => navigate(`/actions/${a.id}`)
                })),
                !actionSession,
                '/actions'
            )
    },

    sql: {
        group: 'Saved queries',
        items: () =>
            withRoot(
                'sql',
                savedQueries.map((q) => ({
                    id: q.id,
                    label: q.name,
                    icon: OBJECT_ICONS.query,
                    createdAt: q.createdAt,
                    active: q.id === currentQueryId,
                    onSelect: () => navigate(`/sql/${q.id}`)
                })),
                !currentQueryId,
                '/sql'
            )
    },

    api: {
        group: 'Endpoints',
        items: () => {
            const builtIn = (g) => g.name.startsWith('api:');
            const item = (g) => ({
                id: g.name,
                label: g.title,
                icon: builtIn(g) ? SECTION_ICONS.api : OBJECT_ICONS.table,
                active: g.name === apiGroupName,
                onSelect: () => navigate(`/api/${g.name}`)
            });
            const groups = typeof apiGroups === 'undefined' ? [] : apiGroups;
            const tables = groups.filter((g) => !builtIn(g)).map(item);
            return [...withRoot('api', tables, !apiGroupName, '/api'), ...groups.filter(builtIn).map(item)];
        }
    },

    settings: {
        items: () =>
            [
                ['host', 'Host'],
                ['auth', 'Authentication'],
                ['providers', 'Providers'],
                ['sites', 'Sites'],
                ['buckets', 'Buckets'],
                ['secrets', 'Secrets'],
                ['connections', 'Connections'],
                ['jobs', 'Jobs'],
                ['backups', 'Backups']
            ].map(([page, label]) => ({
                id: page,
                label,
                active: settingsCurrentPage === page,
                onSelect: () => navigate(`/settings/${page}`)
            }))
    },

    schema: { items: () => [] },
    auth: { items: () => [] },
    logs: { items: () => [] }
};

function sectionItems(section) {
    const spec = SIDEBARS[section];
    if (!spec || !spec.items) return [];
    try {
        return spec.items();
    } catch (e) {
        return [];
    }
}

function renderSidebar(section) {
    const current = section || currentSection;
    if (sortMenuSection !== current) sortMenuSection = null;
    renderSectionNav(current);
    renderSubbar(current);
}

function renderSectionNav(current) {
    const nav = document.getElementById('sectionNav');
    if (!nav) return;
    const next = document.createElement('div');

    SECTION_GROUPS.forEach((rows, i) => {
        if (i) next.append(ui.el('hr'));
        rows.forEach(([id, label]) => {
            const objects = sectionItems(id).filter((i) => !i.root);
            next.append(sectionButton(id, label, objects, id === current));
        });
    });

    nav.replaceChildren(...next.childNodes);
}

function sectionButton(section, label, objects, active) {
    const b = ui.el('button', 'side-nav-btn', {
        type: 'button',
        title: label
    });
    b.dataset.section = section;
    b.setAttribute('aria-label', label);
    if (active) {
        b.classList.add('active');
        b.setAttribute('aria-current', 'page');
    }
    b.append(
        ui.el('span', 'nav-icon', {
            innerHTML: SECTION_ICONS[section]
        })
    );
    b.append(navLabel(label));
    if (objects.length && SIDEBARS[section].group)
        b.append(
            ui.el('span', 'nav-count', {
                textContent: String(objects.length)
            })
        );
    b.onclick = () => {
        closeNavDrawer();
        goSection(section);
    };
    return b;
}

function renderSubbar(section) {
    const bar = document.getElementById('subbar');
    if (!bar) return;

    const spec = SIDEBARS[section];
    const grouped = !!(spec && spec.group);
    const objects = sectionItems(section);
    const root = objects.find((i) => i.root);
    const rest = objects.filter((i) => !i.root);
    const next = document.createElement('div');

    if (root) next.append(sidebarItem(root));
    if (grouped) {
        next.append(filterBar(section, spec.group, rest));
        if (sortMenuSection === section) next.append(sortMenu(section, rest));
    }

    const term = (subbarFilters[section] || '').trim().toLowerCase();
    const matching = term ? rest.filter((i) => i.label.toLowerCase().includes(term)) : rest;
    matching.forEach((item) => {
        const pill = sidebarItem(item);
        if (grouped && !term) attachOrdering(pill, section, item.id);
        next.append(pill);
    });

    if (term && matching.length === 0)
        next.append(
            ui.el('p', 'subbar-empty', {
                textContent: `Nothing matches "${term}".`
            })
        );

    const scroll = bar.scrollTop;
    bar.replaceChildren(...next.childNodes);
    bar.scrollTop = scroll;
}

function navLabel(text) {
    const wrap = ui.el('span', 'nav-label');
    const tail = text.length > 8 ? text.slice(-7) : '';
    wrap.append(
        ui.el('span', 'nav-label-head', {
            textContent: tail ? text.slice(0, -7) : text
        })
    );
    if (tail)
        wrap.append(
            ui.el('span', 'nav-label-tail', {
                textContent: tail
            })
        );
    return wrap;
}

function sidebarItem(item) {
    const b = ui.el('button', 'subbar-pill' + (item.active ? ' active' : ''), {
        type: 'button',
        title: item.label
    });
    if (item.active) b.setAttribute('aria-current', 'page');
    if (item.icon)
        b.append(
            ui.el('span', 'nav-icon', {
                innerHTML: item.icon
            })
        );
    b.append(navLabel(item.label));
    if (item.badge)
        b.append(
            ui.el('span', 'nav-count', {
                textContent: item.badge
            })
        );
    b.onclick = () => {
        closeNavDrawer();
        item.onSelect();
    };
    return b;
}

function filterBar(section, group, objects) {
    const wrap = ui.el('div', 'subbar-filter');
    const field = ui.el('div', 'nav-field');
    const input = ui.el('input', 'input input-sm', {
        type: 'search',
        value: subbarFilters[section] || '',
        placeholder: `Filter ${group.toLowerCase()}…`
    });
    input.setAttribute('aria-label', `Filter ${group.toLowerCase()}`);
    input.oninput = () => setFilter(section, input.value);
    input.onkeydown = (ev) => {
        if (ev.key !== 'Escape' || !input.value) return;
        ev.preventDefault();
        ev.stopPropagation();
        setFilter(section, '');
    };
    field.append(input);

    if (subbarFilters[section]) {
        const clear = ui.el('button', 'nav-clear', {
            type: 'button',
            title: 'Clear filter',
            innerHTML: CLEAR
        });
        clear.setAttribute('aria-label', 'Clear filter');
        clear.onclick = () => setFilter(section, '');
        field.append(clear);
    }
    wrap.append(field);

    const open = sortMenuSection === section;
    const label = (sortsFor(objects).find(([m]) => m === (navSort[section] || 'name')) || [])[1];
    const sort = ui.el('button', 'nav-sort' + (open ? ' open' : ''), {
        type: 'button',
        title: `Sort: ${label}`,
        innerHTML: SORT_ICON
    });
    sort.setAttribute('aria-label', `Sort: ${label}`);
    sort.setAttribute('aria-expanded', String(open));
    sort.onclick = (ev) => {
        ev.stopPropagation();
        sortMenuSection = open ? null : section;
        renderSubbar(section);
        document.querySelector(open ? '.nav-sort' : '.nav-sort-option.checked')?.focus();
    };
    wrap.append(sort);
    return wrap;
}

function sortMenu(section, objects) {
    const menu = ui.el('div', 'nav-sort-menu', {
        role: 'menu'
    });
    const mode = navSort[section] || 'name';
    sortsFor(objects).forEach(([id, label]) => {
        const b = ui.el('button', 'nav-sort-option' + (id === mode ? ' checked' : ''), {
            type: 'button',
            textContent: label
        });
        b.setAttribute('role', 'menuitemradio');
        b.setAttribute('aria-checked', String(id === mode));
        b.onclick = (ev) => {
            ev.stopPropagation();
            navSort[section] = id;
            writeNavStore('baseport.nav.sort', navSort);
            sortMenuSection = null;
            renderSubbar(section);
            document.querySelector('.nav-sort')?.focus();
        };
        menu.append(b);
    });
    return menu;
}

function attachOrdering(b, section, id) {
    b.draggable = true;
    b.dataset.id = id;

    b.ondragstart = (ev) => {
        dragging = { section, id };
        ev.dataTransfer.effectAllowed = 'move';
        ev.dataTransfer.setData('text/plain', id);
        b.classList.add('dragging');
    };
    b.ondragend = () => {
        dragging = null;
        b.classList.remove('dragging');
        clearDropMarks();
    };
    b.ondragover = (ev) => {
        if (!dragging || dragging.section !== section || dragging.id === id) return;
        ev.preventDefault();
        ev.dataTransfer.dropEffect = 'move';
        const after = ev.clientY > b.getBoundingClientRect().top + b.offsetHeight / 2;
        b.classList.toggle('drop-after', after);
        b.classList.toggle('drop-before', !after);
    };
    b.ondragleave = () => b.classList.remove('drop-before', 'drop-after');
    b.ondrop = (ev) => {
        ev.preventDefault();
        const after = b.classList.contains('drop-after');
        clearDropMarks();
        if (!dragging || dragging.section !== section || dragging.id === id) return;
        moveBeside(section, dragging.id, id, after);
    };
    b.onkeydown = (ev) => {
        if (!ev.altKey || (ev.key !== 'ArrowUp' && ev.key !== 'ArrowDown')) return;
        ev.preventDefault();
        moveBy(section, id, ev.key === 'ArrowUp' ? -1 : 1);
    };
}

function clearDropMarks() {
    document
        .querySelectorAll('.subbar-pill.drop-before, .subbar-pill.drop-after')
        .forEach((el) => el.classList.remove('drop-before', 'drop-after'));
}

function commitOrder(section, ids, focusId) {
    navOrder[section] = ids;
    navSort[section] = 'manual';
    writeNavStore('baseport.nav.order', navOrder);
    writeNavStore('baseport.nav.sort', navSort);
    renderSubbar(section);
    if (focusId) document.querySelector(`.subbar-pill[data-id="${focusId}"]`)?.focus();
}

function moveBeside(section, id, targetId, after) {
    const ids = sectionItems(section)
        .filter((i) => !i.root)
        .map((i) => i.id);
    const from = ids.indexOf(id);
    if (from < 0) return;
    ids.splice(from, 1);
    const to = ids.indexOf(targetId);
    if (to < 0) return;
    ids.splice(after ? to + 1 : to, 0, id);
    commitOrder(section, ids);
}

function moveBy(section, id, delta) {
    const ids = sectionItems(section)
        .filter((i) => !i.root)
        .map((i) => i.id);
    const from = ids.indexOf(id);
    const to = from + delta;
    if (from < 0 || to < 0 || to >= ids.length) return;
    ids.splice(to, 0, ids.splice(from, 1)[0]);
    commitOrder(section, ids, id);
}

function setFilter(section, value) {
    const old = document.querySelector('.subbar-filter input');
    const caret = old ? old.selectionStart : null;
    subbarFilters[section] = value;
    renderSubbar(section);
    const next = document.querySelector('.subbar-filter input');
    if (!next) return;
    next.focus();
    next.setSelectionRange(caret ?? next.value.length, caret ?? next.value.length);
}

function refreshSidebar(section) {
    if (currentSection === section) renderSidebar(section);
}

function sectionLabel(section) {
    const s = SECTIONS.find(([s]) => s === section);
    return s ? s[1] : section;
}

function dockSectionList(route, wide) {
    return wide && (['sql', 'api'].includes(route.section) || !!route.id);
}

function renderBreadcrumb(route) {
    const el = document.getElementById('breadcrumb');
    const bar = document.getElementById('subbar');
    const label = sectionLabel(route.section);
    const group = SIDEBARS[route.section].group || label;
    const docked = dockSectionList(route, window.matchMedia('(min-width: 70rem)').matches);
    if (!document.getElementById('navDrawer').open) bar.hidden = !docked;
    bar.setAttribute('aria-label', group);

    const name = crumbName(route);
    const icon = ui.el('span', 'section-icon', { innerHTML: SECTION_ICONS[route.section] });
    const heading = ui.el('h1', 'crumb', { textContent: name || label });
    const trail = [icon];
    if (name) {
        const up = ui.el('a', 'crumb', { href: `${BASE}/${route.section}`, textContent: label });
        up.onclick = (ev) => {
            if (ev.metaKey || ev.ctrlKey || ev.shiftKey) return;
            ev.preventDefault();
            goSection(route.section);
        };
        trail.push(up, ui.el('span', 'crumb-sep', { textContent: '/' }));
    }
    trail.push(heading);
    if (!docked && bar.childElementCount > 0) {
        const browse = ui.el('button', 'topbar-btn', {
            type: 'button',
            title: `Browse ${group.toLowerCase()}`,
            innerHTML: ui.icon('caret-down')
        });
        browse.setAttribute('aria-haspopup', 'dialog');
        browse.setAttribute('aria-label', browse.title);
        browse.onclick = () => openNavDrawer(true);
        trail.push(browse);
    }
    const hint = crumbHint(route);
    if (hint) trail.push(ui.el('p', 'page-sub', { textContent: hint, title: hint }));
    el.replaceChildren(...trail);
}

function crumbName(route) {
    if (!route.id) return '';
    if (route.id === 'new') return route.section === 'forms' ? 'New form' : 'New action';
    return sectionItems(route.section).find((item) => item.id === route.id)?.label || '';
}

function crumbHint(route) {
    if (route.section === 'settings') return SETTINGS_HINTS[route.id] || '';
    if (route.section === 'tables' && route.id) {
        const table = currentTables.find((t) => t.id === route.id);
        if (!table) return '';
        return table.isProxy ? `${table.proxyMethod || 'POST'} ${table.proxyUrl || ''}` : table.description || '';
    }
    if (route.section === 'actions' && route.id)
        return 'Steps run in order. Check recent runs for failures and unconfirmed deliveries.';
    return SECTION_HINTS[route.section] || '';
}

function isNarrowViewport() {
    return window.matchMedia('(max-width: 48rem)').matches;
}

function openDocs() {
    window.open('/docs', '_blank', 'noopener');
}

function toggleSidebar() {
    if (isNarrowViewport()) {
        openNavDrawer(false);
        return;
    }
    const collapsed = document.getElementById('appShell').classList.toggle('sidebar-collapsed');
    try {
        localStorage.setItem('baseport.sidebar', collapsed ? '1' : '0');
    } catch (e) {}
    updateSidebarToggle();
}

function updateSidebarToggle() {
    const trigger = document.querySelector('.topbar-trigger');
    const mobile = isNarrowViewport();
    const expanded = mobile
        ? document.getElementById('navDrawer').open
        : !document.getElementById('appShell').classList.contains('sidebar-collapsed');
    trigger.title = mobile ? 'Open navigation' : expanded ? 'Collapse sidebar' : 'Expand sidebar';
    trigger.setAttribute('aria-label', trigger.title);
    trigger.setAttribute('aria-expanded', String(expanded));
    trigger.setAttribute('aria-controls', mobile ? 'navDrawer' : 'sidebar');
}

function openNavDrawer(items) {
    const drawer = document.getElementById('navDrawer');
    const sidebar = document.getElementById('sidebar');
    const bar = document.getElementById('subbar');
    const toggle = document.getElementById('drawerSwitch');
    const group = bar.getAttribute('aria-label');
    const title = document.getElementById('drawerTitle');
    title.textContent = items ? group : 'Baseport';
    toggle.hidden = !isNarrowViewport() || !bar.childElementCount;
    toggle.textContent = items ? 'All sections' : 'Browse ' + group.toLowerCase();
    if (!drawer.open) {
        if (isNarrowViewport()) drawer.append(sidebar);
        drawer.append(bar);
        drawer.showModal();
    }
    if (drawer.contains(sidebar)) sidebar.hidden = items;
    bar.hidden = !items;
    updateSidebarToggle();
    const pane = items ? bar : sidebar;
    const target = pane.querySelector('input') || pane.querySelector('[aria-current]') || pane.querySelector('button');
    target?.focus();
}

function switchNavDrawer() {
    openNavDrawer(document.getElementById('subbar').hidden);
}

function closeNavDrawer() {
    const drawer = document.getElementById('navDrawer');
    if (!drawer?.open) return;
    const sidebar = document.getElementById('sidebar');
    closeAccountMenu();
    drawer.close();
    if (drawer.contains(sidebar)) {
        sidebar.hidden = false;
        document.getElementById('appShell').prepend(sidebar);
    }
    const bar = document.getElementById('subbar');
    bar.hidden = true;
    document.querySelector('.main').prepend(bar);
    updateSidebarToggle();
}

function applySidebarState() {
    const shell = document.getElementById('appShell');
    try {
        shell.classList.toggle('sidebar-collapsed', localStorage.getItem('baseport.sidebar') === '1');
    } catch (e) {}
    updateSidebarToggle();
    const drawer = document.getElementById('navDrawer');
    drawer.oncancel = (ev) => {
        ev.preventDefault();
        closeNavDrawer();
    };
    drawer.onclick = (ev) => {
        if (ev.target === drawer && ev.clientX >= drawer.getBoundingClientRect().right) closeNavDrawer();
    };
    for (const query of ['(max-width: 48rem)', '(min-width: 70rem)']) {
        window.matchMedia(query).addEventListener('change', () => {
            closeNavDrawer();
            updateSidebarToggle();
            renderBreadcrumb(parseRoute());
        });
    }
}

function toggleAccountMenu(e) {
    if (e) e.stopPropagation();
    const menu = document.getElementById('accountMenu');
    if (!menu) return;
    const opening = menu.classList.contains('hidden');
    closeAppearance();
    menu.classList.toggle('hidden', !opening);
    document.querySelector('.account-trigger')?.setAttribute('aria-expanded', String(opening));
}

function closeAccountMenu() {
    const menu = document.getElementById('accountMenu');
    if (!menu || menu.classList.contains('hidden')) return false;
    menu.classList.add('hidden');
    document.querySelector('.account-trigger')?.setAttribute('aria-expanded', 'false');
    closeAppearance();
    return true;
}

function closeAppearance() {
    document.getElementById('appearanceMenu')?.classList.add('hidden');
    document.getElementById('appearanceTrigger')?.setAttribute('aria-expanded', 'false');
}

function toggleAppearance(e) {
    if (e) e.stopPropagation();
    const menu = document.getElementById('appearanceMenu');
    if (!menu) return;
    const opening = menu.classList.contains('hidden');
    menu.classList.toggle('hidden', !opening);
    document.getElementById('appearanceTrigger')?.setAttribute('aria-expanded', String(opening));
    if (opening) markAppearance();
}

function markAppearance() {
    const chosen = ui.themeChoice();
    document.querySelectorAll('#appearanceMenu [data-appearance]').forEach((btn) => {
        const on = btn.dataset.appearance === chosen;
        btn.classList.toggle('checked', on);
        btn.setAttribute('aria-checked', String(on));
    });
}

function chooseAppearance(next, e) {
    if (e) e.stopPropagation();
    ui.setTheme(next);
    markAppearance();
    closeAccountMenu();
}

document.addEventListener('click', (ev) => {
    closeAccountMenu();
    const hit = ev.target.closest ? ev.target : document.documentElement;
    if (sortMenuSection && !hit.closest('.nav-sort-menu, .nav-sort')) {
        const section = sortMenuSection;
        sortMenuSection = null;
        renderSubbar(section);
    }
});

document.addEventListener('keydown', (ev) => {
    if (ev.key !== 'Escape') return;
    if (closeAccountMenu()) {
        ev.preventDefault();
        document.querySelector('.account-trigger')?.focus();
        return;
    }
    if (sortMenuSection) {
        ev.preventDefault();
        const section = sortMenuSection;
        sortMenuSection = null;
        renderSubbar(section);
        document.querySelector('.nav-sort')?.focus();
    }
});

let formsAll = [];
let formEditingId = null;
let formSession = null;
let formKind = 'form';
let formActions = ['submit'];
let formConfigDraft = {};
let formTableFields = [];
let formTableIsProxy = false;
let layout = {
    rows: []
};
let formOriginalSnapshot = null; // set once the editor finishes loading; hasUnsavedFormChanges diffs against it
let blockDragFrom = null; // { array, index } of the canvas block currently being dragged, same-array reorder only

const ACTION_HINTS = {
    submit: 'Select a field to edit its settings or move it to another column.',
    lookup: 'Finds one record by an identifier the visitor already has. An unknown value returns the same not-found message every time.',
    both: 'Does both: the visitor can look an existing record up, or create a new one, from the same embed.',
    list: 'A paged overview of records. Choose the columns, what the search box matches, and how many rows a page holds.'
};

/* listing */

async function loadForms() {
    formsAll = (await ui.send('/api/_admin/forms', { failure: 'Could not load forms.' })) || [];
    renderFormsList();
    refreshSidebar('forms');
}

async function renderFormsList() {
    const filter = document.getElementById('formsFilterKind').value;
    const sort = sortState('forms', 'title');
    initSortableHeaders('formsHead', 'forms', 'title', () => renderFormsList());
    const params = new URLSearchParams({
        sort: sort.key,
        order: sort.dir
    });
    if (filter) params.set('kind', filter);
    await ui.fragment('formsRows', `/api/_admin/fragments/forms?${params}`);
    for (const input of document.querySelectorAll('#formsRows input[data-embed-src]'))
        input.value = `<script src="${input.dataset.embedSrc}"></script>`;

    const shown = formsAll.filter((f) => !filter || f.kind === filter);
    document.getElementById('formsEmpty').classList.toggle('hidden', shown.length > 0);
    document.getElementById('formsEmpty').innerText = filter
        ? `No ${filter === 'list' ? 'lists' : 'forms'} yet.`
        : 'No forms yet. Create one to get started.';
}

function deleteCurrentForm() {
    const session = formSession;
    if (!session?.editor || session.conflict) return;
    openModal({
        title: 'Delete form',
        message: 'Delete this form and draft? Live links will stop working. Submitted records will remain.',
        confirmLabel: 'Delete',
        danger: true,
        onConfirm: async () => {
            if (session !== formSession) return;
            if (await changeForm('?confirm=true', 'Form deleted.', 'DELETE')) {
                closeFormEditor();
                formsAll = [];
                await navigate('/forms');
            }
        }
    });
}

/* editor shell */

function newForm() {
    closeFormEditor();
    formSession = {};
    document.getElementById('formDeleteBtn').classList.add('hidden');
    document.getElementById('formEditorTitle').innerText = 'New form';
    document.getElementById('formEditorHint').innerText =
        'Choose a source. The draft starts with fields from this table.';
    document.getElementById('formTitle').value = '';
    document.getElementById('formDescription').value = '';
    document.getElementById('formEditor').classList.remove('hidden');
    document.getElementById('formKinds').classList.remove('hidden');
    document.getElementById('formKindBadge').classList.add('hidden');
    document.getElementById('formTable').disabled = false;
    fillTableSelect();
    layout = { rows: [] };
    applyFormShape('form', ['submit']);
    updateFormState();
    formOriginalSnapshot = JSON.stringify(formSnapshot());
}

async function editForm(id) {
    closeFormEditor();
    const session = (formSession = {});
    const response = await fetch(`/api/_admin/forms/${id}/draft`);
    const editor = await ui.handle(response, { failure: 'Failed to load the draft.' });
    if (session !== formSession) return;
    if (!editor?.id) return navigate('/forms', { replace: true });
    showDraft(editor, response.headers.get('ETag'));
}

function showDraft(editor, tag) {
    const doc = editor.document;
    formSession = { editor, tag };
    formEditingId = editor.id;
    document.getElementById('formDeleteBtn').classList.remove('hidden');
    const item = formsAll.find((f) => f.id === editor.id);
    if (item) {
        if (!editor.isPublished || !editor.hasDraft) item.title = doc.title;
        item.isPublished = editor.isPublished;
        refreshSidebar('forms');
        renderBreadcrumb(parseRoute());
    }
    document.getElementById('formEditorTitle').innerText = editor.kind === 'list' ? 'Edit list' : 'Edit form';
    document.getElementById('formTitle').value = doc.title;
    document.getElementById('formDescription').value = doc.description || '';
    document.getElementById('formKinds').classList.add('hidden');
    document.getElementById('formKindBadge').classList.remove('hidden');
    document.getElementById('formKindBadge').innerText = editor.kind === 'list' ? 'List' : 'Form';
    fillTableSelect(editor.tableId);
    document.getElementById('formTable').disabled = true;
    layout = structuredClone(doc.layout);
    resetLayoutHistory();
    loadTableFields(editor.tableId);
    applyFormShape(editor.kind, doc.actions);
    applyKindConfig(doc.config);
    document.getElementById('formEditor').classList.remove('hidden');
    formOriginalSnapshot = JSON.stringify(formSnapshot());
    updateFormState();
}

function closeFormEditor() {
    clearTimeout(formSession?.timer);
    formSession = null;
    formEditingId = null;
    formOriginalSnapshot = null;
    refreshSidebar('forms');
    document.getElementById('formEditor').classList.add('hidden');
}

function cancelFormEditor() {
    navigate('/forms');
}

function fillTableSelect(selected) {
    const sel = document.getElementById('formTable');
    sel.innerHTML = currentTables
        .map((t) => `<option value="${t.id}" ${t.id === selected ? 'selected' : ''}>${escapeHtml(t.name)}</option>`)
        .join('');
}

function applyFormShape(kind, actions) {
    formKind = kind === 'list' ? 'list' : 'form';
    formActions = formKind === 'list' ? [] : normalizeActions(actions);

    const doesSubmit = formActions.includes('submit');
    const doesLookup = formActions.includes('lookup');
    document.getElementById('kindSubmit').classList.toggle('hidden', formKind !== 'form');
    document.getElementById('kindLookup').classList.toggle('hidden', formKind !== 'form' || !doesLookup);
    document.getElementById('kindList').classList.toggle('hidden', formKind !== 'list');
    document
        .getElementById('submitInactiveHint')
        .classList.toggle('hidden', formKind !== 'form' || doesSubmit || formActions.includes('view'));

    document
        .querySelectorAll('#formKinds .seg-btn')
        .forEach((b) => b.classList.toggle('active', b.dataset.kind === formKind));
    document.querySelectorAll('#formActions input').forEach((cb) => {
        cb.checked = formActions.includes(cb.value);
    });
    document.getElementById('formActions').classList.toggle('hidden', formKind !== 'form');

    document.getElementById('formKindHint').innerText = formActions.includes('view')
        ? 'The layout also controls which fields owners can see when they open a record.'
        : formKind === 'list'
          ? ACTION_HINTS.list
          : doesSubmit && doesLookup
            ? ACTION_HINTS.both
            : ACTION_HINTS[formActions[0]] || '';

    if (formKind === 'form') renderCanvas();
}

function normalizeActions(actions) {
    const valid = (actions || []).filter((a) => ['submit', 'lookup', 'view', 'update'].includes(a));
    return valid.length ? valid : ['submit'];
}

function chooseKind(kind) {
    applyFormShape(kind, formActions);
    updateFormState();
}

function onActionsChange() {
    const picked = Array.from(document.querySelectorAll('#formActions input:checked')).map((cb) => cb.value);
    if (picked.includes('update') && !picked.includes('view')) picked.push('view');
    if (!picked.length) {
        ui.toast('A form needs at least one action.', 'error');
        applyFormShape(formKind, formActions);
        return;
    }
    formConfigDraft = editorConfig();
    applyFormShape(formKind, picked);
    applyKindConfig(formConfigDraft);
}

function loadTableFields(tableId) {
    const table = currentTables.find((t) => t.id === tableId);
    formTableFields = table ? table.fields || [] : [];
    formTableIsProxy = !!(table && table.isProxy);
    renderPalette();
    renderKindFieldPickers();
    renderListBuilder();
    applyProxyNotice(table);
}

function applyProxyNotice(table) {
    const note = document.getElementById('formProxyNote');
    note.classList.toggle('hidden', !formTableIsProxy);
    if (formTableIsProxy) {
        note.innerText = `${table.name} is a proxy table. Submissions are forwarded to ${table.proxyUrl} and nothing is stored here; lookups and lists read live from the remote API, which decides ordering.`;
    }
    document.getElementById('listSortField').disabled = formTableIsProxy;
    document.getElementById('listSortDir').disabled = formTableIsProxy;
}

/* kind-specific config */

function selectableFields() {
    return formTableFields.filter((f) => !f.isHidden && f.dataType !== 'derived');
}

function identifierCandidates() {
    return selectableFields().filter(
        (f) => f.isIdentifier || !['multiselect', 'file', 'calculated', 'systemid', 'boolean'].includes(f.dataType)
    );
}

function checkGrid(containerId, fields, checked, emptyText) {
    const el = document.getElementById(containerId);
    if (!fields.length) {
        el.innerHTML = `<p class="muted">${emptyText}</p>`;
        return;
    }
    el.innerHTML = fields
        .map(
            (f) => `
        <label class="check-inline">
            <input type="checkbox" value="${escapeHtml(f.name)}" ${checked.includes(f.name) ? 'checked' : ''}>
            ${escapeHtml(f.label || f.name)}
            <span class="muted">${escapeHtml(f.dataType)}${f.isIdentifier ? ' · identifier' : ''}</span>
        </label>`
        )
        .join('');
}

function checkedValues(containerId) {
    return Array.from(document.querySelectorAll(`#${containerId} input:checked`)).map((i) => i.value);
}

function renderKindFieldPickers(config) {
    const cfg = config || {};
    checkGrid(
        'lookupMatchFields',
        identifierCandidates(),
        cfg.matchFields || [],
        'This table has no field a visitor could type. Mark one as an identifier in the table builder.'
    );
    document.getElementById('lookupMatchFields').onchange = () => syncLookupOnboardNav();
    lookupResultOrder = (cfg.resultFields || []).filter((n) => selectableFields().some((f) => f.name === n));
    renderLookupResultBuilder();
    checkGrid('listSearchFields', selectableFields(), cfg.searchFields || [], 'This table has no visible fields yet.');

    const sort = document.getElementById('listSortField');
    sort.innerHTML =
        '<option value="">Newest first (created date)</option>' +
        selectableFields()
            .map(
                (f) =>
                    `<option value="${escapeHtml(f.name)}" ${cfg.sortField === f.name ? 'selected' : ''}>${escapeHtml(f.label || f.name)}</option>`
            )
            .join('');
}

function renderFormAccess(cfg) {
    const panel = document.getElementById('formAccess');
    const owned = formActions.includes('view') || !!cfg.ownerField;
    panel.replaceChildren(
        ui.field('Audience', {
            id: 'formAudience',
            type: 'select',
            value: cfg.audience || 'public',
            options: [
                ['public', 'Public'],
                ['authenticated', 'Sign-in required']
            ]
        })
    );
    if (!owned) return;
    const choices = (types, selected) => {
        const fields = formTableFields
            .filter((f) => types.includes(f.dataType))
            .map((f) => [f.name, f.label || f.name]);
        if (selected && !fields.some(([name]) => name === selected))
            fields.push([selected, selected + ' (unavailable)']);
        return fields;
    };
    panel.append(
        ui.field('Owner field', {
            id: 'formOwner',
            type: 'select',
            value: cfg.ownerField,
            options: [['', 'Choose a text field'], ...choices(['text'], cfg.ownerField)]
        }),
        ui.field('Status field', {
            id: 'formStatus',
            type: 'select',
            value: cfg.statusField,
            options: [['', 'No status restriction'], ...choices(['text', 'select'], cfg.statusField)]
        }),
        ui.field('Editable statuses', {
            id: 'formStatuses',
            value: (cfg.editableStatuses || []).join(', '),
            placeholder: 'Pending, Draft'
        }),
        ui.el('span', 'field-help', {
            textContent: 'Require sign-in and keep owner and status fields out of the layout.'
        })
    );
}

function collectFormAccess() {
    const cfg = { audience: document.getElementById('formAudience')?.value || 'public' };
    const owner = document.getElementById('formOwner')?.value;
    const status = document.getElementById('formStatus')?.value;
    if (owner) cfg.ownerField = owner;
    if (status) {
        cfg.statusField = status;
        const values = document.getElementById('formStatuses').value;
        cfg.editableStatuses =
            values === formConfigDraft.editableStatuses?.join(', ')
                ? formConfigDraft.editableStatuses
                : values
                      .split(',')
                      .map((s) => s.trim())
                      .filter(Boolean);
    }
    return cfg;
}

function applyKindConfig(cfg) {
    renderFormAccess(cfg);
    formConfigDraft = cfg || {};
    resetListColumnsHistory();
    resetLookupResultHistory();
    const renderers = cfg.renderers || {};
    listColumns = (cfg.columns || []).map((name) => ({
        name,
        render: renderers[name] || ''
    }));
    listActions = (cfg.actions || []).map((a) => ({
        label: a.label || '',
        hrefExpr: a.hrefExpr || ''
    }));
    renderKindFieldPickers(cfg);
    renderListBuilder();
    renderListActions();
    renderListFilters(cfg.filters);
    document.getElementById('lookupNotFound').value = cfg.notFoundText || '';
    document.getElementById('listSortDir').value = cfg.sortDir === 'asc' ? 'asc' : 'desc';
    document.getElementById('listPageSize').value = cfg.pageSize || 25;
    document.getElementById('formSuccessRedirect').value = cfg.onSuccessRedirect || '';

    lookupOnboardStep = (cfg.matchFields || []).length === 0 && (cfg.resultFields || []).length === 0 ? 0 : -1;
    renderLookupOnboardNav();
}

let lookupOnboardStep = -1; // -1 = flat panel (default for an already-configured lookup), 0-2 = wizard step

function renderLookupOnboardNav() {
    const nav = document.getElementById('lookupOnboardNav');
    const onboarding = lookupOnboardStep >= 0;
    nav.classList.toggle('hidden', !onboarding);
    ['lookupStepMatch', 'lookupStepShow', 'lookupStepNotFound'].forEach((id, i) => {
        document.getElementById(id).classList.toggle('hidden', onboarding && lookupOnboardStep !== i);
    });
    if (!onboarding) return;
    nav.querySelectorAll('.seg-btn').forEach((b) =>
        b.classList.toggle('active', Number(b.dataset.step) === lookupOnboardStep)
    );
    document.getElementById('lookupOnboardBack').classList.toggle('hidden', lookupOnboardStep === 0);
    document.getElementById('lookupOnboardNext').innerText = lookupOnboardStep === 2 ? 'Finish setup' : 'Next';
    syncLookupOnboardNav();
}

function syncLookupOnboardNav() {
    if (lookupOnboardStep < 0) return;
    const nextBtn = document.getElementById('lookupOnboardNext');
    if (lookupOnboardStep === 0) nextBtn.disabled = checkedValues('lookupMatchFields').length === 0;
    else if (lookupOnboardStep === 1) nextBtn.disabled = lookupResultOrder.length === 0;
    else nextBtn.disabled = false;
}

function lookupOnboardNext() {
    lookupOnboardStep = lookupOnboardStep >= 2 ? -1 : lookupOnboardStep + 1;
    renderLookupOnboardNav();
}

function lookupOnboardBack() {
    if (lookupOnboardStep > 0) lookupOnboardStep--;
    renderLookupOnboardNav();
}

function goToLookupStep(step) {
    if (lookupOnboardStep < 0) return; // no wizard active (already-configured lookup); nothing to jump between
    lookupOnboardStep = step;
    renderLookupOnboardNav();
}

function lookupOnboardSkip() {
    lookupOnboardStep = -1;
    renderLookupOnboardNav();
}

let lookupResultOrder = []; // field names, in display order
let lookupResultDragFrom = null;

function renderLookupResultPalette() {
    const ul = document.getElementById('lookupResultPalette');
    if (!ul) return;
    ul.innerHTML = '';
    selectableFields()
        .filter((f) => f.dataType !== 'password' && !lookupResultOrder.includes(f.name))
        .forEach((f) => {
            const li = document.createElement('li');
            li.className = 'palette-item';
            li.draggable = true;
            li.innerText = `${f.name} · ${f.dataType}`;
            li.addEventListener('dragstart', (ev) => ev.dataTransfer.setData('text/lookup-result', f.name));
            paletteChoice(li, () => {
                insertLookupResultField(f.name);
                document
                    .getElementById('lookupResultCanvas')
                    .lastElementChild?.querySelector('button:enabled')
                    ?.focus();
            });
            ul.appendChild(li);
        });
    if (!ul.children.length) {
        const li = document.createElement('li');
        li.className = 'muted';
        li.innerText = 'Every field is already shown.';
        ul.appendChild(li);
    }
}

function renderLookupResultCanvas() {
    const canvas = document.getElementById('lookupResultCanvas');
    if (!canvas) return;
    canvas.innerHTML = '';
    if (!lookupResultOrder.length) {
        const empty = document.createElement('div');
        empty.className = 'canvas-empty';
        empty.innerText = 'Select the fields to show when a record is found.';
        canvas.appendChild(empty);
    }

    lookupResultOrder.forEach((name, index) => {
        const field = formTableFields.find((f) => f.name === name);
        const row = document.createElement('div');
        row.className = 'brow column-row';
        row.draggable = true;
        row.dataset.index = index;

        const head = document.createElement('div');
        head.className = 'brow-head';
        const label = document.createElement('span');
        label.className = 'brow-field-name';
        label.innerText = `${field ? field.label || field.name : name}${field ? ' · ' + field.dataType : ''}`;
        const actions = document.createElement('div');
        actions.className = 'brow-actions';

        moveControls(actions, lookupResultOrder, index, (to) => {
            renderLookupResultBuilder();
            canvas.children[to].querySelector('button:enabled')?.focus();
        });
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'btn btn-outline btn-sm';
        remove.innerText = '✕';
        remove.setAttribute('aria-label', 'Remove ' + name);
        remove.onclick = () => {
            lookupResultOrder.splice(index, 1);
            renderLookupResultBuilder();
            document.querySelector('#lookupResultPalette li[role=button]')?.focus();
        };
        actions.appendChild(remove);
        head.appendChild(label);
        head.appendChild(actions);
        row.appendChild(head);

        wireLookupResultDrag(row);
        canvas.appendChild(row);
    });
}

function renderLookupResultBuilder() {
    renderLookupResultPalette();
    renderLookupResultCanvas();
    syncLookupOnboardNav();
    lookupResultHistory.push();
}

function wireLookupResultDrag(row) {
    row.addEventListener('dragstart', (ev) => {
        lookupResultDragFrom = Number(row.dataset.index);
        row.classList.add('dragging');
        ev.dataTransfer.setData('text/move-lookup-result', String(lookupResultDragFrom));
    });
    row.addEventListener('dragend', () => {
        lookupResultDragFrom = null;
        document.querySelectorAll('#lookupResultCanvas .column-row').forEach((r) => r.classList.remove('dragging'));
    });
    row.addEventListener('dragover', (ev) => ev.preventDefault());
    row.addEventListener('drop', (ev) => {
        ev.preventDefault();
        ev.stopPropagation();
        const over = Number(row.dataset.index);

        const added = ev.dataTransfer.getData('text/lookup-result');
        if (added) return insertLookupResultField(added, over);

        if (lookupResultDragFrom === null) return;
        const moved = lookupResultOrder.splice(lookupResultDragFrom, 1)[0];
        lookupResultOrder.splice(over, 0, moved);
        renderLookupResultBuilder();
    });
}

function insertLookupResultField(name, at) {
    if (lookupResultOrder.includes(name)) return;
    lookupResultOrder.splice(at === undefined ? lookupResultOrder.length : at, 0, name);
    renderLookupResultBuilder();
}

(function wireLookupResultCanvasDrop() {
    const canvas = document.getElementById('lookupResultCanvas');
    if (!canvas) return;
    canvas.addEventListener('dragover', (ev) => ev.preventDefault());
    canvas.addEventListener('drop', (ev) => {
        ev.preventDefault();
        const added = ev.dataTransfer.getData('text/lookup-result');
        if (added) insertLookupResultField(added);
    });
})();

let listColumns = []; // [{ name, render }] in display order
let listActions = []; // [{ label, hrefExpr }] — per-row buttons, not bound to a single column

function renderListPalette() {
    const ul = document.getElementById('listPalette');
    if (!ul) return;
    ul.innerHTML = '';
    selectableFields()
        .filter((f) => f.dataType !== 'password' && !listColumns.some((c) => c.name === f.name))
        .forEach((f) => {
            const li = document.createElement('li');
            li.className = 'palette-item';
            li.draggable = true;
            li.innerText = `${f.name} · ${f.dataType}`;
            li.addEventListener('dragstart', (ev) => ev.dataTransfer.setData('text/column', f.name));
            paletteChoice(li, () => {
                insertColumn(f.name);
                document.getElementById('listCanvas').lastElementChild?.querySelector('button:enabled')?.focus();
            });
            ul.appendChild(li);
        });
    if (!ul.children.length) {
        const li = document.createElement('li');
        li.className = 'muted';
        li.innerText = 'Every field is already a column.';
        ul.appendChild(li);
    }
}

function renderListCanvas() {
    const canvas = document.getElementById('listCanvas');
    if (!canvas) return;
    canvas.innerHTML = '';

    if (!listColumns.length) {
        const empty = document.createElement('div');
        empty.className = 'canvas-empty';
        empty.innerText = 'Select fields to add columns.';
        canvas.appendChild(empty);
    }

    listColumns.forEach((col, index) => {
        const field = formTableFields.find((f) => f.name === col.name);
        const row = document.createElement('div');
        row.className = 'brow column-row';
        row.draggable = true;
        row.dataset.index = index;

        const head = document.createElement('div');
        head.className = 'brow-head';
        const label = document.createElement('span');
        label.className = 'brow-field-name';
        label.innerText = `${col.name}${field ? ' · ' + field.dataType : ''}`;
        const actions = document.createElement('div');
        actions.className = 'brow-actions';

        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'btn btn-outline btn-sm';
        remove.innerText = '✕';
        moveControls(actions, listColumns, index, (to) => {
            renderListBuilder();
            canvas.children[to].querySelector('button:enabled')?.focus();
        });
        remove.setAttribute('aria-label', 'Remove ' + col.name);
        remove.onclick = () => {
            listColumns.splice(index, 1);
            renderListBuilder();
            document.querySelector('#listPalette li[role=button]')?.focus();
        };
        actions.appendChild(remove);
        head.appendChild(label);
        head.appendChild(actions);
        row.appendChild(head);

        const renderRow = document.createElement('label');
        renderRow.className = 'brow-field-label';
        renderRow.innerText = 'Render expression (optional)';
        const input = document.createElement('input');
        input.className = 'input input-sm mono';
        input.value = col.render || '';
        input.placeholder = `'<strong>' + data.${col.name} + '</strong>'`;
        input.oninput = () => {
            col.render = input.value.trim();
        };
        renderRow.appendChild(input);
        row.appendChild(renderRow);

        wireColumnDrag(row);
        canvas.appendChild(row);
    });
}

function renderListBuilder() {
    renderListPalette();
    renderListCanvas();
    listColumnsHistory.push();
}

const LINK_EXPR_PLACEHOLDER = "'/view?ref=' + encodeURIComponent(data.YourIdentifierField)";

function addListAction() {
    listActions.push({
        label: '',
        hrefExpr: ''
    });
    renderListActions();
}

function renderListActions() {
    const wrap = document.getElementById('listActions');
    if (!wrap) return;
    wrap.innerHTML = '';
    listActions.forEach((action, index) => {
        const row = document.createElement('div');
        row.className = 'brow-fields';

        const labelLab = labeledInput('Label', action, 'label', 'View');
        row.appendChild(labelLab);

        const hrefLab = labeledInput('URL expression', action, 'hrefExpr', LINK_EXPR_PLACEHOLDER);
        hrefLab.appendChild(testExprButton(() => action.hrefExpr));
        row.appendChild(hrefLab);

        const rm = document.createElement('button');
        rm.type = 'button';
        rm.className = 'btn btn-ghost btn-sm';
        rm.title = 'Remove action';
        rm.innerText = '✕';
        rm.onclick = () => {
            listActions.splice(index, 1);
            renderListActions();
        };
        row.appendChild(rm);

        wrap.appendChild(row);
    });
}

let columnDragFrom = null;

function wireColumnDrag(row) {
    row.addEventListener('dragstart', (ev) => {
        columnDragFrom = Number(row.dataset.index);
        row.classList.add('dragging');
        ev.dataTransfer.setData('text/move-column', String(columnDragFrom));
    });
    row.addEventListener('dragend', () => {
        columnDragFrom = null;
        document.querySelectorAll('.column-row').forEach((r) => r.classList.remove('dragging'));
    });
    row.addEventListener('dragover', (ev) => ev.preventDefault());
    row.addEventListener('drop', (ev) => {
        ev.preventDefault();
        ev.stopPropagation();
        const over = Number(row.dataset.index);

        const added = ev.dataTransfer.getData('text/column');
        if (added) return insertColumn(added, over);

        if (columnDragFrom === null) return;
        const moved = listColumns.splice(columnDragFrom, 1)[0];
        listColumns.splice(over, 0, moved);
        renderListBuilder();
    });
}

function insertColumn(name, at) {
    if (listColumns.some((c) => c.name === name)) return;
    listColumns.splice(at === undefined ? listColumns.length : at, 0, {
        name,
        render: ''
    });
    renderListBuilder();
}

(function wireListCanvasDrop() {
    const canvas = document.getElementById('listCanvas');
    if (!canvas) return;
    canvas.addEventListener('dragover', (ev) => ev.preventDefault());
    canvas.addEventListener('drop', (ev) => {
        ev.preventDefault();
        const added = ev.dataTransfer.getData('text/column');
        if (added) insertColumn(added);
    });
})();

/* list filters */

const FILTER_OPS = [
    ['eq', 'equals'],
    ['ne', 'does not equal'],
    ['gt', 'greater than'],
    ['lt', 'less than'],
    ['contains', 'contains']
];

function renderListFilters(filters) {
    const host = document.getElementById('listFilters');
    host.innerHTML = '';
    (filters || []).forEach((f, i) => host.appendChild(filterRow(f, i)));
}

function filterRow(f, index) {
    const row = document.createElement('div');
    row.className = 'filter-row';

    const field = document.createElement('select');
    field.className = 'input';
    field.innerHTML = selectableFields()
        .map(
            (x) =>
                `<option value="${escapeHtml(x.name)}" ${x.name === f.field ? 'selected' : ''}>${escapeHtml(x.label || x.name)}</option>`
        )
        .join('');

    const op = document.createElement('select');
    op.className = 'input';

    const value = document.createElement('input');
    value.className = 'input filter-value';

    function syncToField() {
        const chosen = formTableFields.find((x) => x.name === field.value);
        const type = chosen ? chosen.dataType : 'text';
        const numeric = type === 'number' || type === 'currency';
        const enumerated = type === 'select' || type === 'multiselect';

        const allowed = numeric
            ? FILTER_OPS
            : enumerated
              ? FILTER_OPS.filter(([v]) => v === 'eq' || v === 'ne')
              : FILTER_OPS.filter(([v]) => v !== 'gt' && v !== 'lt');
        const keep = allowed.some(([v]) => v === op.value) ? op.value : allowed[0][0];
        op.innerHTML = allowed
            .map(([v, l]) => `<option value="${v}" ${v === keep ? 'selected' : ''}>${l}</option>`)
            .join('');

        if (enumerated) {
            const options = parseFieldOptions(chosen);
            const current = value.value;
            const select = document.createElement('select');
            select.className = 'input filter-value';
            select.innerHTML = options
                .map(
                    (o) =>
                        `<option value="${escapeHtml(o)}" ${o === current ? 'selected' : ''}>${escapeHtml(o)}</option>`
                )
                .join('');
            value.replaceWith(select);
            return;
        }
        value.type = numeric ? 'number' : 'text';
        value.placeholder = numeric ? '0' : 'Value';
        value.setAttribute('list', `filter-values-${index}`);
    }

    field.onchange = syncToField;
    value.value = f.value || '';

    const suggestions = document.createElement('datalist');
    suggestions.id = `filter-values-${index}`;

    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'btn btn-ghost btn-sm';
    remove.innerText = '×';
    remove.title = 'Remove filter';
    remove.onclick = () => {
        const all = collectListFilters();
        all.splice(index, 1);
        renderListFilters(all);
    };

    row.append(field, op, value, suggestions, remove);
    op.value = f.op || 'eq';
    syncToField();
    op.value = f.op || op.value;
    value.addEventListener('focus', () => loadFilterSuggestions(field.value, suggestions), { once: true });
    return row;
}

function parseFieldOptions(field) {
    try {
        const parsed = JSON.parse((field && field.optionsJson) || '[]');
        return Array.isArray(parsed) ? parsed : [];
    } catch (e) {
        return [];
    }
}

async function loadFilterSuggestions(fieldName, datalist) {
    const table = document.getElementById('formTable').value;
    if (!table || !fieldName) return;
    const data = await ui.send(`/api/_admin/tables/${table}/records?pageSize=50`, {
        failure: 'Could not load filter suggestions.'
    });
    if (!data || !data.rows) return;
    const seen = [
        ...new Set(
            data.rows.map((r) => r.data && r.data[fieldName]).filter((v) => v !== null && v !== undefined && v !== '')
        )
    ];
    datalist.innerHTML = seen
        .slice(0, 25)
        .map((v) => `<option value="${escapeHtml(String(v))}"></option>`)
        .join('');
}

function addListFilter() {
    if (selectableFields().length === 0) return;
    renderListFilters(
        collectListFilters().concat({
            field: selectableFields()[0].name,
            op: 'eq',
            value: ''
        })
    );
}

function collectListFilters() {
    return Array.from(document.querySelectorAll('#listFilters .filter-row')).map((row) => {
        const [field, op] = row.querySelectorAll('select');
        const value = row.querySelector('.filter-value');
        return {
            field: field.value,
            op: op.value,
            value: value.value
        };
    });
}

function collectConfig() {
    if (formKind === 'form') {
        const cfg = {};
        if (formActions.includes('lookup')) {
            cfg.matchFields = checkedValues('lookupMatchFields');
            cfg.resultFields = lookupResultOrder.slice();
            cfg.notFoundText = document.getElementById('lookupNotFound').value.trim();
        }
        if (formActions.includes('submit')) {
            cfg.onSuccessRedirect = document.getElementById('formSuccessRedirect').value.trim();
        }
        return cfg;
    }
    if (formKind === 'list') {
        const renderers = {};
        listColumns
            .filter((c) => c.render)
            .forEach((c) => {
                renderers[c.name] = c.render;
            });
        return {
            columns: listColumns.map((c) => c.name),
            renderers,
            actions: listActions,
            searchFields: checkedValues('listSearchFields'),
            filters: collectListFilters().filter((f) => f.field),
            sortField: document.getElementById('listSortField').value,
            sortDir: document.getElementById('listSortDir').value,
            pageSize: Number(document.getElementById('listPageSize').value) || 25
        };
    }
    return {};
}

/* save */

function editorConfig() {
    const { ownerField, statusField, editableStatuses, ...other } = formConfigDraft;
    return { ...other, ...collectConfig(), ...collectFormAccess() };
}

function formSnapshot() {
    const title = document.getElementById('formTitle').value;
    if (!formEditingId) return { tableId: document.getElementById('formTable').value, title, kind: formKind };
    return {
        version: 1,
        title,
        description: document.getElementById('formDescription').value,
        actions: formActions,
        isReadOnly: formSession.editor.document.isReadOnly,
        layout: formKind === 'form' ? layout : formSession.editor.document.layout,
        config: editorConfig()
    };
}

function hasUnsavedFormChanges() {
    return (
        formOriginalSnapshot !== null &&
        (formSession.invalidLayout || JSON.stringify(formSnapshot()) !== formOriginalSnapshot)
    );
}

function updateFormState() {
    const { editor, conflict, failed, saving, busy } = formSession;
    const creating = !editor;
    const dirty = hasUnsavedFormChanges();
    const toggle = (id, show) => document.getElementById(id).classList.toggle('hidden', !show);
    toggle('formSettings', !creating);
    toggle('formDescription', !creating);
    toggle('formActions', !creating && formKind === 'form');
    toggle('formConflict', conflict);
    document.querySelector('#formLive [data-click=withdrawForm]')?.toggleAttribute('disabled', !!conflict);
    toggle('formLive', editor?.isPublished);
    toggle('formReviewBtn', !creating && !conflict);
    toggle('formPreviewBtn', !creating);
    toggle('formHistoryBtn', editor?.latestVersion);
    toggle('saveFormBtn', !conflict && (creating || dirty || saving || failed));
    const save = document.getElementById('saveFormBtn');
    save.innerText = creating ? 'Create draft' : failed ? 'Retry save' : 'Save draft';
    save.disabled = !!(saving || busy);
    document.getElementById('formDeleteBtn').disabled = !!conflict;
    document.getElementById('formEditor').inert = !!busy;
    document.getElementById('formSaveState').innerText = creating
        ? ''
        : conflict
          ? 'Changed elsewhere'
          : failed
            ? 'Save failed'
            : saving
              ? 'Saving…'
              : dirty
                ? 'Unsaved changes'
                : editor.hasDraft
                  ? 'Draft saved'
                  : '';
    if (creating) return;
    document.getElementById('formEditorHint').innerText = editor.isPublished
        ? `Published v${editor.latestVersion}${editor.hasDraft ? ' · Unpublished changes' : ''}`
        : editor.latestVersion
          ? 'Unpublished'
          : 'Draft';
    document.getElementById('formReviewBtn').innerText =
        !dirty && editor.diagnostics?.length ? `Review issues (${editor.diagnostics.length})` : 'Review and publish';
    document.getElementById('formReviewBtn').disabled =
        !dirty && editor.isPublished && !editor.hasDraft && !editor.diagnostics?.length;
    document.getElementById('formPreviewBtn').disabled = !dirty && !!editor.diagnostics?.length;
}

function scheduleDraftSave() {
    const session = formSession;
    if (!session?.editor || session.busy || session.conflict) return;
    clearTimeout(session.timer);
    updateFormState();
    if (hasUnsavedFormChanges() && !session.invalidLayout && !session.failed && !session.saving)
        session.timer = setTimeout(saveForm, 750);
}

for (const event of ['input', 'change', 'click', 'drop']) {
    document.getElementById('formEditor').addEventListener(
        event,
        (e) => {
            if (event === 'click' && !e.target.closest('#formSettings, #formActions')) return;
            queueMicrotask(scheduleDraftSave);
        },
        true
    );
}

window.addEventListener('beforeunload', (event) => {
    if (!hasUnsavedFormChanges()) return;
    event.preventDefault();
    event.returnValue = true;
});

async function changeForm(path, success, method = 'POST', body, headers = {}) {
    const session = formSession;
    const response = await fetch(`/api/_admin/forms/${formEditingId}${path}`, {
        method,
        body,
        headers: { 'If-Match': session.tag, ...headers, ...(body ? { 'Content-Type': 'application/json' } : {}) }
    });
    const data = await ui.handle(response, { success, failure: 'Could not change the form.' });
    if (session !== formSession) return null;
    if (response.status === 412) {
        session.conflict = true;
        updateFormState();
    }
    if (!data) return null;
    session.tag = response.headers.get('ETag');
    if (data.document) session.editor = data;
    return data;
}

async function saveForm() {
    const session = formSession;
    if (!session || session.conflict || session.busy) return false;
    if (session.invalidLayout) {
        ui.toast('Fix the layout JSON before saving.', 'error');
        return false;
    }
    clearTimeout(session.timer);
    if (!session.editor) {
        session.busy = true;
        updateFormState();
        try {
            const body = formSnapshot();
            body.title = body.title.trim() || null;
            const result = await ui.send('/api/_admin/forms/drafts', {
                method: 'POST',
                body,
                failure: 'Could not create the draft.'
            });
            if (result && session === formSession) {
                formOriginalSnapshot = null;
                formsAll = [];
                await navigate(`/forms/${result.id}`, { replace: true });
            }
        } finally {
            if (session === formSession) {
                session.busy = false;
                updateFormState();
            }
        }
        return;
    }
    if (session.saving) return session.saving;
    session.failed = false;
    session.saving = (async () => {
        while (session === formSession && hasUnsavedFormChanges()) {
            if (session.invalidLayout) return false;
            const body = JSON.stringify(formSnapshot());
            const saved = await changeForm('/draft', null, 'PUT', body);
            if (!saved || session !== formSession) return false;
            formOriginalSnapshot = body;
        }
        return session === formSession;
    })().catch(() => {
        ui.toast('Could not save the draft. Check your connection and retry.', 'error');
        return false;
    });
    updateFormState();
    try {
        session.failed = !(await session.saving);
    } finally {
        session.saving = null;
        if (session === formSession) updateFormState();
    }
    return !session.failed && session === formSession;
}

/* SUBMIT kind: the matrix layout designer. */
function formColumns() {
    return layout.rows.flatMap((block, i) =>
        (block.rows || [block]).flatMap((row, j) =>
            (row.cols || []).map((column, k) => ({
                column,
                row,
                label: [block.title || 'Row ' + (i + 1), block.rows && 'Row ' + (j + 1), 'Column ' + (k + 1)]
                    .filter(Boolean)
                    .join(' · ')
            }))
        )
    );
}

function focusFormField(name) {
    const button = [...document.querySelectorAll('#layoutCanvas [data-field-name]')].find(
        (el) => el.dataset.fieldName === name
    );
    button?.focus();
    return button;
}

function addFormField(name) {
    if (focusFormField(name)) return;
    layout.rows.push({ t: 'row', cols: [{ ...emptyCol(), items: [name] }] });
    renderCanvas();
    focusFormField(name);
}

function removeFieldFrom(column, index) {
    column.items.splice(index, 1);
    // Keep deliberately configured groups, conditions and multi-column layouts.
    if (column.items.length) return;
    const at = layout.rows.findIndex((r) => r.t === 'row' && !r.showIf && r.cols?.length === 1 && r.cols[0] === column);
    if (at >= 0) layout.rows.splice(at, 1);
}

function fieldProperties(name, column, row) {
    const session = formSession;
    const field = formTableFields.find((f) => f.name === name);
    if (!field) return ui.toast('Remove this unavailable field and choose a replacement.', 'error');
    const settings = Object.hasOwn(layout.fieldSettings || {}, name) ? layout.fieldSettings[name] || {} : {};
    const body = ui.el('div');
    const label = ui.field('Label', { value: settings.label, placeholder: field.label || name });
    const help = ui.field('Help text', { value: settings.helpText, placeholder: field.helpText });
    const columns = formColumns();
    const location = ui.field('Move to', {
        type: 'select',
        value: columns.findIndex((c) => c.column === column),
        options: [...columns.map((c, i) => [i, c.label]), ['new', 'New row']]
    });
    body.append(label, help, location);
    const controlled = field.isReadOnly || COMPUTED_TYPES.includes(field.dataType);
    let required, readOnly, initial, reference;
    if (controlled)
        body.append(ui.el('p', 'muted', { textContent: 'The table controls this value. Visitors cannot change it.' }));
    else {
        if (field.dataType === 'reference') {
            const target = currentTables.find((t) => t.id === refTargetId(field.optionsJson));
            const labels = (target?.fields || []).filter(
                (f) => !f.isHidden && !f.readRule && f.dataType !== 'password'
            );
            reference = ui.field('Reference label', {
                type: 'select',
                value: settings.referenceLabel,
                options: [['', 'Use the current label'], ...labels.map((f) => [f.name, f.label || f.name])],
                help: target?.name
            });
            body.append(reference);
        } else if (
            !['array', 'json', 'multiselect', 'file', 'password', 'slug'].includes(field.dataType) &&
            !field.writeRule &&
            (!row.showIf || settings.defaultValue)
        ) {
            const options =
                field.dataType === 'boolean'
                    ? [
                          ['true', 'True'],
                          ['false', 'False']
                      ]
                    : field.dataType === 'select'
                      ? parseFieldOptions(field).map((v) => [v, v])
                      : null;
            initial = ui.field('Default value', {
                value: settings.defaultValue,
                placeholder: field.defaultValue || 'Use table default',
                ...(options && { type: 'select', options: [['', 'Use table default'], ...options] })
            });
            body.append(initial);
        }
        required = ui.field('Required', {
            type: 'checkbox',
            value: field.isRequired || settings.required,
            help: field.isRequired
                ? 'Required by the table.'
                : row.showIf
                  ? 'Conditional inputs must remain optional.'
                  : ''
        });
        required.ctrl.disabled = field.isRequired || (!!row.showIf && !settings.required);
        readOnly = ui.field('Read only', { type: 'checkbox', value: settings.readOnly });
        body.append(required, readOnly);
    }
    const actions = ui.el('div', 'row');
    actions.append(
        ui.button('Cancel', ui.closeSheet, { variant: 'btn-outline' }),
        ui.button('Apply', () => {
            if (session !== formSession) return;
            const next = {};
            if (label.ctrl.value) next.label = label.ctrl.value;
            if (help.ctrl.value) next.helpText = help.ctrl.value;
            if (initial?.ctrl.value) next.defaultValue = initial.ctrl.value;
            if (reference?.ctrl.value) next.referenceLabel = reference.ctrl.value;
            if (required?.ctrl.checked && !field.isRequired) next.required = true;
            if (readOnly?.ctrl.checked) next.readOnly = true;
            if (Object.keys(next).length) layout.fieldSettings = { ...layout.fieldSettings, [name]: next };
            else if (layout.fieldSettings) delete layout.fieldSettings[name];
            const destination = columns[location.ctrl.value]?.column;
            if (destination !== column) {
                removeFieldFrom(column, column.items.indexOf(name));
                if (destination) destination.items.push(name);
                else layout.rows.push({ t: 'row', cols: [{ ...emptyCol(), items: [name] }] });
            }
            ui.closeSheet();
            renderCanvas();
            focusFormField(name);
            scheduleDraftSave();
        })
    );
    ui.sheet('Field · ' + name, body, actions);
}

function paletteChoice(li, activate) {
    li.setAttribute('role', 'button');
    li.tabIndex = 0;
    li.addEventListener('keydown', (event) => {
        if (!['Enter', ' '].includes(event.key)) return;
        event.preventDefault();
        li.click();
    });
    li.addEventListener('click', activate);
}

function moveControls(actions, items, index, refresh) {
    for (const [offset, label] of [
        [-1, 'Up'],
        [1, 'Down']
    ]) {
        const to = index + offset;
        const button = ui.button(
            label,
            () => {
                items.splice(to, 0, items.splice(index, 1)[0]);
                refresh(to);
            },
            { variant: 'btn-outline', size: 'btn-sm' }
        );
        button.disabled = to < 0 || to >= items.length;
        actions.append(button);
    }
}

function renderPalette() {
    const ul = document.getElementById('paletteFields');
    if (!ul) return;
    ul.innerHTML = '';
    selectableFields().forEach((f) => {
        const li = document.createElement('li');
        li.className = 'palette-item';
        li.draggable = true;
        li.innerText = `${f.name} · ${f.dataType}`;
        li.addEventListener('dragstart', (ev) => ev.dataTransfer.setData('text/field', f.name));
        paletteChoice(li, () => addFormField(f.name));
        ul.appendChild(li);
    });
}

function emptyCol() {
    return {
        t: 'col',
        w: 12,
        items: []
    };
}

function addRow(type, atIndex) {
    let row;
    if (type === 'group')
        row = {
            t: 'group',
            title: 'Group',
            cols: [emptyCol()]
        };
    else if (type === 'row')
        row = {
            t: 'row',
            cols: [emptyCol()]
        };
    else if (type === 'subtotal')
        row = {
            t: 'subtotal',
            label: 'Total',
            expr: '',
            format: 'currency'
        };
    else if (type === 'button')
        row = {
            t: 'button',
            label: 'Button',
            action: 'submit'
        };
    else if (type === 'container')
        row = {
            t: 'container',
            title: 'Section',
            rows: [
                {
                    t: 'row',
                    cols: [emptyCol()]
                }
            ]
        };
    else if (type === 'line_items')
        row = {
            t: 'line_items',
            field: ''
        };
    else if (type === 'child_table')
        row = {
            t: 'child_table',
            table: '',
            refField: '',
            columns: []
        };
    else if (type === 'button_bar')
        row = {
            t: 'button_bar',
            align: 'flex-end',
            buttons: [
                {
                    label: 'Submit',
                    action: 'submit'
                }
            ]
        };
    if (!row) return;
    layout.rows.splice(atIndex, 0, row);
    renderCanvas();
    focusRow(row.id, '.brow-head button');
}

function moveRowIn(arr, ri, dir) {
    const to = ri + dir;
    if (to < 0 || to >= arr.length) return;
    const r = arr.splice(ri, 1)[0];
    arr.splice(to, 0, r);
    renderCanvas();
    focusRow(r.id, `button[title="Move ${dir < 0 ? 'up' : 'down'}"]`);
}

function labeledInput(label, row, prop, ph) {
    const lab = document.createElement('label');
    lab.className = 'brow-field-label';
    lab.innerText = label;
    const inp = document.createElement('input');
    inp.className = 'input input-sm';
    inp.value = row[prop] || '';
    inp.placeholder = ph || '';
    inp.oninput = () => {
        row[prop] = inp.value;
    };
    inp.onchange = () => {
        if (inp.closest('#layoutCanvas')) saveLayoutSnapshot();
    };
    lab.appendChild(inp);
    return lab;
}

function testExprButton(getExpr) {
    const wrap = document.createElement('span');
    wrap.className = 'expr-test';
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'btn btn-outline btn-sm';
    btn.innerText = 'Test';
    btn.onclick = async () => {
        const expr = (getExpr() || '').trim();
        if (!expr) return ui.toast('Enter an expression to test.', 'error');
        const result = await ui.busy(btn, () =>
            ui.send('/api/_admin/validate-expression', {
                method: 'POST',
                body: {
                    expression: expr,
                    fieldNames: formTableFields.map((f) => f.name),
                    tableId: document.getElementById('formTable').value
                },
                failure: 'Could not test the expression.'
            })
        );
        if (result)
            ui.toast(
                result.valid
                    ? 'Valid expression' + (result.sampleOutput ? ' · ' + result.sampleOutput : '')
                    : result.errors,
                result.valid ? 'success' : 'error'
            );
    };
    wrap.appendChild(btn);
    return wrap;
}

function simpleCondition(expr) {
    const match = /^data\.([A-Za-z_]\w*) === ("(?:[^"\\]|\\.)*")$/.exec(expr);
    if (!match) return null;
    try {
        return { name: match[1], value: JSON.parse(match[2]) };
    } catch {
        return null;
    }
}

function editCondition(row) {
    const session = formSession;
    const available = new Set(
        formColumns()
            .filter((c) => c.row !== row)
            .flatMap((c) => c.column.items)
    );
    const choices = selectableFields().filter(
        (f) =>
            available.has(f.name) &&
            !f.isReadOnly &&
            !layout.fieldSettings?.[f.name]?.readOnly &&
            ['text', 'longtext', 'email', 'select', 'url', 'date', 'time'].includes(f.dataType)
    );
    const current = simpleCondition(row.showIf);
    const selected = choices.some((f) => f.name === current?.name)
        ? 'field:' + current.name
        : row.showIf
          ? 'advanced'
          : '';
    const source = ui.field('Show row when', {
        type: 'select',
        value: selected,
        options: [
            ['', 'Always'],
            ...choices.map((f) => ['field:' + f.name, layout.fieldSettings?.[f.name]?.label || f.label || f.name]),
            ['advanced', 'Expression']
        ]
    });
    const expected = ui.field('Equals', { value: current?.value });
    const draft = { showIf: row.showIf };
    const expression = labeledInput('Expression', draft, 'showIf', "data.Country === 'NL'");
    expression.appendChild(testExprButton(() => draft.showIf));
    attachFieldExprAutocomplete(expression.querySelector('input'), () => formTableFields.map((f) => f.name));
    const update = () => {
        expected.hidden = !source.ctrl.value.startsWith('field:');
        expression.hidden = source.ctrl.value !== 'advanced';
    };
    source.ctrl.onchange = update;
    update();
    const body = ui.el('div');
    body.append(source, expected, expression);
    const actions = ui.el('div', 'row');
    actions.append(
        ui.button('Cancel', ui.closeSheet, { variant: 'btn-outline' }),
        ui.button('Apply', () => {
            if (session !== formSession) return;
            const key = source.ctrl.value;
            row.showIf =
                key === 'advanced'
                    ? draft.showIf
                    : key
                      ? 'data.' + key.slice(6) + ' === ' + JSON.stringify(expected.ctrl.value)
                      : '';
            ui.closeSheet();
            renderCanvas();
            focusRow(row.id, '[data-condition]');
            scheduleDraftSave();
        })
    );
    ui.sheet('Row visibility', body, actions);
}

function focusRow(id, selector) {
    document.querySelector(`#layoutCanvas [data-component-id="${CSS.escape(id)}"] ${selector}`)?.focus();
}

function rowFields(row) {
    const div = document.createElement('div');
    div.className = 'brow-fields';
    const condition = simpleCondition(row.showIf);
    const label = condition
        ? 'Show if ' + condition.name + ' equals ' + condition.value
        : row.showIf
          ? 'Edit condition'
          : 'Show when';
    const visibility = ui.button(label, () => editCondition(row), { variant: 'btn-outline', size: 'btn-sm' });
    visibility.dataset.condition = '';
    div.appendChild(visibility);

    const dropdown = (label, prop, options, fallback) => {
        const sel = document.createElement('select');
        sel.className = 'input input-sm';
        sel.innerHTML = options.map(([v, l]) => `<option value="${v}">${l}</option>`).join('');
        sel.value = row[prop] || fallback;
        sel.onchange = () => {
            row[prop] = sel.value;
        };
        const lab = document.createElement('label');
        lab.className = 'brow-field-label';
        lab.innerText = label;
        lab.appendChild(sel);
        return lab;
    };

    if (row.t === 'subtotal') {
        div.appendChild(labeledInput('Label', row, 'label', 'Total'));
        const subtotalExprLab = labeledInput('Expression', row, 'expr', 'data.Quantity * data.Price');
        attachFieldExprAutocomplete(subtotalExprLab.querySelector('input'), () => formTableFields.map((f) => f.name));
        div.appendChild(subtotalExprLab);
        div.appendChild(
            dropdown(
                'Format',
                'format',
                [
                    ['plain', 'Plain'],
                    ['currency', 'Currency']
                ],
                'plain'
            )
        );
    } else if (row.t === 'button') {
        div.appendChild(labeledInput('Label', row, 'label', 'Submit'));

        const actionLab = document.createElement('label');
        actionLab.className = 'brow-field-label';
        actionLab.innerText = 'Action';
        const actionSel = document.createElement('select');
        actionSel.className = 'input input-sm';
        actionSel.innerHTML = [
            ['submit', 'Submit'],
            ['reset', 'Reset'],
            ['cancel', 'Cancel'],
            ['validate', 'Validate'],
            ['link', 'Link'],
            ['run', 'Run expression']
        ]
            .map(([v, l]) => `<option value="${v}">${l}</option>`)
            .join('');
        actionSel.value = row.action || 'submit';
        actionSel.onchange = () => {
            row.action = actionSel.value;
            renderCanvas();
        };
        actionLab.appendChild(actionSel);
        div.appendChild(actionLab);

        if (row.action === 'cancel') {
            div.appendChild(labeledInput('Href (blank = go back)', row, 'href', '/thanks'));
        } else if (row.action === 'link') {
            const hrefLab = labeledInput('URL expression', row, 'hrefExpr', LINK_EXPR_PLACEHOLDER);
            hrefLab.appendChild(testExprButton(() => row.hrefExpr));
            attachFieldExprAutocomplete(hrefLab.querySelector('input'), () => formTableFields.map((f) => f.name));
            div.appendChild(hrefLab);
        } else if (row.action === 'run') {
            const exprLab = labeledInput('Expression', row, 'expr', "'Total: ' + (data.Qty * data.Price)");
            exprLab.appendChild(testExprButton(() => row.expr));
            attachFieldExprAutocomplete(exprLab.querySelector('input'), () => formTableFields.map((f) => f.name));
            div.appendChild(exprLab);
        }
    } else if (row.t === 'group') {
        div.appendChild(labeledInput('Title', row, 'title', 'Group'));
    } else if (row.t === 'line_items') {
        const candidates = lineItemFieldCandidates();
        if (!candidates.length) {
            const hint = document.createElement('p');
            hint.className = 'muted field-hint';
            hint.innerText =
                'No array field with line-item columns yet. Add columns to an array field in the table schema first.';
            div.appendChild(hint);
        } else {
            if (!row.field || !candidates.some((f) => f.name === row.field)) row.field = candidates[0].name;
            const lab = document.createElement('label');
            lab.className = 'brow-field-label';
            lab.innerText = 'Line-item field';
            const sel = document.createElement('select');
            sel.className = 'input input-sm';
            sel.innerHTML = candidates
                .map(
                    (f) =>
                        `<option value="${f.name}" ${row.field === f.name ? 'selected' : ''}>${f.label || f.name}</option>`
                )
                .join('');
            sel.onchange = () => {
                row.field = sel.value;
            };
            lab.appendChild(sel);
            div.appendChild(lab);
        }
    } else if (row.t === 'child_table') {
        div.appendChild(childTableEditor(row));
    } else if (row.t === 'button_bar') {
        div.appendChild(buttonBarEditor(row));
    }
    return div;
}

function clientArrayColumns(optionsJson) {
    try {
        const o = JSON.parse(optionsJson || '{}');
        return Array.isArray(o.fields) && o.fields.length ? o.fields : null;
    } catch (e) {
        return null;
    }
}

function lineItemFieldCandidates() {
    return formTableFields.filter((f) => f.dataType === 'array' && clientArrayColumns(f.optionsJson));
}

// mirrors FieldValidation.RefTableId server-side
function refTargetId(optionsJson) {
    try {
        const o = JSON.parse(optionsJson || '{}');
        return typeof o.tableId === 'string' && o.tableId ? o.tableId : null;
    } catch (e) {
        return null;
    }
}

function childTableCandidates() {
    const formTableId = document.getElementById('formTable').value;
    return currentTables.filter(
        (t) =>
            t.id !== formTableId &&
            (t.fields || []).some((f) => f.dataType === 'reference' && refTargetId(f.optionsJson) === formTableId)
    );
}

function refFieldCandidates(childTable) {
    const formTableId = document.getElementById('formTable').value;
    return (childTable ? childTable.fields || [] : []).filter(
        (f) => f.dataType === 'reference' && refTargetId(f.optionsJson) === formTableId
    );
}

function childTableEditor(row) {
    const wrap = document.createElement('div');
    const candidates = childTableCandidates();
    if (!candidates.length) {
        const hint = document.createElement('p');
        hint.className = 'muted field-hint';
        hint.innerText =
            'No table has a reference field pointing back at this table yet. Add one in the table builder first.';
        wrap.appendChild(hint);
        return wrap;
    }
    if (!row.table || !candidates.some((t) => t.id === row.table)) row.table = candidates[0].id;

    const tableLab = document.createElement('label');
    tableLab.className = 'brow-field-label';
    tableLab.innerText = 'Child table';
    const tableSel = document.createElement('select');
    tableSel.className = 'input input-sm';
    tableSel.innerHTML = candidates
        .map((t) => `<option value="${t.id}" ${row.table === t.id ? 'selected' : ''}>${escapeHtml(t.name)}</option>`)
        .join('');
    tableSel.onchange = () => {
        row.table = tableSel.value;
        row.refField = '';
        row.columns = [];
        renderCanvas();
    };
    tableLab.appendChild(tableSel);
    wrap.appendChild(tableLab);

    const childTable = candidates.find((t) => t.id === row.table);
    const refCandidates = refFieldCandidates(childTable);
    if (!row.refField || !refCandidates.some((f) => f.name === row.refField))
        row.refField = refCandidates[0] ? refCandidates[0].name : '';

    const refLab = document.createElement('label');
    refLab.className = 'brow-field-label';
    refLab.innerText = 'Reference field';
    const refSel = document.createElement('select');
    refSel.className = 'input input-sm';
    refSel.innerHTML = refCandidates
        .map(
            (f) =>
                `<option value="${f.name}" ${row.refField === f.name ? 'selected' : ''}>${escapeHtml(f.label || f.name)}</option>`
        )
        .join('');
    refSel.onchange = () => {
        row.refField = refSel.value;
    };
    refLab.appendChild(refSel);
    wrap.appendChild(refLab);

    if (!Array.isArray(row.columns)) row.columns = [];
    const colsLab = document.createElement('label');
    colsLab.className = 'brow-field-label';
    colsLab.innerText = 'Columns';
    wrap.appendChild(colsLab);
    (childTable ? childTable.fields || [] : [])
        .filter((f) => !f.isHidden && f.name !== row.refField)
        .forEach((f) => {
            const check = document.createElement('label');
            check.className = 'check-inline';
            check.innerHTML = `<input type="checkbox" value="${escapeHtml(f.name)}" ${row.columns.includes(f.name) ? 'checked' : ''}> ${escapeHtml(f.label || f.name)}`;
            check.querySelector('input').onchange = (ev) => {
                row.columns = ev.target.checked ? [...row.columns, f.name] : row.columns.filter((c) => c !== f.name);
            };
            wrap.appendChild(check);
        });
    return wrap;
}

function buttonBarEditor(row) {
    const wrap = document.createElement('div');
    if (!Array.isArray(row.buttons)) row.buttons = [];

    const alignLab = document.createElement('label');
    alignLab.className = 'brow-field-label';
    alignLab.innerText = 'Alignment';
    const alignSel = document.createElement('select');
    alignSel.className = 'input input-sm';
    alignSel.innerHTML = [
        ['flex-start', 'Left'],
        ['center', 'Center'],
        ['flex-end', 'Right'],
        ['space-between', 'Space between']
    ]
        .map(([v, l]) => `<option value="${v}" ${(row.align || 'flex-end') === v ? 'selected' : ''}>${l}</option>`)
        .join('');
    alignSel.onchange = () => {
        row.align = alignSel.value;
    };
    alignLab.appendChild(alignSel);
    wrap.appendChild(alignLab);

    const list = document.createElement('div');
    wrap.appendChild(list);

    function renderButtons() {
        list.innerHTML = '';
        row.buttons.forEach((btn, i) => {
            const line = document.createElement('div');
            line.className = 'brow-fields';
            line.appendChild(labeledInput('Label', btn, 'label', 'Save'));

            const actionLab = document.createElement('label');
            actionLab.className = 'brow-field-label';
            actionLab.innerText = 'Action';
            const actionSel = document.createElement('select');
            actionSel.className = 'input input-sm';
            actionSel.innerHTML = [
                ['submit', 'Submit'],
                ['reset', 'Reset'],
                ['cancel', 'Cancel'],
                ['validate', 'Validate'],
                ['link', 'Link'],
                ['run', 'Run expression']
            ]
                .map(
                    ([v, l]) => `<option value="${v}" ${(btn.action || 'submit') === v ? 'selected' : ''}>${l}</option>`
                )
                .join('');
            actionSel.value = btn.action || 'submit';
            actionSel.onchange = () => {
                btn.action = actionSel.value;
                renderButtons();
            };
            actionLab.appendChild(actionSel);
            line.appendChild(actionLab);

            if (btn.action === 'cancel') {
                line.appendChild(labeledInput('Href (blank = go back)', btn, 'href', '/thanks'));
            } else if (btn.action === 'link') {
                const hrefLab = labeledInput('URL expression', btn, 'hrefExpr', LINK_EXPR_PLACEHOLDER);
                hrefLab.appendChild(testExprButton(() => btn.hrefExpr));
                attachFieldExprAutocomplete(hrefLab.querySelector('input'), () => formTableFields.map((f) => f.name));
                line.appendChild(hrefLab);
            } else if (btn.action === 'run') {
                const exprLab = labeledInput('Expression', btn, 'expr', "'Total: ' + (data.Qty * data.Price)");
                exprLab.appendChild(testExprButton(() => btn.expr));
                attachFieldExprAutocomplete(exprLab.querySelector('input'), () => formTableFields.map((f) => f.name));
                line.appendChild(exprLab);
            }

            const rm = document.createElement('button');
            rm.type = 'button';
            rm.className = 'btn btn-ghost btn-sm';
            rm.title = 'Remove button';
            rm.innerText = '✕';
            rm.onclick = () => {
                row.buttons.splice(i, 1);
                renderButtons();
            };
            line.appendChild(rm);

            list.appendChild(line);
        });
    }
    renderButtons();

    const addBtn = document.createElement('button');
    addBtn.type = 'button';
    addBtn.className = 'btn btn-outline btn-sm';
    addBtn.innerText = '+ Add button';
    addBtn.onclick = () => {
        row.buttons.push({
            label: 'Button',
            action: 'submit'
        });
        renderButtons();
    };
    wrap.appendChild(addBtn);

    return wrap;
}

function newComponentId() {
    return btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(9))))
        .replaceAll('+', '-')
        .replaceAll('/', '_');
}

function renderCanvas(pruneSettings = false) {
    const canvas = document.getElementById('layoutCanvas');
    if (!canvas) return;
    canvas.innerHTML = '';
    if (pruneSettings && layout.fieldSettings) {
        const names = new Set(formColumns().flatMap((c) => c.column.items));
        for (const key of Object.keys(layout.fieldSettings)) if (!names.has(key)) delete layout.fieldSettings[key];
        if (!Object.keys(layout.fieldSettings).length) delete layout.fieldSettings;
    }
    if (!layout.rows.length) {
        const empty = document.createElement('div');
        empty.className = 'canvas-empty';
        empty.innerText = 'Select a field or block to start. You can also drag it here.';
        canvas.appendChild(empty);
    }

    layout.rows.forEach((row, ri) => canvas.appendChild(buildRowElement(row, ri, layout.rows, [ri])));
    saveLayoutSnapshot();
}

function saveLayoutSnapshot() {
    document.getElementById('formLayout').value = JSON.stringify(layout);
    layoutHistory.push();
}

function buildRowElement(row, index, ownerArray, path) {
    row.id ??= newComponentId();
    const el = document.createElement('div');
    el.dataset.componentId = row.id;
    el.className = 'brow' + (row.t === 'group' ? ' brow-group' : '');
    el.draggable = true;

    el.addEventListener('dragstart', (ev) => {
        ev.stopPropagation(); // a nested row starting its own drag must not also start its container's
        blockDragFrom = { array: ownerArray, index };
        ev.dataTransfer.effectAllowed = 'move';
        requestAnimationFrame(() => el.classList.add('dragging')); // after the browser has taken its drag snapshot
    });
    el.addEventListener('dragend', () => {
        el.classList.remove('dragging', 'drop-above', 'drop-below');
        blockDragFrom = null;
    });
    el.addEventListener('dragover', (ev) => {
        ev.preventDefault();
        const above = ev.clientY - el.getBoundingClientRect().top < el.offsetHeight / 2;
        el.classList.toggle('drop-above', above);
        el.classList.toggle('drop-below', !above);
    });
    el.addEventListener('dragleave', () => el.classList.remove('drop-above', 'drop-below'));
    el.addEventListener('drop', (ev) => {
        ev.preventDefault();
        ev.stopPropagation();
        const before = el.classList.contains('drop-above');
        el.classList.remove('drop-above', 'drop-below');
        const insertAt = index + (before ? 0 : 1);

        const block = ev.dataTransfer.getData('text/block');
        if (block) {
            if (path.length > 1) return;
            addRow(block, insertAt);
            return;
        }

        if (!blockDragFrom || blockDragFrom.array !== ownerArray || blockDragFrom.index === index) return;
        const from = blockDragFrom.index;
        const [moved] = ownerArray.splice(from, 1);
        ownerArray.splice(from < insertAt ? insertAt - 1 : insertAt, 0, moved);
        renderCanvas();
    });

    const head = document.createElement('div');
    head.className = 'brow-head';
    const type = document.createElement('span');
    type.className = 'brow-type';
    type.innerText = row.t;
    const actions = document.createElement('div');
    actions.className = 'brow-actions';

    const mkBtn = (label, fn, title) => {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = 'btn btn-outline btn-sm';
        b.innerText = label;
        if (title) {
            b.title = title;
            b.setAttribute('aria-label', title);
        }
        b.onclick = fn;
        actions.appendChild(b);
    };
    if (path.length === 1 && (row.t === 'row' || row.t === 'group'))
        mkBtn(row.t === 'row' ? 'Group' : 'Ungroup', () => {
            row.t = row.t === 'row' ? 'group' : 'row';
            if (row.t === 'group') row.title ||= 'Group';
            renderCanvas();
            focusRow(row.id, row.t === 'group' ? '.brow-fields input' : '.brow-head button');
        });
    if (row.t === 'row' || row.t === 'group') {
        const presetSel = document.createElement('select');
        presetSel.className = 'input input-sm';
        presetSel.setAttribute('aria-label', 'Column layout');
        presetSel.innerHTML = [
            ['', 'Preset…'],
            ['12', '1 column'],
            ['6-6', '2 columns (half)'],
            ['4-4-4', '3 columns (thirds)'],
            ['3-3-3-3', '4 columns (quarters)'],
            ['8-4', '2 columns (main/side)']
        ]
            .map(([v, l]) => `<option value="${v}">${l}</option>`)
            .join('');
        presetSel.onchange = () => {
            applyRowPreset(row, presetSel.value);
            presetSel.value = '';
        };
        actions.appendChild(presetSel);
        mkBtn('+ col', () => {
            row.cols.push(emptyCol());
            renderCanvas();
            focusRow(row.id, '.bcol:last-child .bcol-controls select');
        });
    }
    if (row.t === 'container')
        mkBtn('+ row', () => {
            row.rows.push({
                t: 'row',
                cols: [emptyCol()]
            });
            renderCanvas();
            focusRow(row.rows.at(-1).id, '.brow-head button');
        });
    mkBtn('↑', () => moveRowIn(ownerArray, index, -1), 'Move up');
    mkBtn('↓', () => moveRowIn(ownerArray, index, 1), 'Move down');
    mkBtn(
        '✕',
        () => {
            ownerArray.splice(index, 1);
            renderCanvas(true);
            const next = ownerArray[index] || ownerArray[index - 1];
            if (next) focusRow(next.id, '.brow-head button');
            else document.querySelector('#paletteFields li')?.focus();
        },
        'Remove'
    );

    head.appendChild(type);
    head.appendChild(actions);
    el.appendChild(head);

    el.appendChild(rowFields(row));

    if (row.t === 'container') {
        if (!Array.isArray(row.rows)) row.rows = [];
        el.appendChild(labeledInput('Section title', row, 'title', 'Section'));
        const body = document.createElement('div');
        body.className = 'brow-container-rows';
        row.rows.forEach((nrow, nri) => body.appendChild(buildRowElement(nrow, nri, row.rows, [...path, nri])));
        if (!row.rows.length) {
            const empty = document.createElement('div');
            empty.className = 'canvas-empty';
            empty.innerText = 'Use "+ row" to add this section\'s first row.';
            body.appendChild(empty);
        }
        el.appendChild(body);
    } else if (row.t === 'row' || row.t === 'group') {
        const body = document.createElement('div');
        body.className = 'brow-cols';
        row.cols.forEach((col, ci) => body.appendChild(renderColumn(row, [...path, ci], col, ci)));
        el.appendChild(body);
    }
    return el;
}

function applyRowPreset(row, preset) {
    if (!preset) return;
    const allFields = row.cols.flatMap((c) => c.items);
    const spans = preset.split('-').map(Number);
    row.cols = spans.map((w, idx) => ({
        t: 'col',
        w,
        items: idx === 0 ? allFields : []
    }));
    renderCanvas();
    focusRow(row.id, '.brow-actions select');
}

function setBuilderViewport(size, btn) {
    document.querySelectorAll('#builderViewport .seg-btn').forEach((b) => b.classList.remove('active'));
    if (btn) btn.classList.add('active');
    const canvas = document.getElementById('layoutCanvas');
    canvas.classList.remove('tablet', 'mobile');
    if (size !== 'desktop') canvas.classList.add(size);
}

function createHistory(undoBtnId, redoBtnId) {
    let stack = [];
    let index = -1;
    let suppress = false;
    let getState = () => null;
    let applyState = () => {};

    function sync() {
        const undoBtn = document.getElementById(undoBtnId);
        const redoBtn = document.getElementById(redoBtnId);
        if (undoBtn) undoBtn.disabled = index <= 0;
        if (redoBtn) redoBtn.disabled = index >= stack.length - 1;
    }

    function restore(target) {
        if (target < 0 || target >= stack.length) return;
        index = target;
        suppress = true;
        applyState(JSON.parse(stack[target]));
        suppress = false;
        sync();
    }

    return {
        bind(get, apply) {
            getState = get;
            applyState = apply;
        },
        reset() {
            stack = [];
            index = -1;
            sync();
        },
        push() {
            if (suppress) return;
            const snap = JSON.stringify(getState());
            if (stack[index] === snap) {
                sync();
                return;
            }
            stack = stack.slice(0, index + 1);
            stack.push(snap);
            index++;
            sync();
        },
        undo: () => restore(index - 1),
        redo: () => restore(index + 1)
    };
}

const layoutHistory = createHistory('builderUndo', 'builderRedo');
layoutHistory.bind(
    () => layout,
    (v) => {
        layout = v;
        renderCanvas();
    }
);
function resetLayoutHistory() {
    layoutHistory.reset();
}
function undoLayout() {
    layoutHistory.undo();
}
function redoLayout() {
    layoutHistory.redo();
}

const listColumnsHistory = createHistory('listUndo', 'listRedo');
listColumnsHistory.bind(
    () => listColumns,
    (v) => {
        listColumns = v;
        renderListBuilder();
    }
);
function resetListColumnsHistory() {
    listColumnsHistory.reset();
}
function undoListColumns() {
    listColumnsHistory.undo();
}
function redoListColumns() {
    listColumnsHistory.redo();
}

const lookupResultHistory = createHistory('lookupResultUndo', 'lookupResultRedo');
lookupResultHistory.bind(
    () => lookupResultOrder,
    (v) => {
        lookupResultOrder = v;
        renderLookupResultBuilder();
    }
);
function resetLookupResultHistory() {
    lookupResultHistory.reset();
}
function undoLookupResult() {
    lookupResultHistory.undo();
}
function redoLookupResult() {
    lookupResultHistory.redo();
}

const COL_WIDTHS = [
    [12, 'Full'],
    [9, 'Three quarters'],
    [8, 'Two thirds'],
    [6, 'Half'],
    [4, 'One third'],
    [3, 'One quarter']
];

function colAtPath(path) {
    const ci = path[path.length - 1];
    const row =
        path.length === 2
            ? layout.rows[path[0]]
            : (layout.rows[path[0]] || {}).rows && layout.rows[path[0]].rows[path[1]];
    return row && row.cols && row.cols[ci];
}

function renderColumn(row, path, col, ci) {
    const colEl = document.createElement('div');
    colEl.className = 'bcol';
    colEl.style.flexGrow = col.w || 12;

    function dropFieldAt(ev, targetIndex) {
        const field = ev.dataTransfer.getData('text/field');
        if (!field) return;

        let moved = null;
        try {
            moved = JSON.parse(ev.dataTransfer.getData('text/movefield') || 'null');
        } catch (e) {}

        if (!moved && focusFormField(field)) return;
        if (moved && JSON.stringify(moved.path) === JSON.stringify(path)) {
            const fromIdx = col.items.indexOf(field);
            if (fromIdx === -1) {
                renderCanvas();
                return;
            }
            col.items.splice(fromIdx, 1);
            let insertAt = targetIndex === undefined ? col.items.length : targetIndex;
            if (fromIdx < insertAt) insertAt--; // removing the source first shifts every later index down by one
            col.items.splice(insertAt, 0, field);
            renderCanvas();
            return;
        }

        if (moved) {
            const src = colAtPath(moved.path);
            if (src) {
                const idx = src.items.indexOf(field);
                if (idx >= 0) removeFieldFrom(src, idx);
            }
        }
        col.items.splice(targetIndex === undefined ? col.items.length : targetIndex, 0, field);
        renderCanvas();
    }

    colEl.addEventListener('dragover', (ev) => {
        ev.preventDefault();
        ev.stopPropagation();
        colEl.classList.add('drop-hover');
    });
    colEl.addEventListener('dragleave', (ev) => {
        if (ev.relatedTarget && colEl.contains(ev.relatedTarget)) return;
        colEl.classList.remove('drop-hover');
    });
    colEl.addEventListener('drop', (ev) => {
        ev.preventDefault();
        ev.stopPropagation();
        colEl.classList.remove('drop-hover');
        dropFieldAt(ev, undefined);
    });

    col.items.forEach((item, itemIdx) => {
        const chip = document.createElement('span');
        chip.className = 'chip';
        const edit = ui.button(layout.fieldSettings?.[item]?.label || item, () => fieldProperties(item, col, row), {
            variant: 'btn-ghost',
            size: 'btn-sm'
        });
        edit.dataset.fieldName = item;
        edit.setAttribute('aria-label', 'Edit ' + item);
        chip.append(edit);
        if (col.items.length > 1)
            moveControls(chip, col.items, itemIdx, () => {
                renderCanvas();
                focusFormField(item);
            });
        chip.draggable = true;
        chip.addEventListener('dragstart', (ev) => {
            ev.stopPropagation();
            ev.dataTransfer.setData('text/field', item);
            ev.dataTransfer.setData(
                'text/movefield',
                JSON.stringify({
                    path
                })
            );
        });
        chip.addEventListener('dragend', () => {
            document.querySelectorAll('.chip.drop-before').forEach((c) => c.classList.remove('drop-before'));
            document.querySelectorAll('.bcol.drop-hover').forEach((c) => c.classList.remove('drop-hover'));
        });
        chip.addEventListener('dragover', (ev) => {
            ev.preventDefault();
            ev.stopPropagation();
            chip.classList.add('drop-before');
        });
        chip.addEventListener('dragleave', (ev) => {
            ev.stopPropagation();
            if (ev.relatedTarget && chip.contains(ev.relatedTarget)) return;
            chip.classList.remove('drop-before');
        });
        chip.addEventListener('drop', (ev) => {
            ev.preventDefault();
            ev.stopPropagation();
            chip.classList.remove('drop-before');
            colEl.classList.remove('drop-hover');
            dropFieldAt(ev, itemIdx);
        });
        const x = ui.button(
            'Remove',
            () => {
                const at = formColumns().findIndex((c) => c.column === col);
                removeFieldFrom(col, itemIdx);
                renderCanvas(true);
                const columns = document.querySelectorAll('#layoutCanvas .bcol');
                (
                    columns[Math.min(at, columns.length - 1)]?.querySelector('button,select') ||
                    document.querySelector('#paletteFields li')
                )?.focus();
            },
            { variant: 'btn-ghost', size: 'btn-sm' }
        );
        x.setAttribute('aria-label', 'Remove ' + item);
        chip.appendChild(x);
        colEl.appendChild(chip);
    });

    if (!col.items.length) {
        const hint = document.createElement('span');
        hint.className = 'drop-hint';
        hint.innerText = 'Drop field here';
        colEl.appendChild(hint);
    }

    const controls = document.createElement('div');
    controls.className = 'bcol-controls';
    const widthSel = document.createElement('select');
    widthSel.className = 'input input-sm';
    widthSel.setAttribute('aria-label', 'Column width');
    widthSel.innerHTML = COL_WIDTHS.map(([v, l]) => `<option value="${v}">${l}</option>`).join('');
    widthSel.value = col.w || 12;
    widthSel.onchange = () => {
        col.w = Number(widthSel.value);
        colEl.style.flexGrow = col.w;
        saveLayoutSnapshot();
    };
    controls.appendChild(widthSel);
    if (row.cols.length > 1) {
        const rm = document.createElement('button');
        rm.type = 'button';
        rm.className = 'btn btn-ghost btn-sm';
        rm.setAttribute('aria-label', 'Remove column');
        rm.innerText = '−';
        rm.onclick = () => {
            row.cols.splice(ci, 1);
            renderCanvas(true);
            focusRow(row.id, '.bcol-controls select');
        };
        controls.appendChild(rm);
    }
    colEl.appendChild(controls);
    return colEl;
}

/* designer wiring */

document.getElementById('formLayout').addEventListener('input', () => {
    formSession.invalidLayout = true;
});
document.getElementById('formLayout').addEventListener('change', (ev) => {
    const previous = layout;
    try {
        const p = JSON.parse(ev.target.value);
        if (!p || !Array.isArray(p.rows)) throw new Error();
        layout = p;
        renderCanvas();
        formSession.invalidLayout = false;
    } catch {
        const text = ev.target.value;
        layout = previous;
        renderCanvas();
        ev.target.value = text;
        formSession.invalidLayout = true;
        ui.toast('Fix the layout JSON before saving.', 'error');
    }
});

document.querySelectorAll('.builder-palette [data-block]').forEach((li) => {
    li.addEventListener('dragstart', (ev) => ev.dataTransfer.setData('text/block', li.dataset.block));
    paletteChoice(li, () => addRow(li.dataset.block, layout.rows.length));
});

(function wireCanvasDrops() {
    const canvas = document.getElementById('layoutCanvas');
    canvas.addEventListener('dragover', (ev) => ev.preventDefault());
    canvas.addEventListener('drop', (ev) => {
        ev.preventDefault();
        const block = ev.dataTransfer.getData('text/block');
        if (block) {
            addRow(block, layout.rows.length);
            return;
        }
        const field = ev.dataTransfer.getData('text/field');
        if (field) addFormField(field);
    });
})();

(function wireSuccessRedirectTest() {
    const input = document.getElementById('formSuccessRedirect');
    input.closest('.input-group').appendChild(testExprButton(() => input.value));
})();

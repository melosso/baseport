let formsAll = [];
let formEditingId = null;
let formSession = null;
let formKind = 'form';
let formActions = ['submit'];
let formConfigDraft = {};
let formTableFields = [];
let fileBuckets = [];
let relatedForms = [];
let formTableIsProxy = false;
let layout = {
    rows: []
};
let formOriginalSnapshot = null; // set once the editor finishes loading; hasUnsavedFormChanges diffs against it
let blockDragFrom = null; // { array, index } of the canvas block currently being dragged, same-array reorder only

const ACTION_HINTS = {
    submit: 'Collects answers and saves each one as a record.',
    lookup: 'Finds one record by a value the visitor already knows.',
    both: 'Visitors can find a record or send a new one.',
    list: 'Shows records in a table with search and pages.'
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

    const shown = formsAll.filter((f) => !filter || f.kind === filter);
    document.getElementById('formsEmpty').classList.toggle('hidden', shown.length > 0);
    document.getElementById('formsEmpty').innerText = filter
        ? `No ${filter === 'list' ? 'lists' : 'forms'} yet.`
        : 'No forms yet. Create one to get started.';
    document.getElementById('formsSummary').textContent = `${shown.length} form${shown.length === 1 ? '' : 's'}`;
}

function copyEmbed(src) {
    ui.copyValue(`<script src="${src}"></script>`);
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
    workspaceMode('settings');
    document.getElementById('formAudienceHint').textContent = '';
    document.getElementById('formDeleteBtn').classList.add('hidden');
    document.getElementById('formEditorTitle').innerText = 'New form';
    document.getElementById('formEditorHint').innerText = 'The form starts with the fields of the table you choose.';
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
    const hasFiles = currentTables.find((t) => t.id === editor.tableId)?.fields?.some((f) => f.dataType === 'file');
    if (hasFiles) {
        const buckets = await ui.send('/api/_admin/buckets', { method: 'GET', failure: 'Could not load the buckets.' });
        if (session !== formSession) return;
        fileBuckets = (buckets || []).filter((b) => b.visibility === 'private');
    }
    relatedForms = [];
    const linked = currentTables.some((t) => t.fields?.some((f) => refTargetId(f.optionsJson) === editor.tableId));
    if (linked && editor.kind === 'form') {
        const sources = await ui.send('/api/_admin/apps/sources', {
            method: 'GET',
            failure: 'Could not load the related forms.'
        });
        if (session !== formSession) return;
        relatedForms = (sources?.rows || []).filter(
            (s) => s.parentTableId === editor.tableId && s.formId !== editor.id
        );
    }
    showDraft(editor, response.headers.get('ETag'));
}

function showDraft(editor, tag) {
    const doc = editor.document;
    formSession = { editor, tag, history: [], index: -1 };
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
    document.querySelectorAll('#formSettings .form-section').forEach((section) => (section.open = false));
    document.getElementById('builderViewport').value = 'desktop';
    setBuilderViewport();
    layout = structuredClone(doc.layout);
    if (Array.isArray(layout))
        layout = {
            rows: layout.map((items) =>
                Array.isArray(items)
                    ? {
                          t: 'row',
                          cols: items.map((item) => ({
                              t: 'col',
                              w: Math.max(1, Math.floor(12 / items.length)),
                              items: item === 'spacer' ? [] : [item]
                          }))
                      }
                    : items
            )
        };
    loadTableFields(editor.tableId);
    applyFormShape(editor.kind, doc.actions);
    applyKindConfig(doc.config, doc.distribution);
    formSession.originalConfig = doc.config;
    formSession.initialConfig = structuredClone(editorConfig());
    formSession.initialLayout = JSON.stringify(layout);
    formSession.originalLayout = doc.layout;
    formSession.ready = true;
    rememberFormEdit();
    showDesign();
    document.getElementById('formEditor').classList.remove('hidden');
    formOriginalSnapshot = JSON.stringify(formSnapshot());
    updateFormState();
}

function closeFormEditor() {
    formSession?.testMessage?.remove();
    document.getElementById('formCanvas').replaceChildren();
    document.getElementById('formPanel').replaceChildren();
    document.getElementById('formEditor').removeAttribute('data-editing');
    if (formSession?.ready && document.querySelector('.sheet')) ui.closeSheet();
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
        ? 'Owners see only the fields on this form.'
        : formKind === 'list'
          ? ACTION_HINTS.list
          : doesSubmit && doesLookup
            ? ACTION_HINTS.both
            : ACTION_HINTS[formActions[0]] || '';

    if (formKind === 'form' && !formSession?.ready) renderCanvas();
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
    const distribution = formDistribution();
    applyFormShape(formKind, picked);
    applyKindConfig(formConfigDraft, distribution);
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
        'Visitors need a field to search by. Mark one as identifier in the table.'
    );
    document.getElementById('lookupMatchFields').onchange = () => syncLookupOnboardNav();
    lookupResultOrder = (cfg.resultFields || []).filter((n) => selectableFields().some((f) => f.name === n));
    renderLookupResultBuilder();
    checkGrid(
        'listSearchFields',
        selectableFields(),
        cfg.searchFields?.length ? cfg.searchFields : cfg.columns || [],
        'This table has no visible fields yet.'
    );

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

function formDistribution() {
    return document.getElementById('formAudience')?.value === 'apps' ? 'apps' : 'standalone';
}

function renderFormAccess(cfg, distribution) {
    const panel = document.getElementById('formAccess');
    const owned = formActions.includes('view') || !!cfg.ownerField;
    const availability = ui.field('Audience', {
        id: 'formAudience',
        type: 'select',
        value: distribution === 'apps' ? 'apps' : cfg.audience || 'public',
        options: [
            ['public', 'Public'],
            ['authenticated', 'Sign-in required'],
            ['apps', 'Only in apps']
        ]
    });
    availability.ctrl.addEventListener('change', () => {
        renderFormAccess(editorConfig(), formDistribution());
        document.getElementById('formAudience').focus();
    });
    panel.replaceChildren(availability);
    const parents = formTableFields.filter((f) => f.dataType === 'reference');
    if (distribution === 'apps' && formKind === 'form' && (parents.length || cfg.parentField))
        panel.append(
            ui.field('Submitted', {
                id: 'formParentField',
                type: 'select',
                value: cfg.parentField || '',
                options: [
                    ['', 'On its own'],
                    ...parents.map((f) => {
                        const table = currentTables.find((t) => t.id === refTargetId(f.optionsJson))?.name || f.name;
                        return [f.name, `With a ${table} form, through ${f.label || f.name}`];
                    }),
                    ...(cfg.parentField && !parents.some((f) => f.name === cfg.parentField)
                        ? [[cfg.parentField, cfg.parentField + ' (unavailable)']]
                        : [])
                ],
                help: cfg.parentField ? 'Publish this form, then select it under Linked records in another form.' : ''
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
    const audience = document.getElementById('formAudience')?.value || 'public';
    const cfg = { audience: audience === 'apps' ? 'authenticated' : audience };
    const parent = audience === 'apps' && document.getElementById('formParentField')?.value;
    if (parent) cfg.parentField = parent;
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

function applyKindConfig(cfg, distribution) {
    renderFormAccess(cfg, distribution);
    formConfigDraft = cfg || {};
    renderFormPricing();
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
    document.getElementById('formSubmitLabel').value = cfg.submitLabel || '';
    document.getElementById('formSuccessMessage').value = cfg.successMessage || '';
    document.getElementById('formHourlyLimit').value = cfg.hourlyLimit || '';
    // Settings in use are never hidden behind a closed section.
    const used = {
        formLimits: cfg.hourlyLimit,
        formPricingSection: cfg.pricing,
        formStructure: cfg.onSuccessRedirect,
        listMore: cfg.filters?.length || cfg.sortField || cfg.sortDir === 'asc' || (cfg.pageSize || 25) !== 25,
        listAdvanced: cfg.actions?.length
    };
    for (const [id, value] of Object.entries(used)) if (value) document.getElementById(id).open = true;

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
        remove.className = 'icon-btn danger';
        remove.innerHTML = ui.icon('x');
        remove.setAttribute('aria-label', 'Remove');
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
    rememberFormEdit();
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
        remove.className = 'icon-btn danger';
        remove.innerHTML = ui.icon('x');
        remove.setAttribute('aria-label', 'Remove');
        moveControls(actions, listColumns, index, (to) => {
            renderListBuilder();
            canvas.children[to].querySelector('button:enabled')?.focus();
        });
        remove.setAttribute('aria-label', 'Remove ' + col.name);
        remove.onclick = () => {
            listColumns.splice(index, 1);
            setColumnSearch(col.name, false);
            renderListBuilder();
            document.querySelector('#listPalette li[role=button]')?.focus();
        };
        actions.appendChild(remove);
        head.appendChild(label);
        head.appendChild(actions);
        row.appendChild(head);

        const renderRow = document.createElement('label');
        renderRow.className = 'brow-field-label';
        renderRow.innerText = 'Display expression';
        const input = document.createElement('input');
        input.className = 'input input-sm mono';
        input.value = col.render || '';
        input.placeholder = `'<strong>' + data.${col.name} + '</strong>'`;
        input.oninput = () => {
            col.render = input.value.trim();
        };
        renderRow.appendChild(input);
        row.append(ui.section('Advanced', col.render, renderRow));

        wireColumnDrag(row);
        canvas.appendChild(row);
    });
}

function renderListBuilder() {
    renderListPalette();
    renderListCanvas();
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
        rm.className = 'icon-btn danger';
        rm.title = 'Remove action';
        rm.innerHTML = ui.icon('x');
        rm.setAttribute('aria-label', 'Remove');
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

// Search follows the columns, so removing a column also stops visitors from searching it.
function setColumnSearch(name, on) {
    const box = [...document.querySelectorAll('#listSearchFields input')].find((input) => input.value === name);
    if (box) box.checked = on;
}

function insertColumn(name, at) {
    if (listColumns.some((c) => c.name === name)) return;
    listColumns.splice(at === undefined ? listColumns.length : at, 0, {
        name,
        render: ''
    });
    setColumnSearch(name, true);
    renderListBuilder();
    rememberFormEdit();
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

    let value = document.createElement('input');

    function syncToField() {
        const next = document.createElement('input');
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
            const options = parseFieldOptions(chosen?.optionsJson);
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
            value = select;
            return;
        }
        next.className = 'input filter-value';
        next.type = numeric ? 'number' : 'text';
        next.placeholder = numeric ? '0' : 'Value';
        next.value = value.value;
        value.replaceWith(next);
        value = next;
    }

    field.onchange = syncToField;
    value.value = f.value || '';

    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'icon-btn danger';
    remove.innerHTML = ui.icon('x');
    remove.setAttribute('aria-label', 'Remove');
    remove.title = 'Remove filter';
    remove.onclick = () => {
        const all = collectListFilters();
        all.splice(index, 1);
        renderListFilters(all);
    };

    row.append(field, op, value, remove);
    op.value = f.op || 'eq';
    syncToField();
    op.value = f.op || op.value;
    return row;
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
            cfg.submitLabel = document.getElementById('formSubmitLabel').value.trim();
            cfg.successMessage = document.getElementById('formSuccessMessage').value.trim();
            const limit = document.getElementById('formHourlyLimit').value.trim();
            if (limit) cfg.hourlyLimit = Number(limit);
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
    const { ownerField, statusField, editableStatuses, parentField, ...other } = formConfigDraft;
    const result = { ...other, ...collectConfig(), ...collectFormAccess() };
    // Keep omitted defaults and values that older controls cannot express.
    for (const [key, value] of Object.entries(formSession?.initialConfig || {})) {
        if (JSON.stringify(value) !== JSON.stringify(result[key])) continue;
        if (Object.hasOwn(formSession.originalConfig, key)) result[key] = formSession.originalConfig[key];
        else delete result[key];
    }
    return result;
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
        layout:
            formKind === 'list' || JSON.stringify(layout) === formSession.initialLayout
                ? formSession.originalLayout
                : layout,
        config: editorConfig(),
        distribution: formDistribution()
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
    toggle('formDescriptionRow', !creating);
    toggle('formActions', !creating && formKind === 'form');
    toggle('formNoTables', creating && !currentTables.length);
    toggle('formSetup', !creating || currentTables.length);
    toggle('formConflict', conflict);
    document.querySelector('#formLive [data-click=withdrawForm]')?.toggleAttribute('disabled', !!conflict);
    toggle('formLive', editor?.isPublished);
    toggle('formReviewBtn', !creating && !conflict);
    toggle('formPreviewBtn', !creating);
    toggle('formHistoryBtn', editor?.latestVersion);
    toggle('saveFormBtn', !conflict && (creating || dirty));
    toggle('discardFormBtn', !conflict && !creating && dirty);
    const save = document.getElementById('saveFormBtn');
    save.innerText = creating ? 'Create draft' : failed ? 'Retry save' : 'Save draft';
    save.classList.toggle('btn-outline', !creating);
    document.getElementById('discardFormBtn').disabled = !!(saving || busy);
    save.disabled = !!(saving || busy || (creating && !currentTables.length));
    document.getElementById('formDeleteBtn').disabled = !!(conflict || saving);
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
    document.getElementById('formAudienceHint').textContent =
        {
            authenticated: ' · Sign-in required',
            apps: ' · Only in apps'
        }[document.getElementById('formAudience')?.value] || ' · Public';
    document
        .querySelectorAll('#formLive [data-live]')
        .forEach((button) => button.classList.toggle('hidden', editor.distribution === 'apps'));
    document.getElementById('formEditorHint').innerText = editor.isPublished
        ? editor.latestVersion
            ? `Live v${editor.latestVersion}`
            : 'Live'
        : editor.latestVersion
          ? 'Unpublished'
          : 'Draft';
    document.getElementById('formReviewBtn').innerText = dirty
        ? 'Save and review'
        : editor.diagnostics?.length
          ? `Review (${editor.diagnostics.length})`
          : 'Review';
    document.getElementById('formReviewBtn').disabled =
        !dirty && editor.isPublished && !editor.hasDraft && !editor.diagnostics?.length;
    document.getElementById('formPreviewBtn').disabled = !!formSession.invalidLayout;
}

function formChanged() {
    if (formSession?.editor && !formSession.busy) updateFormState();
}

async function discardFormChanges() {
    const session = formSession;
    const discard = await ui.confirm({
        title: 'Discard changes?',
        message: 'This restores the last saved draft.',
        confirmLabel: 'Discard',
        danger: true
    });
    if (discard && session === formSession && !session.saving) showDraft(session.editor, session.tag);
}

for (const event of ['input', 'change', 'click', 'drop']) {
    document.getElementById('formEditor').addEventListener(
        event,
        (e) => {
            if (event === 'click' && !e.target.closest('#formSettings, #formActions')) return;
            const session = formSession;
            if (e.target.closest('#formWorkspace,#builderViewport') || !session?.ready) return;
            queueMicrotask(() => {
                if (session !== formSession) return;
                if (event !== 'input' && !session.invalidLayout) rememberFormEdit();
                if (session.mode === 'design' && e.target.id === 'formTitle') drawDesign();
                formChanged();
            });
        },
        true
    );
}

// A restored browser history entry must never bring back sample answers.
window.addEventListener('pagehide', () => {
    if (formSession?.mode === 'test') showDesign();
});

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
    if (session !== formSession) return null;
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
        if (session === formSession) ui.toast('Could not save the draft. Check your connection and retry.', 'error');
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
    if (at >= 0) removeLayoutRow(layout.rows, at);
}

function removeLayoutRow(rows, index) {
    const [removed] = rows.splice(index, 1);
    if (removed.step && rows[index] && !rows[index].step) rows[index].step = removed.step;
}

function workspaceMode(mode) {
    const session = formSession;
    session.mode = mode;
    const editing = !!session.editor;
    const settings = mode === 'settings';
    const testing = mode === 'test';
    document.getElementById('formEditor').toggleAttribute('data-editing', editing);
    document.getElementById('formOptions').hidden = !settings;
    document.getElementById('formTools').hidden = !editing;
    document.getElementById('formWorkspace').hidden = settings;
    document.getElementById('formPanel').hidden = testing;
    document.getElementById('formAdd').hidden =
        settings || testing || formKind === 'list' || !formActions.some((a) => a === 'submit' || a === 'view');
    document.getElementById('formTitle').readOnly = testing;
    document.getElementById('formOptionsBtn').textContent = settings ? 'Design' : 'Settings';
    document.getElementById('formPreviewBtn').textContent = testing ? 'Design' : 'Test';
    document.getElementById('builderViewport').hidden = settings;
    document.getElementById('formHistoryTools').hidden = testing;
    document.getElementById('formReviewBtn').hidden = testing;
    if (!testing) {
        session.testMessage?.remove();
        session.paint = null;
        session.preview = null;
        document.getElementById('formCanvas').replaceChildren();
    }
}

function moreFormTools() {
    const body = ui.el('div');
    const device = document.getElementById('builderViewport');
    if (!device.hidden) {
        const size = ui.field('Device width', {
            type: 'select',
            value: device.value,
            options: [...device.options].map((o) => [o.value, o.textContent])
        });
        size.ctrl.onchange = () => {
            device.value = size.ctrl.value;
            setBuilderViewport();
            ui.closeSheet();
        };
        body.append(size);
    }
    const actions = ui.el('div', 'row');
    for (const id of formSession.mode === 'test' ? ['formOptionsBtn'] : ['formOptionsBtn', 'formHistoryBtn']) {
        const button = document.getElementById(id);
        if (!button.classList.contains('hidden'))
            actions.append(
                ui.button(
                    button.textContent,
                    () => {
                        ui.closeSheet();
                        button.click();
                    },
                    { variant: 'btn-outline' }
                )
            );
    }
    if (formSession.mode !== 'test' && formSession.editor.isPublished && formSession.editor.distribution !== 'apps')
        actions.append(
            ui.button('Open live form', openLiveForm, { variant: 'btn-outline' }),
            ui.button('Copy live link', copyLiveForm, { variant: 'btn-outline' })
        );
    body.append(actions);
    ui.sheet('More', body, null, { trackChanges: false });
}

function toggleFormSettings() {
    if (formSession.invalidLayout) return ui.toast('Fix the layout JSON before changing the design.', 'error');
    if (formSession.mode === 'settings') return showDesign();
    if (formKind === 'form') renderCanvas();
    workspaceMode('settings');
    document.getElementById('formAudience').focus();
}

function openStructure(id) {
    workspaceMode('settings');
    document.getElementById('formStructure').open = true;
    if (id) focusRow(id, '.brow-head button');
    else document.querySelector('#formStructure summary').focus();
}

function designFields() {
    return selectableFields().map((field) => {
        const settings = layout.fieldSettings?.[field.name];
        return {
            ...field,
            label: settings?.label || field.label || field.name,
            helpText: settings?.helpText ?? field.helpText,
            defaultValue: field.dataType === 'password' ? '' : (settings?.defaultValue ?? field.defaultValue),
            isRequired: !!(field.isRequired || settings?.required),
            isReadOnly: !!(field.isReadOnly || settings?.readOnly)
        };
    });
}

function fileStorageHelp(id) {
    const bucket = fileBuckets.find((b) => b.id === id);
    if (bucket) return `${fileTypes(bucket.accept)}, up to ${bucket.maxMegabytes} MB. Applies to new uploads.`;
    if (id) return 'This bucket no longer exists. Choose another one.';
    return fileBuckets.length ? 'Applies to new uploads.' : 'Create a private bucket in Settings to use it here.';
}

function fileTypes(accept) {
    return accept?.length ? accept.map((e) => e.slice(1).toUpperCase()).join(', ') : 'No file types';
}

function selectedField() {
    const selected = formSession?.selection;
    if (!selected) return;
    const field = formTableFields.find((f) => f.id === selected.fieldId);
    const name = field?.name ?? selected.missing;
    const locations = formColumns().filter((c) => c.column.items.includes(name));
    const at = locations.find((c) => c.row.id === selected.rowId) || locations[0];
    if (at) return { ...at, name, field };
}

function selectedBlock() {
    const id = formSession?.selection?.blockId;
    return id && layout.rows.find((row) => row.id === id);
}

function selectDesignBlock(id, open = true) {
    formSession.selection = { blockId: id };
    let button;
    for (const control of document.querySelectorAll('#formCanvas :is([data-field-name], [data-block-id])')) {
        const active = control.dataset.blockId === id;
        control.setAttribute('aria-pressed', String(active));
        if (active) button = control;
    }
    button?.focus({ preventScroll: true });
    button?.scrollIntoView({ block: 'nearest' });
    if (!open) return;
    formSession.preview = null;
    if (id === SUBMIT_BLOCK) submitProperties();
    else blockProperties(selectedBlock());
}

function selectDesignField(name, rowId, open = true) {
    const field = formTableFields.find((f) => f.name === name);
    formSession.selection = field ? { rowId, fieldId: field.id } : { rowId, missing: name };
    const selected = selectedField();
    if (!selected) return;
    let button;
    for (const control of document.querySelectorAll('#formCanvas [data-block-id]'))
        control.setAttribute('aria-pressed', 'false');
    for (const control of document.querySelectorAll('#formCanvas [data-field-name]')) {
        const active =
            control.dataset.fieldName === name &&
            control.closest('[data-component-id]').dataset.componentId === selected.row.id;
        control.setAttribute('aria-pressed', String(active));
        if (active) button = control;
    }
    button?.focus();
    if (open) {
        formSession.preview = null;
        fieldProperties(name, selected.column, selected.row);
    }
    return button;
}

function designTarget(row, name, example) {
    const wrap = ui.el('div');
    wrap.dataset.designField = '';
    if (!example.children.length) example.textContent = name + ' (unavailable)';
    const button = ui.button('', () => selectDesignField(name, row.id));
    button.className = '';
    button.draggable = true;
    button.dataset.fieldName = name;
    button.setAttribute(
        'aria-label',
        'Edit ' + (example.querySelector('label, .baseport-readonly-label')?.firstChild?.textContent || name)
    );
    const selected = selectedField();
    button.setAttribute('aria-pressed', String(selected?.name === name && selected.row.id === row.id));
    wrap.append(example, button);
    return wrap;
}

function blockTarget(node, id, label) {
    const wrap = ui.el('div');
    wrap.dataset.designField = '';
    node.inert = true;
    const button = ui.button('', () => selectDesignBlock(id));
    button.className = '';
    button.dataset.blockId = id;
    button.setAttribute('aria-label', 'Edit ' + label);
    button.setAttribute('aria-pressed', String(formSession.selection?.blockId === id));
    wrap.append(node, button);
    return wrap;
}

function blockName(row) {
    return BLOCKS[row.t]?.[0] || 'Block';
}

async function paintForm(schema, update, design) {
    const canvas = document.getElementById('formCanvas');
    const session = formSession;
    const token = (session.paint = {});
    const target = ui.el('div');
    try {
        await window.Baseport.previewForm(target, schema, update, design, (message, kind) => {
            session.testMessage?.remove();
            session.testMessage = ui.toast(message, kind);
            return session.testMessage;
        });
    } catch {
        if (session === formSession && session.paint === token)
            ui.toast('Could not render this draft. Check the layout in Settings.', 'error');
        return false;
    }
    if (session !== formSession || session.paint !== token || (!design && !session.preview)) return false;
    canvas.classList.add('baseport-embed');
    canvas.replaceChildren(...target.childNodes);
    return true;
}

function drawDesign() {
    const fields = designFields();
    const doc = formSnapshot();
    const form = { ...doc, kind: formKind, layoutJson: JSON.stringify(layout), configJson: JSON.stringify(doc.config) };
    const childTables = layout.rows
        .filter((r) => r.t === 'child_table')
        .map((r) => {
            const table = currentTables.find((t) => t.id === r.table);
            return (
                table && {
                    id: table.id,
                    componentId: r.id,
                    name: relatedForms.find((s) => s.formId === r.form)?.title || table.name,
                    form: r.form && { form: {} },
                    min: r.min,
                    max: r.max,
                    columns: table.fields.filter((f) => r.columns?.includes(f.name))
                }
            );
        })
        .filter(Boolean);
    return paintForm({ form, table: { fields, childTables } }, null, {
        field: designTarget,
        block(node, row) {
            if (row.t === 'row' || row.t === 'group') return node;
            if (row.t !== 'container') return blockTarget(node, row.id, blockName(row).toLowerCase());
            const button = ui.button('Edit section', () => selectDesignBlock(row.id), {
                variant: 'btn-ghost',
                size: 'btn-sm'
            });
            button.dataset.blockId = row.id;
            button.setAttribute('aria-pressed', String(formSession.selection?.blockId === row.id));
            node.prepend(button);
            return node;
        },
        slot(row, index) {
            const button = ui.button(
                'Add a field',
                () => {
                    formSession.selection = { slot: { rowId: row.id, index } };
                    showFormAdd();
                },
                { variant: 'btn-outline' }
            );
            button.dataset.slot = index;
            return button;
        },
        submit: (button) => blockTarget(button, SUBMIT_BLOCK, 'submit button'),
        repair(row) {
            const known = BLOCKS[row.t];
            const button = ui.button(known ? 'Set up ' + known[0].toLowerCase() : 'Repair block', () =>
                known ? selectDesignBlock(row.id) : openStructure(row.id)
            );
            button.dataset.repair = '';
            if (known) button.dataset.blockId = row.id;
            return button;
        },
        condition(node, row) {
            const note = ui.el('div', '', { textContent: conditionSummary(row, fields) });
            note.dataset.condition = '';
            node.prepend(note);
        }
    });
}

async function showDesign(focus = false) {
    workspaceMode('design');
    if (!(await drawDesign())) return;
    const current = selectedField();
    if (current && !window.matchMedia('(max-width: 1023px)').matches) {
        fieldProperties(current.name, current.column, current.row, false);
    } else if (selectedBlock() && !window.matchMedia('(max-width: 1023px)').matches) {
        blockProperties(selectedBlock(), false);
    } else showFormAdd(false);
    if (focus && selectedBlock()) selectDesignBlock(selectedBlock().id, false);
    else if (focus && current) selectDesignField(current.name, current.row.id, false);
    else if (focus) document.getElementById('formAdd').focus();
}

function formToolPanel(title, body, open) {
    const panel = document.getElementById('formPanel');
    panel.replaceChildren();
    if (open && window.matchMedia('(max-width: 1023px)').matches) {
        ui.sheet(title, body, null, {
            trackChanges: false,
            restoreFocus: () => {
                if (title === 'Properties') rememberFormEdit();
                const current = selectedField();
                const block = formSession?.selection?.blockId;
                if (current && title === 'Properties') selectDesignField(current.name, current.row.id, false);
                else if (block && title === 'Properties') selectDesignBlock(block, false);
                else document.getElementById('formAdd').focus({ preventScroll: true });
            }
        });
    } else {
        panel.append(ui.el('h3', '', { textContent: title }), body);
        panel.scrollTop = 0;
    }
}

function showFormAdd(open = true) {
    const session = formSession;
    if (open) session.preview = null;
    const body = ui.el('div');
    if (formKind === 'list' || !formActions.some((a) => a === 'submit' || a === 'view')) {
        const list = formKind === 'list';
        body.append(ui.button(list ? 'Edit columns and filters' : 'Edit lookup fields', toggleFormSettings));
        return formToolPanel(list ? 'List' : 'Lookup', body, open);
    }
    const current = selectedField();
    const slot = session.selection?.slot;
    const column = slot && allRows().find((row) => row.id === slot.rowId)?.cols[slot.index];
    const search = ui.field('Search fields and components', { type: 'search' });
    const items = ui.el('ul', 'palette-list');
    const components = ui.el('ul', 'palette-list');
    const used = new Set(formColumns().flatMap((c) => c.column.items));
    for (const row of layout.rows) if (row.t === 'line_items') used.add(row.field);
    const choice = (list, title, hint, run) => {
        const item = ui.el('li', 'palette-item');
        item.append(ui.el('div', '', { textContent: title }), ui.el('small', 'muted', { textContent: hint }));
        paletteChoice(item, () => {
            if (session !== formSession) return;
            ui.closeSheet();
            run();
        });
        list.append(item);
        return item;
    };
    for (const field of designFields()) {
        const name = field.name;
        const placed = used.has(name);
        const item = choice(
            items,
            field.label,
            [field.label !== name && name, field.dataType, placed && 'On form'].filter(Boolean).join(' · '),
            () => {
                if (placed) {
                    const line = layout.rows.find((r) => r.t === 'line_items' && r.field === name);
                    return line ? openStructure(line.id) : selectDesignField(name);
                }
                let row = current?.row;
                const items = current?.column.items;
                const at = items?.indexOf(current.name);
                if (column) {
                    column.items.push(name);
                    row = { id: slot.rowId };
                } else if (items && at < items.length - 1) {
                    items.splice(at + 1, 0, name);
                } else {
                    const parent = layout.rows.find((r) => r.rows?.includes(row));
                    const rows = parent?.rows || layout.rows;
                    const index = row ? rows.indexOf(row) + 1 : blockIndex();
                    row = { id: newComponentId(), t: 'row', cols: [{ ...emptyCol(), items: [name] }] };
                    rows.splice(index, 0, row);
                }
                session.selection = { rowId: row.id, fieldId: field.id };
                commitDesign();
            }
        );
        if (!placed) {
            item.draggable = true;
            item.addEventListener('dragstart', (event) => event.dataTransfer.setData('text/field', name));
        }
    }
    for (const [type, [title, hint]] of Object.entries(BLOCKS))
        choice(components, title, hint, () => {
            const row = newBlock(type);
            layout.rows.splice(blockIndex(), 0, row);
            session.selection = type === 'group' ? { slot: { rowId: row.id, index: 0 } } : { blockId: row.id };
            commitDesign(true);
        });
    const none = ui.el('div', '', { hidden: true });
    const tableId = document.getElementById('formTable').value;
    none.append(
        ui.el('p', 'muted', { textContent: 'No match. Add new fields to the table first.' }),
        ui.button('Open table', () => navigate(`/tables/${tableId}`), { variant: 'btn-outline' })
    );
    search.ctrl.oninput = () => {
        const all = [...items.children, ...components.children];
        for (const item of all) item.hidden = !item.textContent.toLowerCase().includes(search.ctrl.value.toLowerCase());
        none.hidden = all.some((item) => !item.hidden);
    };
    body.append(search);
    if (current)
        body.append(
            ui.el('p', 'muted', {
                textContent:
                    'New items appear below ' +
                    (layout.fieldSettings?.[current.name]?.label || current.field?.label || current.name)
            })
        );
    body.append(none, items, ui.el('h3', '', { textContent: 'Components' }), components);
    formToolPanel('Fields', body, open);
    if (open) search.ctrl.focus();
}

async function commitDesign(edit = false) {
    ui.closeSheet();
    renderCanvas();
    formChanged();
    await showDesign(true);
    // The phone layout has no side panel, so a new block opens its settings.
    if (edit && selectedBlock()) selectDesignBlock(selectedBlock().id);
}

const SUBMIT_BLOCK = 'submit';

const BLOCKS = {
    text: ['Text', 'A heading or instructions'],
    group: ['Group', 'Fields in a titled box'],
    container: ['Section', 'Rows that show or hide together'],
    line_items: ['Line items', 'Rows saved in a list field'],
    child_table: ['Linked records', 'Rows saved in another table'],
    subtotal: ['Calculated value', 'A result based on the answers'],
    button: ['Button', 'Submit, clear, cancel or open a link'],
    button_bar: ['Button bar', 'Several buttons on one line']
};

function allRows() {
    return layout.rows.flatMap((row) => [row, ...(row.rows || [])]);
}

// New items go below the selected item, or at the end.
function blockIndex() {
    const slot = formSession.selection?.slot;
    const current = selectedField()?.row || selectedBlock() || (slot && allRows().find((row) => row.id === slot.rowId));
    const at = layout.rows.findIndex((row) => row === current || row.rows?.includes(current));
    return current && at >= 0 ? at + 1 : layout.rows.length;
}

function blockProperties(row, open = true) {
    const session = formSession;
    const body = ui.el('div', 'block-properties');
    const at = layout.rows.indexOf(row);
    const changed = () => {
        if (session !== formSession) return;
        saveLayoutSnapshot();
        drawDesign();
        formChanged();
    };
    body.append(ui.el('p', 'muted', { textContent: blockName(row) }));
    if (row.t === 'container') body.append(labeledInput('Section title', row, 'title', 'Section'));
    body.append(rowFields(row));
    body.addEventListener('input', () => queueMicrotask(changed));
    body.addEventListener('change', (event) => {
        // Some choices show other settings.
        if (!event.target.matches('select')) return queueMicrotask(changed);
        const index = [...body.querySelectorAll('select')].indexOf(event.target);
        queueMicrotask(() => {
            changed();
            const next = blockProperties(row, 'replace');
            next.querySelectorAll('select')[index]?.focus();
        });
    });
    body.addEventListener('click', (event) => {
        if (event.target.closest('button') && !event.target.closest('[data-block-actions]')) queueMicrotask(changed);
    });
    const actions = ui.el('div', 'row');
    actions.dataset.blockActions = '';
    actions.append(body.querySelector('[data-condition]'));
    const move = (offset) => {
        layout.rows.splice(at + offset, 0, layout.rows.splice(at, 1)[0]);
        commitDesign();
    };
    const up = ui.button('Move up', () => move(-1), { variant: 'btn-outline' });
    const down = ui.button('Move down', () => move(1), { variant: 'btn-outline' });
    up.disabled = at === 0;
    down.disabled = at === layout.rows.length - 1;
    actions.append(
        up,
        down,
        ui.button(
            'Remove',
            () => {
                removeLayoutRow(layout.rows, at);
                formSession.selection = null;
                renderCanvas(true);
                commitDesign();
            },
            { variant: 'btn-outline btn-danger' }
        )
    );
    body.append(actions);
    const sheet = document.querySelector('.sheet .block-properties');
    if (open === 'replace' && sheet) sheet.replaceWith(body);
    else formToolPanel('Properties', body, open === true);
    if (open === true) body.querySelector('input, select, textarea')?.focus();
    return body;
}

function submitProperties() {
    const body = ui.el('div');
    body.append(ui.el('p', 'muted', { textContent: 'Submit button' }));
    for (const [label, id, options] of [
        ['Button text', 'formSubmitLabel', { placeholder: 'Submit' }],
        ['Message after sending', 'formSuccessMessage', { type: 'textarea', placeholder: 'Your answers were sent.' }]
    ]) {
        const setting = document.getElementById(id);
        const field = ui.field(label, { ...options, value: setting.value });
        field.ctrl.maxLength = setting.maxLength;
        field.ctrl.oninput = () => {
            setting.value = field.ctrl.value;
            drawDesign();
            formChanged();
        };
        field.ctrl.onchange = rememberFormEdit;
        body.append(field);
    }
    formToolPanel('Properties', body, true);
    body.querySelector('input').focus();
}

function confirmFieldMove(from, to, beside = false) {
    const condition = (row) =>
        [layout.rows.find((b) => b.rows?.includes(row))?.showIf, row?.showIf].filter(Boolean).join(' && ');
    const changes = [];
    if (condition(from) !== condition(to))
        changes.push('Moving this field changes when it appears. It will use the destination’s conditions.');
    if (beside && to.cols.length > 1) changes.push('All fields alongside the destination will use equal widths.');
    return !changes.length || ui.confirm({ title: 'Move field?', message: changes.join(' '), confirmLabel: 'Move' });
}

function stepSettings(body, row) {
    if (!layout.rows.includes(row)) return;
    const designing = formSession.mode === 'design';
    const title = ui.field('Step title', {
        value: row.step?.title,
        placeholder: 'Start a step here',
        help: designing ? 'A title starts a new step here. Clear it to remove the step.' : ''
    });
    title.ctrl.maxLength = 120;
    const actions = ui.el('div', 'row');
    const move = (offset) => {
        const steps = [];
        for (const block of layout.rows) {
            if (!steps.length || block.step) steps.push([]);
            steps.at(-1).push(block);
        }
        const index = steps.findIndex((blocks) => blocks[0] === row);
        // Give the unnamed first step its own anchor before moving it away from the start.
        steps[0][0].step ??= { id: newComponentId(), title: 'Your details' };
        steps.splice(index + offset, 0, ...steps.splice(index, 1));
        layout.rows = steps.flat();
        if (designing) commitDesign();
        else {
            renderCanvas();
            formChanged();
            focusRow(row.id, '[data-step-title]');
        }
    };
    const earlier = ui.button('Move step up', () => move(-1), { variant: 'btn-outline', size: 'btn-sm' });
    const later = ui.button('Move step down', () => move(1), { variant: 'btn-outline', size: 'btn-sm' });
    actions.append(earlier, later);
    function refresh() {
        const index = layout.rows.indexOf(row);
        earlier.disabled = index === 0;
        later.disabled = !layout.rows.slice(index + 1).some((block) => block.step);
        actions.hidden = !row.step || (earlier.disabled && later.disabled);
    }
    title.ctrl.dataset.stepTitle = '';
    title.ctrl.oninput = () => {
        const text = title.ctrl.value.trim();
        if (text) {
            row.step ??= { id: newComponentId() };
            row.step.title = text;
        } else delete row.step;
        refresh();
        if (designing) drawDesign();
        formChanged();
    };
    title.ctrl.onchange = () => (designing ? renderCanvas() : saveLayoutSnapshot());
    refresh();
    body.append(title, actions);
}

function placedFields() {
    return formColumns().flatMap((c) => c.column.items.map((key) => ({ ...c, key })));
}

function removeDesignField(name) {
    const fields = placedFields();
    const index = fields.findIndex((f) => f.key === name);
    const { column } = fields[index];
    const next = fields[index + 1] || fields[index - 1];
    removeFieldFrom(column, column.items.indexOf(name));
    if (layout.fieldSettings) {
        delete layout.fieldSettings[name];
        if (!Object.keys(layout.fieldSettings).length) delete layout.fieldSettings;
    }
    const field = formTableFields.find((f) => f.name === next?.key);
    formSession.selection = next && { rowId: next.row.id, fieldId: field?.id, missing: next.key };
    commitDesign();
}

// Moves a placed field, or adds a new one, next to another field.
async function placeDesignField(name, targetName, position) {
    const session = formSession;
    const fields = placedFields();
    const from = fields.find((f) => f.key === name);
    const to = fields.find((f) => f.key === targetName);
    if (!to || name === targetName) return;
    const beside = position === 'beside';
    if (from) {
        if (!(await confirmFieldMove(from.row, to.row, beside)) || session !== formSession) return;
        const { column, row } = from;
        if (row === to.row) column.items.splice(column.items.indexOf(name), 1);
        else removeFieldFrom(column, column.items.indexOf(name));
        if (!column.items.length && row.cols.length > 1 && column !== to.column)
            row.cols.splice(row.cols.indexOf(column), 1);
    }
    if (beside) {
        to.row.cols.splice(to.row.cols.indexOf(to.column) + 1, 0, { ...emptyCol(), items: [name] });
        for (const col of to.row.cols) col.w = Math.max(1, Math.floor(12 / to.row.cols.length));
    } else to.column.items.splice(to.column.items.indexOf(targetName) + (position === 'after' ? 1 : 0), 0, name);
    session.selection = { rowId: to.row.id, fieldId: formTableFields.find((f) => f.name === name)?.id, missing: name };
    commitDesign();
}

async function dropInSlot(name, rowId, index) {
    const session = formSession;
    const row = allRows().find((r) => r.id === rowId);
    const from = placedFields().find((f) => f.key === name);
    if (from) {
        if (!(await confirmFieldMove(from.row, row)) || session !== formSession) return;
        removeFieldFrom(from.column, from.column.items.indexOf(name));
    }
    row.cols[index].items.push(name);
    session.selection = { rowId, fieldId: formTableFields.find((f) => f.name === name)?.id, missing: name };
    commitDesign();
}

function designMenu(event) {
    const block = event.target.closest('[data-design-field]')?.querySelector('[data-block-id]');
    const at = block && layout.rows.findIndex((row) => row.id === block.dataset.blockId);
    if (block && at >= 0 && formSession?.mode === 'design') {
        event.preventDefault();
        const row = layout.rows[at];
        selectDesignBlock(row.id, false);
        const swap = (offset) =>
            layout.rows[at + offset] &&
            (() => {
                layout.rows.splice(at + offset, 0, layout.rows.splice(at, 1)[0]);
                commitDesign();
            });
        return ui.menu(event, [
            ['Edit', () => selectDesignBlock(row.id)],
            ['Move up', swap(-1)],
            ['Move down', swap(1)],
            ['Conditions', () => editCondition(row)],
            [
                'Remove',
                () => {
                    removeLayoutRow(layout.rows, at);
                    formSession.selection = null;
                    commitDesign();
                }
            ]
        ]);
    }
    const button = event.target.closest('[data-design-field]')?.querySelector('[data-field-name]');
    if (!button || formSession?.mode !== 'design') return;
    event.preventDefault();
    const name = button.dataset.fieldName;
    selectDesignField(name, button.closest('[data-component-id]').dataset.componentId, false);
    const fields = placedFields();
    const index = fields.findIndex((f) => f.key === name);
    if (index < 0) return;
    const { row } = fields[index];
    const move = (offset, position) =>
        fields[index + offset] && (() => placeDesignField(name, fields[index + offset].key, position));
    ui.menu(event, [
        ['Edit', () => selectDesignField(name, row.id)],
        ['Move up', move(-1, 'before')],
        ['Move down', move(1, 'after')],
        ['Conditions', () => editCondition(row)],
        ['Remove', () => removeDesignField(name)]
    ]);
}

function dropPosition(event, target) {
    const box = target.getBoundingClientRect();
    if (event.clientX > box.right - box.width / 4) return 'beside';
    return event.clientY < box.top + box.height / 2 ? 'before' : 'after';
}

(function wireDesignCanvas() {
    const canvas = document.getElementById('formCanvas');
    const clear = () => canvas.querySelectorAll('[data-drop]').forEach((el) => delete el.dataset.drop);
    const accepts = (event) =>
        formSession?.mode === 'design' && formKind === 'form' && event.dataTransfer.types.includes('text/field');
    canvas.addEventListener('contextmenu', designMenu);
    canvas.addEventListener('dragstart', (event) => {
        const name = event.target.dataset?.fieldName;
        if (name && formSession?.mode === 'design') event.dataTransfer.setData('text/field', name);
    });
    canvas.addEventListener('dragover', (event) => {
        if (!accepts(event)) return;
        event.preventDefault();
        const target = event.target.closest('[data-design-field]:has([data-field-name])');
        clear();
        if (target) target.dataset.drop = dropPosition(event, target);
    });
    canvas.addEventListener('dragleave', (event) => {
        if (!canvas.contains(event.relatedTarget)) clear();
    });
    canvas.addEventListener('dragend', clear);
    canvas.addEventListener('drop', (event) => {
        if (!accepts(event)) return;
        event.preventDefault();
        clear();
        const name = event.dataTransfer.getData('text/field');
        const target = event.target.closest('[data-design-field]:has([data-field-name])');
        const slot = event.target.closest('[data-slot]');
        if (slot) dropInSlot(name, slot.closest('[data-component-id]').dataset.componentId, Number(slot.dataset.slot));
        else if (target)
            placeDesignField(
                name,
                target.querySelector('[data-field-name]').dataset.fieldName,
                dropPosition(event, target)
            );
        else if (!placedFields().length && designFields().some((f) => f.name === name)) {
            layout.rows.push({ id: newComponentId(), t: 'row', cols: [{ ...emptyCol(), items: [name] }] });
            commitDesign();
        }
    });
})();

function designActions(body, name, column, row) {
    const fields = placedFields();
    const labels = new Map(designFields().map((f) => [f.name, f.label]));
    const targets = fields.filter((f) => f.key !== name);
    const commands = ui.el('div', 'row');
    commands.dataset.fieldActions = '';
    const remove = ui.button('Remove', () => removeDesignField(name), { variant: 'btn-outline btn-danger' });
    const move = ui.el('div');
    move.hidden = true;
    if (targets.length) {
        const position = ui.field('Position', {
            type: 'select',
            value: 'after',
            options: [
                ['before', 'Before'],
                ['after', 'After'],
                ['beside', 'Beside']
            ]
        });
        const target = ui.field('Destination', {
            type: 'select',
            value: targets[0].key,
            options: targets.map((f) => [f.key, labels.get(f.key) || f.key])
        });
        move.append(
            position,
            target,
            ui.button('Move field', () => placeDesignField(name, target.ctrl.value, position.ctrl.value))
        );
        commands.append(
            ui.button(
                'Move',
                () => {
                    move.hidden = !move.hidden;
                    if (!move.hidden) position.ctrl.focus();
                },
                { variant: 'btn-outline' }
            )
        );
    }
    commands.append(
        ui.button('Conditions', () => editCondition(row), { variant: 'btn-outline' }),
        remove
    );
    body.append(commands, move);
    if (row.cols.length > 1) {
        const width = ui.field('Width', {
            type: 'select',
            value: column.w,
            options: COL_WIDTHS.filter(([n]) => n < 12 || n === column.w)
        });
        width.ctrl.onchange = () => {
            column.w = Number(width.ctrl.value);
            if (row.cols.length === 2 && column.w < 12) row.cols.find((c) => c !== column).w = 12 - column.w;
            commitDesign();
        };
        body.append(width);
    }
    if (row.cols.flatMap((c) => c.items).length > 1)
        body.append(ui.el('p', 'muted', { textContent: 'Conditions apply to all fields in this group.' }));
    if (layout.rows.includes(row)) {
        const title = ui.field('Group title', { value: row.t === 'group' ? row.title : '', placeholder: 'No group' });
        title.ctrl.oninput = () => {
            row.title = title.ctrl.value;
            row.t = row.title ? 'group' : 'row';
            drawDesign();
            formChanged();
        };
        title.ctrl.onchange = () => renderCanvas();
        body.append(title);
        stepSettings(body, row);
    }
}

function fieldProperties(name, column, row, open = true) {
    const session = formSession;
    const field = formTableFields.find((f) => f.name === name);
    const designing = session.mode === 'design';
    if (!field && !designing) return ui.toast('Remove this unavailable field and choose a replacement.', 'error');
    if (!field) {
        const repair = ui.el('div');
        repair.append(
            ui.button('Repair in layout', () => {
                ui.closeSheet();
                openStructure(row.id);
            })
        );
        return formToolPanel('Unavailable field · ' + name, repair, open);
    }
    const settings = Object.hasOwn(layout.fieldSettings || {}, name) ? layout.fieldSettings[name] || {} : {};
    const body = ui.el('div');
    const label = ui.field('Label', { value: settings.label, placeholder: field.label || name });
    const help = ui.field('Help text', { value: settings.helpText, placeholder: field.helpText });
    const columns = formColumns();
    const location =
        !designing &&
        ui.field('Move to', {
            type: 'select',
            value: columns.findIndex((c) => c.column === column),
            options: [...columns.map((c, i) => [i, c.label]), ['new', 'New row']]
        });
    if (designing) body.append(ui.el('p', 'muted', { textContent: field.name + ' · ' + field.dataType }));
    body.append(label, help);
    if (!designing) body.append(location);
    const controlled = field.isReadOnly || COMPUTED_TYPES.includes(field.dataType);
    let required, readOnly, initial, reference, bucket;
    const more = ui.section(
        'More options',
        settings.defaultValue || settings.referenceLabel || settings.bucket || settings.readOnly
    );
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
            more.append(reference);
        } else if (field.dataType === 'file' && !formTableIsProxy) {
            bucket = ui.field('Store files in', {
                type: 'select',
                value: settings.bucket || '',
                options: [
                    ['', 'Database'],
                    ...fileBuckets.map((b) => [b.id, 'Private bucket · ' + b.name]),
                    ...(settings.bucket && !fileBuckets.some((b) => b.id === settings.bucket)
                        ? [[settings.bucket, 'Unavailable bucket']]
                        : [])
                ],
                help: fileStorageHelp(settings.bucket)
            });
            bucket.ctrl.addEventListener('change', () => {
                bucket.querySelector('.field-help').textContent = fileStorageHelp(bucket.ctrl.value);
            });
            more.append(bucket);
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
                      ? parseFieldOptions(field.optionsJson).map((v) => [v, v])
                      : null;
            initial = ui.field('Default value', {
                value: settings.defaultValue,
                placeholder: field.defaultValue || 'Use table default',
                ...(options && { type: 'select', options: [['', 'Use table default'], ...options] })
            });
            more.append(initial);
        }
        const conditional = row.showIf || layout.rows.some((parent) => parent.showIf && parent.rows?.includes(row));
        required = ui.field(conditional && !field.isRequired ? 'Required when visible' : 'Required', {
            type: 'checkbox',
            value: field.isRequired || settings.required,
            help: field.isRequired ? 'Required by the table.' : ''
        });
        required.ctrl.disabled = field.isRequired;
        readOnly = ui.field('Read only', { type: 'checkbox', value: settings.readOnly });
        more.append(readOnly);
        body.append(required, more);
    }
    function update(changed) {
        const next = { ...layout.fieldSettings?.[name] };
        for (const [key, control] of Object.entries({
            label,
            helpText: help,
            defaultValue: initial,
            referenceLabel: reference,
            bucket,
            required,
            readOnly
        })) {
            if (!control || control.ctrl.disabled || (changed && changed !== control)) continue;
            const value = control.ctrl.type === 'checkbox' ? control.ctrl.checked : control.ctrl.value;
            if (value) next[key] = value;
            else delete next[key];
        }
        if (Object.keys(next).length) layout.fieldSettings = { ...layout.fieldSettings, [name]: next };
        else if (layout.fieldSettings) {
            delete layout.fieldSettings[name];
            if (!Object.keys(layout.fieldSettings).length) delete layout.fieldSettings;
        }
    }
    if (designing) {
        for (const control of [label, help, initial, reference, bucket, required, readOnly].filter(Boolean)) {
            control.ctrl.oninput = () => {
                if (session !== formSession) return;
                update(control);
                drawDesign();
                formChanged();
            };
            control.ctrl.onchange = () => {
                if (session !== formSession) return;
                update(control);
                saveLayoutSnapshot();
                formChanged();
            };
        }
        designActions(body, name, column, row);
        formToolPanel('Properties', body, open);
        if (open) label.ctrl.focus();
        return;
    }
    const actions = ui.el('div', 'row');
    actions.append(
        ui.button('Cancel', ui.closeSheet, { variant: 'btn-outline' }),
        ui.button('Apply', async () => {
            const target = columns[location.ctrl.value];
            if (!(await confirmFieldMove(row, target?.row)) || session !== formSession) return;
            update();
            const destination = target?.column;
            if (destination !== column) {
                removeFieldFrom(column, column.items.indexOf(name));
                if (destination) destination.items.push(name);
                else layout.rows.push({ t: 'row', cols: [{ ...emptyCol(), items: [name] }] });
            }
            ui.closeSheet();
            renderCanvas();
            focusFormField(name);
            formChanged();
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

function newBlock(type) {
    let row;
    if (type === 'text') row = { t: 'text', title: '', text: 'Add your instructions here.' };
    else if (type === 'group')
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
    return row && { id: newComponentId(), ...row };
}

function addRow(type, atIndex) {
    const row = newBlock(type);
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
                    sample: {}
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

function conditionSummary(row, fields) {
    const rule = simpleCondition(row.showIf);
    if (!rule) return 'Visibility depends on an expression.';
    const label = fields.find((f) => f.name === rule.name)?.label || rule.name;
    return 'Visible when ' + label + ' is “' + rule.value + '”';
}

function editCondition(row) {
    const session = formSession;
    const available = new Set(
        formColumns()
            .filter((c) => c.row !== row && !row.rows?.includes(c.row))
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
    const names = row.cols?.flatMap((col) => col.items) || [];
    const group = names.length > 1 || row.t === 'container' || row.t === 'group';
    const prompt = group ? 'Show this group when' : names.length ? 'Show this field when' : 'Show this component when';
    const source = ui.field(prompt, {
        type: 'select',
        value: selected,
        options: [
            ['', 'Always visible'],
            ...choices.map((f) => ['field:' + f.name, layout.fieldSettings?.[f.name]?.label || f.label || f.name]),
            ['advanced', 'Advanced expression']
        ]
    });
    const body = ui.el('div');
    const target = names.map(
        (name) => layout.fieldSettings?.[name]?.label || formTableFields.find((f) => f.name === name)?.label || name
    );
    if (target.length)
        body.append(ui.el('p', 'muted', { textContent: group ? 'Applies to ' + target.join(', ') : target[0] }));
    const draft = { showIf: row.showIf };
    const expression = labeledInput('Expression', draft, 'showIf', "data.Country === 'Other'");
    expression.appendChild(testExprButton(() => draft.showIf));
    attachFieldExprAutocomplete(expression.querySelector('input'), () => formTableFields.map((f) => f.name));
    let expected;
    const update = () => {
        expected?.remove();
        expected = null;
        expression.hidden = source.ctrl.value !== 'advanced';
        const field = choices.find((f) => 'field:' + f.name === source.ctrl.value);
        if (!field) return;
        const value = current?.name === field.name ? current.value : '';
        const options = field.dataType === 'select' ? parseFieldOptions(field.optionsJson) : [];
        if (options.length && value && !options.includes(value)) options.push(value);
        expected = ui.field('Answer is', {
            value,
            ...(options.length && {
                type: 'select',
                options: [['', 'Choose an answer'], ...options.map((v) => [v, v])]
            })
        });
        body.append(expected);
    };
    body.append(source, expression);
    source.ctrl.onchange = update;
    update();
    const actions = ui.el('div', 'row');
    actions.append(
        ui.button('Cancel', ui.closeSheet, { variant: 'btn-outline' }),
        ui.button('Apply conditions', () => {
            if (session !== formSession) return;
            const key = source.ctrl.value;
            if (expected && !expected.ctrl.value.trim()) {
                expected.ctrl.focus();
                return ui.toast('Choose or enter the answer that makes this visible.', 'error');
            }
            if (key === 'advanced' && !draft.showIf?.trim()) {
                expression.querySelector('input').focus();
                return ui.toast('Enter an expression or choose Always visible.', 'error');
            }
            row.showIf =
                key === 'advanced'
                    ? draft.showIf
                    : key
                      ? 'data.' + key.slice(6) + ' === ' + JSON.stringify(expected.ctrl.value)
                      : '';
            if (session.mode === 'design') return commitDesign();
            ui.closeSheet();
            renderCanvas();
            focusRow(row.id, '[data-condition]');
            formChanged();
        })
    );
    ui.sheet('Conditions', body, actions);
}

function focusRow(id, selector) {
    document.querySelector(`#layoutCanvas [data-component-id="${CSS.escape(id)}"] ${selector}`)?.focus();
}

function rowFields(row) {
    const div = document.createElement('div');
    div.className = 'brow-fields';
    const visibility = ui.button('Conditions', () => editCondition(row), { variant: 'btn-outline', size: 'btn-sm' });
    if (row.showIf) visibility.title = conditionSummary(row, designFields());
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

    if (row.t === 'text') {
        div.appendChild(labeledInput('Heading', row, 'title', 'Optional'));
        const text = ui.field('Text', { type: 'textarea', value: row.text });
        text.ctrl.maxLength = 2000;
        text.ctrl.oninput = () => {
            row.text = text.ctrl.value;
        };
        text.ctrl.onchange = saveLayoutSnapshot;
        div.appendChild(text);
    } else if (row.t === 'subtotal') {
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
            hint.innerText = 'No list field with columns yet. Add one to the table first.';
            div.appendChild(hint);
        } else {
            const lab = document.createElement('label');
            lab.className = 'brow-field-label';
            lab.innerText = 'Line-item field';
            const sel = document.createElement('select');
            sel.className = 'input input-sm';
            sel.innerHTML =
                '<option value="">Choose a field</option>' +
                candidates
                    .map(
                        (f) =>
                            `<option value="${escapeHtml(f.name)}" ${row.field === f.name ? 'selected' : ''}>${escapeHtml(f.label || f.name)}</option>`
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
    if (row.t === 'line_items' || row.t === 'child_table') {
        const title = ui.field('Section title', { value: row.title, placeholder: 'Use the field or table name' });
        title.ctrl.oninput = () => {
            if (title.ctrl.value.trim()) row.title = title.ctrl.value.trim();
            else delete row.title;
        };
        title.ctrl.onchange = saveLayoutSnapshot;
        div.append(title);
    }
    stepSettings(div, row);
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
    if (relatedForms.length || row.form) relatedFormPicker(wrap, row);
    if (!row.form) childColumnsEditor(wrap, row);
    const limits = document.createElement('div');
    limits.className = 'brow-fields';
    for (const [label, key, lowest] of [
        ['Fewest rows', 'min', 0],
        ['Most rows', 'max', 1]
    ]) {
        const field = ui.field(label, { type: 'number', value: row[key] ?? '', placeholder: 'No limit' });
        field.ctrl.min = lowest;
        field.ctrl.max = 127;
        field.ctrl.oninput = () => {
            if (field.ctrl.value === '') delete row[key];
            else row[key] = Number(field.ctrl.value);
        };
        field.ctrl.onchange = saveLayoutSnapshot;
        limits.append(field);
    }
    wrap.append(limits);
    return wrap;
}

function relatedFormPicker(wrap, row) {
    const source = relatedForms.find((s) => s.formId === row.form);
    const use = (next) => {
        if (next) {
            row.form = next.formId;
            row.release = next.releaseId;
            row.table = next.tableId;
            row.refField = next.parentField;
            row.columns = next.fields.slice();
        } else {
            delete row.form;
            delete row.release;
        }
        renderCanvas();
        focusRow(row.id, '[data-related-form]');
    };
    const choice = ui.field('Row form', {
        type: 'select',
        value: row.form || '',
        options: [
            ['', 'Columns of a table'],
            ...relatedForms.map((s) => [s.formId, s.title]),
            ...(row.form && !source ? [[row.form, 'Withdrawn form']] : [])
        ],
        help:
            row.form && source?.releaseId === row.release
                ? `Version ${source.version}`
                : row.form
                  ? 'Uses an older version'
                  : ''
    });
    choice.ctrl.dataset.relatedForm = '';
    choice.ctrl.onchange = () => use(relatedForms.find((s) => s.formId === choice.ctrl.value));
    wrap.append(choice);
    if (source && source.releaseId !== row.release)
        wrap.append(
            ui.button(`Use version ${source.version}`, () => use(source), { variant: 'btn-outline', size: 'btn-sm' })
        );
}

function childColumnsEditor(wrap, row) {
    const candidates = childTableCandidates();
    if (!candidates.length) {
        const hint = document.createElement('p');
        hint.className = 'muted field-hint';
        hint.innerText = 'No table links to this one yet. Add a reference field there first.';
        wrap.appendChild(hint);
        return;
    }

    const tableLab = document.createElement('label');
    tableLab.className = 'brow-field-label';
    tableLab.innerText = 'Child table';
    const tableSel = document.createElement('select');
    tableSel.className = 'input input-sm';
    tableSel.innerHTML =
        '<option value="">Choose a table</option>' +
        candidates
            .map(
                (t) => `<option value="${t.id}" ${row.table === t.id ? 'selected' : ''}>${escapeHtml(t.name)}</option>`
            )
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

    const refLab = document.createElement('label');
    refLab.className = 'brow-field-label';
    refLab.innerText = 'Reference field';
    const refSel = document.createElement('select');
    refSel.className = 'input input-sm';
    refSel.innerHTML =
        '<option value="">Choose a reference</option>' +
        refCandidates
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

    const colsLab = document.createElement('label');
    colsLab.className = 'brow-field-label';
    colsLab.innerText = 'Columns';
    wrap.appendChild(colsLab);
    (childTable ? childTable.fields || [] : [])
        .filter((f) => !f.isHidden && f.name !== row.refField)
        .forEach((f) => {
            const check = document.createElement('label');
            check.className = 'check-inline';
            check.innerHTML = `<input type="checkbox" value="${escapeHtml(f.name)}" ${row.columns?.includes(f.name) ? 'checked' : ''}> ${escapeHtml(f.label || f.name)}`;
            check.querySelector('input').onchange = (ev) => {
                row.columns = ev.target.checked
                    ? [...(row.columns || []), f.name]
                    : row.columns.filter((c) => c !== f.name);
            };
            wrap.appendChild(check);
        });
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
            rm.className = 'icon-btn danger';
            rm.title = 'Remove button';
            rm.innerHTML = ui.icon('x');
            rm.setAttribute('aria-label', 'Remove');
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
    addBtn.innerText = 'Add button';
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
    rememberFormEdit();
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
    type.innerText = row.t === 'row' ? 'Row' : blockName(row);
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
        mkBtn('Add column', () => {
            row.cols.push(emptyCol());
            renderCanvas();
            focusRow(row.id, '.bcol:last-child .bcol-controls select');
        });
    }
    if (row.t === 'container')
        mkBtn('Add row', () => {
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
            removeLayoutRow(ownerArray, index);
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

function setBuilderViewport() {
    document.getElementById('formStage').className = document.getElementById('builderViewport').value;
}

function syncFormHistory() {
    const { history, index } = formSession;
    document.getElementById('builderUndo').disabled = index <= 0;
    document.getElementById('builderRedo').disabled = index >= history.length - 1;
}

function rememberFormEdit() {
    const session = formSession;
    if (!session?.ready || session.invalidLayout || session.restoring) return;
    const state = JSON.stringify({ ...formSnapshot(), layout });
    if (session.history[session.index] === state) return;
    session.history.length = session.index + 1;
    session.history.push(state);
    if (session.history.length > 100) session.history.shift();
    session.index = session.history.length - 1;
    syncFormHistory();
}

function restoreFormEdit(offset) {
    const session = formSession;
    const next = session.index + offset;
    if (!session.history[next] || session.mode === 'test' || session.busy) return;
    if (session.invalidLayout) return ui.toast('Fix the layout JSON before changing the design.', 'error');
    const doc = JSON.parse(session.history[next]);
    const old = formColumns().flatMap((c) => c.column.items);
    const selected = selectedField();
    layout = doc.layout;
    const names = formColumns().flatMap((c) => c.column.items);
    const restored = names.find((name) => !old.includes(name));
    const name =
        restored ||
        (selected && !names.includes(selected.name) && names[Math.min(old.indexOf(selected.name), names.length - 1)]);
    if (name) session.selection = { fieldId: formTableFields.find((f) => f.name === name)?.id, missing: name };
    session.restoring = true;
    try {
        document.getElementById('formTitle').value = doc.title;
        document.getElementById('formDescription').value = doc.description;
        applyFormShape(formKind, doc.actions);
        applyKindConfig(doc.config, doc.distribution);
        if (formKind === 'form') renderCanvas();
        session.index = next;
        syncFormHistory();
    } finally {
        session.restoring = false;
    }
    if (session.mode === 'design') showDesign(true);
    formChanged();
}

function undoLayout() {
    restoreFormEdit(-1);
}

function redoLayout() {
    restoreFormEdit(1);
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

    async function dropFieldAt(ev, targetIndex) {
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
            const from = formColumns().find((c) => c.column === src);
            const session = formSession;
            if (
                !from ||
                !src.items.includes(field) ||
                !(await confirmFieldMove(from.row, row)) ||
                session !== formSession
            )
                return;
            removeFieldFrom(src, src.items.indexOf(field));
        }
        col.items.splice(targetIndex === undefined ? col.items.length : targetIndex, 0, field);
        renderCanvas();
        formChanged();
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

document.addEventListener('keydown', (event) => {
    if ((event.ctrlKey || event.metaKey) && event.key === 's' && formSession) {
        event.preventDefault();
        if (hasUnsavedFormChanges() || !formSession.editor) saveForm();
        return;
    }
    if (!formSession?.ready || document.querySelector('.sheet,.modal')) return;
    if (event.key === 'Escape') {
        if (formSession.mode === 'test') return showDesign(true);
        if (formSession.mode === 'settings') return toggleFormSettings();
        const current = selectedField();
        if (current) selectDesignField(current.name, current.row.id, false);
    }
    if (
        (event.ctrlKey || event.metaKey) &&
        event.key.toLowerCase() === 'z' &&
        !event.target.closest('input,textarea,select') &&
        formSession.mode !== 'test'
    ) {
        event.preventDefault();
        if (event.shiftKey) redoLayout();
        else undoLayout();
    }
});

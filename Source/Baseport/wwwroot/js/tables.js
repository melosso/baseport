function selectTable(table) {
    currentTablePublicId = table.id;
    currentTableProxyUrl = table.proxyUrl || '';
    editingFieldId = null;
    fieldDraft = (table.fields || []).map(cloneField);
    fieldOriginal = {};
    fieldDraft.forEach((f) => (fieldOriginal[fieldKey(f)] = cloneField(f)));
    fieldsDirty = false;
    tableDirty = false;
    document.getElementById('saveFieldsBtn').disabled = true;
    document.getElementById('tableName').value = table.name || '';
    document.getElementById('tableDescription').value = table.description || '';
    applyProxySettings(table);
    document.getElementById('tableFormsHint').innerText =
        (table.formCount || 0) === 0 ? '' : `Used by ${ui.count(table.formCount, 'form')}.`;
    document.getElementById('saveTableBtn').disabled = true;
    document.getElementById('fieldName').value = '';
    setTypeComboboxValue('fieldType', 'text');
    renderFields(fieldDraft);
    document.getElementById('tableSections').classList.toggle('hidden', !!table.isProxy);
    for (const id of Object.keys(TABLE_SECTIONS)) document.getElementById(id + 'Rows').replaceChildren();
    reloadTableSections();
}

const TABLE_SECTIONS = {
    tableIndexes: (table) => ui.fragment('tableIndexesRows', `/api/_admin/fragments/indexes/${table}`),
    tableActions: async (table, page = 1, pageSize = 25) => {
        const query = new URLSearchParams({ tableId: table, page, pageSize });
        const meta = await ui.fragment('tableActionsRows', `/api/_admin/fragments/actions?${query}`);
        if (!meta) return null;
        ui.pager(document.getElementById('tableActionsPager'), {
            ...meta,
            onPage: (p) => TABLE_SECTIONS.tableActions(table, p, pageSize),
            onPageSize: (n) => TABLE_SECTIONS.tableActions(table, 1, n)
        });
        return meta;
    }
};

async function loadTableSection(section) {
    if (!section.open || !currentTablePublicId) return;
    const table = currentTablePublicId;
    const loaded = await TABLE_SECTIONS[section.id](table);
    // The reply can belong to a table that is no longer open.
    if (table !== currentTablePublicId) return loadTableSection(section);
    const rows = document.getElementById(section.id + 'Rows');
    document.getElementById(section.id + 'Empty').classList.toggle('hidden', !loaded || !!rows.innerHTML);
}

function reloadTableSections() {
    return Promise.all(Object.keys(TABLE_SECTIONS).map((id) => loadTableSection(document.getElementById(id))));
}

async function loadTableSchema() {
    const loaded = await ui.fragment('tableSchema', `/api/_admin/fragments/schema/${currentTablePublicId}`, {
        failure: 'Could not load the schema.'
    });
    const sql = document.querySelector('#tableSchema pre');
    if (loaded && sql) sql.replaceWith(ui.copyable(sql.cloneNode(true), sql.textContent));
}

function newTableAction() {
    return newAction(currentTablePublicId);
}

function applyProxySettings(table) {
    const panel = document.getElementById('proxySettings');
    panel.classList.toggle('hidden', !table.isProxy);
    document.getElementById('apiSettings').classList.toggle('hidden', table.isProxy);
    document.querySelector('#viewToggle [data-view="schema"]').classList.toggle('hidden', table.isProxy);
    if (!table.isProxy) return;

    document.getElementById('proxyMethod').value = table.proxyMethod || 'POST';
    document.getElementById('proxyUrl').value = table.proxyUrl || '';
    document.getElementById('proxyReadUrl').value = table.proxyReadUrl || '';
    const token = document.getElementById('proxyToken');
    token.value = '';
    delete token.dataset.clear;
    document.getElementById('proxyTokenState').innerText = table.hasProxyToken
        ? 'A token is saved. Enter a new one to replace it.'
        : 'No token set. The remote API will be called unauthenticated.';
}

function clearProxyToken() {
    const token = document.getElementById('proxyToken');
    token.value = '';
    token.dataset.clear = 'true';
    markTableDirty();
    ui.toast('Token will be cleared when you save.', 'info');
}

const API_NAME_PATTERN = /^[a-z][a-z0-9-]{1,62}$/;

function apiNameIsValid(name, required) {
    return !required || API_NAME_PATTERN.test(name);
}

function normalizeApiName(input) {
    const before = input.value;
    const caret = input.selectionStart;
    const after = before
        .toLowerCase()
        .replace(/[\s_]+/g, '-')
        .replace(/[^a-z0-9-]/g, '');
    if (after !== before) {
        input.value = after;
        const at = Math.max(0, caret - (before.length - after.length));
        input.setSelectionRange(at, at);
    }
    markTableDirty();
}

function tableSettingsPayload() {
    const body = {
        name: document.getElementById('tableName').value.trim(),
        description: document.getElementById('tableDescription').value
    };
    const table = currentTables.find((t) => t.id === currentTablePublicId);
    if (table && table.isProxy) {
        const token = document.getElementById('proxyToken');
        body.proxyMethod = document.getElementById('proxyMethod').value;
        body.proxyUrl = document.getElementById('proxyUrl').value;
        body.proxyReadUrl = document.getElementById('proxyReadUrl').value;
        if (token.value.trim()) body.proxyToken = token.value.trim();
        if (token.dataset.clear === 'true') body.clearProxyToken = true;
    }
    return body;
}

function settingSwitch(id, checked, label, desc) {
    const row = ui.el('div', 'setting-row');
    const info = ui.el('div', 'setting-label');
    info.append(
        ui.el('label', null, {
            htmlFor: id,
            textContent: label
        }),
        ui.el('p', 'muted', {
            textContent: desc
        })
    );
    const sw = ui.el('label', 'switch');
    const box = ui.el('input', null, {
        type: 'checkbox',
        id,
        checked: !!checked
    });
    sw.append(box, ui.el('span', 'track'), ui.el('span', 'thumb'));
    row.append(info, sw);
    row.ctrl = box;
    return row;
}

const SCOPE_FIELD_TYPES = ['text', 'select', 'reference'];

function openEndpointSheet(id) {
    const table = currentTables.find((t) => t.id === (id || currentTablePublicId));
    if (!table) return;

    const body = ui.el('div', 'sheet-form');

    const exposed = settingSwitch(
        'sheetApiEnabled',
        Boolean(table.apiEnabled),
        'Expose',
        'Enables read/write access from the API.'
    );

    const apiName = ui.field('Endpoint name', {
        id: 'sheetApiName',
        value: table.apiName || '',
        placeholder: 'e.g. sales-orders',
        help: 'The route this table answers at: /api/v1/{name}.'
    });
    const apiNameHelp = apiName.querySelector('.field-help');
    const apiNameHelpDefault = apiNameHelp.textContent;
    function refreshEndpointSaveState() {
        const name = apiName.ctrl.value.trim();
        const valid = apiNameIsValid(name, exposed.ctrl.checked);
        saveBtn.disabled = !valid;
        apiNameHelp.textContent = valid
            ? apiNameHelpDefault
            : name
              ? 'Lowercase letters, digits and hyphens only, starting with a letter.'
              : "Required while this table's API is enabled.";
        apiNameHelp.style.color = valid ? '' : '#d63d3d';
    }
    apiName.ctrl.addEventListener('input', () => {
        normalizeApiName(apiName.ctrl);
        refreshEndpointSaveState();
    });
    exposed.ctrl.addEventListener('change', refreshEndpointSaveState);

    const docsEnabled = settingSwitch(
        'sheetApiDocsEnabled',
        table.apiDocsEnabled !== false,
        'Show in API docs',
        'Lists this table in /api/openapi.json. Needs Expose on.'
    );
    function syncDocsSwitch() {
        docsEnabled.ctrl.disabled = !exposed.ctrl.checked;
    }
    exposed.ctrl.addEventListener('change', syncDocsSwitch);
    syncDocsSwitch();
    const displayName = ui.field('Name', {
        value: table.apiDisplayName || '',
        placeholder: table.apiName || 'Sales orders',
        help: 'Shown in the reference instead of the route name.'
    });
    const namespace = ui.field('Namespace', {
        value: table.apiNamespace || '',
        placeholder: 'Sales',
        help: 'Groups this endpoint with others under one heading.'
    });
    const documentation = ui.field('Documentation', {
        type: 'textarea',
        rows: 10,
        value: table.apiDocumentation || '',
        placeholder: 'What this endpoint is for, and how to use it.'
    });

    const scopeField = ui.field('Scope by', {
        type: 'select',
        value: table.scopeField || '',
        options: [['', 'Not scoped']].concat(
            (table.fields || [])
                .filter((f) => SCOPE_FIELD_TYPES.includes(f.dataType))
                .map((f) => [f.name, f.label || f.name])
        ),
        help: "Limits each account to rows whose field matches the account's scope."
    });

    const methods = ui.methodSwitches(
        ['GET', 'POST', 'PATCH', 'PUT', 'DELETE'],
        table.apiMethods,
        'The API refuses methods you turn off and hides them from the documentation.'
    );

    body.append(exposed, apiName, docsEnabled, displayName, namespace, documentation, scopeField, methods);

    const actions = ui.el('div', 'form-actions');
    const saveBtn = ui.button('Save', () =>
        ui.busy(saveBtn, async () => {
            const saved = await ui.send(`/api/_admin/tables/${table.id}`, {
                method: 'PATCH',
                body: {
                    apiName: apiName.ctrl.value.trim().toLowerCase(),
                    apiEnabled: exposed.ctrl.checked,
                    apiDocsEnabled: docsEnabled.ctrl.checked,
                    apiDisplayName: displayName.ctrl.value,
                    apiNamespace: namespace.ctrl.value,
                    apiDocumentation: documentation.ctrl.value,
                    apiMethods: methods.selected(),
                    scopeField: scopeField.ctrl.value
                },
                success: 'Endpoint updated.'
            });
            if (!saved) return;
            ui.closeSheet();
            await loadTables();
        })
    );
    actions.append(
        ui.button('Cancel', ui.closeSheet, {
            variant: 'btn-outline'
        }),
        saveBtn
    );
    refreshEndpointSaveState();

    ui.sheet(`${table.name} endpoint`, body, actions);
}

const OPTIONS_SHOWN = 3;

function fieldConfig(f) {
    if (f.expression) return `<code class="field-expr">${escapeHtml(f.expression)}</code>`;
    if (f.optionsJson) {
        try {
            const o = JSON.parse(f.optionsJson);
            if (Array.isArray(o) && o.length) {
                const rest = o.length - OPTIONS_SHOWN;
                const shown = o.slice(0, OPTIONS_SHOWN).map(escapeHtml).join(', ');
                const more = rest > 0 ? ` <span class="muted">+${rest} more</span>` : '';
                return `<span class="option-list" title="${escapeHtml(o.join(', '))}">${shown}${more}</span>`;
            }
            if (o && o.tableId) {
                const tb = currentTables.find((x) => x.id === o.tableId);
                return `<span class="object">${ui.icon('arrow-right')}${escapeHtml(tb ? tb.name : o.tableId)}</span>`;
            }
            if (o && o.sourceField)
                return `<span class="object">${ui.icon('arrow-right')}from ${escapeHtml(o.sourceField)}</span>`;
        } catch (e) {}
    }
    if (f.pattern) return `<code class="field-expr">${escapeHtml(f.pattern)}</code>`;
    return '';
}

async function renderTablesOverview() {
    const sort = sortState('tables', 'name');
    initSortableHeaders('tablesHead', 'tables', 'name', () => renderTablesOverview());
    await ui.fragment('tablesRows', `/api/_admin/fragments/tables?sort=${sort.key}&order=${sort.dir}`);
    document.getElementById('tablesEmpty').classList.toggle('hidden', currentTables.length > 0);
}

const TYPE_LABELS = new Map();
const NESTABLE_TYPES = [];
let fieldTypeRows = [];
let fieldTypeGroups = [];

const COMPUTED_TYPES = [];

function syncComputedGuards(type) {
    const computed = COMPUTED_TYPES.includes(type);
    for (const id of ['feRequired', 'feIdentifier']) {
        const el = document.getElementById(id);
        if (!el) continue;
        if (computed) el.checked = false;
        el.disabled = computed;
        const row = el.closest('.setting-row') || el.parentElement;
        if (row)
            row.title = computed
                ? `The server fills a ${type} field in, so it cannot be required or a lookup identifier.`
                : '';
    }
}

function setFieldTypes(types, groups) {
    TYPE_LABELS.clear();
    NESTABLE_TYPES.length = 0;
    fieldTypeRows = types || [];
    fieldTypeGroups = groups || [];
    COMPUTED_TYPES.length = 0;
    for (const t of fieldTypeRows) {
        TYPE_LABELS.set(t.name, t.label);
        if (t.nestable) NESTABLE_TYPES.push(t.name);
        if (t.computed) COMPUTED_TYPES.push(t.name);
    }
}

function fieldTypeOptions(query) {
    const q = (query || '').trim().toLowerCase();
    const matches = fieldTypeRows.filter(
        (t) =>
            !q ||
            t.label.toLowerCase().includes(q) ||
            t.name.includes(q) ||
            (t.aliases || []).some((a) => a.toLowerCase().includes(q))
    );

    const rows = [];
    for (const group of fieldTypeGroups) {
        const inGroup = matches.filter((t) => t.group === group);
        if (!inGroup.length) continue;
        rows.push({ group: true, label: group });
        for (const t of inGroup) rows.push({ id: t.name, label: t.label });
    }
    return rows;
}

function setTypeComboboxValue(id, value) {
    const hidden = document.getElementById(id);
    if (!hidden) return;
    hidden.value = value;
    hidden.show?.(TYPE_LABELS.get(value) || value);
}

function initFieldTypeCombobox() {
    const mount = document.getElementById('fieldTypeRow');
    if (!mount) return;
    const row = ui.combobox('', {
        id: 'fieldType',
        value: 'text',
        valueLabel: TYPE_LABELS.get('text'),
        placeholder: 'Data type',
        browseAll: true,
        fetchOptions: (q) => fieldTypeOptions(q)
    });
    mount.replaceWith(row);
    row.id = 'fieldTypeRow';
}

const TYPE_ICONS = {
    text: 'text-t',
    longtext: 'text-align-left',
    richtext: 'text-align-left',
    slug: 'link',
    number: 'hash',
    currency: 'currency-eur',
    boolean: 'check-square',
    date: 'calendar-blank',
    datetime: 'calendar-blank',
    time: 'clock',
    select: 'list-bullets',
    multiselect: 'list-bullets',
    file: 'paperclip',
    reference: 'link',
    calculated: 'function',
    derived: 'function',
    systemid: 'fingerprint',
    email: 'at',
    url: 'globe',
    json: 'brackets-curly',
    array: 'brackets-square',
    password: 'key'
};

const typeIconName = (dataType) => TYPE_ICONS[dataType] || 'text-t';

const typeCell = (dataType, label) =>
    `<span class="object">${ui.icon(typeIconName(dataType))}${escapeHtml(label)}</span>`;

function fieldRules(f) {
    return [
        f.isRequired && 'Required',
        f.isUnique && 'Unique',
        f.isIdentifier && 'Identifier',
        f.isHidden && 'Hidden',
        f.isSensitive && 'Sensitive'
    ]
        .filter(Boolean)
        .map((rule) => `<span class="badge${rule === 'Identifier' ? ' badge-purple' : ''}">${rule}</span>`)
        .join(' ');
}

const TEXT_LENGTH_TYPES = new Set(['text', 'longtext', 'richtext', 'slug', 'email', 'url', 'password']);

function fieldLimits(f) {
    const unit = TEXT_LENGTH_TYPES.has(f.dataType) ? ' chars' : '';
    if (f.min !== null && f.min !== undefined && f.max !== null && f.max !== undefined)
        return `${f.min}-${f.max}${unit}`;
    if (f.min !== null && f.min !== undefined) return `≥ ${f.min}${unit}`;
    if (f.max !== null && f.max !== undefined) return `≤ ${f.max}${unit}`;
    return '';
}

const SYSTEM_COLUMNS = [
    ['Created', 'Set once when the record is written.'],
    ['Modified', 'Restamped on every change.']
];

function renderFields(fields) {
    const tbody = document.getElementById('fieldsList');
    const empty = document.getElementById('fieldsEmpty');
    tbody.innerHTML = '';
    empty.classList.toggle('hidden', fields.length > 0);
    fields.forEach((f, i) => {
        const tr = document.createElement('tr');
        tr.className = 'field-row';
        tr.draggable = true;
        tr.dataset.index = i;
        tr.tabIndex = 0;
        const key = fieldKey(f);
        const extras = [fieldLimits(f), f.defaultValue ? `default ${f.defaultValue}` : ''].filter(Boolean).join(', ');
        tr.innerHTML = `<td class="drag-cell" title="Drag to reorder, or Alt+Arrow" aria-hidden="true">${ui.icon('dots-six-vertical')}</td>
                    <td><strong>${escapeHtml(f.name)}</strong></td>
                    <td class="muted">${f.label && f.label !== f.name ? escapeHtml(f.label) : ''}</td>
                    <td>${typeCell(f.dataType, TYPE_LABELS.get(f.dataType) || f.dataType)}</td>
                    <td>${fieldRules(f)}</td>
                    <td class="field-config">${fieldConfig(f)}${extras ? ` <span class="muted">${escapeHtml(extras)}</span>` : ''}</td>
                    <td class="actions"><div class="field-row-actions">
                        <button class="icon-btn" title="Edit" aria-label="Edit ${escapeHtml(f.name)}" data-click="openFieldEditor" data-args="${escapeHtml(JSON.stringify([key]))}">${pencilIcon}</button>
                        <button class="icon-btn danger" title="Delete" aria-label="Delete ${escapeHtml(f.name)}" data-click="deleteField" data-args="${escapeHtml(JSON.stringify([key]))}">${trashIcon}</button>
                    </div></td>`;
        wireFieldDrag(tr);
        tbody.appendChild(tr);
    });
    if (fields.length > 0 && !currentTableProxyUrl) {
        SYSTEM_COLUMNS.forEach(([name, note]) => {
            const sys = document.createElement('tr');
            sys.className = 'field-row system-field';
            sys.innerHTML = `<td class="drag-cell" aria-hidden="true"></td>
        <td><strong>${name}</strong></td>
        <td></td>
        <td>${typeCell('time', 'Timestamp')}</td>
        <td></td>
        <td class="muted">${note}</td>
        <td></td>`;
            tbody.appendChild(sys);
        });
    }
}

let dragFrom = null;

function wireFieldDrag(tr) {
    tr.addEventListener('dragstart', (ev) => {
        dragFrom = Number(tr.dataset.index);
        tr.classList.add('dragging');
        ev.dataTransfer.effectAllowed = 'move';
        ev.dataTransfer.setData('text/plain', String(dragFrom));
    });
    tr.addEventListener('dragend', () => {
        dragFrom = null;
        document
            .querySelectorAll('.field-row')
            .forEach((r) => r.classList.remove('dragging', 'drop-above', 'drop-below'));
    });
    tr.addEventListener('dragover', (ev) => {
        if (dragFrom === null) return;
        ev.preventDefault();
        const midpoint = tr.getBoundingClientRect().top + tr.offsetHeight / 2;
        tr.classList.toggle('drop-above', ev.clientY < midpoint);
        tr.classList.toggle('drop-below', ev.clientY >= midpoint);
    });
    tr.addEventListener('dragleave', () => tr.classList.remove('drop-above', 'drop-below'));
    tr.addEventListener('drop', (ev) => {
        ev.preventDefault();
        if (dragFrom === null) return;
        const over = Number(tr.dataset.index);
        const midpoint = tr.getBoundingClientRect().top + tr.offsetHeight / 2;
        let to = ev.clientY < midpoint ? over : over + 1;

        if (dragFrom < to) to -= 1;
        moveFieldTo(dragFrom, to);
    });
    tr.addEventListener('keydown', (ev) => {
        if (!ev.altKey || (ev.key !== 'ArrowUp' && ev.key !== 'ArrowDown')) return;
        ev.preventDefault();
        const from = Number(tr.dataset.index);
        const to = from + (ev.key === 'ArrowUp' ? -1 : 1);
        moveFieldTo(from, to).then(() => document.querySelectorAll('.field-row')[to]?.focus());
    });
}

async function moveFieldTo(from, to) {
    if (from === to || to < 0 || to > fieldDraft.length - 1) return;
    const moved = fieldDraft.splice(from, 1)[0];
    fieldDraft.splice(to, 0, moved);
    renderFields(fieldDraft);

    const saved = fieldDraft.filter((f) => f.id).map((f) => f.id);
    if (!saved.length) return;
    await fetch(`/api/_admin/tables/${currentTablePublicId}/fields/order`, {
        method: 'PUT',
        headers: {
            'Content-Type': 'application/json'
        },
        body: JSON.stringify(saved)
    });
}

function fieldNameFrom(label) {
    if (/^[A-Za-z_][A-Za-z0-9_]*$/.test(label)) return label;
    const name = label
        .normalize('NFKD')
        .replace(/\p{M}/gu, '')
        .replace(/[^A-Za-z0-9]+/g, '_')
        .replace(/^_+|_+$/g, '');
    return /^\d/.test(name) ? '_' + name : name;
}

async function addField() {
    const typeEl = document.getElementById('fieldType');
    if (!typeEl) {
        ui.toast('The page is out of date. Reload and try again.', 'error');
        return;
    }
    const label = document.getElementById('fieldName').value.trim();
    const name = fieldNameFrom(label);
    const dataType = typeEl.value;
    if (!currentTablePublicId) return;
    if (!name) {
        ui.toast(label ? 'Use at least one letter or number.' : 'Enter a field name first.', 'error');
        document.getElementById('fieldName').focus();
        return;
    }
    if (!dataType) {
        ui.toast('Choose a data type from the list.', 'error');
        return;
    }
    if (fieldDraft.some((x) => x.name === name)) {
        ui.toast(`Field name '${name}' already exists.`, 'error');
        document.getElementById('fieldName').focus();
        return;
    }

    // staged locally; committed via "Save field changes"
    fieldDraft.push(
        cloneField({
            id: null,
            key: 'tmp-' + ++fieldSeq,
            name,
            label: label === name ? '' : label,
            dataType,
            expression: '',
            optionsJson: '[]',
            isRequired: false,
            pattern: '',
            isHidden: false
        })
    );
    document.getElementById('fieldName').value = '';
    renderFields(fieldDraft);
    markFieldsDirty();
    if (dataType === 'select' || dataType === 'multiselect') openFieldEditor('tmp-' + fieldSeq);
}

/* reusable side sheet */

function openSheet(title, bodyEl, actionsEl) {
    return ui.sheet(title, bodyEl, actionsEl);
}

function closeSheet() {
    ui.closeSheet();
    editingFieldId = null;
}

window.addEventListener('popstate', async () => {
    if (hasUnsavedChanges()) {
        const leave = await ui.confirm({
            title: 'Discard changes?',
            message: 'You have unsaved changes here. Leave without saving?',
            confirmLabel: 'Discard',
            danger: true
        });
        if (!leave) {
            history.pushState({}, '', lastRenderedUrl);
            return;
        }
    }
    render();
});

/* reusable modal */

function openModal({ title, message, confirmLabel, cancelLabel, danger, onConfirm }) {
    ui.confirm({
        title,
        message,
        confirmLabel: confirmLabel || 'Confirm',
        cancelLabel,
        danger
    }).then((ok) => {
        if (ok && onConfirm) onConfirm();
    });
}

function closeModal() {
    ui.closeSheet();
}

function fieldSelectRow(label, id, value, options) {
    const lab = document.createElement('label');
    lab.className = 'field-label';
    lab.innerText = label;
    const sel = document.createElement('select');
    sel.className = 'input';
    sel.id = id;
    ui.fillOptions(sel, options, value || '');
    lab.appendChild(sel);
    return lab;
}

function fieldInputRow(label, id, value, placeholder, mono, dataField) {
    const lab = document.createElement('label');
    lab.className = 'field-label';
    lab.innerText = label;
    const inp = document.createElement('input');
    inp.className = 'input' + (mono ? ' embed-input' : '');
    inp.id = id;
    if (dataField) inp.dataset.field = dataField;
    inp.value = value || '';
    inp.placeholder = placeholder || '';
    lab.appendChild(inp);
    return lab;
}

function subSchemaEditor(f, isList) {
    let cols = [];
    try {
        const o = JSON.parse(f.optionsJson || '{}');
        if (Array.isArray(o.fields))
            cols = o.fields.map((c) => ({
                name: c.name || '',
                label: c.label || '',
                dataType: c.dataType || 'text',
                isRequired: !!c.isRequired
            }));
    } catch (e) {}

    const wrap = document.createElement('div');

    const hint = document.createElement('p');
    hint.className = 'sheet-note';
    hint.innerText = isList
        ? 'Leave blank for a simple list. Add members to collect rows, like order lines.'
        : 'Leave blank to accept any object. Add members to check its contents.';
    wrap.appendChild(hint);

    const hidden = document.createElement('input');
    hidden.type = 'hidden';
    hidden.id = 'feConfig';
    wrap.appendChild(hidden);

    const list = document.createElement('div');
    wrap.appendChild(list);

    const addBtn = document.createElement('button');
    addBtn.type = 'button';
    addBtn.className = 'btn btn-outline btn-sm';
    addBtn.innerText = isList ? 'Add column' : 'Add member';
    addBtn.onclick = () => {
        cols.push({ name: '', label: '', dataType: 'text', isRequired: false });
        render();
    };
    wrap.appendChild(addBtn);

    function sync() {
        hidden.value = cols.length ? JSON.stringify({ fields: cols }) : '[]';
    }

    function render() {
        list.innerHTML = '';
        cols.forEach((c, i) => {
            const line = document.createElement('div');
            line.className = 'brow-fields';

            const nameInp = document.createElement('input');
            nameInp.className = 'input input-sm';
            nameInp.placeholder = isList ? 'Column name, e.g. Qty' : 'Member name, e.g. Street';
            nameInp.value = c.name;
            nameInp.onchange = () => {
                c.name = nameInp.value.trim();
                sync();
            };

            const labelInp = document.createElement('input');
            labelInp.className = 'input input-sm';
            labelInp.placeholder = 'Label (optional)';
            labelInp.value = c.label;
            labelInp.onchange = () => {
                c.label = labelInp.value.trim();
                sync();
            };

            const typeSel = document.createElement('select');
            typeSel.className = 'input input-sm';
            typeSel.innerHTML = NESTABLE_TYPES.map(
                (t) => `<option value="${t}" ${c.dataType === t ? 'selected' : ''}>${TYPE_LABELS.get(t) || t}</option>`
            ).join('');
            typeSel.onchange = () => {
                c.dataType = typeSel.value;
                sync();
            };

            const req = ui.switchRow('Required', { checked: !!c.isRequired });
            req.ctrl.onchange = () => {
                c.isRequired = req.ctrl.checked;
                sync();
            };

            const rm = document.createElement('button');
            rm.type = 'button';
            rm.className = 'btn btn-ghost btn-sm';
            rm.innerText = '✕';
            rm.title = isList ? 'Remove column' : 'Remove member';
            rm.onclick = () => {
                cols.splice(i, 1);
                sync();
                render();
            };

            line.append(nameInp, labelInp, typeSel, req, rm);
            list.appendChild(line);
        });
        sync();
    }
    render();

    return wrap;
}

function openFieldEditor(fieldId) {
    const f = fieldDraft.find((x) => String(fieldKey(x)) === String(fieldId));
    if (!f) return;
    editingFieldId = fieldKey(f);
    let exprRequestId = 0; // read by validateExprLive below, which is declared after this function's own early return
    let valExprRequestId = 0; // same, for validateValidationExprLive

    const wrap = document.createElement('div');

    wrap.appendChild(fieldInputRow('Field name', 'feName', f.name, 'e.g. UnitPrice'));
    wrap.appendChild(fieldInputRow('Display label', 'feLabel', f.label, 'Unit price'));
    wrap.appendChild(fieldInputRow('Help text', 'feHelp', f.helpText, 'Excluding VAT'));

    const typeRow = ui.combobox('Data type', {
        id: 'feType',
        value: f.dataType,
        valueLabel: TYPE_LABELS.get(f.dataType) || f.dataType,
        placeholder: 'Search types…',
        browseAll: true,
        fetchOptions: (q) => fieldTypeOptions(q)
    });
    const typeSel = typeRow.ctrl; // hidden input, .value works like the old <select>
    const owningTable = currentTables.find((t) => t.id === currentTablePublicId);
    const hasData = !!f.id && (owningTable?.recordCount || 0) > 0;
    if (f.dataType === 'systemid' || hasData) {
        typeRow.querySelector('.combobox-box input[type="text"]').disabled = true;
        typeRow.querySelector('.combobox-chip-remove').classList.add('hidden');
        if (hasData) typeRow.title = 'A field with data cannot change type.';
    }
    typeSel.onchange = () => syncFeConfig();
    wrap.appendChild(typeRow);

    const cfgRow = document.createElement('div');
    cfgRow.id = 'feCfgRow';
    wrap.appendChild(cfgRow);

    wrap.appendChild(
        settingSwitch('feRequired', f.isRequired, 'Required', 'Submissions without a value are rejected.')
    );

    const bounded = (value) => value !== null && value !== undefined;
    const more = ui.section(
        'More options',
        f.defaultValue ||
            f.currency ||
            f.isUnique ||
            f.isHidden ||
            f.isSensitive ||
            [f.min, f.max, f.scale].some(bounded)
    );
    const advanced = ui.section(
        'Advanced',
        f.pattern || f.validationExpr || f.isIdentifier || f.readRule || f.writeRule || f.transitions
    );
    wrap.append(more, advanced);

    const defaultRow = document.createElement('div');
    defaultRow.id = 'feDefaultRow';
    more.append(defaultRow);
    const instanceCurrency = (settingsData && settingsData.currency) || 'EUR';
    more.append(
        fieldSelectRow(
            'Currency code',
            'feCurrency',
            f.currency,
            [['', `Instance default (${instanceCurrency})`]].concat(ui.currencyOptions())
        )
    );

    const boundsRow = document.createElement('div');
    boundsRow.className = 'grid-form two';
    boundsRow.id = 'feBoundsRow';
    boundsRow.appendChild(
        fieldInputRow('Minimum', 'feMin', f.min === null || f.min === undefined ? '' : String(f.min), '')
    );
    boundsRow.appendChild(
        fieldInputRow('Maximum', 'feMax', f.max === null || f.max === undefined ? '' : String(f.max), '')
    );
    more.append(boundsRow);
    const boundsHint = document.createElement('p');
    boundsHint.className = 'sheet-note';
    boundsHint.id = 'feBoundsHint';
    more.append(boundsHint);

    const scaleRow = fieldInputRow(
        'Decimal places',
        'feScale',
        f.scale === null || f.scale === undefined ? '' : String(f.scale),
        'Leave blank for no limit'
    );
    scaleRow.id = 'feScaleRow';
    more.append(scaleRow);

    more.append(settingSwitch('feUnique', f.isUnique, 'Unique', 'Reject a submission whose value already exists.'));
    more.append(settingSwitch('feHidden', f.isHidden, 'Hidden', 'Never shown on forms. You still see it in Records.'));
    more.append(
        settingSwitch(
            'feSensitive',
            f.isSensitive,
            'Sensitive',
            'Mask the value in Records. Accounts need permission to read it.'
        )
    );
    const transitionsRow = document.createElement('div');
    transitionsRow.id = 'feTransitionsRow';
    advanced.append(transitionsRow);

    advanced.append(fieldInputRow('Format pattern', 'fePattern', f.pattern, 'e.g. ^[A-Z]{2}[0-9]{9}$', true));
    const patHint = document.createElement('p');
    patHint.className = 'sheet-note';
    patHint.id = 'fePatternHint';
    patHint.innerText = 'A regular expression the whole answer must match.';
    advanced.append(patHint);

    advanced.append(
        fieldInputRow('Validation rule', 'feValidationExpr', f.validationExpr, 'data.Qty <= data.Stock', true)
    );
    const valExprHint = document.createElement('p');
    valExprHint.className = 'expr-status';
    valExprHint.id = 'feValidationExprStatus';
    advanced.append(valExprHint);
    advanced.append(
        fieldInputRow(
            'Validation message',
            'feValidationMessage',
            f.validationMessage,
            'Shown when the rule above is false'
        )
    );

    const identifierRow = settingSwitch(
        'feIdentifier',
        f.isIdentifier,
        'Identifier',
        'Lets visitors look up a record by this field.'
    );
    identifierRow.ctrl.addEventListener('change', () => {
        if (!identifierRow.ctrl.checked) return;
        const required = document.getElementById('feRequired');
        if (required && !required.checked) {
            required.checked = true;
            ui.toast('An identifier must be required, so every record can be found.');
        }
    });
    advanced.append(identifierRow);
    advanced.append(fieldInputRow('Read rule', 'feReadRule', f.readRule, "_USER_.role = 'consumer'", true));
    advanced.append(fieldInputRow('Write rule', 'feWriteRule', f.writeRule, '_ROW_.owner = _USER_.id', true));

    const valPanel = document.createElement('div');
    valPanel.id = 'feValidation';
    valPanel.className = 'fe-validation';
    wrap.appendChild(valPanel);

    const actions = ui.el('div', 'form-actions');
    actions.append(
        ui.button('Validate', validateFieldEditor, { variant: 'btn-outline' }),
        ui.el('span', 'form-actions-spacer'),
        ui.button('Cancel', closeSheet, { variant: 'btn-outline' }),
        ui.button('Apply', saveFieldChanges)
    );

    openSheet('Edit field · ' + f.name, wrap, actions);
    syncFeConfig();
    syncFeDefault();
    syncBoundsHint();
    typeSel.addEventListener('change', syncFeDefault);
    typeSel.addEventListener('change', syncBoundsHint);
    document.getElementById('feValidationExpr').addEventListener('input', debounceValidationExprValidate);
    document.getElementById('feValidationExpr').addEventListener('blur', () => {
        clearTimeout(debounceValidationExprValidate._t);
        validateValidationExprLive();
    });
    debounceValidationExprValidate();
    attachFieldExprAutocomplete(document.getElementById('feValidationExpr'), () => fieldDraft.map((x) => x.name));
    return;

    function syncFeDefault() {
        const t = typeSel.value;
        const row = document.getElementById('feDefaultRow');
        const existing = document.getElementById('feDefault');
        const current = existing ? existing.value : f.defaultValue || '';
        row.innerHTML = '';
        if (t === 'boolean') {
            row.appendChild(defaultSelectRow(['true', 'false'], current));
            return;
        }
        if (t === 'select' || t === 'multiselect') {
            const opts = currentOptionDraft();
            if (!opts.length) {
                row.appendChild(fieldInputRow('Default value', 'feDefault', current, 'Add choices first'));
                return;
            }
            if (t === 'select') {
                row.appendChild(defaultSelectRow(opts, current));
                return;
            }
            row.appendChild(fieldInputRow('Default value', 'feDefault', current, opts.join(', ')));
            const hint = document.createElement('p');
            hint.className = 'sheet-note';
            hint.innerText = `Allowed: ${opts.join(', ')}. One value, or a JSON array for more than one.`;
            row.appendChild(hint);
            return;
        }
        row.appendChild(
            fieldInputRow('Default value', 'feDefault', current, 'Applied when the submission omits this field')
        );
    }

    function currentOptionDraft() {
        const cfg = document.getElementById('feConfig');
        if (cfg && cfg.tagName === 'INPUT' && (typeSel.value === 'select' || typeSel.value === 'multiselect'))
            return splitOptions(cfg.value);
        try {
            const o = JSON.parse(f.optionsJson || '[]');
            return Array.isArray(o) ? o : [];
        } catch (e) {
            return [];
        }
    }

    function defaultSelectRow(options, current) {
        const lab = document.createElement('label');
        lab.className = 'field-label';
        lab.innerText = 'Default value';
        const sel = document.createElement('select');
        sel.className = 'input';
        sel.id = 'feDefault';
        const none = document.createElement('option');
        none.value = '';
        none.innerText = '- Unset -';
        sel.appendChild(none);
        options.forEach((o) => {
            const op = document.createElement('option');
            op.value = o;
            op.innerText = o;
            if (o === current) op.selected = true;
            sel.appendChild(op);
        });
        lab.appendChild(sel);
        return lab;
    }

    function syncBoundsHint() {
        const t = typeSel.value;
        const currencyRow =
            document.getElementById('feCurrency').closest('.field-label') ||
            document.getElementById('feCurrency').parentElement;
        currencyRow.classList.toggle('hidden', t !== 'currency');
        document.getElementById('feScaleRow').classList.toggle('hidden', t !== 'number' && t !== 'currency');
        const hint = document.getElementById('feBoundsHint');
        if (!hint) return;
        const bounds = [
            'number',
            'currency',
            'text',
            'longtext',
            'richtext',
            'slug',
            'password',
            'json',
            'array'
        ].includes(t);
        document.getElementById('feBoundsRow').classList.toggle('hidden', !bounds);
        hint.classList.toggle('hidden', !bounds);
        hint.innerText =
            t === 'number' || t === 'currency'
                ? 'Smallest and largest accepted value. Leave blank for no limit.'
                : t === 'text' || t === 'longtext' || t === 'richtext'
                  ? 'Shortest and longest accepted length in characters. Leave blank for no limit.'
                  : t === 'slug' || t === 'password' || t === 'json'
                    ? 'Longest accepted length in characters (Minimum is ignored). Leave blank for no limit.'
                    : 'Most items accepted (Minimum is ignored). Leave blank for no limit.';
    }

    function syncFeConfig() {
        const t = typeSel.value;
        syncComputedGuards(t);
        const row = document.getElementById('feCfgRow');
        row.innerHTML = '';
        const transitions = document.getElementById('feTransitionsRow');
        transitions.replaceChildren();
        if (t === 'calculated' || t === 'derived') {
            row.appendChild(
                fieldInputRow(
                    'JS expression',
                    'feConfig',
                    f.expression,
                    t === 'derived' ? 'data.Name ? "complete" : "incomplete"' : 'data.Qty * 2',
                    true
                )
            );
            const hint = document.createElement('p');
            hint.className = 'expr-status';
            hint.id = 'feExprStatus';
            row.appendChild(hint);
            const inp = document.getElementById('feConfig');
            inp.addEventListener('input', debounceExprValidate);
            inp.addEventListener('blur', () => {
                clearTimeout(debounceExprValidate._t);
                validateExprLive();
            });
            debounceExprValidate();
            attachFieldExprAutocomplete(inp, () =>
                fieldDraft.filter((x) => String(fieldKey(x)) !== String(editingFieldId)).map((x) => x.name)
            );
        } else if (t === 'select' || t === 'multiselect') {
            let options = [];
            try {
                options = JSON.parse(f.optionsJson || '[]');
            } catch (e) {}
            row.append(
                ui.field('Choices', {
                    id: 'feConfig',
                    value: Array.isArray(options) ? joinOptions(options) : '',
                    placeholder: 'red, blue, green',
                    help: 'Separate choices with commas. Write \\, for a comma inside a choice.'
                })
            );
            document.getElementById('feConfig').addEventListener('input', syncFeDefault);
            if (t === 'select')
                transitions.append(
                    ui.field('Allowed changes', {
                        id: 'feTransitions',
                        type: 'textarea',
                        value: formatTransitions(f.transitions),
                        placeholder: 'Pending > Confirmed, Cancelled',
                        help: 'One value per line. Unlisted values are final. Leave blank to allow every change.'
                    })
                );
        } else if (t === 'reference') {
            const sel = document.createElement('select');
            sel.className = 'input';
            sel.id = 'feConfig';
            try {
                const o = JSON.parse(f.optionsJson || '{}');
                const cur = o.tableId;
                currentTables.forEach((tb) => {
                    if (tb.isProxy && tb.id !== cur) return;
                    const op = document.createElement('option');
                    op.value = tb.name;
                    op.innerText = tb.name;
                    if (tb.id === cur) op.selected = true;
                    sel.appendChild(op);
                });
            } catch (e) {}
            const lab = document.createElement('label');
            lab.className = 'field-label';
            lab.innerText = 'Reference target';
            lab.appendChild(sel);
            row.appendChild(lab);
        } else if (t === 'slug') {
            const sel = document.createElement('select');
            sel.className = 'input';
            sel.id = 'feConfig';
            const none = document.createElement('option');
            none.value = '';
            none.innerText = '- Manual entry only -';
            sel.appendChild(none);
            let cur = '';
            try {
                cur = JSON.parse(f.optionsJson || '{}').sourceField || '';
            } catch (e) {}
            fieldDraft
                .filter((x) => String(fieldKey(x)) !== String(editingFieldId))
                .forEach((x) => {
                    const op = document.createElement('option');
                    op.value = x.name;
                    op.innerText = x.name;
                    if (x.name === cur) op.selected = true;
                    sel.appendChild(op);
                });
            const lab = document.createElement('label');
            lab.className = 'field-label';
            lab.innerText = 'Auto-generate from field (optional)';
            lab.appendChild(sel);
            row.appendChild(lab);
        } else if (t === 'array' || t === 'json') {
            row.appendChild(subSchemaEditor(f, t === 'array'));
        }
    }

    function debounceExprValidate() {
        clearTimeout(debounceExprValidate._t);
        debounceExprValidate._t = setTimeout(validateExprLive, 400);
    }

    function debounceValidationExprValidate() {
        clearTimeout(debounceValidationExprValidate._t);
        debounceValidationExprValidate._t = setTimeout(validateValidationExprLive, 400);
    }

    async function validateValidationExprLive() {
        const inp = document.getElementById('feValidationExpr');
        const hint = document.getElementById('feValidationExprStatus');
        if (!inp || !hint) return;
        const expr = inp.value.trim();
        const id = ++valExprRequestId;
        if (!expr) {
            hint.className = 'expr-status';
            hint.innerText = '';
            return;
        }
        const fieldNames = fieldDraft.map((x) => x.name);
        const r = await fetch('/api/_admin/validate-expression', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ expression: expr, fieldNames })
        }).then((res) => res.json());
        if (id !== valExprRequestId) return;
        if (r.valid) {
            hint.className = 'expr-status ok';
            hint.innerText = '✓ Valid, ' + (r.referencedFields.join(', ') || 'no field references');
        } else {
            hint.className = 'expr-status bad';
            hint.innerText = '✕ ' + (r.errors || []).join('; ');
        }
    }

    async function validateExprLive() {
        const inp = document.getElementById('feConfig');
        if (!inp) return;
        const expr = inp.value.trim();
        const hint = document.getElementById('feExprStatus');
        if (!hint) return;
        const id = ++exprRequestId;
        if (!expr) {
            hint.className = 'expr-status';
            hint.innerText = '';
            return;
        }
        const fieldNames = fieldDraft.filter((x) => String(fieldKey(x)) !== String(editingFieldId)).map((x) => x.name);
        const r = await fetch('/api/_admin/validate-expression', {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify({
                expression: expr,
                fieldNames,
                tableId: currentTablePublicId
            })
        }).then((res) => res.json());
        if (id !== exprRequestId) return; // a newer request already landed; this reply is stale
        if (r.valid) {
            hint.className = 'expr-status ok';
            hint.innerText =
                '✓ Valid, ' +
                (r.referencedFields.join(', ') || 'no field references') +
                (r.sampleOutput ? ` · example result: ${r.sampleOutput}` : '');
        } else {
            hint.className = 'expr-status bad';
            hint.innerText = '✕ ' + (r.errors || []).join('; ');
        }
    }

    async function validateFieldEditor() {
        const panel = document.getElementById('feValidation');
        if (!panel) return;
        panel.className = 'fe-validation checking';
        panel.innerText = 'Checking…';
        const type = document.getElementById('feType').value;
        const cfg = document.getElementById('feConfig');
        const val = cfg ? cfg.value.trim() : '';
        let optionsJson = '[]';
        if (type === 'select' || type === 'multiselect') optionsJson = JSON.stringify(splitOptions(val));
        else if (type === 'reference') {
            const target = currentTables.find((t) => t.name === val);
            optionsJson = target
                ? JSON.stringify({
                      tableId: target.id
                  })
                : '{}';
        } else if (type === 'slug') {
            optionsJson = val
                ? JSON.stringify({
                      sourceField: val
                  })
                : '{}';
        } else if (type === 'array') {
            optionsJson = val || '[]';
        }
        const body = {
            name: document.getElementById('feName').value.trim(),
            dataType: type,
            expression: type === 'calculated' || type === 'derived' ? val : '',
            optionsJson,
            isRequired: document.getElementById('feRequired').checked,
            pattern: document.getElementById('fePattern').value.trim(),
            validationExpr: document.getElementById('feValidationExpr').value.trim(),
            validationMessage: document.getElementById('feValidationMessage').value.trim(),
            scale: (() => {
                const raw = document.getElementById('feScale').value.trim();
                return raw ? Math.trunc(Number(raw)) : null;
            })(),
            isHidden: document.getElementById('feHidden').checked,
            isSensitive: document.getElementById('feSensitive').checked,
            isUnique: document.getElementById('feUnique').checked,
            isIdentifier: document.getElementById('feIdentifier').checked,
            tableId: currentTablePublicId,
            fieldId: String(editingFieldId)
        };
        const r = await fetch('/api/_admin/validate-field', {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify(body)
        })
            .then((res) => res.json())
            .catch(() => null);
        if (!r) {
            panel.className = 'fe-validation bad';
            panel.innerText = '✕ Validation could not be run.';
            return;
        }
        if (r.valid) {
            const refs = (r.referencedFields || []).length ? ', references ' + r.referencedFields.join(', ') : '';
            panel.className = 'fe-validation ok';
            panel.innerText = '✓ Valid' + (r.dataType ? ' (' + r.dataType + ')' : '') + refs;
        } else {
            panel.className = 'fe-validation bad';
            panel.innerText = '✕ ' + (r.errors || []).join('; ');
        }
    }
}

async function saveFieldChanges() {
    const draft = fieldDraft.find((x) => String(fieldKey(x)) === String(editingFieldId));
    if (!draft) {
        closeSheet();
        return;
    }

    const newName = document.getElementById('feName').value.trim();
    const newType = document.getElementById('feType').value;
    const cfg = document.getElementById('feConfig');

    const dup = fieldDraft.find((x) => String(fieldKey(x)) !== String(editingFieldId) && x.name === newName);
    if (!newName) {
        ui.toast('Field name is required.', 'error');
        return;
    }
    if (dup) {
        ui.toast(`Field name '${newName}' already exists.`, 'error');
        return;
    }

    if (newType === 'calculated' || newType === 'derived') {
        const expr = cfg ? cfg.value.trim() : '';
        const fieldNames = fieldDraft.filter((x) => String(fieldKey(x)) !== String(editingFieldId)).map((x) => x.name);
        const r = await fetch('/api/_admin/validate-expression', {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify({
                expression: expr,
                fieldNames
            })
        }).then((res) => res.json());
        if (!r.valid) {
            ui.toast(r.errors || ['The expression is not valid.'], 'error');
            return;
        }
    }

    if (newType === 'select' || newType === 'multiselect') {
        const opts = cfg ? splitOptions(cfg.value) : [];
        if (!opts.length) {
            ui.toast('At least one option is required for this field type.', 'error');
            return;
        }
    }

    let transitions = '';
    if (newType === 'select') {
        transitions = parseTransitions(document.getElementById('feTransitions').value);
        if (transitions === null) {
            ui.toast('Write each allowed change as: Pending > Confirmed, Cancelled', 'error');
            return;
        }
    }

    const newValidationExpr = document.getElementById('feValidationExpr').value.trim();
    const newValidationMessage = document.getElementById('feValidationMessage').value.trim();
    const newReadRule = document.getElementById('feReadRule').value.trim();
    const newWriteRule = document.getElementById('feWriteRule').value.trim();
    if (!newValidationExpr && newValidationMessage) {
        ui.toast('A validation message needs a validation rule.', 'error');
        return;
    }
    if (newValidationExpr) {
        const fieldNames = fieldDraft.map((x) => (x === draft ? newName : x.name));
        const r = await fetch('/api/_admin/validate-expression', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ expression: newValidationExpr, fieldNames })
        }).then((res) => res.json());
        if (!r.valid) {
            ui.toast(r.errors || ['The validation rule is not valid.'], 'error');
            return;
        }
    }

    const newPattern = document.getElementById('fePattern').value.trim();
    if (newPattern) {
        try {
            new RegExp(newPattern);
        } catch (e) {
            ui.toast('Pattern is not a valid regular expression.', 'error');
            return;
        }
    }

    const num = (id) => {
        const raw = document.getElementById(id).value.trim();
        if (!raw) return null;
        const n = Number(raw);
        return Number.isFinite(n) ? n : null;
    };
    const min = num('feMin');
    const max = num('feMax');
    if (min !== null && max !== null && min > max) {
        ui.toast('Minimum cannot be greater than maximum.', 'error');
        return;
    }
    const scaleRaw = num('feScale');
    const scale = scaleRaw === null ? null : Math.trunc(scaleRaw);

    const newLabel = document.getElementById('feLabel').value.trim();
    const newHelp = document.getElementById('feHelp').value.trim();
    const newDefault = document.getElementById('feDefault').value;
    const newCurrency = newType === 'currency' ? document.getElementById('feCurrency').value.trim().toUpperCase() : '';
    const newRequired = document.getElementById('feRequired').checked;
    const newUnique = document.getElementById('feUnique').checked;
    const newIdentifier = document.getElementById('feIdentifier').checked;
    const newHidden = document.getElementById('feHidden').checked;

    if (draft.id && draft.dataType !== newType) {
        const table = currentTables.find((t) => t.id === currentTablePublicId);
        if ((table?.recordCount || 0) > 0) {
            ui.toast(`Could not change the type of "${draft.name}". The table already has records.`, 'error');
            return;
        }
    }

    draft.name = newName;
    draft.dataType = newType;
    draft.label = newLabel;
    draft.helpText = newHelp;
    draft.defaultValue = newDefault;
    draft.currency = newCurrency;
    draft.min = min;
    draft.max = max;
    draft.scale = newType === 'number' || newType === 'currency' ? scale : null;
    draft.isRequired = newRequired;
    draft.isUnique = newUnique;
    draft.isIdentifier = newIdentifier;
    draft.isHidden = newHidden;
    draft.isSensitive = document.getElementById('feSensitive').checked;
    draft.pattern = newPattern;
    draft.validationExpr = newValidationExpr;
    draft.validationMessage = newValidationMessage;
    draft.readRule = newReadRule;
    draft.writeRule = newWriteRule;
    draft.transitions = transitions;
    if (cfg && (newType === 'calculated' || newType === 'derived')) draft.expression = cfg.value.trim();
    else if (cfg && (newType === 'select' || newType === 'multiselect'))
        draft.optionsJson = JSON.stringify(splitOptions(cfg.value));
    else if (cfg && newType === 'reference') {
        const target = currentTables.find((t) => t.name === cfg.value);
        draft.optionsJson = target
            ? JSON.stringify({
                  tableId: target.id
              })
            : '{}';
    } else if (cfg && newType === 'slug') {
        draft.optionsJson = cfg.value
            ? JSON.stringify({
                  sourceField: cfg.value
              })
            : '{}';
    } else if (cfg && newType === 'array') {
        draft.optionsJson = cfg.value || '[]';
    }

    closeSheet();
    renderFields(fieldDraft);
    markFieldsDirty();
}

function fieldPayload(f) {
    return {
        name: f.name,
        label: f.label,
        helpText: f.helpText,
        dataType: f.dataType,
        expression: f.expression,
        optionsJson: f.optionsJson,
        defaultValue: f.defaultValue,
        currency: f.currency,
        min: f.min,
        max: f.max,
        scale: f.scale,
        isRequired: f.isRequired,
        pattern: f.pattern,
        validationExpr: f.validationExpr,
        validationMessage: f.validationMessage,
        isHidden: f.isHidden,
        isSensitive: f.isSensitive,
        isUnique: f.isUnique,
        isIdentifier: f.isIdentifier,
        readRule: f.readRule,
        writeRule: f.writeRule,
        transitions: f.transitions
    };
}

async function commitFields() {
    const btn = document.getElementById('saveFieldsBtn');
    await ui.busy(btn, async () => {
        const add = [],
            patch = [],
            del = [];
        fieldDraft.forEach((f) => {
            if (!f.id) add.push(f);
            else {
                const orig = fieldOriginal[fieldKey(f)];
                const changed = !orig || JSON.stringify(orig) !== JSON.stringify(f);
                if (changed) patch.push(f);
            }
        });
        (fieldOriginal && Object.values(fieldOriginal)).forEach((o) => {
            if (!fieldDraft.some((f) => fieldKey(f) === fieldKey(o))) del.push(o);
        });

        const nameCounts = new Map();
        fieldDraft.forEach((f) => nameCounts.set(f.name, (nameCounts.get(f.name) || 0) + 1));
        for (const [name, count] of nameCounts) {
            if (count > 1) {
                ui.toast(`Field name '${name}' is used by more than one field.`, 'error');
                return;
            }
        }
        for (const f of [...add, ...patch]) {
            if (f.dataType !== 'select' && f.dataType !== 'multiselect') continue;
            let opts = [];
            try {
                opts = JSON.parse(f.optionsJson || '[]');
            } catch (e) {
                /* falls through to the empty-options message below */
            }
            if (!Array.isArray(opts) || !opts.length) {
                ui.toast(`"${f.name}": at least one option is required for this field type.`, 'error');
                return;
            }
        }

        for (const f of add) {
            const res = await fetch(`/api/_admin/tables/${currentTablePublicId}/fields`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify(fieldPayload(f))
            });
            if (!res.ok) {
                const data = await res.json().catch(() => ({}));
                openModal({
                    title: 'Could not save fields',
                    message: `"${f.name}": ` + (data.errors || ['Could not add the field.']).join('\n'),
                    confirmLabel: 'OK'
                });
                return;
            }
        }
        for (const f of patch) {
            const res = await fetch(`/api/_admin/tables/${currentTablePublicId}/fields/${f.id}`, {
                method: 'PATCH',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify(fieldPayload(f))
            });
            if (!res.ok) {
                const data = await res.json().catch(() => ({}));
                openModal({
                    title: 'Could not save fields',
                    message: `"${f.name}": ` + (data.errors || ['Could not update the field.']).join('\n'),
                    confirmLabel: 'OK'
                });
                return;
            }
        }
        for (const o of del) {
            const res = await fetch(`/api/_admin/tables/${currentTablePublicId}/fields/${o.id}`, {
                method: 'DELETE'
            });
            if (!res.ok) {
                const data = await res.json().catch(() => ({}));
                openModal({
                    title: 'Could not delete field',
                    message: `"${o.name}": ` + (data.errors || ['Could not delete the field.']).join('\n'),
                    confirmLabel: 'OK'
                });
                return;
            }
        }

        const tables = await fetch('/api/_admin/tables').then((r) => r.json());
        currentTables = tables;
        const table = tables.find((x) => x.id === currentTablePublicId);
        fieldDraft = (table ? table.fields : []).map(cloneField);
        fieldOriginal = {};
        fieldDraft.forEach((f) => (fieldOriginal[fieldKey(f)] = cloneField(f)));
        fieldsDirty = false;
        renderFields(fieldDraft);
        await loadTables();
        await reloadTableSections();
    });
    updateSaveButtons();
}

function deleteField(fieldId) {
    const f = fieldDraft.find((x) => String(fieldKey(x)) === String(fieldId));
    if (!f) return;
    openModal({
        title: 'Delete field',
        message: f.id
            ? `Delete "${f.name}" and its value in every record? This cannot be undone.`
            : `Remove "${f.name}"? You have not saved it yet.`,
        confirmLabel: 'Delete',
        danger: true,
        onConfirm: () => {
            fieldDraft = fieldDraft.filter((x) => String(fieldKey(x)) !== String(fieldId));
            if (String(editingFieldId) === String(fieldId)) closeSheet();
            renderFields(fieldDraft);
            markFieldsDirty();
        }
    });
}

/* dropdown menu */
function toggleDropdown(e, button) {
    e.stopPropagation();
    const menu = button.nextElementSibling;
    if (!menu) return;
    const opening = menu.classList.contains('hidden');
    closeDropdown();
    if (opening) {
        menu.classList.remove('hidden');
        button.setAttribute('aria-expanded', 'true');
        menu.querySelector('button')?.focus();
    }
}

function closeDropdown() {
    document.querySelectorAll('.dropdown-menu:not(.hidden)').forEach((menu) => {
        menu.classList.add('hidden');
        menu.previousElementSibling.setAttribute('aria-expanded', 'false');
    });
}

document.addEventListener('click', closeDropdown);
document.addEventListener('keydown', (event) => {
    if (event.key !== 'Escape') return;
    const menu = document.querySelector('.dropdown-menu:not(.hidden)');
    if (!menu) return;
    closeDropdown();
    menu.previousElementSibling.focus();
});

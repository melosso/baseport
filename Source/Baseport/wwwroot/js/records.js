let recordPageSize = 25;
const NUMERIC_TYPES = new Set(['number', 'currency']);

/* records grid: server-paged, server-searched */

function debouncedRecordSearch() {
    clearTimeout(recordSearchTimer);
    recordSearchTimer = setTimeout(() => {
        recordPage = 1;
        loadRecords();
    }, 250);
}

async function loadRecords(page) {
    if (!currentTablePublicId) return;
    const proxyNote = document.getElementById('recordsProxyNote');
    const wrap = document.querySelector('#recordsView .table-wrap');
    if (currentTableProxyUrl) {
        proxyNote.classList.remove('hidden');
        proxyNote.innerText = `Proxy table, submissions are forwarded to ${currentTableProxyUrl} and nothing is stored locally.`;
        wrap.classList.add('hidden');
        document.getElementById('recordsEmpty').classList.add('hidden');
        document.getElementById('recordsPager').replaceChildren();
        return;
    }
    proxyNote.classList.add('hidden');
    wrap.classList.remove('hidden');

    recordPage = page || recordPage || 1;
    const q = (document.getElementById('recordSearch').value || '').trim();

    const table = currentTables.find((t) => t.id === currentTablePublicId);
    const columns = table ? table.fields : [];
    document.getElementById('recordsHead').innerHTML =
        columns
            .map(
                (f) =>
                    `<th${NUMERIC_TYPES.has(f.dataType) ? ' class="r"' : ''} data-sort="${escapeHtml(f.name)}" data-icon="${typeIconName(f.dataType)}">${escapeHtml(f.label || f.name)}</th>`
            )
            .join('') +
        `<th data-sort="__created" data-icon="clock">Created</th><th data-sort="updatedAt" data-icon="clock">Modified</th><th><span class="sr-only">Actions</span></th>`;
    const sortKey = 'records.' + currentTablePublicId;
    initSortableHeaders('recordsHead', sortKey, '__created', () => {
        recordPage = 1;
        loadRecords();
    });

    const sort = sortState(sortKey, '__created');
    const sortParams =
        sort.key === '__created' ? `&order=${sort.dir}` : `&sort=${encodeURIComponent(sort.key)}&order=${sort.dir}`;

    const meta = await ui.fragment(
        'recordsBody',
        `/api/_admin/fragments/records/${currentTablePublicId}?page=${recordPage}&pageSize=${recordPageSize}` +
            (q ? `&q=${encodeURIComponent(q)}` : '') +
            sortParams
    );
    if (!meta) return;

    document.getElementById('recordsEmpty').classList.toggle('hidden', meta.total > 0);
    document.getElementById('recordsEmpty').innerText = q
        ? 'No records match that search. Try a whole word, or the start of one.'
        : 'No records yet.';
    ui.pager(document.getElementById('recordsPager'), {
        ...meta,
        onPage: loadRecords,
        onPageSize: (n) => {
            recordPageSize = n;
            loadRecords(1);
        }
    });
}

function deleteRecord(rid, label) {
    openModal({
        title: 'Delete record',
        message: label ? `Delete "${label}"? This cannot be undone.` : 'Delete this record? This cannot be undone.',
        confirmLabel: 'Delete',
        danger: true,
        onConfirm: async () => {
            await fetch(`/api/_admin/tables/${currentTablePublicId}/records/${rid}`, {
                method: 'DELETE'
            });
            await loadRecords();
            await loadTables();
        }
    });
}

const NON_WRITABLE_TYPES = new Set(['calculated', 'formula', 'derived', 'internal', 'systemid', 'system_id']);

function normalizeFieldType(t) {
    return (
        {
            markdown: 'longtext',
            price: 'currency',
            checkbox: 'boolean',
            timestamp: 'datetime',
            tags: 'multiselect',
            media: 'file',
            relation: 'reference'
        }[t] || t
    );
}

function parseFieldOptions(json) {
    try {
        const o = JSON.parse(json || '[]');
        return Array.isArray(o) ? o.filter((x) => typeof x === 'string') : [];
    } catch (e) {
        return [];
    }
}

function schemaMembers(f) {
    try {
        const o = JSON.parse(f.optionsJson || '{}');
        return Array.isArray(o.fields) ? o.fields.map((m) => m.name).filter(Boolean) : [];
    } catch (e) {
        return [];
    }
}

function refTableId(json) {
    try {
        const o = JSON.parse(json || '{}');
        return o && typeof o === 'object' && !Array.isArray(o) ? o.tableId || '' : '';
    } catch (e) {
        return '';
    }
}

function fetchReferenceOptions(targetId, query, signal) {
    return fetch(`/api/_admin/tables/${targetId}/records?q=${encodeURIComponent(query)}&pageSize=20`, {
        signal
    })
        .then((r) => r.json())
        .then((data) =>
            (data.rows || []).map((rec) => ({
                id: rec.id,
                label: recordLabel(rec)
            }))
        );
}

function recordLabel(rec) {
    const vals = Object.values(rec.data || {})
        .filter((v) => !v?.masked)
        .map((v) => String(v))
        .filter(Boolean);
    return (vals[0] || 'Record').slice(0, 40);
}

const IDENTIFIER_ICON = '<i class="ph ph-key field-id-icon" title="Identifier field"></i>';

function openNewRecordModal() {
    recordSheet();
}

async function openRecord(id) {
    const record = await ui.send(`/api/_admin/tables/${currentTablePublicId}/records/${id}`, {
        failure: 'Could not open the record.'
    });
    if (record) recordSheet(record);
}

function recordInputText(type, value) {
    if (value === null || value === undefined) return '';
    if (type === 'multiselect') return joinOptions([].concat(value));
    if (type === 'datetime') return String(value).slice(0, 16);
    return typeof value === 'object' ? JSON.stringify(value, null, 2) : String(value);
}

function recordSheet(record) {
    const table = currentTables.find((t) => t.id === currentTablePublicId);
    if (!table) return;
    const fields = (table.fields || [])
        .filter((f) => !NON_WRITABLE_TYPES.has(f.dataType))
        .sort((a, b) => a.position - b.position);

    const body = document.createElement('div');
    const inputs = {};

    const fieldRow = (f) => {
        const type = normalizeFieldType(f.dataType);
        const label = (f.label || f.name) + (f.isRequired ? ' *' : '');
        const id = 'rf_' + f.name;
        if (f.isSensitive && record?.data[f.name]?.masked) {
            const masked = ui.field(label, {
                id,
                value: '••••••',
                help: 'Select Show to read the value. The audit log records it.'
            });
            masked.ctrl.disabled = true;
            const line = ui.el('div', 'input-group');
            masked.ctrl.replaceWith(line);
            const show = ui.button(
                'Show',
                () =>
                    ui.busy(show, async () => {
                        const shown = await ui.send(
                            `/api/_admin/tables/${currentTablePublicId}/records/${record.id}/reveal`,
                            { method: 'POST', body: { field: f.name }, failure: 'Could not show the value.' }
                        );
                        if (!shown) return;
                        record.data[f.name] = shown.value;
                        masked.replaceWith(fieldRow(f));
                    }),
                { variant: 'btn-outline' }
            );
            show.setAttribute('aria-label', `Show ${f.label || f.name}`);
            line.append(masked.ctrl, show);
            return masked;
        }
        const stored = recordInputText(type, record?.data[f.name]);
        let row;
        if (type === 'longtext')
            row = ui.field(label, {
                id,
                type: 'textarea',
                help: f.helpText
            });
        else if (type === 'boolean')
            row = ui.field(label, {
                id,
                type: 'checkbox',
                help: f.helpText
            });
        else if (type === 'number')
            row = ui.field(label, {
                id,
                type: 'number',
                help: f.helpText
            });
        else if (type === 'currency')
            row = ui.field(label, {
                id,
                type: 'number',
                placeholder: '0.00',
                help: f.helpText || f.currency || ''
            });
        else if (type === 'date')
            row = ui.field(label, {
                id,
                type: 'date',
                help: f.helpText
            });
        else if (type === 'datetime')
            row = ui.field(label, {
                id,
                type: 'datetime-local',
                help: f.helpText
            });
        else if (type === 'select') {
            const opts = parseFieldOptions(f.optionsJson);
            if (stored && !opts.includes(stored)) opts.push(stored);
            row = ui.field(label, {
                id,
                type: 'select',
                options: [['', '- Select -']].concat(opts.map((o) => [o, o])),
                help: f.helpText
            });
        } else if (type === 'multiselect') {
            const opts = parseFieldOptions(f.optionsJson);
            row = ui.field(label, {
                id,
                type: 'text',
                placeholder: opts.length ? opts.join(', ') : '',
                help: ((f.helpText ? f.helpText + ' ' : '') + 'Comma-separated.').trim()
            });
        } else if (type === 'file') {
            row = ui.field(label, {
                id,
                type: 'file',
                help: stored ? 'Choose a file to replace the current one.' : f.helpText
            });
            // An upload here is stored publicly, so it cannot replace a private attachment.
            if (stored.startsWith('/api/forms/')) {
                row.ctrl.disabled = true;
                row.querySelector('.field-help').textContent = 'A visitor sent this file. You cannot replace it here.';
            }
        } else if (type === 'reference') {
            const targetId = refTableId(f.optionsJson);
            row = ui.combobox(label, {
                id,
                value: stored,
                placeholder: 'Search…',
                help: f.helpText,
                fetchOptions: (query, signal) => fetchReferenceOptions(targetId, query, signal)
            });
        } else if (type === 'email')
            row = ui.field(label, {
                id,
                type: 'email',
                help: f.helpText
            });
        else if (type === 'url')
            row = ui.field(label, {
                id,
                type: 'url',
                help: f.helpText
            });
        else if (type === 'time')
            row = ui.field(label, {
                id,
                type: 'time',
                help: f.helpText
            });
        else if (type === 'password')
            row = ui.field(label, {
                id,
                type: 'password',
                help: record ? 'Leave blank to keep the current password.' : f.helpText
            });
        else if (type === 'slug') {
            row = ui.field(label, {
                id,
                type: 'text',
                placeholder: 'auto-generated if left blank',
                help: f.helpText
            });
        } else if (type === 'richtext') {
            row = ui.field(label, {
                id,
                type: 'textarea',
                help: ((f.helpText ? f.helpText + ' ' : '') + 'HTML is sanitized on save.').trim()
            });
        } else if (type === 'json') {
            const members = schemaMembers(f);
            row = ui.field(label, {
                id,
                type: 'textarea',
                placeholder: members.length ? `{ "${members[0]}": ... }` : '{ }',
                help: (
                    (f.helpText ? f.helpText + ' ' : '') +
                    (members.length ? `Members: ${members.join(', ')}.` : 'Raw JSON object.')
                ).trim()
            });
        } else if (type === 'array') {
            const members = schemaMembers(f);
            row = ui.field(label, {
                id,
                type: 'textarea',
                placeholder: members.length ? `[{ "${members[0]}": ... }]` : '["a", "b"]',
                help: (
                    (f.helpText ? f.helpText + ' ' : '') +
                    (members.length ? `Rows of: ${members.join(', ')}.` : 'JSON array of text/number/boolean values.')
                ).trim()
            });
        } else {
            row = ui.field(label, {
                id,
                type: 'text',
                help: f.helpText
            });
        }
        (row.querySelector('.combobox-box input[type="text"]') || row.ctrl).dataset.field = f.name.toLowerCase();
        if (f.isIdentifier) {
            const labelText = row.querySelector('.field-label-text');
            if (labelText) labelText.insertAdjacentHTML('beforeend', ' ' + IDENTIFIER_ICON);
        }
        if (type === 'boolean') row.ctrl.checked = record?.data[f.name] === true;
        else if (type !== 'file') row.ctrl.value = stored;
        inputs[f.name] = {
            type,
            ctrl: row.ctrl,
            // The browser can normalize a value, so compare with what the control shows.
            before: type === 'boolean' ? row.ctrl.checked : row.ctrl.value
        };
        return row;
    };
    fields.forEach((f) => body.appendChild(fieldRow(f)));

    if (!fields.length)
        body.appendChild(
            Object.assign(document.createElement('p'), {
                className: 'muted',
                innerText: 'This table has no editable fields.'
            })
        );

    const actions = document.createElement('div');
    actions.className = 'form-actions';
    const createBtn = ui.button(record ? 'Save' : 'Create', () =>
        ui.busy(createBtn, () => submitRecord(inputs, record))
    );
    actions.appendChild(
        ui.button('Cancel', closeSheet, {
            variant: 'btn-outline'
        })
    );
    actions.appendChild(createBtn);

    openSheet(record ? 'Edit record' : 'New record', body, actions);
}

async function submitRecord(all, record) {
    const inputs = Object.fromEntries(
        Object.entries(all).filter(
            ([, { type, ctrl, before }]) => !record || (type === 'boolean' ? ctrl.checked : ctrl.value) !== before
        )
    );
    if (record && !Object.keys(inputs).length) return closeSheet();
    const hasFile = Object.values(inputs).some((i) => i.type === 'file');
    const url = `/api/_admin/tables/${currentTablePublicId}/records${record ? '/' + record.id : ''}`;
    const method = record ? 'PATCH' : 'POST';
    let res;

    if (hasFile) {
        const fd = new FormData();
        for (const name in inputs) {
            const { type, ctrl } = inputs[name];
            if (type === 'file') {
                if (ctrl.files[0]) fd.append(name, ctrl.files[0]);
            } else if (type === 'boolean') {
                if (ctrl.checked || record) fd.append(name, String(ctrl.checked));
            } else if (type === 'multiselect') {
                const chosen = splitOptions(ctrl.value);
                (chosen.length || !record ? chosen : ['']).forEach((v) => fd.append(name, v));
            } else if (ctrl.value !== '' || record) {
                fd.append(name, ctrl.value);
            }
        }
        res = await fetch(url, {
            method,
            body: fd
        });
    } else {
        const payload = {};
        for (const name in inputs) {
            const { type, ctrl } = inputs[name];
            if (type === 'boolean') {
                payload[name] = ctrl.checked;
                continue;
            }
            const raw = ctrl.value;
            if (raw === '' || raw === null || raw === undefined) {
                if (record) payload[name] = null;
                continue;
            }
            if (type === 'number' || type === 'currency') payload[name] = Number(raw);
            else if (type === 'multiselect') payload[name] = splitOptions(raw);
            else if (type === 'json' || type === 'array') {
                try {
                    payload[name] = JSON.parse(raw);
                } catch (e) {
                    payload[name] = raw; // not valid json, let the server reject it
                }
            } else payload[name] = raw;
        }
        res = await fetch(url, {
            method,
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify(payload)
        });
    }

    const created = await ui.handle(res, {
        success: record ? 'Record saved.' : 'Record created.',
        failure: 'Could not save the record.'
    });
    if (!created) return;
    closeSheet();
    await loadRecords();
    await loadTables();
}

/* table settings: description + REST API exposure */

async function saveTableSettings(btn) {
    if (!currentTablePublicId) return;
    let saved = false;
    await ui.busy(btn, async () => {
        const res = await fetch(`/api/_admin/tables/${currentTablePublicId}`, {
            method: 'PATCH',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify(tableSettingsPayload())
        });
        saved = await ui.handle(res, {
            success: 'Table settings saved.',
            failure: 'Could not save the table settings.'
        });
        if (!saved) return;
        tableDirty = false;
        await loadTables();
        const table = currentTables.find((t) => t.id === currentTablePublicId) || {};
        applyProxySettings(table);
        renderBreadcrumb(parseRoute());
    });
    if (saved) updateSaveButtons();
}

async function refreshAll() {
    await loadTables();
    if (!currentTablePublicId) return;
    const table = currentTables.find((x) => x.id === currentTablePublicId);
    if (table) renderFields(table.fields);
    reloadTableSections();
    if (parseRoute().view === 'schema') loadTableSchema();
    loadRecords();
}

function escapeHtml(s) {
    return ui.escape(s);
}

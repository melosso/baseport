// table and record import utility functions

const IMPORT_ACCEPT = '.csv,.tsv,.txt,.json,.jsonl,.ndjson,.xml';

let importFile = null;

function importForm(extra) {
    const data = new FormData();
    data.append('file', importFile);
    Object.entries(extra || {}).forEach(([k, v]) => data.append(k, v));
    return data;
}

function importFileRow(help, onPick) {
    const row = ui.field('File', {
        id: 'impFile',
        type: 'file',
        help
    });
    row.ctrl.accept = IMPORT_ACCEPT;
    row.ctrl.onchange = () => {
        importFile = row.ctrl.files && row.ctrl.files[0];
        if (importFile) onPick();
    };
    return row;
}

let importEls = null;

function openImportDefinition() {
    importFile = null;
    const body = ui.el('div');
    body.appendChild(importFileRow('CSV, JSON or XML. Field types are detected from the data.', () => previewImport()));

    const nameRow = ui.field('Table name', {
        id: 'impName',
        placeholder: 'Taken from the file name'
    });
    nameRow.hidden = true;
    body.appendChild(nameRow);

    const preview = ui.el('div', null, {
        id: 'impPreview'
    });
    body.appendChild(preview);

    const withRowsRow = ui.field('Also import the rows', {
        id: 'impWithRows',
        type: 'checkbox',
        value: true
    });
    withRowsRow.hidden = true;
    body.appendChild(withRowsRow);

    const create = ui.button('Create table', () => ui.busy(create, () => createFromImport()));
    create.hidden = true;
    create.id = 'impCreate';

    importEls = {
        nameRow,
        name: nameRow.ctrl,
        preview,
        withRowsRow,
        withRows: withRowsRow.ctrl,
        create
    };

    const actions = ui.el('div', 'form-actions');
    actions.appendChild(
        ui.button('Cancel', () => ui.closeSheet(), {
            variant: 'btn-outline'
        })
    );
    actions.appendChild(create);

    ui.sheet('Import', body, actions);
}

async function previewImport() {
    const els = importEls;
    els.preview.textContent = 'Reading the file...';

    const res = await fetch('/api/_admin/tables/import', {
        method: 'POST',
        body: importForm({
            preview: 'true'
        })
    });
    const data = await ui.handle(res, {
        failure: 'Could not read the file.'
    });
    if (!data) {
        els.preview.textContent = '';
        return;
    }

    renderImportPreview(els.preview, data);
    els.nameRow.hidden = false;
    if (!els.name.value.trim()) els.name.value = data.name || '';
    els.withRowsRow.hidden = false;
    els.withRowsRow.querySelector('.field-label-text').textContent = `Also import ${ui.count(data.rowCount, 'row')}`;
    els.create.hidden = false;
}

function renderImportPreview(target, data) {
    target.textContent = '';
    const note = ui.el('p', 'sheet-note', {
        textContent: `${ui.count(data.fields.length, 'column')}, ${ui.count(data.rowCount, 'row')}.`
    });
    target.appendChild(note);

    const wrap = ui.el('div', 'table-wrap');
    const table = ui.el('table', 'table');
    const head = ui.el('tr');
    ['Column', 'Field', 'Type', 'Required'].forEach((h) =>
        head.appendChild(
            ui.el('th', null, {
                textContent: h
            })
        )
    );
    table.appendChild(ui.el('thead')).appendChild(head);

    const tbody = ui.el('tbody');
    (data.fields || []).forEach((f) => {
        const tr = ui.el('tr');
        [f.label || f.name, f.name, f.dataType, f.isRequired ? 'Yes' : ''].forEach((v) =>
            tr.appendChild(
                ui.el('td', null, {
                    textContent: v
                })
            )
        );
        tbody.appendChild(tr);
    });
    table.appendChild(tbody);
    wrap.appendChild(table);
    target.appendChild(wrap);

    (data.errors || []).forEach((e) => ui.toast(e, 'error'));
}

async function createFromImport() {
    const name = importEls.name.value.trim();
    const withRecords = importEls.withRows.checked;

    const res = await fetch('/api/_admin/tables/import', {
        method: 'POST',
        body: importForm({
            name,
            withRecords: withRecords ? 'true' : 'false'
        })
    });
    const data = await ui.handle(res, {
        failure: 'Could not create the table.'
    });
    if (!data) return;

    ui.toast(`Imported ${ui.count(data.fieldCount, 'field')} and ${ui.count(data.recordCount, 'row')}.`, 'success');
    ui.closeSheet();
    await loadTables();
    navigate(`/tables/${data.table.id}`);
}

function importExistingNote(count) {
    return `Every row becomes a new record. Existing records (${count}) stay unchanged.`;
}

function openImportRecords() {
    importFile = null;
    const body = ui.el('div');
    const submit = ui.button('Import', () => ui.busy(submit, () => importRecords()));
    submit.hidden = true;

    body.appendChild(
        importFileRow('CSV, JSON or XML. Columns are matched to fields by name or label.', () => {
            submit.hidden = false;
        })
    );
    body.appendChild(
        ui.el('p', 'sheet-note', {
            textContent: 'If any row has an error, nothing is imported.'
        })
    );

    const existing = currentTables.find((t) => t.id === currentTablePublicId)?.recordCount || 0;
    if (existing > 0) {
        body.appendChild(
            ui.el('p', 'sheet-note sheet-warning', {
                textContent: importExistingNote(existing)
            })
        );
    }

    const actions = ui.el('div', 'form-actions');
    actions.appendChild(
        ui.button('Cancel', () => ui.closeSheet(), {
            variant: 'btn-outline'
        })
    );
    actions.appendChild(submit);
    ui.sheet('Import records', body, actions);
}

async function importRecords() {
    const existing = currentTables.find((t) => t.id === currentTablePublicId)?.recordCount || 0;
    if (existing > 0) {
        const ok = await ui.confirm({
            title: 'Add to existing records?',
            message: importExistingNote(existing),
            confirmLabel: 'Import'
        });
        if (!ok) return;
    }

    const res = await fetch(`/api/_admin/tables/${currentTablePublicId}/records/import`, {
        method: 'POST',
        body: importForm()
    });
    const data = await ui.handle(res, {
        failure: 'Could not import the rows.'
    });
    if (!data) return;

    ui.toast(`Imported ${ui.count(data.imported, 'row')} into ${(data.fields || []).join(', ')}.`, 'success');
    ui.closeSheet();
    await loadRecords();
}

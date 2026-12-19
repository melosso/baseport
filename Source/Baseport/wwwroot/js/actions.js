let actionsAll = [];
let actionEditingId = null;
let actionSteps = []; // [{ type: 'runExpression', expr }] | [{ type: 'updateRecord', setJson: { Field: expr, ... } }]
let actionTableFieldsList = [];

async function loadActions() {
    const actions = await ui.send('/api/_admin/actions', { failure: 'Could not load actions.' });
    if (!actions) return;
    actionsAll = actions;
    await renderActionsList();
    refreshSidebar('actions');
}

const TRIGGER_LABELS = {
    onCreate: 'On create',
    onUpdate: 'On update',
    onDelete: 'On delete'
};

async function renderActionsList(page = 1, pageSize = 25) {
    const sort = sortState('actions', 'name');
    initSortableHeaders('actionsHead', 'actions', 'name', () => renderActionsList(1, pageSize));
    const query = new URLSearchParams({ sort: sort.key, order: sort.dir, page, pageSize });
    const meta = await ui.fragment('actionsRows', `/api/_admin/fragments/actions?${query}`);
    if (!meta) return;
    document.getElementById('actionsEmpty').classList.toggle('hidden', meta.total > 0);
    ui.pager(document.getElementById('actionsPager'), {
        ...meta,
        onPage: (p) => renderActionsList(p, pageSize),
        onPageSize: (n) => renderActionsList(1, n)
    });
}

function deleteAction(id) {
    const a = actionsAll.find((x) => x.id === id);
    openModal({
        title: 'Delete action',
        message: `Are you sure you want to delete the action "${a ? a.name : id}"? Queued runs will not execute.`,
        confirmLabel: 'Delete',
        danger: true,
        onConfirm: async () => {
            const res = await fetch(`/api/_admin/actions/${id}`, {
                method: 'DELETE'
            });
            if (
                !(await ui.handle(res, {
                    success: 'Action deleted.',
                    failure: 'The action could not be deleted.'
                }))
            )
                return;
            if (actionEditingId === id) return navigate('/actions');
            await loadActions();
        }
    });
}

function deleteCurrentAction() {
    if (actionEditingId) deleteAction(actionEditingId);
}

/* editor shell */

function newAction() {
    actionEditingId = null;
    document.getElementById('actionDeleteBtn').classList.add('hidden');
    document.getElementById('actionRunsPanel').classList.add('hidden');
    document.getElementById('actionName').value = '';
    document.getElementById('actionTrigger').value = 'onCreate';
    document.getElementById('actionEnabled').checked = true;
    document.getElementById('saveActionBtn').innerText = 'Save action';
    document.getElementById('actionTable').disabled = false;
    fillActionTableSelect();
    onActionTableChange();
    actionSteps = [];
    renderActionSteps();
    document.getElementById('actionEditor').classList.remove('hidden');
    document.getElementById('actionEditor').scrollIntoView({
        behavior: 'smooth'
    });
}

async function editAction(id) {
    const a = await fetch(`/api/_admin/actions/${id}`)
        .then((r) => r.json())
        .catch(() => null);
    if (!a || !a.id)
        return navigate('/actions', {
            replace: true
        });

    actionEditingId = a.id;
    document.getElementById('actionDeleteBtn').classList.remove('hidden');
    refreshSidebar('actions');
    document.getElementById('actionName').value = a.name || '';
    document.getElementById('actionTrigger').value = a.triggerKind;
    document.getElementById('actionEnabled').checked = !!a.isEnabled;
    document.getElementById('saveActionBtn').innerText = 'Save changes';
    fillActionTableSelect(a.tableId);
    document.getElementById('actionTable').disabled = true; // fixed after creation, same reason as a form's table
    onActionTableChange();
    actionSteps = parseStepsJson(a.stepsJson);
    renderActionSteps();
    document.getElementById('actionRunsPanel').classList.remove('hidden');
    await loadActionRuns(id);
    document.getElementById('actionEditor').classList.remove('hidden');
    document.getElementById('actionEditor').scrollIntoView({
        behavior: 'smooth'
    });
}

function closeActionEditor() {
    actionEditingId = null;
    refreshSidebar('actions');
    document.getElementById('actionEditor').classList.add('hidden');
}

function cancelActionEditor() {
    navigate('/actions');
}

function fillActionTableSelect(selected) {
    const sel = document.getElementById('actionTable');
    sel.innerHTML = currentTables
        .map((t) => `<option value="${t.id}" ${t.id === selected ? 'selected' : ''}>${escapeHtml(t.name)}</option>`)
        .join('');
}

function onActionTableChange() {
    const tableId = document.getElementById('actionTable').value;
    const table = currentTables.find((t) => t.id === tableId);
    actionTableFieldsList = table ? table.fields || [] : [];
    renderActionSteps(); // field pickers inside updateRecord steps depend on the table
}

const RUN_STATUS = {
    done: ['Done', 'status-ok'],
    pending: ['Pending', 'status-off'],
    closed: ['Closed', 'status-off'],
    failed: ['Failed', 'status-bad'],
    uncertain: ['Uncertain', 'status-bad']
};

async function loadActionRuns(id) {
    const runs = await ui.send(`/api/_admin/actions/${id}/runs`, { failure: 'Could not load recent runs.' });
    if (!runs || id !== actionEditingId) return;
    const rows = document.getElementById('actionRunsRows');
    rows.innerHTML = runs
        .map((r) => {
            const [label, color] = RUN_STATUS[r.status] || [r.status, 'status-off'];
            const detail =
                r.status === 'pending' ? `Next attempt ${ui.when(r.nextAttemptAt)}. ${r.lastError}` : r.lastError;
            return `<tr>
                <td class="muted">${escapeHtml(ui.when(r.createdAt))}</td>
                <td class="mono-id">${escapeHtml(r.recordId)}</td>
                <td>${escapeHtml(TRIGGER_LABELS[r.triggerKind] || r.triggerKind)}</td>
                <td><span class="${color}">${escapeHtml(label)}</span></td>
                <td class="r">${r.step} of ${r.steps}</td>
                <td class="r">${r.attempts}</td>
                <td>${escapeHtml(detail || '-')}</td>
                <td class="actions"></td>
            </tr>`;
        })
        .join('');
    runs.forEach((run, i) =>
        rows.rows[i].cells[7].append(ui.button('Inspect', () => inspectRun(run), { variant: 'btn-outline btn-sm' }))
    );
    document.getElementById('actionRunsEmpty').classList.toggle('hidden', runs.length > 0);
}

function inspectRun(run) {
    const body = ui.el('div');
    const [label] = RUN_STATUS[run.status] || [run.status];
    const details = {
        Status: `${label}, step ${run.step} of ${run.steps}`,
        Detail: run.lastError,
        Record: run.recordId,
        Submission: run.receiptId,
        Form: run.formId && `${run.formId}, release ${run.publishedRevision}`,
        'Started by': run.actorId,
        Queued: ui.when(run.createdAt),
        Updated: ui.when(run.updatedAt),
        Decision: run.decision && `${run.decision} by ${run.decidedBy}, ${ui.when(run.decidedAt)}`
    };
    for (const [name, value] of Object.entries(details)) if (value) formProperty(body, name, value);

    const actions = ui.el('div', 'row');
    if (run.status === 'uncertain') {
        const received = ui.field('The receiver confirmed that nothing arrived', { type: 'checkbox' });
        const retry = ui.button('Retry', () => decideRun(run, 'retry'), { variant: 'btn-outline' });
        retry.disabled = true;
        received.addEventListener('change', (e) => (retry.disabled = !e.target.checked));
        body.append(received);
        actions.append(
            ui.button('Close run', () => decideRun(run, 'close'), { variant: 'btn-outline' }),
            retry,
            ui.button('Mark delivered', () => decideRun(run, 'delivered'))
        );
    } else if (run.status === 'failed')
        actions.append(
            ui.button('Close run', () => decideRun(run, 'close'), { variant: 'btn-outline' }),
            ui.button('Retry', () => decideRun(run, 'retry'))
        );
    ui.sheet('Action run', body, actions, { trackChanges: false });
}

async function decideRun(run, decision) {
    const success = {
        retry: 'The run continues within a minute.',
        delivered: 'Delivery recorded.',
        close: 'Run closed.'
    }[decision];
    const result = await ui.send(`/api/_admin/actions/${actionEditingId}/runs/${run.id}/${decision}`, {
        method: 'POST',
        success,
        failure: 'Could not update this run.'
    });
    if (!result) return;
    ui.closeSheet();
    await loadActionRuns(actionEditingId);
}

/* steps */

function parseStepsJson(stepsJson) {
    try {
        const parsed = JSON.parse(stepsJson || '[]');
        return Array.isArray(parsed) ? parsed : [];
    } catch (e) {
        return [];
    }
}

function stepsToJson() {
    return JSON.stringify(actionSteps);
}

function addActionStep(type) {
    actionSteps.push(
        type === 'updateRecord'
            ? { type: 'updateRecord', setJson: {} }
            : type === 'httpRequest'
              ? { type: 'httpRequest', url: '', method: 'POST', headers: {}, bodyTemplate: {} }
              : { type: 'runExpression', expr: '' }
    );
    renderActionSteps();
}

const STEP_LABELS = {
    updateRecord: 'update record',
    httpRequest: 'HTTP request',
    runExpression: 'run expression'
};

function removeActionStep(i) {
    actionSteps.splice(i, 1);
    renderActionSteps();
}

function renderActionSteps() {
    const container = document.getElementById('actionSteps');
    container.innerHTML = '';
    document.getElementById('actionStepsEmpty').classList.toggle('hidden', actionSteps.length > 0);

    actionSteps.forEach((step, i) => {
        const el = document.createElement('div');
        el.className = 'brow';

        const head = document.createElement('div');
        head.className = 'brow-head';
        const type = document.createElement('span');
        type.className = 'brow-type';
        type.innerText = STEP_LABELS[step.type] || step.type;
        head.appendChild(type);
        const actions = document.createElement('div');
        actions.className = 'brow-actions';
        const rm = document.createElement('button');
        rm.type = 'button';
        rm.className = 'icon-btn danger';
        rm.innerHTML = ui.icon('x');
        rm.setAttribute('aria-label', 'Remove');
        rm.title = 'Remove step';
        rm.onclick = () => removeActionStep(i);
        actions.appendChild(rm);
        head.appendChild(actions);
        el.appendChild(head);

        if (step.type === 'runExpression') {
            const lab = document.createElement('label');
            lab.className = 'brow-field-label';
            lab.innerText = 'Expression';
            const inp = document.createElement('input');
            inp.className = 'input input-sm';
            inp.value = step.expr || '';
            inp.placeholder = 'data.Qty > 0';
            inp.oninput = () => {
                step.expr = inp.value;
            };
            lab.appendChild(inp);
            el.appendChild(lab);
            attachFieldExprAutocomplete(inp, () => actionTableFieldsList.map((f) => f.name));
        } else if (step.type === 'updateRecord') {
            const rows = document.createElement('div');
            rows.className = 'brow-container-rows';
            Object.keys(step.setJson).forEach((fieldName) => {
                rows.appendChild(actionSetFieldRow(step, fieldName));
            });
            el.appendChild(rows);

            const addBtn = document.createElement('button');
            addBtn.type = 'button';
            addBtn.className = 'btn btn-outline btn-sm';
            addBtn.innerText = 'Set field';
            addBtn.style.marginTop = '.5rem';
            addBtn.onclick = () => {
                const first = actionTableFieldsList.find((f) => !(f.name in step.setJson));
                if (!first) {
                    ui.toast('Every field on this table already has a value here.', 'error');
                    return;
                }
                step.setJson[first.name] = '';
                renderActionSteps();
            };
            el.appendChild(addBtn);
        } else if (step.type === 'httpRequest') {
            el.appendChild(actionHttpRequestEditor(step));
        }

        container.appendChild(el);
    });
}

function actionHttpRequestEditor(step) {
    const wrap = document.createElement('div');
    if (!step.headers) step.headers = {};
    if (!step.bodyTemplate) step.bodyTemplate = {};

    const urlLab = document.createElement('label');
    urlLab.className = 'brow-field-label';
    urlLab.innerText = 'URL';
    const urlInp = document.createElement('input');
    urlInp.className = 'input input-sm';
    urlInp.value = step.url || '';
    urlInp.placeholder = 'https://example.com/hook';
    urlInp.oninput = () => {
        step.url = urlInp.value;
    };
    urlLab.appendChild(urlInp);
    wrap.appendChild(urlLab);

    const methodLab = document.createElement('label');
    methodLab.className = 'brow-field-label';
    methodLab.innerText = 'Method';
    const methodSel = document.createElement('select');
    methodSel.className = 'input input-sm';
    methodSel.innerHTML = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE']
        .map((m) => `<option value="${m}" ${(step.method || 'POST') === m ? 'selected' : ''}>${m}</option>`)
        .join('');
    methodSel.onchange = () => {
        step.method = methodSel.value;
    };
    methodLab.appendChild(methodSel);
    wrap.appendChild(methodLab);

    const retry = ui.switchRow('Receiver supports retries with Idempotency-Key', {
        checked: step.supportsIdempotency === true
    });
    retry.ctrl.onchange = () => {
        step.supportsIdempotency = retry.ctrl.checked;
    };
    wrap.appendChild(retry);

    wrap.appendChild(actionKeyValueList('Headers', step.headers, 'Add header', 'Header name', 'Value', false));
    wrap.appendChild(actionKeyValueList('Body', step.bodyTemplate, 'Add field', 'Field name', "'received'", true));
    return wrap;
}

function actionKeyValueList(title, obj, addLabel, keyPlaceholder, valuePlaceholder, isExpression) {
    const wrap = document.createElement('div');
    const heading = document.createElement('label');
    heading.className = 'brow-field-label';
    heading.innerText = title;
    wrap.appendChild(heading);

    const rows = document.createElement('div');
    rows.className = 'brow-container-rows';

    function renderRows() {
        rows.innerHTML = '';
        Object.keys(obj).forEach((initialKey) => {
            let currentKey = initialKey;
            const row = document.createElement('div');
            row.className = 'brow-fields';

            const keyInp = document.createElement('input');
            keyInp.className = 'input input-sm';
            keyInp.value = currentKey;
            keyInp.placeholder = keyPlaceholder;
            keyInp.onchange = () => {
                if (!keyInp.value || keyInp.value === currentKey) {
                    keyInp.value = currentKey;
                    return;
                }
                if (keyInp.value in obj) {
                    keyInp.value = currentKey;
                    ui.toast(`'${keyInp.value}' is already used here.`, 'error');
                    return;
                }
                const value = obj[currentKey];
                delete obj[currentKey];
                obj[keyInp.value] = value;
                currentKey = keyInp.value;
            };
            row.appendChild(keyInp);

            const valInp = document.createElement('input');
            valInp.className = 'input input-sm';
            valInp.value = obj[currentKey] || '';
            valInp.placeholder = valuePlaceholder;
            valInp.oninput = () => {
                obj[currentKey] = valInp.value;
            };
            row.appendChild(valInp);
            if (isExpression) attachFieldExprAutocomplete(valInp, () => actionTableFieldsList.map((f) => f.name));

            const rm = document.createElement('button');
            rm.type = 'button';
            rm.className = 'icon-btn danger';
            rm.innerHTML = ui.icon('x');
            rm.setAttribute('aria-label', 'Remove');
            rm.title = 'Remove';
            rm.onclick = () => {
                delete obj[currentKey];
                renderRows();
            };
            row.appendChild(rm);

            rows.appendChild(row);
        });
    }
    renderRows();
    wrap.appendChild(rows);

    const addBtn = document.createElement('button');
    addBtn.type = 'button';
    addBtn.className = 'btn btn-outline btn-sm';
    addBtn.innerText = addLabel;
    addBtn.style.marginTop = '.5rem';
    addBtn.onclick = () => {
        let key = keyPlaceholder;
        let n = 1;
        while (key in obj) key = `${keyPlaceholder}${++n}`;
        obj[key] = '';
        renderRows();
    };
    wrap.appendChild(addBtn);
    return wrap;
}

function actionSetFieldRow(step, fieldName) {
    const row = document.createElement('div');
    row.className = 'brow-fields';

    const fieldLab = document.createElement('label');
    fieldLab.className = 'brow-field-label';
    fieldLab.innerText = 'Field';
    const fieldSel = document.createElement('select');
    fieldSel.className = 'input input-sm';
    fieldSel.innerHTML = actionTableFieldsList
        .map(
            (f) =>
                `<option value="${f.name}" ${f.name === fieldName ? 'selected' : ''}>${escapeHtml(f.label || f.name)}</option>`
        )
        .join('');
    fieldSel.onchange = () => {
        const expr = step.setJson[fieldName];
        delete step.setJson[fieldName];
        step.setJson[fieldSel.value] = expr;
        renderActionSteps();
    };
    fieldLab.appendChild(fieldSel);
    row.appendChild(fieldLab);

    const exprLab = document.createElement('label');
    exprLab.className = 'brow-field-label';
    exprLab.innerText = 'Expression';
    const exprInp = document.createElement('input');
    exprInp.className = 'input input-sm';
    exprInp.value = step.setJson[fieldName] || '';
    exprInp.placeholder = "'received'";
    exprInp.oninput = () => {
        step.setJson[fieldName] = exprInp.value;
    };
    exprLab.appendChild(exprInp);
    row.appendChild(exprLab);
    attachFieldExprAutocomplete(exprInp, () => actionTableFieldsList.map((f) => f.name));

    const rm = document.createElement('button');
    rm.type = 'button';
    rm.className = 'icon-btn danger';
    rm.innerHTML = ui.icon('x');
    rm.setAttribute('aria-label', 'Remove');
    rm.title = 'Remove';
    rm.onclick = () => {
        delete step.setJson[fieldName];
        renderActionSteps();
    };
    row.appendChild(rm);

    return row;
}

async function saveAction(btn) {
    const name = document.getElementById('actionName').value.trim();
    if (!name) {
        ui.toast('Action name is required.', 'error');
        return;
    }
    if (!actionSteps.length) {
        ui.toast('An action needs at least one step.', 'error');
        return;
    }
    const body = {
        tableId: document.getElementById('actionTable').value,
        name,
        triggerKind: document.getElementById('actionTrigger').value,
        isEnabled: document.getElementById('actionEnabled').checked,
        stepsJson: stepsToJson()
    };

    await ui.busy(btn, async () => {
        const isNew = !actionEditingId;
        const res = await fetch(isNew ? '/api/_admin/actions' : `/api/_admin/actions/${actionEditingId}`, {
            method: isNew ? 'POST' : 'PATCH',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify(body)
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) {
            ui.toast(data.errors || ['The action could not be saved.'], 'error');
            return;
        }
        ui.toast(isNew ? 'Action created.' : 'Action saved.', 'success');
        await loadActions();
        navigate(`/actions/${data.id}`, {
            replace: true
        });
    });
}

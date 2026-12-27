let actionsAll = [];
let actionSession = null; // { id, editor, doc, name, saved, step, tab, traces, samples, connections, busy }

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
    onDelete: 'On delete',
    schedule: 'Schedule',
    webhook: 'Webhook',
    button: 'App button'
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

async function newAction(tableId) {
    if (!currentTables.length) await loadTables();
    const tables = currentTables.filter((t) => !t.isProxy);
    if (!tables.length) return ui.toast('Create a table first.', 'error');
    const name = ui.field('Name', { placeholder: 'e.g. Approve small orders' });
    const trigger = ui.field('Starts when', { type: 'select', value: 'onCreate', options: FLOW_TRIGGERS });
    const table = ui.field('Table', {
        type: 'select',
        value: tableId || tables[0].id,
        options: tables.map((t) => [t.id, t.name])
    });
    const body = ui.el('div');
    body.append(name, trigger, table);
    const create = ui.button('Create', () =>
        ui.busy(create, async () => {
            const action = await ui.send('/api/_admin/actions/flows', {
                method: 'POST',
                body: {
                    name: name.ctrl.value,
                    tableId: table.ctrl.value,
                    definition: { version: 2, trigger: flowTrigger(trigger.ctrl.value), steps: [] }
                },
                failure: 'Could not create the action.'
            });
            if (!action) return;
            ui.closeSheet();
            actionsAll = [];
            await navigate(`/actions/${action.id}`);
        })
    );
    ui.sheet('New action', body, create);
}

function closeActionEditor() {
    actionSession = null;
}

function actionDocument() {
    return JSON.stringify([actionSession.name, actionSession.doc]);
}

function actionChanged() {
    return !!actionSession?.doc && actionDocument() !== actionSession.saved;
}

window.addEventListener('beforeunload', (event) => {
    if (!actionChanged()) return;
    event.preventDefault();
    event.returnValue = true;
});

function openActionDocument(session, editor) {
    session.editor = editor;
    session.name = editor.name;
    session.doc = structuredClone(editor.definition);
    session.saved = actionDocument();
    session.traces = null;
}

async function editAction(id) {
    const session = (actionSession = { id, step: 'trigger', tab: 'steps', samples: {}, responses: {} });
    const [editor, connections, accounts] = await Promise.all([
        ui.send(`/api/_admin/actions/${encodeURIComponent(id)}/draft`, { failure: 'Could not open this action.' }),
        ui.send('/api/_admin/connections', { failure: 'Could not load connections.' }),
        ui.send('/api/_admin/accounts', { failure: 'Could not load accounts.' })
    ]);
    if (session !== actionSession) return;
    if (!editor || !connections || !accounts) {
        closeActionEditor();
        return navigate('/actions', { replace: true });
    }
    session.connections = connections;
    session.accounts = accounts.filter((a) => !a.isAnonymous && !a.isDisabled);
    openActionDocument(session, editor);
    renderAction();
}

async function changeAction(path, method, success, body) {
    const session = actionSession;
    if (!session || session.busy) return null;
    session.busy = true;
    renderActionState();
    try {
        const data = await ui.send(`/api/_admin/actions/${session.id}${path}`, {
            method,
            body,
            success,
            failure: 'Could not change the action.'
        });
        if (!data || session !== actionSession) return null;
        if (data.definition) {
            openActionDocument(session, data);
            const listed = actionsAll.find((a) => a.id === session.id);
            if (listed) listed.name = data.name;
            refreshSidebar('actions');
            renderBreadcrumb(parseRoute());
        }
        return data;
    } finally {
        session.busy = false;
        if (session === actionSession && session.doc) renderAction();
    }
}

function saveAction() {
    return storeAction('Action saved.');
}

function storeAction(success) {
    const { name, doc, editor } = actionSession;
    return changeAction('/draft', 'PUT', success, { name, definition: doc, updatedAt: editor.updatedAt });
}

async function discardAction() {
    const session = actionSession;
    const discard = await ui.confirm({
        title: 'Discard changes?',
        message: 'This restores the last saved draft.',
        confirmLabel: 'Discard',
        danger: true
    });
    if (!discard || session !== actionSession) return;
    openActionDocument(session, session.editor);
    renderAction();
}

async function publishAction() {
    const session = actionSession;
    if (actionChanged() && !(await storeAction(null))) return;
    if (session !== actionSession) return;
    const issue = session.editor.issues[0];
    if (issue) {
        Object.assign(session, { step: issue.stepId, tab: 'steps' });
        renderAction();
        return ui.toast(issue.message, 'error');
    }
    const publish = await ui.confirm({
        title: 'Publish action?',
        message: session.editor.version
            ? 'New runs use this version. Runs that already started keep theirs.'
            : 'The action turns on and runs whenever its trigger occurs.',
        confirmLabel: 'Publish'
    });
    if (publish && session === actionSession) await changeAction('/publish', 'POST', 'Action published.');
}

function actionMore(event) {
    const { editor } = actionSession;
    ui.menu(event, [
        [editor.isEnabled ? 'Turn off' : 'Turn on', editor.isPublished && (() => switchAction(!editor.isEnabled))],
        ['History', editor.version && actionHistory],
        ['Delete', deleteAction]
    ]);
}

async function switchAction(isEnabled) {
    const session = actionSession;
    if (actionChanged() && !(await storeAction(null))) return;
    const saved = await changeAction('', 'PATCH', isEnabled ? 'Action turned on.' : 'Action turned off.', {
        isEnabled
    });
    if (!saved || session !== actionSession) return;
    await reloadAction(session);
}

async function reloadAction(session) {
    const editor = await ui.send(`/api/_admin/actions/${session.id}/draft`, { failure: 'Could not open this action.' });
    if (!editor || session !== actionSession) return;
    openActionDocument(session, editor);
    renderAction();
}

async function deleteAction() {
    const session = actionSession;
    const remove = await ui.confirm({
        title: 'Delete action?',
        message: `Delete "${session.name}" and its history? Queued runs will not execute. This cannot be undone.`,
        confirmLabel: 'Delete',
        danger: true
    });
    if (!remove || session !== actionSession || !(await changeAction('', 'DELETE', 'Action deleted.'))) return;
    closeActionEditor();
    actionsAll = [];
    await navigate('/actions');
}

async function actionHistory() {
    const session = actionSession;
    const versions = await ui.send(`/api/_admin/actions/${session.id}/versions`, {
        failure: 'Could not load history.'
    });
    if (!versions || session !== actionSession) return;
    const body = ui.el('div');
    for (const row of versions) {
        formProperty(
            body,
            `Version ${row.version}${row.version === session.editor.version ? ' · Latest' : ''}`,
            [ui.when(row.createdAt), row.publisher].filter(Boolean).join(' · ')
        );
        body.lastElementChild.append(
            ui.button(
                'Use as draft',
                () => {
                    session.doc = structuredClone(row.definition);
                    Object.assign(session, { step: 'trigger', tab: 'steps', traces: null });
                    ui.closeSheet();
                    renderAction();
                },
                { variant: 'btn-outline' }
            )
        );
    }
    ui.sheet('History', body, ui.el('div', 'row'));
}

/* rendering */

function renderActionState() {
    const { editor, busy } = actionSession;
    const changed = actionChanged();
    const issues = editor.issues.length;
    document.getElementById('actionState').textContent = [
        !editor.isPublished
            ? 'Not published'
            : `${editor.isEnabled ? 'On' : 'Off'}${editor.version ? `, v${editor.version}` : ''}`,
        changed ? 'Unsaved changes' : editor.isPublished && editor.hasDraft ? 'Unpublished changes' : '',
        !changed && issues ? `${issues} issue${issues === 1 ? '' : 's'} to fix` : '',
        editor.isEnabled && editor.nextRunAt ? `Next run ${ui.when(editor.nextRunAt)}` : ''
    ]
        .filter(Boolean)
        .join(' · ');
    document.getElementById('actionDiscardBtn').disabled = busy || !changed;
    document.getElementById('actionSaveBtn').disabled = busy || !changed;
    document.getElementById('actionPublishBtn').disabled = busy || (!changed && !!editor.version && !editor.hasDraft);
}

function renderAction() {
    renderActionState();
    const { tab } = actionSession;
    for (const name of ['steps', 'runs']) {
        const button = document.getElementById(`actionTab-${name}`);
        button.classList.toggle('active', tab === name);
        button.setAttribute('aria-pressed', String(tab === name));
    }
    document.getElementById('actionWorkspace').classList.toggle('hidden', tab !== 'steps');
    document.getElementById('actionRunsPanel').classList.toggle('hidden', tab !== 'runs');
    if (tab === 'steps') renderFlow();
    else loadActionRuns(actionSession.id);
}

function showActionTab(tab) {
    actionSession.tab = tab;
    renderAction();
}

/* runs */

const RUN_STATUS = {
    done: ['Done', 'status-ok'],
    pending: ['Pending', 'status-off'],
    closed: ['Closed', 'status-off'],
    failed: ['Failed', 'status-bad'],
    uncertain: ['Uncertain', 'status-bad']
};

async function loadActionRuns(id) {
    const runs = await ui.send(`/api/_admin/actions/${id}/runs`, { failure: 'Could not load recent runs.' });
    if (!runs || id !== actionSession?.id) return;
    const rows = document.getElementById('actionRunsRows');
    rows.innerHTML = runs
        .map((r) => {
            const [label, color] = RUN_STATUS[r.status] || [r.status, 'status-off'];
            const detail =
                r.status === 'pending' ? `Continues ${ui.when(r.nextAttemptAt)}. ${r.lastError}` : r.lastError;
            return `<tr>
                <td class="muted">${escapeHtml(ui.when(r.createdAt))}</td>
                <td class="mono-id">${escapeHtml(r.recordId || '-')}</td>
                <td>${escapeHtml(TRIGGER_LABELS[r.triggerKind] || r.triggerKind)}</td>
                <td><span class="${color}">${escapeHtml(label)}</span></td>
                <td>${escapeHtml(runPosition(r))}</td>
                <td class="r">${r.attempts}</td>
                <td class="run-detail">${escapeHtml(detail || '-')}</td>
                <td class="actions"></td>
            </tr>`;
        })
        .join('');
    runs.forEach((run, i) =>
        rows.rows[i].cells[7].append(ui.button('Inspect', () => inspectRun(run), { variant: 'btn-outline btn-sm' }))
    );
    document.getElementById('actionRunsEmpty').classList.toggle('hidden', runs.length > 0);
}

function runPosition(run) {
    if (!run.version) return `${run.step} of ${run.steps}`;
    return run.status === 'done' || !run.nextStep ? '-' : flowStepName(run.nextStep);
}

async function inspectRun(run) {
    const session = actionSession;
    const trace = run.version
        ? await ui.send(`/api/_admin/actions/${session.id}/runs/${run.id}/steps`, {
              failure: 'Could not load the steps.'
          })
        : { rows: [] };
    const reviews = run.version
        ? await ui.send(`/api/_admin/actions/${session.id}/runs/${run.id}/reviews`, {
              failure: 'Could not load the reviews.'
          })
        : [];
    if (!trace || !reviews || session !== actionSession) return;
    const body = ui.el('div');
    const [label] = RUN_STATUS[run.status] || [run.status];
    const details = {
        Status: run.version ? `${label}, version ${run.version}` : `${label}, step ${run.step} of ${run.steps}`,
        'Next step': run.version && run.status !== 'done' && runPosition(run),
        Continues: run.status === 'pending' && ui.when(run.nextAttemptAt),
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

    if (reviews.length) body.append(ui.el('h3', '', { textContent: 'Decisions' }));
    for (const review of reviews) {
        const time = review.decidedAt ? ui.when(review.decidedAt) : `due ${ui.when(review.dueAt)}`;
        formProperty(
            body,
            review.reviewer || 'Deleted account',
            [`${flowOutcome(review.status)}, ${time}`, review.reason].filter(Boolean).join('. ')
        );
        if (review.status === 'pending')
            body.lastElementChild.append(
                ui.button('Reassign', () => reassignReview(review), { variant: 'btn-outline' })
            );
    }
    if (trace.rows.length) body.append(ui.el('h3', '', { textContent: 'Steps' }));
    const steps = flowStepList(trace.steps || []);
    for (const row of trace.rows) body.append(traceDetails(row, steps));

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
    const result = await ui.send(`/api/_admin/actions/${actionSession.id}/runs/${run.id}/${decision}`, {
        method: 'POST',
        success,
        failure: 'Could not update this run.'
    });
    if (!result) return;
    ui.closeSheet();
    await loadActionRuns(actionSession.id);
}

function reassignReview(review) {
    const session = actionSession;
    const others = session.accounts.filter((a) => a.id !== review.assigneeId);
    const reviewer = ui.field('Reviewer', {
        type: 'select',
        value: '',
        options: [['', 'Choose an account'], ...others.map((a) => [a.id, a.username])],
        help: 'The link of the current reviewer stops working.'
    });
    const body = ui.el('div');
    body.append(reviewer);
    const save = ui.button('Reassign', () =>
        ui.busy(save, async () => {
            const saved = await ui.send(`/api/_admin/reviews/${review.id}/assign`, {
                method: 'POST',
                body: { accountId: reviewer.ctrl.value },
                success: 'Review reassigned.',
                failure: 'Could not reassign the review.'
            });
            if (!saved) return;
            ui.closeSheet();
            if (session === actionSession) renderAction();
        })
    );
    ui.sheet('Reassign review', body, save);
}

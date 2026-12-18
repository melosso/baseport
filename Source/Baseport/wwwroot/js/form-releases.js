function openLiveForm() {
    window.open(`/f/${formEditingId}`, '_blank', 'noopener');
}

function copyLiveForm() {
    return ui.copyValue(`${location.origin}/f/${formEditingId}`);
}

async function previewCurrentForm() {
    const session = formSession;
    if (session.invalidLayout) return ui.toast('Fix the layout JSON before previewing.', 'error');
    const schema = await ui.send(`/api/_admin/forms/${formEditingId}/preview`, {
        method: 'POST',
        body: formSnapshot(),
        failure: 'Could not preview the draft.'
    });
    if (!schema || session !== formSession) return;
    const body = ui.el('div');
    const target = ui.el('div');
    body.append(
        ui.el('p', 'muted', { textContent: 'Sample data only. Submission, uploads and links are disabled.' }),
        target
    );
    const sizes = ui.el('div', 'row');
    const sheet = ui.sheet('Draft preview', body, sizes, { trackChanges: false });
    for (const [label, width] of [
        ['Phone', '375px'],
        ['Tablet', '768px'],
        ['Desktop', '1140px']
    ]) {
        const button = ui.button(
            label,
            () => {
                target.style.maxWidth = width;
                for (const option of sizes.children) {
                    option.setAttribute('aria-pressed', String(option === button));
                    option.classList.toggle('btn-outline', option !== button);
                }
            },
            { variant: 'btn-outline' }
        );
        sizes.append(button);
    }
    sheet.style.width = 'min(100vw, 75rem)';
    sizes.lastElementChild.click();
    let revision = 0;
    window.Baseport.previewForm(target, schema, (form, sample) => {
        if (!form.isConnected) return;
        const current = ++revision;
        const fieldNames = schema.table.fields.map((f) => f.name);
        form.querySelectorAll('[data-show-if], [data-expr]').forEach(async (el) => {
            const expression = el.dataset.showIf || el.dataset.expr;
            const result = await ui.send('/api/_admin/validate-expression', {
                method: 'POST',
                body: { expression, fieldNames, sample },
                failure: 'Could not evaluate the preview.'
            });
            if (!result || current !== revision) return;
            if (el.dataset.showIf) el.hidden = !result.visible;
            else if (el.tagName === 'INPUT') el.value = result.sampleOutput;
            else el.textContent = result.sampleOutput;
        });
    });
}

function formProperty(body, label, value) {
    const row = ui.el('div', 'setting-row stack');
    const text = ui.el('div', 'setting-label');
    text.append(ui.el('strong', '', { textContent: label }), ui.el('p', 'muted', { textContent: value }));
    row.append(text);
    body.append(row);
}

function documentDetails(label, value) {
    const details = ui.el('details', 'builder-raw-json');
    details.append(
        ui.el('summary', '', { textContent: label }),
        ui.el('pre', '', { textContent: JSON.stringify(value, null, 2) })
    );
    return details;
}

async function compareForm() {
    const session = formSession;
    const latest = await ui.send(`/api/_admin/forms/${formEditingId}/draft`, {
        failure: 'Could not load the saved draft.'
    });
    if (!latest || session !== formSession) return;
    const body = ui.el('div');
    for (const [key, local] of Object.entries(formSnapshot())) {
        const saved = latest.document[key];
        if (JSON.stringify(local) === JSON.stringify(saved)) continue;
        formProperty(body, key[0].toUpperCase() + key.slice(1), 'Your edits and the saved draft differ.');
        body.append(documentDetails('Your edits', local), documentDetails('Saved draft', saved));
    }
    if (!body.children.length)
        formProperty(body, 'Same content', 'Reload to get the latest release state and permissions.');
    ui.sheet('Compare drafts', body, ui.button('Reload saved draft', reloadDraft));
}

async function reloadDraft() {
    const session = formSession;
    if (
        !(await ui.confirm({
            title: 'Reload saved draft?',
            message: 'Discard your local edits and load the latest saved version?',
            confirmLabel: 'Reload',
            danger: true
        }))
    )
        return;
    if (session !== formSession) return;
    const response = await fetch(`/api/_admin/forms/${formEditingId}/draft`);
    const editor = await ui.handle(response, { failure: 'Could not reload the draft.' });
    if (!editor || session !== formSession) return;
    ui.closeSheet();
    showDraft(editor, response.headers.get('ETag'));
}

function contractDetails(body, contract, doc) {
    if (!contract) return;
    const tableName = (id) => currentTables.find((t) => t.id === id)?.name || id;
    const operations = Object.keys(contract.operations).filter((name) => contract.operations[name]);
    formProperty(body, 'Audience', contract.audience === 'authenticated' ? 'Sign-in required' : 'Public');
    formProperty(body, 'Actions', operations.join(', ') || 'None');
    if (doc.config.ownerField) formProperty(body, 'Owner', doc.config.ownerField);
    if (doc.config.statusField)
        formProperty(body, 'Editable statuses', doc.config.editableStatuses?.join(', ') || 'None');
    for (const destination of contract.destinations) {
        const fields = contract.bindings.filter((b) => b.tableId === destination.tableId).map((b) => b.publicName);
        const access = [
            destination.readVersion && (destination.readVersion === 'local' ? 'Read' : 'Proxy GET'),
            destination.writeMethod === 'local'
                ? 'Write'
                : destination.writeMethod && 'Proxy ' + destination.writeMethod,
            destination.scope && 'Scope ' + destination.scope
        ].filter(Boolean);
        formProperty(
            body,
            [tableName(destination.tableId), ...access].join(' · '),
            [...new Set(fields)].join(', ') || 'No fields'
        );
    }
    for (const [name, settings] of Object.entries(doc.layout.fieldSettings || {})) {
        const changes = [
            settings?.readOnly && 'Read only',
            settings?.required && 'Required',
            settings?.defaultValue && 'Default ' + settings.defaultValue,
            settings?.referenceLabel && 'Reference label ' + settings.referenceLabel
        ].filter(Boolean);
        if (changes.length) formProperty(body, name, changes.join(' · '));
    }
    for (const workflow of contract.workflows)
        formProperty(body, 'Workflow · ' + tableName(workflow.tableId), workflow.trigger + ' · ' + workflow.actionId);
    if (doc.config.onSuccessRedirect) formProperty(body, 'Success redirect', doc.config.onSuccessRedirect);
}

async function releaseChange(session, path, success, method = 'POST', body, headers) {
    if (session !== formSession || session.busy || session.conflict) return;
    clearTimeout(session.timer);
    session.busy = true;
    updateFormState();
    try {
        if (session.saving) await session.saving;
        if (session !== formSession || session.conflict) return;
        const result = await changeForm(path, success, method, body, headers);
        if (session !== formSession) return;
        if (!result) {
            if (session.conflict) ui.closeSheet();
            return;
        }
        ui.closeSheet();
        if (result.document) showDraft(result, session.tag);
        else {
            session.editor.isPublished = false;
            if (hasUnsavedFormChanges() && !session.failed) session.timer = setTimeout(saveForm, 750);
        }
    } catch {
        ui.toast('Connection lost. Check the saved draft and history before retrying.', 'error');
    } finally {
        if (session === formSession) {
            session.busy = false;
            updateFormState();
        }
    }
}

async function reviewForm() {
    if (!(await saveForm())) return;
    const session = formSession;
    const { editor } = session;
    const { comparison, diagnostics, document: doc } = editor;
    const body = ui.el('div');
    const actions = ui.el('div', 'row');
    if (diagnostics.length) {
        for (const issue of diagnostics) {
            const row = [...document.querySelectorAll('#layoutCanvas [data-component-id]')].find(
                (el) => el.dataset.componentId === issue.componentId
            );
            const target =
                row ||
                document.getElementById(
                    {
                        title: 'formTitle',
                        'config.audience': 'formAudience',
                        'config.ownerField': 'formOwner',
                        'config.statusField': 'formStatus'
                    }[issue.path]
                );
            body.append(
                ui.button(
                    issue.message,
                    () => {
                        ui.closeSheet();
                        if (
                            issue.path.startsWith('layout.fieldSettings.') &&
                            focusFormField(issue.path.slice('layout.fieldSettings.'.length))
                        )
                            return;
                        if (row && issue.path.endsWith('showIf'))
                            return focusRow(issue.componentId, '[data-condition]');
                        const control = target || document.getElementById('formTitle');
                        if (row) control.tabIndex = -1;
                        control.focus();
                        control.scrollIntoView({ block: 'center' });
                    },
                    { variant: 'btn-outline' }
                )
            );
        }
        if (
            diagnostics.some((d) =>
                ['bindings.review', 'field.changed', 'workflow.changed', 'destination.changed'].includes(d.code)
            )
        ) {
            contractDetails(body, comparison.proposed, doc);
            body.append(
                documentDetails('Previous bindings', doc.contract),
                documentDetails('Proposed bindings', comparison.proposed)
            );
            actions.append(
                ui.button('Accept bindings in draft', () =>
                    releaseChange(session, '/draft?rebind=true', 'Draft bindings updated.', 'PUT', JSON.stringify(doc))
                )
            );
        }
        ui.sheet('Review draft issues', body, actions);
        return;
    }
    formProperty(
        body,
        doc.title,
        editor.latestVersion ? 'Changes to ' + (comparison.changes.join(', ') || 'form content') : 'First publication'
    );
    contractDetails(body, comparison.proposed, doc);
    if (comparison.previous) body.append(documentDetails('Previous contract', comparison.previous));
    body.append(documentDetails('Proposed contract', comparison.proposed));
    const publish = ui.button('Publish', () =>
        releaseChange(session, '/publish', 'Form published.', 'POST', undefined, { 'X-Form-Review': editor.reviewHash })
    );
    if (comparison.changes.some((c) => c === 'permissions' || c === 'actions' || c === 'fields')) {
        const consent = ui.field('Allow this audience to use the fields and actions shown', { type: 'checkbox' });
        publish.disabled = true;
        consent.addEventListener('change', (e) => {
            publish.disabled = !e.target.checked;
        });
        body.append(consent);
    }
    actions.append(ui.button('Cancel', ui.closeSheet, { variant: 'btn-outline' }), publish);
    ui.sheet('Review publication', body, actions, { trackChanges: false });
}

async function withdrawForm() {
    const session = formSession;
    if (
        await ui.confirm({
            title: 'Withdraw live form?',
            message: 'Visitors lose access immediately. The draft, history and records stay available.',
            confirmLabel: 'Withdraw',
            danger: true
        })
    )
        await releaseChange(session, '/unpublish', 'Form withdrawn.');
}

async function formHistory(page = 1) {
    const session = formSession;
    const url = `/api/_admin/forms/${formEditingId}/releases`;
    const history = await ui.send(`${url}?page=${page}&pageSize=10`, { failure: 'Could not load history.' });
    if (!history || session !== formSession) return;
    const body = ui.el('div');
    const actions = ui.el('div', 'row');
    for (const row of history.rows) {
        const live = session.editor.isPublished && session.editor.publishedRevision === row.publishedRevision;
        const title = 'Version ' + row.version + (live ? ' · Live' : '');
        formProperty(
            body,
            title,
            [row.summary, row.publishedAt && ui.when(row.publishedAt), row.submissionCount + ' submissions']
                .filter(Boolean)
                .join(' · ')
        );
        body.lastElementChild.append(
            ui.button(
                'Inspect',
                async () => {
                    const release = await ui.send(url + '/' + row.id, { failure: 'Could not load this version.' });
                    if (!release || session !== formSession) return;
                    const detail = ui.el('div');
                    formProperty(detail, release.document.title, release.summary);
                    contractDetails(detail, release.contract, release.document);
                    detail.append(documentDetails('Published definition', release.document));
                    const controls = ui.el('div', 'row');
                    controls.append(ui.button('Back', () => formHistory(page), { variant: 'btn-outline' }));
                    if (!session.conflict)
                        controls.append(
                            ui.button('Restore to draft', async () => {
                                if (
                                    await ui.confirm({
                                        title: 'Replace draft?',
                                        message: `Replace the draft and any unsaved edits with version ${row.version}? The live form stays unchanged.`,
                                        confirmLabel: 'Replace draft',
                                        danger: true
                                    })
                                )
                                    await releaseChange(
                                        session,
                                        `/releases/${row.id}/restore?replaceDraft=true`,
                                        'Version restored to draft.'
                                    );
                            })
                        );
                    ui.sheet(title, detail, controls);
                },
                { variant: 'btn-outline' }
            )
        );
    }
    if (page > 1) actions.append(ui.button('Newer', () => formHistory(page - 1)));
    if (page < history.totalPages) actions.append(ui.button('Older', () => formHistory(page + 1)));
    ui.sheet('Release history', body, actions);
}

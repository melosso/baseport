function openLiveForm() {
    window.open(`/f/${formEditingId}`, '_blank', 'noopener');
}

function copyLiveForm() {
    return ui.copyValue(`${location.origin}/f/${formEditingId}`);
}

async function previewCurrentForm() {
    const session = formSession;
    if (session.invalidLayout) return ui.toast('Fix the JSON in Advanced layout before testing.', 'error');
    if (session.mode === 'test') return showDesign(true);
    const snapshot = structuredClone(formSnapshot());
    session.preview = snapshot;
    let schema;
    try {
        schema = await ui.send(`/api/_admin/forms/${formEditingId}/preview`, {
            method: 'POST',
            body: snapshot,
            failure: 'Could not open Test.'
        });
    } catch {
        if (session === formSession) ui.toast('Could not open Test. Check your connection.', 'error');
        return;
    }
    const currentPreview = () =>
        session === formSession &&
        session.preview === snapshot &&
        JSON.stringify(snapshot) === JSON.stringify(formSnapshot());
    if (!schema || !currentPreview()) return;
    const fieldNames = schema.table.fields.map((f) => f.name);
    const painted = await paintForm(schema, async (form, sample, expression, names = fieldNames) => {
        if (!form.isConnected || !currentPreview()) return;
        try {
            return await ui.send('/api/_admin/validate-expression', {
                method: 'POST',
                body: { expression, fieldNames: names, sample },
                failure: 'Could not evaluate this condition. Check the expression in Conditions.'
            });
        } catch {
            if (form.isConnected && currentPreview())
                ui.toast('Could not test this form. Check your connection and try again.', 'error');
        }
    });
    if (painted && currentPreview()) {
        workspaceMode('test');
        session.testMessage = ui.toast('Use sample answers. Test won’t upload files or submit the form.', 'info');
    }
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
            message: 'This replaces your unsaved edits with the last saved draft.',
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
    formProperty(
        body,
        'Audience',
        doc.distribution === 'apps'
            ? 'Only in apps, sign-in required'
            : contract.audience === 'authenticated'
              ? 'Sign-in required'
              : 'Public'
    );
    const labels = {
        submit: 'Create records',
        lookup: 'Look up a record',
        list: 'Show a list',
        view: 'View own records',
        update: 'Edit own records'
    };
    formProperty(body, 'Visitors can', operations.map((name) => labels[name] || name).join(', ') || 'Do nothing yet');
    for (const row of doc.layout.rows?.filter((r) => r.form) || []) {
        const source = relatedForms.find((s) => s.formId === row.form);
        const version = source?.releaseId === row.release ? `version ${source.version}` : 'an older version';
        formProperty(body, 'Related form', `${source?.title || 'Withdrawn form'}, ${version}`);
    }
    if (doc.config.ownerField) formProperty(body, 'Owner', doc.config.ownerField);
    if (doc.config.statusField)
        formProperty(body, 'Editable statuses', doc.config.editableStatuses?.join(', ') || 'None');
    if (doc.config.pricing) {
        const { price, currency, discountPercent = 0, taxPercent = 0 } = doc.config.pricing;
        formProperty(
            body,
            'Order pricing',
            `${price} in ${currency}, ${discountPercent}% discount, ${taxPercent}% tax`
        );
    }
    const labelOf = (tableId, name) =>
        (tableId === formSession.editor.tableId && doc.layout.fieldSettings?.[name]?.label) ||
        currentTables.find((t) => t.id === tableId)?.fields?.find((f) => f.name === name)?.label ||
        name;
    if (doc.config.columns) {
        const { columns, searchFields } = doc.config;
        const shown = (names) => names.map((name) => labelOf(formSession.editor.tableId, name)).join(', ');
        const extra = (searchFields || []).filter((name) => !columns.includes(name));
        formProperty(body, 'Visitors see', shown(columns));
        if (extra.length) formProperty(body, 'Not shown, but visitors can search it', shown(extra));
    }
    for (const destination of contract.destinations) {
        const fields = contract.bindings
            .filter((b) => b.tableId === destination.tableId)
            .map((b) => labelOf(b.tableId, b.publicName));
        const access = [
            destination.readVersion && (destination.readVersion === 'local' ? 'Reads' : 'Proxy GET'),
            destination.writeMethod === 'local'
                ? 'Saves'
                : destination.writeMethod && 'Proxy ' + destination.writeMethod,
            destination.scope && 'Limited by ' + destination.scope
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
            settings?.referenceLabel && 'Reference label ' + settings.referenceLabel,
            settings?.bucket &&
                'Files in bucket ' + (fileBuckets.find((b) => b.id === settings.bucket)?.name || settings.bucket)
        ].filter(Boolean);
        if (changes.length) formProperty(body, labelOf(formSession.editor.tableId, name), changes.join(' · '));
    }
    for (const workflow of contract.workflows)
        formProperty(
            body,
            'Action · ' + tableName(workflow.tableId),
            workflow.trigger === 'onUpdate' ? 'Starts after a change' : 'Starts after a new record'
        );
    if (doc.config.submitLabel) formProperty(body, 'Button text', doc.config.submitLabel);
    if (doc.config.successMessage) formProperty(body, 'Message after sending', doc.config.successMessage);
    if (doc.config.hourlyLimit) formProperty(body, 'Hourly limit', `${doc.config.hourlyLimit} submissions`);
    if (doc.config.onSuccessRedirect) formProperty(body, 'Opens another page', doc.config.onSuccessRedirect);
}

async function releaseChange(session, path, success, method = 'POST', body, headers) {
    if (session !== formSession || session.busy || session.conflict) return;
    session.busy = true;
    updateFormState();
    try {
        if (session.saving) await session.saving;
        if (session !== formSession || session.conflict) return;
        if (
            (path === '/publish' || path === '/approvals') &&
            (hasUnsavedFormChanges() || headers['X-Form-Review'] !== session.editor.reviewHash)
        ) {
            ui.closeSheet();
            ui.toast('The draft changed. Review it again before publishing.', 'error');
            return;
        }
        const live = path === '/publish' && formDistribution() !== 'apps';
        const result = await changeForm(path, live ? '' : success, method, body, headers);
        if (session !== formSession) return;
        if (!result) {
            if (session.conflict) ui.closeSheet();
            return;
        }
        ui.closeSheet();
        if (live) {
            const copy = ui.button('Copy link', copyLiveForm, { variant: 'btn-outline btn-sm' });
            copy.addEventListener('click', (event) => event.stopPropagation());
            ui.toast(success, 'success', 0).querySelector('.toast-actions').prepend(copy);
        }
        if (result.document) showDraft(result, session.tag);
        else {
            session.editor.isPublished = false;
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
    const session = formSession;
    if (!(await saveForm()) || session !== formSession || hasUnsavedFormChanges()) return;
    const { editor } = session;
    const { comparison, diagnostics, document: doc } = editor;
    const body = ui.el('div', 'draft-issues');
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
                        'config.hourlyLimit': 'formHourlyLimit',
                        'config.ownerField': 'formOwner',
                        'config.statusField': 'formStatus',
                        ...(issue.path.startsWith('config.pricing') && { [issue.path]: 'formPricingLines' })
                    }[issue.path]
                );
            body.append(
                ui.button(
                    issue.message,
                    async () => {
                        ui.closeSheet();
                        if (
                            issue.path.startsWith('layout.fieldSettings.') &&
                            session.mode === 'design' &&
                            selectDesignField(issue.path.slice('layout.fieldSettings.'.length), issue.componentId)
                        )
                            return;
                        const block = layout.rows.find((r) => r.id === issue.componentId);
                        if (block && BLOCKS[block.t] && block.t !== 'group' && session.mode === 'design')
                            return selectDesignBlock(block.id);
                        if (row || issue.path.startsWith('layout')) openStructure(issue.componentId);
                        else if (target?.closest('.kind-settings') && kindInPanel()) await showDesign();
                        else if (issue.path !== 'title') workspaceMode('settings');
                        if (
                            issue.path.startsWith('layout.fieldSettings.') &&
                            focusFormField(issue.path.slice('layout.fieldSettings.'.length))
                        )
                            return;
                        if (row && issue.path.endsWith('showIf'))
                            return focusRow(issue.componentId, '[data-condition]');
                        const control =
                            target ||
                            (issue.path.startsWith('layout')
                                ? document.querySelector('#formStructure summary')
                                : issue.path.startsWith('config')
                                  ? document.getElementById('formAudience')
                                  : document.getElementById('formTitle'));
                        control.closest?.('details')?.setAttribute('open', '');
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
        editor.latestVersion ? 'Changes to ' + (comparison.changes.join(', ') || 'form content') : 'First version'
    );
    contractDetails(body, comparison.proposed, doc);
    if (comparison.previous) body.append(documentDetails('Technical details of the live form', comparison.previous));
    body.append(documentDetails('Technical details', comparison.proposed));
    const { approval } = editor;
    let confirm;
    actions.append(ui.button('Cancel', ui.closeSheet, { variant: 'btn-outline' }));
    if (approval.required && approval.status !== 'approved') confirm = approvalControls(session, body, actions);
    else {
        if (approval.status === 'approved')
            formProperty(body, 'Approval', `Approved by ${approval.decidedBy}, ${ui.when(approval.decidedAt)}`);
        confirm = ui.button('Publish', () =>
            releaseChange(session, '/publish', 'Form published.', 'POST', undefined, {
                'X-Form-Review': editor.reviewHash
            })
        );
        actions.append(confirm);
    }
    if (
        confirm &&
        comparison.changes.some((c) =>
            ['permissions', 'availability', 'actions', 'fields', 'related forms', 'file storage'].includes(c)
        )
    ) {
        const consent = ui.field('Let these visitors use the fields and actions above', {
            type: 'checkbox',
            help: 'Turn this on to publish.'
        });
        confirm.disabled = true;
        consent.addEventListener('change', (e) => {
            confirm.disabled = !e.target.checked;
        });
        body.append(consent);
    }
    ui.sheet('Review and publish', body, actions, { trackChanges: false });
}

function approvalControls(session, body, actions) {
    const { approval, reviewHash } = session.editor;
    const decide = (verb, success, note) =>
        releaseChange(
            session,
            `/approvals/${approval.id}/${verb}`,
            success,
            'POST',
            JSON.stringify({ reason: note?.value || null })
        );
    if (approval.status === 'requested') {
        formProperty(body, 'Approval', `Requested by ${approval.requestedBy}, ${ui.when(approval.requestedAt)}`);
        if (approval.canWithdraw)
            actions.append(
                ui.button('Withdraw request', () => decide('withdraw', 'Request withdrawn.'), {
                    variant: 'btn-outline'
                })
            );
        if (!approval.canDecide) return;
        const reason = ui.field('Reason', { help: 'Required to reject.' });
        const approve = ui.button('Approve', () => decide('approve', 'Draft approved.', reason.ctrl));
        body.append(reason);
        actions.append(
            ui.button('Reject', () => decide('reject', 'Draft rejected.', reason.ctrl), { variant: 'btn-outline' }),
            approve
        );
        return approve;
    }
    const state = {
        rejected: `Rejected by ${approval.decidedBy}: ${approval.reason}`,
        invalidated: 'The form or its dependencies changed after the last request.'
    }[approval.status];
    formProperty(body, 'Approval', state || 'Another admin must approve this draft before it is published.');
    const request = ui.button('Request approval', () =>
        releaseChange(session, '/approvals', 'Approval requested.', 'POST', undefined, { 'X-Form-Review': reviewHash })
    );
    actions.append(request);
    return request;
}

async function withdrawForm() {
    const session = formSession;
    const apps = [...(session.editor.forms || []), ...(session.editor.apps || [])];
    const affected = apps.length
        ? ` It also closes these forms and apps until you choose a new version there: ${apps.join(', ')}.`
        : '';
    if (
        await ui.confirm({
            title: 'Withdraw live form?',
            message: `Visitors lose access immediately. The draft, history and records stay available.${affected}`,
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

(function () {
    const vendorLoads = (window.__baseportVendorLoads = window.__baseportVendorLoads || {});
    function loadVendorScript(src) {
        if (!vendorLoads[src]) {
            vendorLoads[src] = new Promise((resolve, reject) => {
                const s = document.createElement('script');
                s.src = src;
                s.onload = () => resolve();
                s.onerror = () => reject(new Error(`Could not load ${src}`));
                document.head.appendChild(s);
            });
        }
        return vendorLoads[src];
    }
    function ensurePreactHtm(apiBase) {
        if (window.preact && window.htm) return Promise.resolve();
        return Promise.all([
            loadVendorScript(`${apiBase}/js/vendor/preact.min.js`),
            loadVendorScript(`${apiBase}/js/vendor/htm.js`)
        ]);
    }
    function usesPreact(layoutJson) {
        return /"t"\s*:\s*"(line_items|child_table)"/.test(layoutJson || '');
    }

    // Open dialogs from outer to inner. Browser Back closes the innermost one.
    const sheets = [];
    let leaving = 0;
    window.addEventListener('popstate', () => {
        if (leaving) leaving--;
        else sheets.pop()?.close();
    });
    function openSheet(label, host, tracked) {
        const dialog = document.createElement('dialog');
        dialog.className = 'baseport-sheet';
        dialog.setAttribute('aria-label', label);
        const body = document.createElement('div');
        dialog.append(body);
        host.append(dialog);
        if (tracked) {
            window.history.pushState(null, '', window.location.href);
            sheets.push(dialog);
        }
        dialog.addEventListener('close', () => {
            dialog.remove();
            const at = sheets.indexOf(dialog);
            if (at < 0) return;
            sheets.splice(at, 1);
            leaving++;
            window.history.back();
        });
        return { dialog, body };
    }

    function mountBaseportForm(
        container,
        formId,
        apiBase,
        recordId = '',
        preview = null,
        portal = null,
        rowEditor = null
    ) {
        const api =
            apiBase +
            (portal
                ? `/api/portal/apps/${portal.app}/screens/${portal.screen}/placements/${formId}`
                : `/api/forms/${formId}`);
        container.classList.add('baseport-embed');

        if (!document.getElementById('baseport-embed-style')) {
            const style = document.createElement('style');
            style.id = 'baseport-embed-style';
            style.innerText = `
            .baseport-embed {
                overflow-wrap: anywhere;
                --baseport-font: system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif;
                --baseport-fg: #1a1a1a;
                --baseport-muted: #6b7280;
                --baseport-border: #e5e7eb;
                --baseport-surface: #fff;
                --baseport-accent: #1a1a1a;
                --baseport-accent-fg: #fff;
                --baseport-radius: .5rem;
                --baseport-gap: .75rem;

                font-family: var(--baseport-font);
                font-size: 16px;
                line-height: 1.5;
                color: var(--baseport-fg);
                color-scheme: light;
                max-width: 46rem;
                width: 100%;
            }
            .baseport-embed form { margin: 0; }
            .baseport-embed label + small, .baseport-embed .baseport-ms + small { display: block; margin: -.5rem 0 .75rem; color: var(--baseport-muted); }
            .baseport-toasts { position: fixed; bottom: 1rem; right: 1rem; z-index: 2147483000; display: flex; flex-direction: column; gap: .5rem; max-width: min(24rem, calc(100vw - 2rem)); font-family: system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif; font-size: .875rem; }
            .baseport-toast { padding: .625rem .75rem; border-radius: .5rem; color: #fff; box-shadow: 0 4px 16px rgb(0 0 0 / .18); cursor: pointer; }
            .baseport-toast-success { background: #2d9d5f; }
            .baseport-toast-error { background: #d63d3d; }
            .baseport-toast-info { background: #334155; }
            .baseport-readonly { display: flex; justify-content: space-between; gap: 1rem; padding: .5rem 0; border-bottom: 1px solid var(--baseport-border); }
            .baseport-readonly-label { color: var(--baseport-muted); }
            .baseport-readonly-value { font-weight: 500; text-align: right; }

            /* ---- list and lookup ---- */
            .baseport-head { margin: 0 0 var(--baseport-gap); }
            .baseport-desc { margin: 0 0 var(--baseport-gap); color: var(--baseport-muted); font-size: .875rem; }
            .baseport-toolbar { display: flex; gap: .5rem; align-items: center; margin-bottom: var(--baseport-gap); }
            .baseport-table-wrap { width: 100%; overflow-x: auto; border: 1px solid var(--baseport-border); border-radius: var(--baseport-radius); background: var(--baseport-surface); }
            .baseport-table { width: 100%; border-collapse: collapse; font-size: .875rem; }
            .baseport-table th, .baseport-table td { padding: .5rem .75rem; text-align: left; border-bottom: 1px solid var(--baseport-border); vertical-align: middle; }
            .baseport-table th { font-weight: 600; color: var(--baseport-muted); font-size: .8125rem; white-space: nowrap; }
            .baseport-table tbody tr:last-child td { border-bottom: none; }
            .baseport-table tbody tr:hover { background: color-mix(in srgb, var(--baseport-border) 35%, transparent); }
            .baseport-table td > .baseport-btn { margin: .125rem .375rem .125rem 0; }
            .baseport-empty { padding: 1.25rem; text-align: center; color: var(--baseport-muted); font-size: .875rem; }
            .baseport-child-rows { margin-top: var(--baseport-gap); }
            .baseport-embed .baseport-subhead { margin: 0 0 .5rem; font-size: .9375rem; font-weight: 600; }
            .baseport-pager { display: flex; align-items: center; justify-content: flex-end; gap: .5rem; margin-top: var(--baseport-gap); font-size: .875rem; }
            .baseport-pager-status { color: var(--baseport-muted); }
            .baseport-embed .baseport-search {
                flex: 1;
                min-width: 0;
                width: 100%;
                margin: 0;
                padding: .5rem .625rem;
                font: inherit;
                font-size: .875rem;
                color: var(--baseport-fg);
                background: var(--baseport-surface);
                border: 1px solid var(--baseport-border);
                border-radius: var(--baseport-radius);
                box-sizing: border-box;
            }
            .baseport-embed .baseport-search:focus { outline: 2px solid var(--baseport-accent); outline-offset: -1px; }
            .baseport-embed .baseport-btn,
            .baseport-toasts .baseport-btn {
                margin: 0;
                padding: .375rem .75rem;
                font: inherit;
                font-size: .8125rem;
                font-weight: 500;
                color: var(--baseport-fg);
                background: var(--baseport-surface);
                border: 1px solid var(--baseport-border);
                border-radius: var(--baseport-radius);
                cursor: pointer;
            }
            .baseport-embed .baseport-btn:hover:not(:disabled) { background: color-mix(in srgb, var(--baseport-border) 40%, transparent); }
            .baseport-embed .baseport-btn:disabled { opacity: .45; cursor: default; }
            .baseport-record { width: 100%; border-collapse: collapse; font-size: .875rem; margin-top: var(--baseport-gap); border: 1px solid var(--baseport-border); border-radius: var(--baseport-radius); background: var(--baseport-surface); }
            .baseport-record th { width: 40%; text-align: left; font-weight: 500; color: var(--baseport-muted); padding: .5rem .75rem; border-bottom: 1px solid var(--baseport-border); }
            .baseport-record td { padding: .5rem .75rem; border-bottom: 1px solid var(--baseport-border); }
            .baseport-record tr:last-child th, .baseport-record tr:last-child td { border-bottom: none; }
            .baseport-section + .baseport-section { margin-top: 1.75rem; padding-top: 1.5rem; border-top: 1px solid var(--baseport-border); }
            .baseport-embed h3 { font-size: 1.25rem; font-weight: 600; margin: 0 0 1rem; color: inherit; }
            .baseport-embed label {
                display: block;
                font-size: .875rem;
                font-weight: 500;
                margin: 0 0 .375rem;
                color: inherit;
            }
            .baseport-embed input[type='file'] { display: block; width: 100%; margin-top: .375rem; font: inherit; }
            .baseport-embed form.baseport-quoting > :not([data-quote]) { display: none; }
            .baseport-embed .baseport-table-wrap:has(.baseport-combobox-list:not([hidden])) { overflow: visible; }
            .baseport-embed td :is(.baseport-combobox, .baseport-combobox-chip, input, select) { margin: 0; }
            .baseport-embed td .baseport-combobox-chip-remove { min-height: 0; }
            .baseport-embed .baseport-table { overflow-wrap: break-word; }
            .baseport-embed td > button { padding-inline: .5rem; }
            .baseport-embed td:has([data-edit-row]) { width: 0; white-space: nowrap; }
            .baseport-embed td button[data-edit-row] { margin-right: .375rem; }
            .baseport-embed td .baseport-btn { white-space: nowrap; }
            .baseport-embed [data-order] a { margin-right: 1rem; }
            .baseport-embed [data-order] dl { display: grid; grid-template-columns: 1fr auto; gap: .375rem 0; margin: 1rem 0 1.25rem auto; max-width: 20rem; font-variant-numeric: tabular-nums; }
            .baseport-embed [data-order] dd { margin: 0; text-align: right; }
            .baseport-embed [data-order] :is(dt, dd):nth-last-child(-n+2) { font-weight: 600; padding-top: .5rem; border-top: 1px solid var(--baseport-border); }
            .baseport-embed [data-order] :is(th, td):not(:first-child) { text-align: right; }
            .baseport-embed [data-order] .baseport-btn { margin-left: .5rem; }
            .baseport-embed .baseport-file-remove { display: block; margin-top: .5rem; }
            .baseport-embed input[type='text'],
            .baseport-embed input[type='number'],
            .baseport-embed input[type='date'],
            .baseport-embed input[type='datetime-local'],
            .baseport-embed input[type='url'],
            .baseport-embed input[type='email'],
            .baseport-embed input[type='tel'],
            .baseport-embed input[type='time'],
            .baseport-embed input[type='password'],
            .baseport-embed select,
            .baseport-embed textarea {
                display: block;
                width: 100%;
                box-sizing: border-box;
                padding: .5rem .625rem;
                font-size: .9375rem;
                font-family: inherit;
                color: #1a1a1a;
                background: #fff;
                border: 1px solid #c9c9c9;
                border-radius: .375rem;
                margin: 0 0 .75rem;
                transition: border-color .15s, box-shadow .15s;
            }
            @media (pointer: coarse), (max-width: 40rem) {
                .baseport-embed :is(input:not([type='checkbox']), select, button) { min-height: 2.75rem; }
            }
            .baseport-embed h4 { font-size: 1rem; margin: 1.25rem 0 1rem; overflow-wrap: anywhere; }
            .baseport-embed [data-review] :is(button, dd, dt) { max-width: 100%; overflow-wrap: anywhere; }
            .baseport-embed [data-review] header { display: flex; align-items: center; justify-content: space-between; gap: .75rem; border-top: 1px solid var(--baseport-border); padding-top: .5rem; }
            .baseport-embed [data-review] header button { margin: 0; padding: .375rem .75rem; }
            .baseport-embed [data-review] dl { margin: .5rem 0 1.25rem; display: grid; grid-template-columns: minmax(0, 2fr) minmax(0, 3fr); gap: .625rem 1rem; }
            .baseport-embed [data-lines] { margin-bottom: 1rem; }
            .baseport-embed [data-lines] .baseport-table-wrap { box-sizing: border-box; margin-bottom: .25rem; }
            .baseport-embed [data-lines] td input { min-width: 6rem; margin-bottom: 0; }
            .baseport-embed [data-lines] td button { margin: 0; padding-inline: .75rem; white-space: nowrap; }
            .baseport-embed [data-lines] :is(th, td) { padding-inline: .5rem; }
            .baseport-embed button:disabled { cursor: default; opacity: .6; }
            .baseport-embed .baseport-sheet { box-sizing: border-box; width: min(34rem, calc(100vw - 2rem)); max-height: calc(100dvh - 2rem); padding: 1.25rem 1.25rem 0; overflow: auto; color: inherit; background: var(--baseport-surface); border: 1px solid var(--baseport-border); border-radius: .75rem; box-shadow: 0 12px 40px rgb(0 0 0 / .18); }
            .baseport-sheet::backdrop { background: rgb(0 0 0 / .35); }
            .baseport-embed .baseport-sheet-actions { position: sticky; bottom: 0; display: flex; justify-content: flex-end; gap: .5rem; margin: 0 -1.25rem; padding: .75rem 1.25rem; background: var(--baseport-surface); border-top: 1px solid var(--baseport-border); }
            .baseport-embed .baseport-sheet-actions button { margin: 0; }
            @media (max-width: 40rem) { .baseport-embed [data-row-form] :is(th, td):nth-child(n + 3):not(:last-child) { display: none; } }
            @media (max-width: 40rem) { .baseport-toasts { top: 1rem; bottom: auto; left: 1rem; } }
            @media (max-width: 40rem) { .baseport-embed .baseport-sheet { width: 100%; max-width: none; margin: auto 0 0; border-radius: .75rem .75rem 0 0; } }
            .baseport-embed [data-review] dt { font-size: .875rem; }
            .baseport-embed [data-review] dd { margin: 0; font-weight: 500; white-space: pre-wrap; }
            .baseport-embed [hidden] { display: none !important; }
            .baseport-embed input:focus-visible,
            .baseport-embed select:focus-visible,
            .baseport-embed textarea:focus-visible {
                outline: none;
                border-color: #4a4a4a;
                box-shadow: 0 0 0 2px rgb(0 0 0 / .08);
            }
            .baseport-embed .baseport-invalid, .baseport-embed input.baseport-invalid { border-color: #bb3030; }
            .baseport-embed form[aria-busy] button { cursor: progress; opacity: .7; }
            .baseport-embed .baseport-ms.baseport-invalid { border: 1px solid #d63d3d; border-radius: .375rem; padding: .375rem .5rem; }
            .baseport-embed textarea { min-height: 4rem; resize: vertical; }
            .baseport-embed input[type='checkbox'] { width: auto; margin: 0 .375rem 0 0; accent-color: var(--baseport-accent); }
            .baseport-embed input[readonly] { background: #f4f4f4; color: #555; }
            .baseport-embed button {
                font-family: inherit;
                font-size: .9375rem;
                font-weight: 500;
                padding: .5rem 1.25rem;
                border-radius: .375rem;
                border: 1px solid transparent;
                cursor: pointer;
                margin: .25rem .5rem .25rem 0;
            }
            .baseport-embed button:is([type='submit'], [data-check-answers], [data-next-step]) { background: var(--baseport-accent); color: var(--baseport-accent-fg); }
            .baseport-embed button:is([type='submit'], [data-check-answers], [data-next-step]):hover { background: color-mix(in srgb, var(--baseport-accent) 88%, #fff); }
            .baseport-embed .baseport-btn-custom { background: #fff; color: #1a1a1a; border-color: #c9c9c9; }
            .baseport-embed .baseport-btn-custom:hover { background: #f4f4f4; }
            .baseport-row, .baseport-group:has(> .baseport-col) { display: flex; flex-wrap: wrap; gap: 0 1.25rem; margin-bottom: .5rem; }
            .baseport-col { flex: 1 1 0; min-width: min(100%, 12rem); }
            .baseport-group {
                border: 1px solid #d3d3d3;
                border-radius: .5rem;
                padding: .75rem .875rem .25rem;
                margin: 0 0 1rem;
                min-width: 0;
            }
            .baseport-group legend { font-weight: 600; font-size: .875rem; padding: 0 .25rem; color: inherit; }
            .baseport-group > small { display: block; margin: 0 0 .75rem; color: var(--baseport-muted); }
            .baseport-text h4 { margin: 0 0 .25rem; }
            .baseport-text p { white-space: pre-line; }
            .baseport-embed [data-receipt] { outline: none; }
            .baseport-embed [data-receipt] p { margin: 0 0 1rem; white-space: pre-line; }
            .baseport-embed [data-receipt] a { display: block; margin: 0 0 1rem; }
            .baseport-subtotal {
                display: flex;
                justify-content: space-between;
                align-items: baseline;
                gap: 1rem;
                padding: .625rem .875rem;
                margin: .5rem 0 1rem;
                border-top: 1px solid #d3d3d3;
                background: #f8f8f8;
                border-radius: .375rem;
            }
            .baseport-subtotal span { font-weight: 500; font-size: .9375rem; }
            .baseport-subtotal-value { font-weight: 700; font-variant-numeric: tabular-nums; }
            .baseport-ms-opt { display: flex; align-items: center; font-weight: 400; font-size: .875rem; margin: 0 0 .25rem; }
            .baseport-ms-opt input { flex-shrink: 0; }
            .baseport-embed article { font-size: .875rem; padding: .75rem; border-radius: .375rem; margin-top: .75rem; }
            .baseport-combobox { position: relative; margin: 0 0 .75rem; }
            .baseport-combobox input[type='text'] { margin-bottom: 0; }
            .baseport-combobox-list { position: absolute; z-index: 20; top: calc(100% + .25rem); left: 0; right: 0; max-height: 14rem; overflow-y: auto; margin: 0; padding: .25rem; list-style: none; background: var(--baseport-surface); border: 1px solid var(--baseport-border); border-radius: var(--baseport-radius); box-shadow: 0 4px 12px rgb(0 0 0 / .12); }
            .baseport-combobox-list li { padding: .375rem .5rem; border-radius: .25rem; cursor: pointer; font-size: .875rem; }
            .baseport-combobox-list li:hover, .baseport-combobox-list li.active { background: var(--baseport-border); }
            .baseport-combobox-empty { color: var(--baseport-muted); cursor: default !important; }
            .baseport-combobox-empty:hover { background: transparent !important; }
            .baseport-combobox-chip { display: flex; align-items: center; justify-content: space-between; gap: .5rem; padding: .5rem .5rem .5rem .625rem; margin: 0; font-size: .9375rem; border: 1px solid #c9c9c9; border-radius: .375rem; background: var(--baseport-border); }
            .baseport-combobox-chip-label { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
            .baseport-embed .baseport-combobox-chip-remove { flex-shrink: 0; display: inline-flex; align-items: center; justify-content: center; width: 1.25rem; height: 1.25rem; padding: 0; margin: 0; border: none; border-radius: 999px; background: transparent; color: var(--baseport-muted); font-size: 1rem; line-height: 1; cursor: pointer; }
            .baseport-embed .baseport-combobox-chip-remove:hover { background: rgb(0 0 0 / .08); color: var(--baseport-fg); }
        `;
            document.head.appendChild(style);
        }

        function toastHost() {
            let host = document.querySelector('.baseport-toasts');
            if (!host) {
                host = document.createElement('div');
                host.className = 'baseport-toasts';
                host.setAttribute('role', 'status');
                host.setAttribute('aria-live', 'polite');
                document.body.appendChild(host);
            }
            return host;
        }

        function toast(message, kind) {
            if (preview?.notify) return preview.notify(message, kind);
            const text = Array.isArray(message) ? message.join(' ') : String(message || '');
            if (!text.trim()) return;
            const host = toastHost();
            while (host.children.length >= 8) host.firstChild.remove();
            const el = document.createElement('div');
            el.className = 'baseport-toast baseport-toast-' + (kind || 'info');
            el.textContent = text;
            el.title = 'Click to copy';
            el.addEventListener('click', () => copyToast(el, text));
            host.appendChild(el);
            setTimeout(() => el.remove(), kind === 'error' ? 8000 : 4500);
            return el;
        }

        function copyToast(el, text) {
            const flash = () => {
                const original = el.textContent;
                el.textContent = 'Copied to clipboard';
                setTimeout(() => (el.textContent = original), 1200);
            };
            if (navigator.clipboard && window.isSecureContext) {
                navigator.clipboard
                    .writeText(text)
                    .then(flash)
                    .catch(() => legacyCopy(text, flash));
            } else {
                legacyCopy(text, flash);
            }
        }

        function legacyCopy(text, done) {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.setAttribute('readonly', '');
            ta.style.position = 'fixed';
            ta.style.opacity = '0';
            document.body.appendChild(ta);
            ta.select();
            try {
                document.execCommand('copy');
            } catch (e) {}
            ta.remove();
            done();
        }

        let formEl = null;
        let navigation, validationMessage;
        const lineTables = new WeakMap();
        let conditionInputs;
        const clearAnswers = new WeakMap();
        let tableSchema = null;
        let formIsReadOnly = false;
        let formCurrency = 'EUR';
        let editing = null;
        let readOnlyData = null;

        function recordHref(id) {
            return `${portal ? portal.open : `${apiBase}/f/${encodeURIComponent(formId)}`}?record=${encodeURIComponent(id)}`;
        }

        // A separate form. It saves its own record and never the answers behind the dialog.
        async function launchForm(launch, record) {
            if (launch.action) return runAction(launch, record);
            const target = { ...portal, launch: null, button: null, synced: false };
            if (record) {
                target.select = { source: formId, record };
                const selected = await selectRow(launch.id, target);
                if (!selected) return toast('This row is no longer available. Reload the list.', 'error');
                target.selected = selected;
            }
            const { dialog, body } = openSheet(launch.label, container, true);
            target.close = () => dialog.close();
            await mountBaseportForm(body, launch.id, apiBase, '', null, target);
            dialog.showModal();
            body.querySelector('input:not([type=hidden]), select, textarea, button')?.focus();
        }

        // A repeated press with the same key starts the action once.
        async function runAction(launch, record) {
            const pressed = (portal.pressed ||= new Map());
            const id = `${launch.id}/${record}`;
            if (!pressed.has(id)) pressed.set(id, randomUuid());
            try {
                const response = await fetch(
                    `${apiBase}/api/portal/apps/${portal.app}/screens/${portal.screen}/actions/${launch.id}`,
                    {
                        method: 'POST',
                        headers: {
                            'Content-Type': 'application/json',
                            'X-App-Revision': portal.revision,
                            'Idempotency-Key': pressed.get(id)
                        },
                        body: JSON.stringify({ record })
                    }
                );
                pressed.delete(id);
                if (response.ok) {
                    // The queue runs every 30 seconds.
                    for (const seconds of [5, 15, 35])
                        setTimeout(() => window.dispatchEvent(new CustomEvent('baseport:saved')), seconds * 1000);
                    return toast('Started. The result appears within a minute.', 'success');
                }
                const problem = await response.json().catch(() => null);
                toast(
                    response.status === 404
                        ? 'This action is not available for this row.'
                        : problem?.detail || 'Could not start the action.',
                    'error'
                );
            } catch {
                toast('Could not reach the server. Try again.', 'error');
            }
        }

        // The server checks the row again on submit. Its proof is short-lived, so each submission asks for a new one.
        async function selectRow(placement, at) {
            try {
                const response = await fetch(
                    `${apiBase}/api/portal/apps/${at.app}/screens/${at.screen}/placements/${placement}/context`,
                    {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json', 'X-App-Revision': at.revision },
                        body: JSON.stringify(at.select)
                    }
                );
                return response.ok ? await response.json() : null;
            } catch {
                return null;
            }
        }

        if (portal?.button) {
            const button = document.createElement('button');
            button.type = 'button';
            button.className = 'portal-button';
            button.textContent = portal.button;
            button.onclick = () => launchForm({ id: formId, label: portal.button });
            container.append(button);
            return;
        }

        function recordLink(parent, id) {
            const link = document.createElement('a');
            link.textContent = 'Open record';
            link.href = recordHref(id);
            parent.appendChild(link);
        }

        function changedValues(data, before) {
            return Object.fromEntries(
                Object.entries(data).filter(
                    ([key, value]) => value instanceof File || JSON.stringify(value) !== JSON.stringify(before[key])
                )
            );
        }
        let pendingChildTables = [];
        const objectInputs = new Map();
        const referenceLabels = rowEditor?.labels ?? new Map();

        const TEXT_LENGTH_TYPES = new Set(['text', 'longtext', 'richtext', 'slug', 'email', 'url', 'password']);

        function sample(fields) {
            const examples = {
                currency: 12.5,
                number: 2,
                boolean: true,
                date: '2026-01-15',
                email: 'alex@example.com',
                password: '',
                file: '',
                array: [],
                json: {}
            };
            return Object.fromEntries(
                fields.map((f) => [f.name, f.defaultValue || (examples[f.dataType] ?? 'Sample')])
            );
        }

        const schema = rowEditor
            ? Promise.resolve(rowEditor.schema)
            : preview
              ? Promise.resolve(preview.schema)
              : fetch(`${api}/schema`).then((res) => (res.ok ? res.json() : Promise.reject(res.status)));
        const rendered = schema
            .then((data) =>
                (usesPreact(data.form.layoutJson) ||
                data.table.fields.some((f) => f.dataType === 'array' && arrayColumns(f))
                    ? ensurePreactHtm(apiBase)
                    : Promise.resolve()
                ).then(() => data)
            )
            .then(async (data) => {
                tableSchema = data.table;
                const locked = portal?.selected && tableSchema.fields.find((f) => f.name === portal.selected.field);
                if (locked) {
                    locked.isReadOnly = true;
                    locked.defaultValue = portal.selected.record;
                    referenceLabels.set(portal.selected.record, portal.selected.label);
                }
                formIsReadOnly = !!data.form.isReadOnly;
                formCurrency = data.currency || 'EUR';
                if (data.form.kind === 'list') {
                    renderList(data.form, data.table, container);
                } else {
                    const actions = data.form.actions || ['submit'];
                    if (rowEditor) {
                        if (rowEditor.data) {
                            editing = { children: {} };
                            readOnlyData = rowEditor.data;
                        }
                        renderForm(data.form, data.table, container);
                    } else if (preview && actions.includes('view') && !actions.includes('submit')) {
                        readOnlyData = sample(data.table.fields);
                        editing = { children: {} };
                        formIsReadOnly = !actions.includes('update');
                        renderForm(data.form, data.table, container);
                    } else if (recordId) {
                        if (!actions.includes('view')) throw 404;
                        const response = await fetch(`${api}/form/${encodeURIComponent(recordId)}`);
                        if (!response.ok) throw response.status;
                        editing = await response.json();
                        if (editing.publishedRevision !== data.form.publishedRevision) throw 409;
                        editing.tag = response.headers.get('ETag');
                        readOnlyData = editing.parent;
                        keepLabels(editing.labels);
                        formIsReadOnly = !editing.canUpdate || !editing.tag;
                        renderForm(data.form, data.table, container);
                    } else {
                        if (actions.includes('lookup')) renderLookup(data.form, data.table, container);
                        if (actions.includes('submit')) renderForm(data.form, data.table, container);
                        if (!actions.includes('lookup') && !actions.includes('submit'))
                            container.textContent = 'Open a record using its link.';
                    }
                }
                if (preview?.design) {
                    for (const control of container.querySelectorAll('input,select,textarea,button,a')) {
                        if (!control.matches('[data-field-name], [data-repair], [data-block-id], [data-slot]'))
                            control.inert = true;
                    }
                }
                if (!preview) document.getElementById('baseport-ssr')?.remove();
            })
            .catch((status) => {
                if (preview) throw status;
                container.innerHTML = '<p>This form is not available.</p>';
                if (!preview && status === 404) {
                    const link = document.createElement('a');
                    const query = new URLSearchParams({ form: formId });
                    if (recordId) query.set('record', recordId);
                    link.href = `${apiBase}/auth/login?${query}`;
                    link.textContent = 'Sign in to try again';
                    container.appendChild(link);
                }
            });

        function parseConfig(json) {
            try {
                return JSON.parse(json || '{}') || {};
            } catch (e) {
                return {};
            }
        }

        function fieldLabel(f) {
            return f.label || f.name;
        }

        const BANNED = new Set(['SCRIPT', 'STYLE', 'IFRAME', 'OBJECT', 'EMBED', 'LINK', 'META', 'BASE', 'FORM', 'SVG']);

        function isUnsafeUrl(v) {
            const s = String(v == null ? '' : v)
                .replace(/[\s\u0000-\u001f]/g, '')
                .toLowerCase();
            return (
                s.startsWith('javascript:') ||
                s.startsWith('vbscript:') ||
                (s.startsWith('data:') && !/^data:image\/(png|gif|jpeg|webp|avif);/.test(s))
            );
        }

        function setSafeHtml(target, html) {
            const parsed = new DOMParser().parseFromString(String(html), 'text/html');
            parsed.body.querySelectorAll('*').forEach((el) => {
                if (BANNED.has(el.tagName)) {
                    el.remove();
                    return;
                }
                [...el.attributes].forEach((attr) => {
                    const name = attr.name.toLowerCase();
                    // on* is script by another name.
                    if (name.startsWith('on') || name === 'style' || isUnsafeUrl(attr.value)) {
                        el.removeAttribute(attr.name);
                    }
                });
            });
            target.replaceChildren(...parsed.body.childNodes);
        }

        function safeEval(expression, data) {
            try {
                return new Function('data', 'return ' + expression)(data || {});
            } catch (e) {
                return null;
            }
        }

        // escapes strings at any depth
        function escapeDeep(v) {
            if (typeof v === 'string') return escapeHtml(v);
            if (Array.isArray(v)) return v.map(escapeDeep);
            if (v && typeof v === 'object')
                return Object.fromEntries(Object.entries(v).map(([k, x]) => [k, escapeDeep(x)]));
            return v;
        }

        function renderCell(expression, data) {
            const safe = escapeDeep(data || {});
            try {
                const out = new Function('data', 'return ' + expression)(safe);
                return out === null || out === undefined ? '' : String(out);
            } catch (e) {
                return escapeHtml(displayValue(data ? data[Object.keys(data)[0]] : ''));
            }
        }

        function escapeHtml(s) {
            return String(s === null || s === undefined ? '' : s)
                .replace(/&/g, '&amp;')
                .replace(/</g, '&lt;')
                .replace(/>/g, '&gt;')
                .replace(/"/g, '&quot;')
                .replace(/'/g, '&#39;');
        }

        function displayValue(v) {
            if (v === null || v === undefined || v === '') return '-';
            if (typeof v === 'object')
                return (
                    Object.values(v)
                        .map(displayValue)
                        .filter((text) => text !== '-')
                        .join(', ') || '-'
                );
            return String(v);
        }

        function heading(text) {
            const h = document.createElement('h3');
            h.className = 'baseport-head';
            h.innerText = text;
            return h;
        }

        function description(text) {
            const p = document.createElement('p');
            p.className = 'baseport-desc';
            p.innerText = text;
            return p;
        }

        function emptyNote(text) {
            const p = document.createElement('p');
            p.className = 'baseport-empty';
            p.innerText = text;
            return p;
        }

        /* LOOKUP */

        function renderLookup(form, table, parent) {
            const cfg = parseConfig(form.configJson);
            const both = (form.actions || []).includes('submit') && (form.actions || []).includes('lookup');
            const wrap = document.createElement('div');
            wrap.className = 'baseport-section';
            if (form.title) wrap.appendChild(heading(both ? cfg.lookupTitle || 'Find an existing record' : form.title));
            if (form.description && !both) wrap.appendChild(description(form.description));

            const searchForm = document.createElement('form');
            searchForm.className = 'baseport-toolbar';
            const input = document.createElement('input');
            input.className = 'baseport-search';
            input.type = 'search';
            input.required = true;
            input.placeholder = (cfg.matchFields || []).length
                ? 'Enter your ' +
                  cfg.matchFields
                      .map((n) => {
                          const f = (table.fields || []).find((x) => x.name === n);
                          return f ? fieldLabel(f) : n;
                      })
                      .join(' or ')
                : 'Enter your reference';
            input.setAttribute('aria-label', input.placeholder);
            const btn = document.createElement('button');
            btn.type = 'submit';
            btn.innerText = 'Look up';
            searchForm.appendChild(input);
            searchForm.appendChild(btn);

            const result = document.createElement('div');
            result.setAttribute('aria-live', 'polite');

            function runLookup(term) {
                input.value = term;
                if (preview) {
                    const fields = (cfg.resultFields || [])
                        .map((name) => table.fields.find((f) => f.name === name))
                        .filter(Boolean);
                    result.replaceChildren(renderRecordTable(fields, sample(fields)));
                    return;
                }
                window.dispatchEvent(
                    new CustomEvent('baseport:lookup', {
                        detail: {
                            formId,
                            term
                        }
                    })
                );
                btn.setAttribute('aria-busy', 'true');
                fetch(`${api}/form?mode=lookup&q=${encodeURIComponent(term)}`)
                    .then((r) =>
                        r.json().then((body) => ({
                            ok: r.ok,
                            body
                        }))
                    )
                    .then(({ ok, body }) => {
                        btn.removeAttribute('aria-busy');
                        if (!ok || !body.found) {
                            result.innerHTML = '';
                            toast(
                                body.message || (body.errors || []).join(' ') || 'No matching record was found.',
                                'error'
                            );
                            return;
                        }
                        result.innerHTML = '';
                        keepLabels(body.labels);
                        result.appendChild(renderRecordTable(table.fields, body.data));
                        if (body.id && form.actions?.includes('view')) recordLink(result, body.id);
                        if (!body.proxy && body.id) renderChildRows(table, body.id, body.childToken, result);
                    })
                    .catch(() => {
                        btn.removeAttribute('aria-busy');
                        toast('Could not look up the record. Try again.', 'error');
                    });
            }

            searchForm.onsubmit = (ev) => {
                ev.preventDefault();
                const term = input.value.trim();
                if (term) runLookup(term);
            };

            wrap.appendChild(searchForm);
            wrap.appendChild(result);
            parent.appendChild(wrap);

            const qs = (new URLSearchParams(window.location.search).get('q') || '').trim();
            if (preview) runLookup('Sample');
            else if (qs) runLookup(qs);
        }

        function cellText(f, raw) {
            if (raw === null || raw === undefined || raw === '') return displayValue(raw);
            if (f.dataType === 'reference') return referenceLabels.get(raw) || displayValue(raw);
            if (f.dataType === 'currency') return fmtCurrency(raw, f.currency);
            if (f.dataType === 'boolean') return raw ? 'Yes' : 'No';
            if (f.dataType === 'richtext')
                return new DOMParser()
                    .parseFromString(String(raw).replace(/</g, ' <'), 'text/html')
                    .body.textContent.replace(/\s+/g, ' ')
                    .trim();
            return displayValue(raw);
        }

        function keepLabels(labels) {
            for (const [id, label] of Object.entries(labels || {})) referenceLabels.set(id, label);
        }

        function renderChildRows(table, headerId, childToken, parent) {
            ((table && table.childTables) || []).forEach((child) => {
                if (!child.columns.length) return;
                fetch(`${api}/child/${encodeURIComponent(child.id)}?refId=${encodeURIComponent(headerId)}`, {
                    headers: { 'X-Form-Parent': childToken }
                })
                    .then((r) => (r.ok ? r.json() : Promise.reject(r)))
                    .then((body) => parent.appendChild(childRowsTable(child, body.rows || [])))
                    .catch(() => toast(`Could not load ${child.name}.`, 'error'));
            });
        }

        function childRowsTable(child, rows) {
            const section = document.createElement('div');
            section.className = 'baseport-child-rows';
            const caption = document.createElement('h4');
            caption.className = 'baseport-subhead';
            caption.innerText = child.name;
            section.appendChild(caption);
            if (!rows.length) {
                section.appendChild(emptyNote('No rows yet.'));
                return section;
            }
            const wrap = document.createElement('div');
            wrap.className = 'baseport-table-wrap';
            const table = document.createElement('table');
            table.className = 'baseport-table';
            const head = document.createElement('tr');
            child.columns.forEach((c) => {
                const th = document.createElement('th');
                th.scope = 'col';
                th.innerText = c.label || c.name;
                head.appendChild(th);
            });
            table.appendChild(document.createElement('thead')).appendChild(head);
            const tbody = document.createElement('tbody');
            rows.forEach((row) => {
                const tr = document.createElement('tr');
                child.columns.forEach((c) => {
                    const td = document.createElement('td');
                    td.innerText = cellText(c, row[c.name]);
                    tr.appendChild(td);
                });
                tbody.appendChild(tr);
            });
            table.appendChild(tbody);
            wrap.appendChild(table);
            section.appendChild(wrap);
            return section;
        }

        function renderRecordTable(fields, data) {
            const table = document.createElement('table');
            table.className = 'baseport-record';
            const tbody = document.createElement('tbody');
            fields.forEach((f) => {
                const tr = document.createElement('tr');
                const th = document.createElement('th');
                th.scope = 'row';
                th.innerText = fieldLabel(f);
                const td = document.createElement('td');
                td.innerText = cellText(f, data ? data[f.name] : null);
                tr.appendChild(th);
                tr.appendChild(td);
                tbody.appendChild(tr);
            });
            table.appendChild(tbody);
            return table;
        }

        /* LIST */

        function renderList(form, table, parent) {
            const cfg = parseConfig(form.configJson);
            const wrap = document.createElement('div');
            if (form.title) wrap.appendChild(heading(form.title));
            if (form.description) wrap.appendChild(description(form.description));

            const toolbar = document.createElement('div');
            toolbar.className = 'baseport-toolbar';
            const search = document.createElement('input');
            search.className = 'baseport-search';
            search.type = 'search';
            search.placeholder = 'Search…';
            search.setAttribute('aria-label', 'Search the list');
            toolbar.appendChild(search);

            const body = document.createElement('div');
            body.setAttribute('aria-live', 'polite');
            const pager = document.createElement('div');
            pager.className = 'baseport-pager';

            const query = new URLSearchParams(window.location.search);
            let page = Math.max(1, parseInt((portal?.synced && query.get('page')) || '1', 10) || 1);
            let timer = null;
            search.addEventListener('input', () => {
                clearTimeout(timer);
                timer = setTimeout(() => {
                    page = 1;
                    load();
                }, 250);
            });

            if (!preview && cfg.followLookup) {
                window.addEventListener('baseport:lookup', (e) => {
                    if (e.detail.formId !== cfg.followLookup) return;
                    page = 1;
                    search.value = e.detail.term;
                    load();
                });
            }

            if (portal && !preview) {
                window.addEventListener('baseport:saved', () => {
                    if (wrap.isConnected) load();
                });
            }

            function load() {
                if (preview) {
                    const columns = (cfg.columns || [])
                        .map((name) => table.fields.find((f) => f.name === name))
                        .filter(Boolean);
                    body.replaceChildren(
                        buildListTable({
                            columns: columns.map((f) => ({ ...f, label: fieldLabel(f) })),
                            rows: [{ data: sample(columns) }],
                            actions: cfg.actions
                        })
                    );
                    return;
                }
                const q = search.value.trim();
                // Back returns to the same search and page.
                if (portal?.synced) {
                    const next = new URLSearchParams();
                    if (q) next.set('q', q);
                    if (page > 1) next.set('page', page);
                    const search = next.toString();
                    window.history.replaceState(null, '', window.location.pathname + (search ? '?' + search : ''));
                }
                if (cfg.requireQuery && !q) {
                    body.innerHTML = '';
                    pager.innerHTML = '';
                    body.appendChild(emptyNote('Enter a value to search.'));
                    return;
                }
                const url = `${api}/list?page=${page}` + (q ? `&q=${encodeURIComponent(q)}` : '');
                fetch(url)
                    .then((r) => (r.ok ? r.json() : Promise.reject(r.status)))
                    .then((data) => {
                        const { launch, launchRow } = document.activeElement.dataset;
                        body.innerHTML = '';
                        pager.innerHTML = '';
                        if (!data.rows || !data.rows.length) {
                            body.appendChild(emptyNote(q ? 'Nothing matches that search.' : 'Nothing to show yet.'));
                            return;
                        }
                        keepLabels(data.labels);
                        body.appendChild(buildListTable(data));
                        buildPager(data);
                        if (launchRow)
                            body.querySelector(`[data-launch="${launch}"][data-launch-row="${launchRow}"]`)?.focus();
                    })
                    .catch(() => toast('Could not load the list.', 'error'));
            }

            function buildListTable(data) {
                const wrapper = document.createElement('div');
                wrapper.className = 'baseport-table-wrap';
                const t = document.createElement('table');
                t.className = 'baseport-table';
                const actions = data.actions || [];
                const thead = document.createElement('thead');
                const hr = document.createElement('tr');
                data.columns.forEach((c) => {
                    const th = document.createElement('th');
                    th.scope = 'col';
                    th.innerText = c.label;
                    hr.appendChild(th);
                });
                const launches = (!preview && portal?.launch) || [];
                if (actions.length || launches.length) hr.appendChild(document.createElement('th'));
                thead.appendChild(hr);
                const tbody = document.createElement('tbody');
                data.rows.forEach((row) => {
                    const tr = document.createElement('tr');
                    data.columns.forEach((c) => {
                        const td = document.createElement('td');
                        const raw = row.data ? row.data[c.name] : null;
                        if (!preview && c.render) setSafeHtml(td, renderCell(c.render, row.data));
                        else td.innerText = cellText(c, raw);
                        tr.appendChild(td);
                    });
                    if (portal?.open && row.id) {
                        const first = tr.firstChild;
                        const link = document.createElement('a');
                        link.href = recordHref(row.id);
                        if (first.textContent.trim()) link.append(...first.childNodes);
                        else link.textContent = 'Open';
                        first.appendChild(link);
                    }
                    if (actions.length || launches.length) {
                        const td = document.createElement('td');
                        for (const launch of launches) {
                            const b = document.createElement('button');
                            b.type = 'button';
                            b.className = 'baseport-btn';
                            b.textContent = launch.label;
                            b.setAttribute('aria-label', `${launch.label}: ${tr.firstChild.textContent}`);
                            b.dataset.launch = launch.id;
                            b.dataset.launchRow = row.id;
                            b.onclick = () => launchForm(launch, row.id);
                            td.appendChild(b);
                        }
                        actions.forEach((a) => {
                            const b = document.createElement('button');
                            b.type = 'button';
                            b.className = 'baseport-btn';
                            b.innerText = a.label;
                            b.onclick = () => {
                                const url = safeEval(a.hrefExpr, row.data);
                                if (!preview && typeof url === 'string' && url && !isUnsafeUrl(url))
                                    window.location.href = url;
                            };
                            td.appendChild(b);
                        });
                        tr.appendChild(td);
                    }
                    tbody.appendChild(tr);
                });
                t.appendChild(thead);
                t.appendChild(tbody);
                wrapper.appendChild(t);
                return wrapper;
            }

            function buildPager(data) {
                if (data.paged === false) return;
                const prev = document.createElement('button');
                prev.type = 'button';
                prev.className = 'baseport-btn';
                prev.innerText = 'Previous';
                prev.disabled = data.page <= 1;
                prev.onclick = () => {
                    page = data.page - 1;
                    load();
                };

                const next = document.createElement('button');
                next.type = 'button';
                next.className = 'baseport-btn';
                next.innerText = 'Next';
                next.disabled = data.page >= data.totalPages;
                next.onclick = () => {
                    page = data.page + 1;
                    load();
                };

                const status = document.createElement('span');
                status.className = 'baseport-pager-status';
                status.innerText = `Page ${data.page} of ${data.totalPages} · ${data.total} record${data.total === 1 ? '' : 's'}`;

                pager.appendChild(status);
                pager.appendChild(prev);
                pager.appendChild(next);
            }

            wrap.appendChild(toolbar);
            wrap.appendChild(body);
            wrap.appendChild(pager);
            parent.appendChild(wrap);

            const qs = ((!portal || portal.synced) && query.get('q')?.trim()) || '';
            if (preview) search.disabled = true;
            else if (qs) search.value = qs;
            load();
        }

        function parseLayout(layoutJson, table) {
            try {
                const p = JSON.parse(layoutJson || '[]');
                if (p && Array.isArray(p.rows)) return p;
                if (Array.isArray(p)) {
                    const rows = p.map((r) => ({
                        t: 'row',
                        cols: [
                            {
                                t: 'col',
                                w: 12,
                                items: r.filter((x) => x !== 'spacer')
                            }
                        ]
                    }));
                    return {
                        rows
                    };
                }
            } catch (e) {}
            return {
                rows: [
                    {
                        t: 'row',
                        cols: [
                            {
                                t: 'col',
                                w: 12,
                                items: table.fields.map((f) => f.name)
                            }
                        ]
                    }
                ]
            };
        }

        // Pages hide their content for navigation only. Conditions alone remove answers.
        function stepNavigation(pages, table, submitLabel) {
            formEl.noValidate = true;
            const review = document.createElement('section');
            review.dataset.review = '';
            const progress = document.createElement('h4');
            progress.tabIndex = -1;
            progress.setAttribute('aria-live', 'polite');
            pages[0].before(progress);
            const back = document.createElement('button');
            back.type = 'button';
            back.className = 'baseport-btn-custom';
            back.textContent = 'Back';
            const next = document.createElement('button');
            next.type = 'button';
            next.dataset.nextStep = '';
            formEl.append(review, back, next);
            const custom = [...formEl.querySelectorAll('[data-submit-action]')];
            for (const button of custom) button.hidden = true;
            const submit = document.createElement('button');
            submit.type = preview ? 'button' : 'submit';
            if (preview) submit.dataset.checkAnswers = '';
            formEl.append(submit);
            let active = [],
                current;
            const visible = (el) => !el.closest('[hidden][data-show-if]');
            const content =
                '[data-name], .baseport-text, .baseport-table, .baseport-subtotal, .baseport-readonly, button:not([data-submit-action])';

            function summarize() {
                review.replaceChildren();
                const data = extractFormData();
                for (const page of active) {
                    const edit = document.createElement('button');
                    edit.type = 'button';
                    edit.className = 'baseport-btn-custom';
                    const header = document.createElement('header');
                    const title = document.createElement('strong');
                    title.textContent = page.dataset.title;
                    edit.textContent = 'Edit';
                    edit.setAttribute('aria-label', 'Edit ' + page.dataset.title);
                    header.append(title, edit);
                    edit.onclick = () => show(page);
                    const list = document.createElement('dl');
                    const add = (name, value) => {
                        const label = document.createElement('dt');
                        label.textContent = name;
                        const answer = document.createElement('dd');
                        answer.textContent = value;
                        list.append(label, answer);
                    };
                    const seen = new Set();
                    for (const el of page.querySelectorAll('[data-name], .baseport-subtotal, [data-lines]')) {
                        if (!visible(el)) continue;
                        if (el.matches('.baseport-subtotal')) {
                            add(el.firstChild.textContent, el.lastChild.textContent);
                            continue;
                        }
                        if (el.hasAttribute('data-lines')) {
                            const { columns, rows, label } = lineTables.get(el);
                            rows().forEach((row, i) => {
                                const cells = columns.filter((c) => !['file', 'password'].includes(c.dataType));
                                add(
                                    label + ' \u00b7 Row ' + (i + 1),
                                    cells
                                        .map((c) => (c.label || c.name) + ' ' + cellText(c, row[c.name]))
                                        .join(' \u00b7 ')
                                );
                            });
                            continue;
                        }
                        const name = el.dataset.name;
                        if (seen.has(name) || el.closest('[data-lines]')) continue;
                        seen.add(name);
                        const field = table.fields.find((f) => f.name === name);
                        if (!field || field.dataType === 'password') continue;
                        const value = data[name];
                        let text = el.textContent;
                        if (field.dataType === 'file')
                            text = value?.name || (readOnlyData?.[name] ? 'Current file' : '');
                        else if (field.dataType === 'reference')
                            text =
                                el.closest('.baseport-combobox')?.querySelector('.baseport-combobox-chip-label')
                                    ?.textContent || '';
                        else if (Object.hasOwn(data, name)) text = cellText(field, value);
                        if (text && text !== '-') add(fieldLabel(field), text);
                    }
                    review.append(header, list);
                }
            }

            function show(page, focus = true) {
                if (current !== page && !formEl.hasAttribute('aria-busy')) validationMessage?.remove();
                current = page;
                const checking = page === review;
                for (const section of pages) section.hidden = section !== page;
                review.hidden = !checking;
                const index = checking ? active.length : active.indexOf(page);
                const label = checking ? 'Review answers' : page.dataset.title;
                const text = 'Step ' + (index + 1) + ' of ' + (active.length + 1) + ' \u00b7 ' + label;
                if (progress.textContent !== text) progress.textContent = text;
                back.hidden = index === 0;
                next.hidden = checking;
                next.textContent = index === active.length - 1 ? 'Review answers' : 'Next';
                const action = custom.find(visible);
                submit.hidden = !checking || (!preview && custom.length > 0 && !action);
                submit.textContent = preview
                    ? custom.length
                        ? 'Check answers'
                        : submitLabel || 'Submit'
                    : editing
                      ? 'Save changes'
                      : action?.textContent || submitLabel || 'Submit';
                if (checking) summarize();
                else review.replaceChildren();
                if (focus) progress.focus();
            }

            function refresh() {
                active = pages.filter((page) => [...page.querySelectorAll(content)].some(visible));
                show(current === review || active.includes(current) ? current : active[0] || review, false);
            }
            function reveal(input) {
                const page = input?.closest('[data-step-id]');
                if (page && active.includes(page) && page !== current) show(page);
            }
            function advance() {
                if (current === review) return submit.hidden;
                if (!next.disabled && checkAnswers(current)) show(active[active.indexOf(current) + 1] || review);
                return true;
            }
            next.onclick = advance;
            back.onclick = () => show(current === review ? active.at(-1) : active[active.indexOf(current) - 1]);
            if (preview) submit.onclick = () => checkAnswers(formEl, true);
            refresh();
            return {
                refresh,
                reveal,
                advance,
                next,
                restart() {
                    current = null;
                    refresh();
                }
            };
        }

        function checkAnswers(scope, confirm = false) {
            const result = validate(scope);
            markInvalid(result.invalid);
            for (const block of scope.querySelectorAll('[data-lines]')) {
                const missing = !block.closest('[hidden][data-show-if]') && lineTables.get(block).missing?.();
                if (!missing) continue;
                result.errors.push(missing);
                block.querySelector('[data-add-row]').classList.add('baseport-invalid');
            }
            const first = scope.querySelector('.baseport-invalid, input:invalid, select:invalid, textarea:invalid');
            if (first || result.errors.length) {
                const target = invalidTarget(first);
                navigation?.reveal(target);
                target?.focus();
                const label = first?.getAttribute('aria-label');
                validationMessage?.remove();
                validationMessage = toast(
                    result.errors.length ? result.errors : (label ? label + '. ' : '') + first.validationMessage,
                    'error'
                );
                return false;
            }
            if (confirm) toast('These answers are complete. Test does not save them.', 'success');
            return true;
        }

        function invalidTarget(el) {
            if (el?.type !== 'hidden') return el;
            return el.parentElement.querySelector('input:not([type=hidden]), button') || el;
        }

        function renderForm(formConfig, table, parent) {
            const cfg = parseConfig(formConfig.configJson);
            const both = (formConfig.actions || []).includes('submit') && (formConfig.actions || []).includes('lookup');
            conditionInputs = formConfig.conditionInputs || {};
            formEl = document.createElement('form');
            formEl.className = 'baseport-section';
            if (preview) formEl.autocomplete = 'off';

            const shownTitle = rowEditor
                ? ''
                : editing
                  ? formIsReadOnly
                      ? 'View record'
                      : 'Edit record'
                  : both
                    ? cfg.submitTitle || 'Or create a new one'
                    : formConfig.title;
            if (shownTitle) {
                const title = document.createElement('h3');
                title.className = 'baseport-head';
                title.innerText = shownTitle;
                formEl.appendChild(title);
            }

            pendingChildTables = [];
            const layout = parseLayout(formConfig.layoutJson, table);
            let hasSubmitButton = false;
            navigation = null;
            const pages = [];
            const stepped = !(editing && formIsReadOnly) && layout.rows.some((row) => row.step?.title);
            let target = formEl;

            layout.rows.forEach((row) => {
                if (stepped && (row.step?.title || !pages.length)) {
                    const page = document.createElement('section');
                    page.dataset.stepId = row.step?.id || row.id;
                    page.dataset.title = row.step?.title || 'Your details';
                    if (preview?.design) {
                        const label = document.createElement('h4');
                        label.textContent = page.dataset.title;
                        page.append(label);
                    }
                    pages.push(page);
                    formEl.append(page);
                    target = page;
                }
                const node = renderLayoutRow(row, table);
                if (!node) return;
                if (row.t === 'button' && row.action === 'submit') hasSubmitButton = true;
                if (row.t === 'button_bar' && (row.buttons || []).some((b) => b.action === 'submit'))
                    hasSubmitButton = true;
                target.appendChild(node);
            });

            if (editing?.order) formEl.append(orderSummary(editing.order.amounts, 'Order ' + editing.order.reference));
            if (editing && formIsReadOnly) {
                formEl.querySelectorAll('button, input, select, textarea').forEach((el) => {
                    el.disabled = true;
                    if (el.tagName === 'BUTTON') el.hidden = true;
                });
                formEl.onsubmit = (e) => e.preventDefault();
                triggerReactiveUpdate();
                parent.append(formEl);
                return;
            }
            if (stepped && !preview?.design) navigation = stepNavigation(pages, table, cfg.submitLabel);
            if (!rowEditor && !navigation && !hasSubmitButton && (!preview || preview.design)) {
                const saveBtn = document.createElement('button');
                saveBtn.type = 'submit';
                saveBtn.dataset.save = '';
                saveBtn.disabled = !!preview;
                saveBtn.innerText = formConfig.requiresQuote
                    ? 'Review order'
                    : editing
                      ? 'Save changes'
                      : cfg.submitLabel || 'Submit';
                formEl.appendChild(preview?.design ? preview.design.submit(saveBtn) : saveBtn);
            }

            formEl.addEventListener('input', (e) => {
                if (navigation || e.target.closest?.('[data-lines]')) clearInvalid();
                else if (e.target && e.target.classList) {
                    const object = e.target.closest?.('.baseport-object');
                    for (const el of [e.target, ...(object?.querySelectorAll('.baseport-invalid') || [])]) {
                        el.classList.remove('baseport-invalid');
                        el.removeAttribute('aria-invalid');
                    }
                    if (!formEl.querySelector('.baseport-invalid')) validationMessage?.remove();
                }
                triggerReactiveUpdate();
            });
            triggerReactiveUpdate();

            formEl.addEventListener('reset', () => {
                for (const block of formEl.querySelectorAll('[data-lines], .baseport-combobox input[type=hidden]'))
                    clearAnswers.get(block)?.();
                clearInvalid();
                navigation?.restart();
            });
            if (rowEditor || portal?.close) {
                const actions = document.createElement('div');
                actions.className = 'baseport-sheet-actions';
                const cancel = document.createElement('button');
                cancel.type = 'button';
                cancel.className = 'baseport-btn-custom';
                cancel.textContent = 'Cancel';
                cancel.onclick = rowEditor?.cancel || portal.close;
                const save = formEl.querySelector('[data-save]');
                actions.append(cancel, ...(save ? [save] : []));
                formEl.append(actions);
            }
            if (rowEditor) {
                const apply = document.createElement('button');
                apply.type = 'submit';
                apply.textContent = rowEditor.data ? 'Apply' : 'Add';
                formEl.lastChild.append(apply);
                formEl.noValidate = true;
                formEl.onsubmit = (e) => {
                    e.preventDefault();
                    if (!checkAnswers(formEl)) return;
                    const values = extractFormData();
                    for (const el of formEl.querySelectorAll('[hidden][data-show-if] [data-name]'))
                        delete values[el.dataset.name];
                    rowEditor.save(values);
                };
                parent.append(formEl);
                return;
            }
            if (!navigation && preview && !preview.design) {
                const check = document.createElement('button');
                check.type = 'button';
                check.dataset.checkAnswers = '';
                check.textContent = hasSubmitButton
                    ? 'Check answers'
                    : formConfig.requiresQuote
                      ? 'Review order'
                      : cfg.submitLabel || 'Submit';
                check.onclick = () => {
                    clearInvalid();
                    checkAnswers(formEl, true);
                };
                formEl.appendChild(check);
            }
            const original = editing ? extractFormData() : null;
            let unsaved = false;
            if (portal && !preview) {
                formEl.addEventListener('input', () => (unsaved = true));
                formEl.addEventListener('reset', () => (unsaved = false));
                window.addEventListener('beforeunload', (e) => unsaved && formEl.isConnected && e.preventDefault());
            }
            let pending = false;
            let session;
            let key;
            let accepted;
            let panel;
            function closeQuote() {
                if (!panel) return;
                panel.remove();
                panel = undefined;
                formEl.classList.remove('baseport-quoting');
            }
            function showQuote(result, changed) {
                closeQuote();
                panel = orderSummary(result.order, 'Review your order');
                panel.dataset.quote = '';
                const change = document.createElement('button');
                change.type = 'button';
                change.className = 'baseport-btn';
                change.textContent = 'Change order';
                change.onclick = () => {
                    closeQuote();
                    formEl.querySelector('[data-lines] input')?.focus();
                };
                const confirm = document.createElement('button');
                confirm.type = 'submit';
                confirm.textContent = editing ? 'Confirm changes' : 'Place order';
                panel.append(confirm, change);
                formEl.append(panel);
                formEl.classList.add('baseport-quoting');
                if (changed) toast('The order total changed. Review it before you continue.', 'error');
            }
            function refused(res) {
                closeQuote();
                const block = pendingChildTables.find((entry) => entry.id === res.componentId);
                const message =
                    res.errors?.map((text) => withLabels(text, block?.columns || tableSchema.fields)).join(' ') ||
                    'Submit failed. Try again.';
                if (block) {
                    const input = block.markInvalid(res.rowIndex, res.invalid || []);
                    const at = res.rowIndex == null ? '' : `, row ${res.rowIndex + 1}`;
                    validationMessage = toast(`${block.name}${at}. ${message}`, 'error');
                    return input;
                }
                markInvalid(res.invalid, res.errors);
                validationMessage = toast(message, 'error');
                return invalidTarget(formEl.querySelector('.baseport-invalid'));
            }
            formEl.onsubmit = async (e) => {
                e.preventDefault();
                if (pending || navigation?.advance() || preview) return;
                if (!checkAnswers(formEl)) return;
                const values = extractFormData();
                const data = editing ? changedValues(values, original) : values;
                formEl
                    .querySelectorAll('[hidden][data-show-if] [data-name]')
                    .forEach((el) => delete data[el.dataset.name]);
                const linked = !!editing || formConfig.requiresSubmission || table.childTables?.length > 0;
                const controls = formEl.querySelectorAll(
                    'button:enabled, input:enabled, select:enabled, textarea:enabled'
                );
                let invalidInput;
                pending = true;
                controls.forEach((control) => (control.disabled = true));
                formEl.setAttribute('aria-busy', 'true');
                try {
                    const headers = {};
                    const files = Object.entries(data).filter(([, value]) => value instanceof File);
                    let body;
                    if (linked) {
                        if (pendingChildTables.length !== table.childTables.length) {
                            toast('Some rows could not load. Reload the form before submitting.', 'error');
                            return;
                        }
                        session ??= randomUuid();
                        key ??= randomUuid();
                        headers['Idempotency-Key'] = key;
                        if (editing) headers['If-Match'] = editing.tag;
                        else headers['X-Form-Session'] = session;
                        const parent = { ...data };
                        files.forEach(([name]) => delete parent[name]);
                        const children = Object.fromEntries(
                            pendingChildTables.map((entry) => [entry.id, entry.rows()])
                        );
                        const json = JSON.stringify({
                            publishedRevision: formConfig.publishedRevision,
                            parent,
                            children
                        });
                        if (files.length) {
                            body = new FormData();
                            body.append('document', json);
                            files.forEach(([name, file]) => body.append(name, file));
                        } else body = json;
                    } else {
                        if (formConfig.publishedRevision) headers['X-Form-Revision'] = formConfig.publishedRevision;
                        body = files.length ? toFormData(data) : JSON.stringify(data);
                    }
                    if (typeof body === 'string') headers['Content-Type'] = 'application/json';

                    if (portal) headers['X-App-Revision'] = portal.revision;
                    if (portal?.select) {
                        const selected = await selectRow(formId, portal);
                        if (!selected) {
                            toast('This row is no longer available. Your answers were not saved.', 'error');
                            return;
                        }
                        headers['X-Portal-Context'] = selected.token;
                    }
                    const canOpen = portal ? portal.open : formConfig.actions?.includes('view');
                    const route = editing
                        ? 'form/' + encodeURIComponent(editing.recordId)
                        : linked
                          ? 'submissions'
                          : 'form';
                    const quote = async (json, changed) => {
                        const reply = await fetch(`${api}/${editing ? route + '/quote' : 'quote'}`, {
                            method: 'POST',
                            headers: { ...headers, 'Content-Type': 'application/json' },
                            body: json
                        });
                        const result = await reply.json();
                        accepted = reply.ok ? { json, quote: result.quote } : undefined;
                        if (reply.ok) showQuote(result, changed);
                        else invalidInput = refused(result);
                    };
                    const order = formConfig.requiresQuote
                        ? typeof body === 'string'
                            ? body
                            : body.get('document')
                        : null;
                    if (order) {
                        if (accepted?.json !== order || !panel) return await quote(order);
                        headers['X-Order-Quote'] = accepted.quote;
                    }
                    const response = await fetch(`${api}/${route}`, {
                        method: editing ? 'PATCH' : 'POST',
                        headers,
                        body
                    });
                    const res = await response.json();
                    if (response.status === 404) res.errors = ['This form is no longer available.'];
                    if (order && res.quoteRequired) return await quote(order, true);
                    const ok = response.ok && res.success && (!linked || res.receiptId);
                    if (ok) {
                        key = undefined;
                        unsaved = false;
                        validationMessage?.remove();
                        if (editing) {
                            container.replaceChildren();
                            mountBaseportForm(container, formId, apiBase, editing.recordId, null, portal);
                            toast('Changes saved.', 'success');
                            return;
                        }
                        if (cfg.onSuccessRedirect) {
                            const url = safeEval(cfg.onSuccessRedirect, data);
                            if (typeof url === 'string' && url && !isUnsafeUrl(url)) {
                                window.location.href = url;
                                return;
                            }
                        }
                        closeQuote();
                        accepted = undefined;
                        if (portal) window.dispatchEvent(new CustomEvent('baseport:saved'));
                        if (portal?.close && !res.order) {
                            toast(cfg.successMessage || 'Your answers were sent.', 'success');
                            return portal.close();
                        }
                        const receipt = res.order
                            ? orderSummary(res.order.amounts, 'Order received')
                            : document.createElement('section');
                        const text = document.createElement('p');
                        if (res.order) {
                            text.textContent = 'Reference ' + res.order.reference;
                            receipt.children[0].after(text);
                        } else {
                            text.textContent = 'Your answers were sent.';
                            receipt.append(heading('Thank you'), text);
                        }
                        if (cfg.successMessage) {
                            const message = res.order ? document.createElement('p') : text;
                            message.textContent = cfg.successMessage;
                            text.after(...(res.order ? [message] : []));
                        }
                        if (canOpen && res.recordId) recordLink(receipt, res.recordId);
                        receipt.dataset.receipt = '';
                        const again = document.createElement('button');
                        again.type = 'button';
                        again.className = 'baseport-btn-custom';
                        again.textContent = res.order ? 'Place another order' : 'Send another response';
                        again.onclick = () => {
                            receipt.remove();
                            formEl.hidden = false;
                            formEl.querySelector('input:not([type=hidden]), select, textarea, button')?.focus();
                        };
                        receipt.append(again);
                        formEl.before(receipt);
                        formEl.hidden = true;
                        receipt.tabIndex = -1;
                        receipt.focus();
                        formEl.reset();
                    } else invalidInput = refused(res);
                } catch {
                    validationMessage?.remove();
                    validationMessage = toast(
                        linked
                            ? 'Submission could not be confirmed. Retry with the same answers.'
                            : 'Submit failed. Check whether it was received before retrying.',
                        'error'
                    );
                } finally {
                    pending = false;
                    controls.forEach((control) => (control.disabled = false));
                    triggerReactiveUpdate();
                    if (invalidInput) navigation?.reveal(invalidInput);
                    formEl.removeAttribute('aria-busy');
                    invalidInput?.focus();
                }
            };

            parent.appendChild(formEl);
        }

        function buildActionButton(row) {
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'baseport-btn-custom';
            if (row.action === 'submit') btn.dataset.submitAction = '';
            if (editing && (formIsReadOnly || row.action === 'reset')) {
                btn.hidden = true;
                return btn;
            }
            btn.innerText = editing && row.action === 'submit' ? 'Save changes' : row.label || 'Button';
            if (preview && row.action !== 'reset') {
                btn.disabled = true;
                return btn;
            }
            btn.onclick = () => {
                if (row.action === 'submit') formEl.requestSubmit();
                else if (row.action === 'reset') {
                    formEl.reset();
                    triggerReactiveUpdate();
                } else if (row.action === 'cancel') {
                    const url = (row.href || '').trim();
                    if (!url) window.history.back();
                    else if (!isUnsafeUrl(url)) window.location.href = url;
                } else if (row.action === 'validate') {
                    const result = validate();
                    if (result.errors.length) {
                        markInvalid(result.invalid);
                        toast(result.errors, 'error');
                    } else {
                        toast('Looks good.', 'success');
                    }
                } else if (row.action === 'link') {
                    const url = safeEval(row.hrefExpr, extractFormData());
                    if (typeof url === 'string' && url && !isUnsafeUrl(url)) window.location.href = url;
                } else if (row.action === 'run') {
                    const result = safeEval(row.expr, extractFormData());
                    if (result !== '' && result !== null && result !== undefined) toast(String(result), 'info');
                }
            };
            return btn;
        }

        function arrayColumns(field) {
            try {
                const o = JSON.parse(field.optionsJson || '{}');
                return Array.isArray(o.fields) && o.fields.length ? o.fields : null;
            } catch (e) {
                return null;
            }
        }

        function lineItemInputType(dataType) {
            if (dataType === 'number' || dataType === 'currency') return 'number';
            if (dataType === 'boolean') return 'checkbox';
            if (dataType === 'date') return 'date';
            return 'text';
        }

        function renderLineItems(row, table) {
            const field = table.fields.find((f) => f.name === row.field);
            const columns = field && arrayColumns(field);
            if (!columns || (editing && !Object.hasOwn(readOnlyData, field.name))) return null;
            if (editing && field.isReadOnly) return renderRecordTable([field], readOnlyData);
            return renderLines(row.title || field.label || field.name, columns, table, field);
        }

        // Amounts always come from the server. Nothing here is calculated in the browser.
        function orderSummary(amounts, title) {
            const section = document.createElement('section');
            section.dataset.order = '';
            const heading = document.createElement('h4');
            heading.className = 'baseport-subhead';
            heading.textContent = title;
            const money = (value) => fmtCurrency(value, amounts.currency);
            const rows = childRowsTable(
                {
                    name: '',
                    columns: ['Product', 'Quantity', 'Unit price', 'Total'].map((name) => ({ name, dataType: 'text' }))
                },
                amounts.lines.map((l) => ({
                    Product: l.product,
                    Quantity: l.quantity,
                    'Unit price': money(l.unitPrice),
                    Total: money(l.total)
                }))
            ).lastChild;
            const list = document.createElement('dl');
            for (const [name, value, optional] of [
                ['Subtotal', amounts.subtotal],
                ['Discount', -amounts.discount, true],
                ['Tax', amounts.tax, true],
                ['Total', amounts.total]
            ]) {
                if (optional && !value) continue;
                const term = document.createElement('dt');
                term.textContent = name;
                const detail = document.createElement('dd');
                detail.textContent = money(value);
                list.append(term, detail);
            }
            section.append(heading, rows, list);
            return section;
        }

        function renderChildTable(row, table) {
            const child = table.childTables?.find((c) => c.id === row.table);
            if (!child?.columns.length) return null;
            return renderLines(row.title || child.form?.form.title || child.name, child.columns, table, null, child);
        }

        function renderLines(label, columns, table, field, child) {
            const html = htm.bind(preact.h);
            const wrap = document.createElement('div');
            wrap.dataset.lines = label;
            const caption = document.createElement('label');
            const mount = document.createElement('div');
            wrap.append(caption, mount);
            const limit = field ? Math.trunc(field.max ?? 1000) : table.maxChildOperations;
            const most = child?.max ?? limit;
            const least = child?.min || 0;
            caption.textContent = label;
            if (least || child?.max != null) {
                if (most > 1)
                    caption.textContent += ` (${least === most ? least : least ? `${least} to ${most}` : `up to ${most}`} rows)`;
                else if (least) caption.textContent += ' *';
            } else if (limit != null)
                caption.textContent += field
                    ? ' (up to ' + limit + ' rows)'
                    : ' (up to ' + limit + ' linked rows per form)';
            const hidden = document.createElement('input');
            if (field) {
                hidden.type = 'hidden';
                hidden.dataset.name = field.name;
                hidden.dataset.kind = 'json';
                wrap.append(hidden);
            }

            const existing = child ? editing?.children[child.componentId] || [] : [];
            const original = new Map();
            const keys = new WeakMap();
            let rows = [],
                changedRows = [];
            lineTables.set(wrap, {
                label,
                columns,
                rows: () => rows,
                missing: () =>
                    rows.length < least ? `${label}. Add at least ${least === 1 ? 'one row' : least + ' rows'}.` : ''
            });

            function operations() {
                if (wrap.hidden) return [];
                if (!editing) return rows;
                const ops = [];
                changedRows = [];
                rows.forEach((row, index) => {
                    const before = original.get(row);
                    const values = before ? changedValues(row, before.data) : row;
                    if (before && !Object.keys(values).length) return;
                    changedRows.push(index);
                    ops.push(before ? { op: 'change', id: before.id, values } : { op: 'add', values });
                });
                for (const [row, line] of original) if (!rows.includes(row)) ops.push({ op: 'remove', id: line.id });
                return ops;
            }

            function cellInput(row, c, index) {
                if (child?.form || formIsReadOnly || c.isReadOnly || (original.has(row) && !Object.hasOwn(row, c.name)))
                    return cellText(c, row[c.name]);
                const name = `${label}, row ${index + 1}, ${c.label || c.name}`;
                if (c.dataType === 'reference' && (c.isSearchable || preview)) {
                    const mountBox = (el) => {
                        if (!el || el.firstChild) return;
                        const cell = {
                            component: child?.componentId,
                            value: row[c.name],
                            change: (id) => (row[c.name] = id)
                        };
                        el.append(createReferenceCombobox({ ...c, label: name }, cell));
                    };
                    return html`<div ref=${mountBox}></div>`;
                }
                if (c.options?.length)
                    return html`<select aria-label=${name} data-column=${c.name} required=${!!c.isRequired} value=${row[c.name] ?? ''}
                        onChange=${(e) => (row[c.name] = e.target.value)}>
                        <option value=""></option>
                        ${c.options.map((o) => html`<option value=${o}>${o}</option>`)}
                    </select>`;
                const type = lineItemInputType(c.dataType);
                const onInput = ({ target }) => {
                    row[c.name] =
                        type === 'checkbox'
                            ? target.checked
                            : type === 'number' && target.value !== ''
                              ? Number(target.value)
                              : target.value;
                    if (field) hidden.value = JSON.stringify(rows);
                };
                return type === 'checkbox'
                    ? html`<input aria-label=${name} data-column=${c.name} type="checkbox" checked=${!!row[c.name]} onInput=${onInput} />`
                    : html`<input aria-label=${name} data-column=${c.name} type=${type} required=${!!c.isRequired} step=${type === 'number' ? 'any' : undefined} value=${row[c.name] ?? ''} onInput=${onInput} />`;
            }

            function paint(notify = false) {
                if (field) hidden.value = JSON.stringify(rows);
                for (const row of rows) if (!keys.has(row)) keys.set(row, randomUuid());
                preact.render(html`<${Table} />`, mount);
                if (notify) wrap.dispatchEvent(new Event('input', { bubbles: true }));
            }

            function add() {
                if (child && pendingChildTables.reduce((n, entry) => n + entry.rows().length, 0) >= limit) {
                    toast('Save up to ' + limit + ' linked row changes at a time.', 'error');
                    return;
                }
                if (child?.form) return openRow();
                const row = {};
                for (const c of columns)
                    if (!c.isReadOnly && c.dataType === 'boolean' && c.isRequired) row[c.name] = false;
                rows.push(row);
                paint(true);
                mount.querySelector('tbody tr:last-child input')?.focus();
            }

            // Edits a copy with the related form. Only Add or Apply changes the unsaved answers.
            function openRow(row) {
                const line = original.get(row);
                const known = row && (line ? Object.keys(line.data) : columns.map((c) => c.name));
                const { dialog, body } = openSheet(
                    label,
                    wrap.closest('.baseport-embed') || container,
                    portal && !preview
                );
                dialog.prepend(heading(row ? 'Edit ' + label.toLowerCase() : label));
                if (child.form.form.description) dialog.children[0].after(description(child.form.form.description));
                dialog.addEventListener('close', () => {
                    const at = rows.indexOf(row);
                    (
                        mount.querySelectorAll('[data-edit-row]')[at] ||
                        mount.querySelector('[data-add-row]:enabled') ||
                        mount.querySelector('[data-edit-row]')
                    )?.focus();
                });
                mountBaseportForm(body, formId, apiBase, '', preview && { ...preview, design: null }, portal, {
                    schema: { ...child.form, currency: formCurrency },
                    component: child.componentId,
                    labels: referenceLabels,
                    data: row && { ...Object.fromEntries(known.map((name) => [name, null])), ...row },
                    cancel: () => dialog.close(),
                    save(values) {
                        for (const name of Object.keys(values))
                            if (line && values[name] === '' && line.data[name] == null) values[name] = line.data[name];
                        const next = row || {};
                        for (const c of columns)
                            if (Object.hasOwn(values, c.name) || !c.isReadOnly) delete next[c.name];
                        Object.assign(next, values);
                        if (!row) rows.push((row = next));
                        paint(true);
                        dialog.close();
                    }
                }).then(() => {
                    dialog.showModal();
                    body.querySelector('input:not([type=hidden]), select, textarea')?.focus();
                });
            }

            function remove(index) {
                rows.splice(index, 1);
                paint(true);
                (
                    mount.querySelectorAll('[data-remove-row]')[Math.min(index, rows.length - 1)] ||
                    mount.querySelector('[data-add-row]')
                ).focus();
            }

            function Table() {
                const shown = child?.form ? columns.slice(0, 4) : columns;
                return html`
                    <div class="baseport-table-wrap" data-row-form=${!!child?.form} hidden=${!!child?.form && !rows.length}>
                        <table class="baseport-table">
                            <thead><tr>
                                ${shown.map((c) => html`<th>${c.label || c.name}</th>`)}
                                <th></th>
                            </tr></thead>
                            <tbody>
                                ${rows.map(
                                    (row, i) => html`
                                    <tr key=${keys.get(row)}>
                                        ${shown.map((c) => html`<td>${cellInput(row, c, i)}</td>`)}
                                        <td>${
                                            child?.form &&
                                            !formIsReadOnly &&
                                            html`<button type="button" class="baseport-btn-custom" data-edit-row
                                            aria-label=${'Edit row ' + (i + 1)} onClick=${() => openRow(row)}>Edit</button>`
                                        }<button type="button" class="baseport-btn-custom" data-remove-row
                                            aria-label=${'Remove row ' + (i + 1)} onClick=${() => remove(i)}>Remove</button></td>
                                    </tr>
                                `
                                )}
                            </tbody>
                        </table>
                    </div>
                    <button type="button" class="baseport-btn-custom" data-add-row hidden=${!!child?.form && most === 1 && rows.length > 0}
                        disabled=${rows.length >= most} onClick=${add}>${child?.form ? 'Add ' + label.toLowerCase() : 'Add row'}</button>
                `;
            }

            function reset() {
                original.clear();
                rows = existing.map((line) => {
                    const row = { ...line.data };
                    original.set(row, line);
                    return row;
                });
                paint();
            }
            clearAnswers.set(wrap, reset);
            if (field) clearAnswers.set(hidden, reset);
            if (field && Array.isArray(readOnlyData?.[field.name])) {
                rows = structuredClone(readOnlyData[field.name]);
                paint();
            } else reset();
            if (child)
                pendingChildTables.push({
                    id: child.componentId,
                    name: label,
                    columns,
                    rows: operations,
                    markInvalid: (index, invalid) => {
                        if (index == null)
                            return (
                                mount.querySelector('[data-add-row]:enabled') ||
                                mount.querySelector('[data-remove-row]')
                            );
                        if (editing) index = changedRows[index];
                        if (child.form) return mount.querySelectorAll('[data-edit-row]')[index];
                        const inputs = mount.querySelectorAll('tbody tr')[index]?.querySelectorAll('[data-column]');
                        let first;
                        inputs?.forEach((input) => {
                            if (!invalid.includes(input.dataset.column)) return;
                            input.classList.add('baseport-invalid');
                            input.setAttribute('aria-invalid', 'true');
                            first ??= input.hidden
                                ? input.closest('.baseport-combobox').querySelector('button')
                                : input;
                        });
                        return first || inputs?.[0];
                    }
                });
            return wrap;
        }

        function randomUuid() {
            if (crypto.randomUUID) return crypto.randomUUID();
            const bytes = crypto.getRandomValues(new Uint8Array(16));
            bytes[6] = (bytes[6] & 15) | 64;
            bytes[8] = (bytes[8] & 63) | 128;
            return Array.from(
                bytes,
                (b, i) => ([4, 6, 8, 10].includes(i) ? '-' : '') + b.toString(16).padStart(2, '0')
            ).join('');
        }

        function renderLayoutRow(row, table) {
            let node = renderLayoutRowInner(row, table);
            if (preview?.design) {
                if (!node) node = preview.design.repair(row);
                else node = preview.design.block(node, row);
                node.dataset.componentId = row.id;
                if (row.showIf) preview.design.condition(node, row);
            }
            if (node && row.showIf) node.dataset.showIf = row.showIf;
            return node;
        }

        function renderLayoutRowInner(row, table) {
            if (row.t === 'subtotal') {
                const div = document.createElement('div');
                div.className = 'baseport-subtotal';
                const lab = document.createElement('span');
                lab.innerText = row.label || 'Total';
                const val = document.createElement('strong');
                val.className = 'baseport-subtotal-value';
                val.dataset.expr = row.expr || '0';
                val.dataset.format = row.format || '';
                if (row.currency) val.dataset.currency = row.currency;
                div.appendChild(lab);
                div.appendChild(val);
                return div;
            }

            if (row.t === 'text') {
                const div = document.createElement('div');
                div.className = 'baseport-text';
                if (row.title) {
                    const title = document.createElement('h4');
                    title.innerText = row.title;
                    div.append(title);
                }
                if (row.text) div.append(description(row.text));
                return div.childNodes.length ? div : null;
            }

            if (row.t === 'button') return buildActionButton(row);

            if (row.t === 'button_bar') {
                const bar = document.createElement('div');
                bar.style.display = 'flex';
                bar.style.gap = '.5rem';
                bar.style.flexWrap = 'wrap';
                bar.style.justifyContent = row.align || 'flex-end';
                (row.buttons || []).forEach((btnCfg) => bar.appendChild(buildActionButton(btnCfg)));
                return bar;
            }

            if (row.t === 'container') {
                const wrap = document.createElement('fieldset');
                wrap.className = 'baseport-group';
                if (row.title) {
                    const leg = document.createElement('legend');
                    leg.innerText = row.title;
                    wrap.appendChild(leg);
                }
                const nodes = (row.rows || []).map((nrow) => renderLayoutRow(nrow, table)).filter(Boolean);
                nodes.forEach((node) => wrap.appendChild(node));
                return preview?.design || nodes.length ? wrap : null;
            }

            if (row.t === 'line_items') return renderLineItems(row, table);
            if (row.t === 'child_table') return renderChildTable(row, table);

            if (row.t !== 'row' && row.t !== 'group') return null;

            const wrap = document.createElement(row.t === 'group' ? 'fieldset' : 'div');
            wrap.className = row.t === 'group' ? 'baseport-group' : 'baseport-row';
            if (row.t === 'group' && row.title) {
                const leg = document.createElement('legend');
                leg.innerText = row.title;
                wrap.appendChild(leg);
            }
            let filled = !!preview?.design;
            (row.cols || []).forEach((col, index) => {
                const colDiv = document.createElement('div');
                colDiv.className = 'baseport-col';
                const total = row.cols.length || 1;
                colDiv.style.flexGrow = col.w || 12 / total;
                (col.items || []).forEach((item) => {
                    if (typeof item !== 'string') return;
                    if (!preview?.design) return renderField(item, table, colDiv);
                    const example = document.createElement('div');
                    example.inert = true;
                    renderField(item, table, example);
                    colDiv.append(preview.design.field(row, item, example));
                });
                if (preview?.design && !col.items?.length) colDiv.append(preview.design.slot(row, index));
                filled ||= colDiv.childNodes.length > 0;
                wrap.appendChild(colDiv);
            });
            return filled ? wrap : null;
        }

        function renderField(name, table, parent) {
            const field = table.fields.find((f) => f.name === name);
            if (!field) return;
            if (field.isHidden || field.dataType === 'derived') return;
            field.options = parseOptions(field);

            if (editing && !Object.hasOwn(readOnlyData, name)) return;
            const current = readOnlyData?.[name];
            let download;
            if (
                editing &&
                field.dataType === 'file' &&
                /^\/api\/forms\/[\w-]+\/attachments\/[\w-]+$/.test(current || '')
            ) {
                download = document.createElement('a');
                download.href = api + current.slice(current.indexOf('/attachments/'));
                download.textContent = 'Download current file';
                download.style.display = 'block';
            }
            if (
                formIsReadOnly ||
                field.isReadOnly ||
                (editing && ['systemid', 'calculated'].includes(field.dataType))
            ) {
                const row = document.createElement('div');
                row.className = 'baseport-readonly';
                const label = document.createElement('span');
                label.className = 'baseport-readonly-label';
                label.innerText = fieldLabel(field);
                const value = document.createElement('span');
                value.className = 'baseport-readonly-value';
                value.dataset.name = field.name;
                const raw = readOnlyData ? readOnlyData[field.name] : field.defaultValue;
                value.innerText = field.dataType === 'boolean' ? displayValue(raw) : cellText(field, raw);
                row.appendChild(label);
                row.appendChild(download || value);
                parent.appendChild(row);
                return;
            }
            const members = ['json', 'array'].includes(field.dataType) && arrayColumns(field);
            if (members && field.dataType === 'array') {
                parent.append(renderLines(fieldLabel(field), members, table, field));
                return;
            }
            if (members) {
                const object = renderObject(field, current, name, parent);
                const hidden = document.createElement('input');
                hidden.type = 'hidden';
                hidden.dataset.name = name;
                hidden.dataset.kind = 'json';
                parent.lastChild.append(hidden);
                objectInputs.set(hidden, { ...object, isRequired: field.isRequired });
                return;
            }
            const input = createFieldInput(field);
            appendInput(field, input, parent, download ? ' (replace file)' : field.isRequired ? ' *' : '', download);
            if (input.type === 'file' && !preview) {
                const remove = document.createElement('button');
                remove.type = 'button';
                remove.className = 'baseport-btn baseport-file-remove';
                remove.textContent = 'Remove file';
                remove.hidden = true;
                remove.addEventListener('click', () => {
                    input.value = '';
                    input.dispatchEvent(new Event('change', { bubbles: true }));
                    input.focus();
                });
                formEl.addEventListener('reset', () => (remove.hidden = true));
                input.addEventListener('change', () => {
                    const file = input.files[0];
                    remove.hidden = !file;
                    input.setCustomValidity(
                        file && field.maxBytes && file.size > field.maxBytes ? 'Choose a smaller file.' : ''
                    );
                });
                parent.appendChild(remove);
            }
        }

        function appendInput(field, input, parent, suffix, download) {
            const label = document.createElement('label');
            label.innerText = fieldLabel(field) + suffix;

            const limits = field.accept?.length
                ? `${field.accept.map((e) => e.slice(1).toUpperCase()).join(', ')}, up to ${Math.floor(field.maxBytes / 1048576)} MB.`
                : '';
            const helpText = [field.helpText, limits].filter(Boolean).join(' ');
            const help = helpText ? document.createElement('small') : null;
            if (help) {
                help.innerText = helpText;
                help.id = 'baseport-help-' + crypto.getRandomValues(new Uint32Array(2)).join('-');
                input.setAttribute('aria-describedby', help.id);
            }

            if (input.dataset && (input.dataset.multiselect || input.dataset.standalone)) {
                input.setAttribute('role', 'group');
                input.setAttribute('aria-label', fieldLabel(field));
                parent.appendChild(label);
                parent.appendChild(input);
            } else {
                label.appendChild(input);
                parent.appendChild(label);
            }
            if (download) parent.appendChild(download);
            if (help) parent.appendChild(help);
        }

        function parseOptions(field) {
            try {
                const o = JSON.parse(field.optionsJson || '[]');
                return Array.isArray(o) ? o : o || {};
            } catch (e) {
                return [];
            }
        }

        function slugSourceField(field) {
            try {
                return JSON.parse(field.optionsJson || '{}').sourceField || '';
            } catch (e) {
                return '';
            }
        }

        function createFieldInput(field, stored = readOnlyData?.[field.name]) {
            const type = field.dataType || 'text';
            let el;

            if (type === 'longtext' || type === 'markdown') {
                el = document.createElement('textarea');
                el.rows = 3;
            } else if (type === 'boolean' || type === 'checkbox') {
                el = document.createElement('input');
                el.type = 'checkbox';
            } else if (type === 'number') {
                el = document.createElement('input');
                el.type = 'number';
                el.step =
                    field.scale === null || field.scale === undefined
                        ? 'any'
                        : (1 / Math.pow(10, field.scale)).toString();
                el.dataset.kind = 'num';
            } else if (type === 'currency' || type === 'price') {
                el = document.createElement('input');
                el.type = 'number';
                el.step = (
                    1 / Math.pow(10, field.scale === null || field.scale === undefined ? 2 : field.scale)
                ).toString();
                el.inputMode = 'decimal';
                el.placeholder = '0.00';
                el.dataset.kind = 'num';
                el.dataset.currency = field.currency || formCurrency;
            } else if (type === 'date') {
                el = document.createElement('input');
                el.type = 'date';
            } else if (type === 'datetime' || type === 'timestamp') {
                el = document.createElement('input');
                el.type = 'datetime-local';
            } else if (type === 'select') {
                el = document.createElement('select');
                const ph = document.createElement('option');
                ph.value = '';
                ph.innerText = '- Select -';
                el.appendChild(ph);
                (Array.isArray(field.options) ? field.options : []).forEach((o) => {
                    const op = document.createElement('option');
                    op.value = o;
                    op.innerText = o;
                    el.appendChild(op);
                });
            } else if (type === 'multiselect') {
                el = document.createElement('div');
                el.className = 'baseport-ms';
                el.dataset.multiselect = field.name;
                (Array.isArray(field.options) ? field.options : []).forEach((o) => {
                    const lab = document.createElement('label');
                    lab.className = 'baseport-ms-opt';
                    const c = document.createElement('input');
                    c.type = 'checkbox';
                    c.value = o;
                    c.dataset.name = field.name;
                    c.checked = stored?.includes?.(o) || false;
                    lab.appendChild(c);
                    lab.appendChild(document.createTextNode(' ' + o));
                    el.appendChild(lab);
                });
                return el;
            } else if (type === 'file' || type === 'media') {
                el = document.createElement('input');
                el.type = 'file';
                el.disabled = !!preview;
                if (field.accept?.length) el.accept = field.accept.join(',');
            } else if (type === 'reference' || type === 'relation') {
                return createReferenceCombobox(field);
            } else if (type === 'calculated' || type === 'formula') {
                el = document.createElement('input');
                el.type = 'text';
                el.readOnly = true;
                el.dataset.expr = field.expression;
                el.dataset.kind = 'calc';
            } else if (type === 'systemid') {
                el = document.createElement('input');
                el.type = 'text';
                el.readOnly = true;
                el.dataset.kind = 'sysid';
                el.value = generateShortId();
            } else if (type === 'email') {
                el = document.createElement('input');
                el.type = 'email';
            } else if (type === 'url') {
                el = document.createElement('input');
                el.type = 'url';
            } else if (type === 'time') {
                el = document.createElement('input');
                el.type = 'time';
            } else if (type === 'password') {
                el = document.createElement('input');
                el.type = 'password';
            } else if (type === 'slug') {
                el = document.createElement('input');
                el.type = 'text';
                el.placeholder = 'auto-generated if left blank';
            } else if (type === 'richtext') {
                el = document.createElement('textarea');
                el.rows = 4;
            } else if (type === 'json') {
                el = document.createElement('textarea');
                el.rows = 4;
                el.placeholder = '{ }';
                el.dataset.kind = 'json';
            } else if (type === 'array') {
                el = document.createElement('textarea');
                el.rows = 3;
                el.placeholder = 'One value per line';
                el.dataset.kind = stored?.some?.((v) => String(v).includes('\n')) ? 'json' : 'list';
            } else {
                el = document.createElement('input');
                el.type = 'text';
            }

            el.dataset.name = field.name;

            if (field.isRequired && type !== 'calculated' && type !== 'systemid') el.required = true;
            if (field.pattern && el.tagName === 'INPUT' && ['text', 'url', 'search', 'email', 'tel'].includes(el.type))
                el.pattern = field.pattern;
            if (field.min !== null && field.min !== undefined) {
                if (el.type === 'number') el.min = field.min;
                else if (TEXT_LENGTH_TYPES.has(type)) el.minLength = field.min;
            }
            if (field.max !== null && field.max !== undefined) {
                if (el.type === 'number') el.max = field.max;
                else if (TEXT_LENGTH_TYPES.has(type)) el.maxLength = field.max;
            }
            if (editing) {
                const value = stored;
                if (el.type === 'checkbox') el.checked = !!value;
                else if (el.type === 'file') el.required = field.isRequired && !value;
                else if (el.dataset.kind === 'list') el.value = value?.join('\n') ?? '';
                else if (el.dataset.kind === 'json' && value != null) el.value = JSON.stringify(value);
                else el.value = value ?? '';
                return el;
            }
            if (field.defaultValue && el.type !== 'file') {
                if (el.type === 'checkbox') el.defaultChecked = field.defaultValue === 'true';
                else if (el.tagName === 'SELECT') {
                    for (const option of el.options) option.defaultSelected = option.value === field.defaultValue;
                } else if (el.dataset.kind === 'list') el.defaultValue = listLines(field.defaultValue);
                else if (!el.value) el.defaultValue = field.defaultValue;
            }

            return el;
        }

        function listLines(json) {
            try {
                return JSON.parse(json).join('\n');
            } catch (e) {
                return json;
            }
        }

        function createReferenceCombobox(field, cell) {
            const wrap = document.createElement('div');
            wrap.className = 'baseport-combobox';
            wrap.dataset.standalone = 'true';

            const search = document.createElement('input');
            search.type = 'text';
            search.placeholder = 'Search…';
            search.autocomplete = 'off';
            search.setAttribute('aria-label', fieldLabel(field));

            const hidden = document.createElement('input');
            hidden.type = 'hidden';
            if (cell) search.dataset.column = field.name;
            else hidden.dataset.name = field.name;

            const chip = document.createElement('div');
            chip.className = 'baseport-combobox-chip';
            chip.hidden = true;
            const chipLabel = document.createElement('span');
            chipLabel.className = 'baseport-combobox-chip-label';
            const chipRemove = document.createElement('button');
            chipRemove.type = 'button';
            chipRemove.className = 'baseport-combobox-chip-remove';
            chipRemove.setAttribute('aria-label', 'Remove');
            chipRemove.innerText = '×';
            chip.append(chipLabel, chipRemove);

            const list = document.createElement('ul');
            list.className = 'baseport-combobox-list';
            list.hidden = true;

            wrap.append(chip, search, hidden, list);

            let debounceTimer = null;
            let controller = null;
            let active = -1;

            function closeList() {
                list.hidden = true;
                list.innerHTML = '';
                active = -1;
            }

            function showChip(label) {
                chipLabel.innerText = label;
                chip.hidden = false;
                search.hidden = true;
                search.value = '';
            }

            function hideChip() {
                chip.hidden = true;
                search.hidden = false;
            }

            clearAnswers.set(hidden, () => {
                clearTimeout(debounceTimer);
                controller?.abort();
                closeList();
                hideChip();
            });

            function selectOption(id, label) {
                hidden.value = id;
                referenceLabels.set(id, label);
                cell?.change(id);
                hidden.dispatchEvent(
                    new Event('input', {
                        bubbles: true
                    })
                );
                showChip(label);
                search.classList.remove('baseport-invalid');
                closeList();
            }

            const stored = cell ? cell.value : readOnlyData?.[field.name];
            if (stored) {
                hidden.value = stored;
                showChip(referenceLabels.get(stored) || stored);
            }
            chipRemove.addEventListener('click', (e) => {
                e.preventDefault();
                hidden.value = '';
                cell?.change('');
                hidden.dispatchEvent(
                    new Event('input', {
                        bubbles: true
                    })
                );
                hideChip();
                search.focus();
            });

            function renderOptions(rows) {
                list.innerHTML = '';
                if (!rows.length) {
                    const li = document.createElement('li');
                    li.className = 'baseport-combobox-empty';
                    li.innerText = 'No matches.';
                    list.appendChild(li);
                } else {
                    rows.forEach((r) => {
                        const li = document.createElement('li');
                        li.innerText = r.label;
                        li.addEventListener('mousedown', (e) => {
                            e.preventDefault();
                            selectOption(r.id, r.label);
                        });
                        list.appendChild(li);
                    });
                }
                active = -1;
                list.hidden = false;
            }

            search.addEventListener('input', () => {
                if (hidden.value) {
                    hidden.value = '';
                    hidden.dispatchEvent(
                        new Event('change', {
                            bubbles: true
                        })
                    );
                }
                if (preview) return renderOptions([{ id: 'sample', label: 'Sample' }]);
                clearTimeout(debounceTimer);
                const query = search.value.trim();
                if (!query) {
                    closeList();
                    return;
                }
                debounceTimer = setTimeout(() => {
                    if (controller) controller.abort();
                    controller = new AbortController();
                    fetch(
                        `${api}/reference/${encodeURIComponent(field.name)}?q=${encodeURIComponent(query)}${cell || rowEditor ? '&component=' + encodeURIComponent((cell || rowEditor).component) : ''}`,
                        {
                            signal: controller.signal
                        }
                    )
                        .then((r) => r.json())
                        .then((data) => renderOptions((data && data.rows) || []))
                        .catch((err) => {
                            if (err.name !== 'AbortError') closeList();
                        });
                }, 250);
            });

            search.addEventListener('keydown', (e) => {
                const items = Array.from(list.children).filter(
                    (li) => !li.classList.contains('baseport-combobox-empty')
                );
                if (e.key === 'ArrowDown' && items.length) {
                    e.preventDefault();
                    active = (active + 1) % items.length;
                } else if (e.key === 'ArrowUp' && items.length) {
                    e.preventDefault();
                    active = (active - 1 + items.length) % items.length;
                } else if (e.key === 'Enter') {
                    if (active >= 0 && items[active]) {
                        e.preventDefault();
                        items[active].dispatchEvent(new Event('mousedown'));
                    }
                    return;
                } else if (e.key === 'Escape') {
                    closeList();
                    return;
                } else {
                    return;
                }
                items.forEach((li, i) => li.classList.toggle('active', i === active));
                if (items[active])
                    items[active].scrollIntoView({
                        block: 'nearest'
                    });
            });

            search.addEventListener('blur', () => setTimeout(closeList, 100));

            return wrap;
        }

        function extractFormData() {
            const groups = {};
            formEl.querySelectorAll('input, select, textarea').forEach((el) => {
                if (!el.dataset.name) return;
                (groups[el.dataset.name] = groups[el.dataset.name] || []).push(el);
            });
            for (const [hidden, object] of objectInputs) {
                const value = object.read();
                object.require(object.isRequired);
                hidden.value = value && JSON.stringify(value);
            }
            return Object.fromEntries(
                Object.entries(groups).map(([name, els]) => [name, readAnswer(els, readOnlyData?.[name])])
            );
        }

        function readAnswer(els, stored) {
            const el = els[0];
            if (els.length > 1 || el.closest('[data-multiselect]'))
                return els.filter((e) => e.type === 'checkbox' && e.checked).map((e) => e.value);
            if (el.type === 'checkbox') return el.checked;
            if (el.type === 'file') return el.files[0] || null;
            const text = el.value;
            if (text === '') return '';
            if (el.dataset.kind === 'num' || el.dataset.kind === 'calc')
                return isNaN(Number(text)) ? text : Number(text);
            if (el.dataset.kind === 'list') {
                const lines = text
                    .split('\n')
                    .map((line) => line.trim())
                    .filter(Boolean);
                // An unchanged number or boolean keeps its type.
                return lines.length ? lines.map((line) => stored?.find?.((v) => String(v) === line) ?? line) : '';
            }
            if (el.dataset.kind === 'json') {
                try {
                    return JSON.parse(text);
                } catch (e) {
                    return text; // not valid json, let the server reject it
                }
            }
            return text;
        }

        // Unset members are omitted. Members that the visitor did not change keep the stored value.
        function renderMembers(owner, stored, path, parent) {
            const parts = arrayColumns(owner)
                .filter((m) => !m.isHidden)
                .map((m) => {
                    const at = path + '.' + m.name;
                    const before = stored?.[m.name];
                    let part;
                    if (m.isReadOnly) part = { read: () => before ?? '', require() {} };
                    else if (m.dataType === 'json' && arrayColumns(m)) part = renderObject(m, before, at, parent);
                    else {
                        const input = createFieldInput(
                            { ...m, isRequired: false, options: parseOptions(m) },
                            before ?? null
                        );
                        const els = input.dataset.multiselect ? [...input.querySelectorAll('input')] : [input];
                        for (const el of els) {
                            delete el.dataset.name;
                            el.dataset.member = at;
                        }
                        appendInput(m, input, parent, m.isRequired ? ' *' : '');
                        part = {
                            read: () => readAnswer(els, before),
                            require: (on) => !input.dataset.multiselect && (input.required = on)
                        };
                    }
                    return {
                        ...part,
                        name: m.name,
                        before,
                        isRequired: !!m.isRequired,
                        initial: JSON.stringify(part.read())
                    };
                });
            let filled;
            return {
                read() {
                    const next = { ...stored };
                    filled = !!stored;
                    for (const part of parts) {
                        const value = part.read();
                        const same = JSON.stringify(value) === part.initial;
                        if (same && part.before !== undefined) continue;
                        if (value === '' || (Array.isArray(value) && !value.length)) {
                            if (part.before == null) delete next[part.name];
                            else next[part.name] = null;
                            continue;
                        }
                        next[part.name] = value;
                        if (!same) filled = true;
                    }
                    return filled ? next : '';
                },
                require(on) {
                    for (const part of parts) part.require(part.isRequired && (on || filled));
                }
            };
        }

        function renderObject(field, stored, path, parent) {
            const box = document.createElement('fieldset');
            box.className = 'baseport-group baseport-object';
            const legend = document.createElement('legend');
            legend.innerText = fieldLabel(field) + (field.isRequired ? ' *' : '');
            box.append(legend);
            if (field.helpText) {
                const help = document.createElement('small');
                help.innerText = field.helpText;
                box.append(help);
            }
            parent.append(box);
            return renderMembers(field, stored, path, box);
        }

        function toFormData(data) {
            const fd = new FormData();
            const compound = new Set(
                (tableSchema.fields || [])
                    .filter((f) => f.dataType === 'json' || f.dataType === 'array')
                    .map((f) => f.name)
            );
            Object.keys(data).forEach((name) => {
                const v = data[name];
                if (v === null || v === undefined || v === '') return;
                if (compound.has(name)) fd.append(name, JSON.stringify(v));
                else if (Array.isArray(v)) v.forEach((item) => fd.append(name, item));
                else if (typeof v === 'boolean') fd.append(name, String(v));
                else fd.append(name, v);
            });
            return fd;
        }

        function sumOverColumn(arr, col) {
            return (Array.isArray(arr) ? arr : []).reduce((total, row) => total + (Number(row && row[col]) || 0), 0);
        }

        function safeEval(expr, data) {
            const sData = new Proxy(data || {}, {
                get: (t, p) => (t[p] === undefined ? '' : t[p])
            });
            try {
                const rewritten = (expr || '').replace(/\bSUM\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*,/g, 'SUM(data.$1,');
                const val = new Function('data', 'SUM', `return ${rewritten}`)(sData, sumOverColumn);
                if (typeof val === 'number' && !Number.isInteger(val)) return Math.round(val * 100) / 100;
                return val;
            } catch (e) {
                return '';
            }
        }

        function fmtCurrency(n, code) {
            const num = Number(n);
            if (isNaN(num)) return '';
            const currency = code || formCurrency || 'EUR';
            try {
                return new Intl.NumberFormat(navigator.language || 'en', {
                    style: 'currency',
                    currency
                }).format(num);
            } catch (e) {
                return currency + ' ' + num.toFixed(2);
            }
        }

        // Remove inactive dependencies before calculating totals, regardless of the visual order.
        function applyVisibility(data, blocks, results) {
            const missing = (name) =>
                data[name] == null ||
                (typeof data[name] === 'string' && !data[name].trim()) ||
                (Array.isArray(data[name]) && !data[name].length);
            const pending = new Set(blocks);
            let changed;
            do {
                changed = false;
                for (const block of pending) {
                    const dependencies = conditionInputs[block.dataset.showIf] || [];
                    if (results.get(block) && !dependencies.some(missing)) continue;
                    pending.delete(block);
                    block.hidden = true;
                    for (const input of block.querySelectorAll('[data-name]')) delete data[input.dataset.name];
                    changed = true;
                }
            } while (changed && pending.size);
            for (const block of pending) block.hidden = false;
            for (const block of blocks) {
                if (block.hidden && !block.dataset.inactive) clearAnswers.get(block)?.();
                if (block.hidden) block.dataset.inactive = 'true';
                else delete block.dataset.inactive;
            }
            formEl.querySelectorAll('[data-show-if] :is(input, select, textarea)').forEach((el) => {
                if (el.closest('[hidden][data-show-if]')) {
                    if (!el.disabled) el.dataset.conditionDisabled = 'true';
                    el.disabled = true;
                    if (el.type === 'checkbox') el.checked = false;
                    else if (el.dataset.kind !== 'json' || el.type !== 'hidden') el.value = '';
                    el.classList.remove('baseport-invalid');
                    el.removeAttribute('aria-invalid');
                    clearAnswers.get(el)?.();
                } else if (el.dataset.conditionDisabled) {
                    delete el.dataset.conditionDisabled;
                    el.disabled = false;
                }
            });
        }

        let previewUpdate,
            revision = 0;
        function triggerReactiveUpdate() {
            if (!formEl || preview?.design) return;
            const data = { ...readOnlyData, ...extractFormData() };
            const blocks = [...formEl.querySelectorAll('[data-show-if]')];
            if (preview) {
                clearTimeout(previewUpdate);
                for (const field of tableSchema.fields)
                    if (['file', 'password'].includes(field.dataType)) delete data[field.name];
                if (navigation) navigation.next.disabled = true;
                const current = ++revision;
                const names = tableSchema.fields.map((f) => f.name);
                previewUpdate = setTimeout(async () => {
                    const results = await Promise.all(
                        blocks.map(async (block) => {
                            const result = await preview.update(formEl, data, block.dataset.showIf, names);
                            return [block, result?.visible];
                        })
                    );
                    if (current !== revision || !formEl.isConnected) return;
                    applyVisibility(data, blocks, new Map(results));
                    for (const el of formEl.querySelectorAll('[data-expr]')) {
                        const result = await preview.update(formEl, data, el.dataset.expr, names);
                        if (current !== revision || !formEl.isConnected) return;
                        if (!result) continue;
                        if (el.tagName === 'INPUT') el.value = result.sampleOutput;
                        else el.textContent = result.sampleOutput;
                    }
                    if (navigation) {
                        navigation.next.disabled = false;
                        navigation.refresh();
                    }
                }, 180);
                return;
            }
            applyVisibility(
                data,
                blocks,
                new Map(blocks.map((block) => [block, safeEval(block.dataset.showIf, data)]))
            );
            formEl.querySelectorAll('input[data-expr], .baseport-subtotal-value[data-expr]').forEach((el) => {
                if (el.dataset.expr === 'GETDATE()') {
                    el.value = new Date().toISOString().split('T')[0];
                    return;
                }
                const val = safeEval(el.dataset.expr, data);
                if (el.classList.contains('baseport-subtotal-value')) {
                    el.innerText =
                        el.dataset.format === 'currency' && typeof val === 'number'
                            ? fmtCurrency(val, el.dataset.currency)
                            : val;
                } else if (el.dataset.kind === 'num') el.value = val === '' ? '' : val;
                else el.value = val;
            });
            navigation?.refresh();
        }

        function clearInvalid() {
            validationMessage?.remove();
            formEl.querySelectorAll('.baseport-invalid').forEach((el) => {
                el.classList.remove('baseport-invalid');
                el.removeAttribute('aria-invalid');
            });
        }

        function markInvalid(names, messages = []) {
            const mark = (el) => {
                el.classList.add('baseport-invalid');
                el.setAttribute('aria-invalid', 'true');
            };
            (names || []).forEach((name) => {
                formEl.querySelectorAll('input, select, textarea').forEach((el) => {
                    if (el.dataset.name !== name) return;
                    if (!objectInputs.has(el)) return mark(el);
                    const members = [...el.parentElement.querySelectorAll('[data-member]')];
                    const wrong = members.filter((m) =>
                        messages.some((text) => text.startsWith(m.dataset.member + ' '))
                    );
                    (wrong.length ? wrong : members.slice(0, 1)).forEach(mark);
                });
            });
        }

        // Server messages start with the field name. Visitors know the field by its label.
        function withLabels(message, fields) {
            const next = (list, text) =>
                list
                    .filter((f) => text.startsWith(f.name + ' ') || text.startsWith(f.name + '.'))
                    .sort((a, b) => b.name.length - a.name.length)[0];
            let field = next(fields, message);
            const labels = [];
            let rest = message;
            while (field) {
                labels.push(fieldLabel(field));
                rest = rest.slice(field.name.length);
                field = rest[0] === '.' && next(arrayColumns(field) || [], rest.slice(1));
                if (field) rest = rest.slice(1);
            }
            return labels.join(': ') + rest;
        }

        function validate(scope = formEl) {
            const errors = [];
            const invalid = [];
            const els = scope.querySelectorAll('input, select, textarea');
            (tableSchema.fields || []).forEach((field) => {
                if (
                    field.dataType === 'calculated' ||
                    field.dataType === 'systemid' ||
                    field.dataType === 'derived' ||
                    field.isHidden
                )
                    return;
                const group = Array.from(els).filter(
                    (el) => el.dataset.name === field.name && !el.closest('[hidden][data-show-if]')
                );
                if (!group.length) return;
                if (field.dataType === 'boolean') {
                    if (field.isRequired && !group.some((el) => el.type === 'checkbox' && el.checked)) {
                        errors.push(fieldLabel(field) + ' is required.');
                        invalid.push(field.name);
                    }
                    return;
                }
                const empty = group.every((el) => (el.type === 'checkbox' ? !el.checked : el.value === ''));
                if (empty) {
                    if (field.dataType === 'file' && readOnlyData?.[field.name]) return;
                    const slugAutoFills = field.dataType === 'slug' && slugSourceField(field);
                    if (field.isRequired && !slugAutoFills) {
                        errors.push(fieldLabel(field) + ' is required.');
                        invalid.push(field.name);
                    }
                    return;
                }
                if (field.dataType === 'json') {
                    try {
                        const parsed = JSON.parse(group[0].value);
                        if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) throw 0;
                    } catch (e) {
                        errors.push(fieldLabel(field) + ' must be a JSON object.');
                        invalid.push(field.name);
                        return;
                    }
                }
                if (field.dataType === 'array' && group[0].dataset.kind !== 'list') {
                    const columns = arrayColumns(field);
                    try {
                        const parsed = JSON.parse(group[0].value);
                        if (
                            !Array.isArray(parsed) ||
                            parsed.some((x) => x === null || Array.isArray(x) || (typeof x === 'object') !== !!columns)
                        )
                            throw 0;
                        if (parsed.length > (field.max ?? 1000)) {
                            errors.push(fieldLabel(field) + ' allows up to ' + (field.max ?? 1000) + ' rows.');
                            invalid.push(field.name);
                        }
                    } catch (e) {
                        errors.push(
                            fieldLabel(field) +
                                (columns
                                    ? ' must be an array of rows.'
                                    : ' must be a JSON array of text, numbers or booleans.')
                        );
                        invalid.push(field.name);
                        return;
                    }
                }
                if (field.pattern) {
                    try {
                        if (!group.every((el) => el.type === 'checkbox' || new RegExp(field.pattern).test(el.value))) {
                            errors.push(fieldLabel(field) + ' does not match the required format.');
                            invalid.push(field.name);
                        }
                    } catch (e) {}
                }
                if (
                    (field.dataType === 'number' || field.dataType === 'currency') &&
                    !group.every((el) => el.value === '' || !isNaN(Number(el.value)))
                ) {
                    errors.push(fieldLabel(field) + ' must be a number.');
                    invalid.push(field.name);
                }
                if (field.dataType === 'select') {
                    const sel = group.find((el) => el.tagName === 'SELECT');
                    if (sel && sel.value && !(field.options || []).includes(sel.value)) {
                        errors.push('Choose a listed option for ' + fieldLabel(field) + '.');
                        invalid.push(field.name);
                    }
                }
                if (field.dataType === 'multiselect') {
                    const chosen = group.filter((el) => el.type === 'checkbox' && el.checked).map((el) => el.value);
                    if (chosen.some((v) => !(field.options || []).includes(v))) {
                        errors.push('Choose a listed option for ' + fieldLabel(field) + '.');
                        invalid.push(field.name);
                    }
                }
            });
            return {
                errors,
                invalid
            };
        }

        function generateShortId(len) {
            len = len || 10;
            const chars = '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_-';
            const arr = new Uint8Array(len);
            if (typeof crypto !== 'undefined' && crypto.getRandomValues) crypto.getRandomValues(arr);
            else for (let i = 0; i < len; i++) arr[i] = Math.floor(Math.random() * 256);
            let out = '';
            for (let i = 0; i < len; i++) out += chars[arr[i] % chars.length];
            return out;
        }
        return rendered;
    } // end mountBaseportForm

    window.Baseport = window.Baseport || {};
    window.Baseport.mountForm = mountBaseportForm;
    window.Baseport.previewForm = (container, schema, update, design, notify) =>
        mountBaseportForm(container, '', '', '', { schema, update, design, notify });

    const script = document.currentScript;
    if (script && new URL(script.src).searchParams.get('id')) {
        const urlParams = new URL(script.src);
        const formId = urlParams.searchParams.get('id');
        const apiBase = urlParams.origin;
        const container = document.createElement('div');
        // Content in the head is never displayed.
        if (script.closest('head'))
            document.addEventListener('DOMContentLoaded', () => document.body.append(container));
        else script.after(container);
        const { app, screen, revision, open, launch, button } = script.dataset;
        mountBaseportForm(
            container,
            formId,
            apiBase,
            script.dataset.record,
            null,
            app
                ? {
                      app,
                      screen,
                      revision,
                      open,
                      button,
                      launch: launch && JSON.parse(launch),
                      synced: 'synced' in script.dataset
                  }
                : null
        );
    }
})();

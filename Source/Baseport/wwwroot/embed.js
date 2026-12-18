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

    function mountBaseportForm(container, formId, apiBase, recordId = '', preview = null) {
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
            .baseport-table th, .baseport-table td { padding: .5rem .75rem; text-align: left; border-bottom: 1px solid var(--baseport-border); vertical-align: top; }
            .baseport-table th { font-weight: 600; color: var(--baseport-muted); font-size: .8125rem; white-space: nowrap; }
            .baseport-table tbody tr:last-child td { border-bottom: none; }
            .baseport-table tbody tr:hover { background: color-mix(in srgb, var(--baseport-border) 35%, transparent); }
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
            .baseport-embed input[type='checkbox'] { width: auto; margin: 0 .375rem 0 0; accent-color: #1a1a1a; }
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
            .baseport-embed button[type='submit'] { background: #1a1a1a; color: #fff; }
            .baseport-embed button[type='submit']:hover { background: #333; }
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
        let tableSchema = null;
        let formIsReadOnly = false;
        let formCurrency = 'EUR';
        let editing = null;
        let readOnlyData = null;

        function recordLink(parent, id) {
            const link = document.createElement('a');
            link.textContent = 'Open record';
            link.href = `${apiBase}/f/${encodeURIComponent(formId)}?record=${encodeURIComponent(id)}`;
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

        const schema = preview
            ? Promise.resolve(preview.schema)
            : fetch(`${apiBase}/api/forms/${formId}/schema`).then((res) =>
                  res.ok ? res.json() : Promise.reject(res.status)
              );
        schema
            .then((data) =>
                (usesPreact(data.form.layoutJson) ? ensurePreactHtm(apiBase) : Promise.resolve()).then(() => data)
            )
            .then(async (data) => {
                tableSchema = data.table;
                formIsReadOnly = !!data.form.isReadOnly;
                formCurrency = data.currency || 'EUR';
                if (data.form.kind === 'list') {
                    renderList(data.form, data.table, container);
                } else {
                    const actions = data.form.actions || ['submit'];
                    if (preview && actions.includes('view') && !actions.includes('submit')) {
                        readOnlyData = sample(data.table.fields);
                        editing = { children: {} };
                        formIsReadOnly = !actions.includes('update');
                        renderForm(data.form, data.table, container);
                    } else if (recordId) {
                        if (!actions.includes('view')) throw 404;
                        const response = await fetch(
                            `${apiBase}/api/forms/${formId}/form/${encodeURIComponent(recordId)}`
                        );
                        if (!response.ok) throw response.status;
                        editing = await response.json();
                        if (editing.publishedRevision !== data.form.publishedRevision) throw 409;
                        editing.tag = response.headers.get('ETag');
                        readOnlyData = editing.parent;
                        formIsReadOnly = !editing.canUpdate || !editing.tag;
                        renderForm(data.form, data.table, container);
                    } else {
                        if (actions.includes('lookup')) renderLookup(data.form, data.table, container);
                        if (actions.includes('submit')) renderForm(data.form, data.table, container);
                        if (!actions.includes('lookup') && !actions.includes('submit'))
                            container.textContent = 'Open a record using its link.';
                    }
                }
                if (!preview) document.getElementById('baseport-ssr')?.remove();
            })
            .catch((status) => {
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
            if (Array.isArray(v)) return v.join(', ');
            if (typeof v === 'object') return JSON.stringify(v);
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
                fetch(`${apiBase}/api/forms/${formId}/form?mode=lookup&q=${encodeURIComponent(term)}`)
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
                        result.appendChild(renderRecordTable(table.fields, body.data));
                        if (body.id && form.actions?.includes('view')) recordLink(result, body.id);
                        if (!body.proxy && body.id) renderChildRows(table, body.id, body.childToken, result);
                    })
                    .catch(() => {
                        btn.removeAttribute('aria-busy');
                        toast('Lookup failed. Please try again.', 'error');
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
            if (f.dataType === 'currency') return fmtCurrency(raw, f.currency);
            if (f.dataType === 'boolean') return raw ? 'Yes' : 'No';
            return displayValue(raw);
        }

        function renderChildRows(table, headerId, childToken, parent) {
            ((table && table.childTables) || []).forEach((child) => {
                if (!child.columns.length) return;
                fetch(
                    `${apiBase}/api/forms/${formId}/child/${encodeURIComponent(child.id)}?refId=${encodeURIComponent(headerId)}`,
                    { headers: { 'X-Form-Parent': childToken } }
                )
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

            let page = 1;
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

            function load() {
                if (preview) {
                    const columns = (cfg.columns || [])
                        .map((name) => table.fields.find((f) => f.name === name))
                        .filter(Boolean);
                    body.replaceChildren(
                        buildListTable({
                            columns: columns.map((f) => ({ ...f, label: fieldLabel(f) })),
                            rows: [{ data: sample(columns) }]
                        })
                    );
                    return;
                }
                const q = search.value.trim();
                if (cfg.requireQuery && !q) {
                    body.innerHTML = '';
                    pager.innerHTML = '';
                    body.appendChild(emptyNote('Enter a value to search.'));
                    return;
                }
                const url =
                    `${apiBase}/api/forms/${formId}/list?page=${page}` + (q ? `&q=${encodeURIComponent(q)}` : '');
                fetch(url)
                    .then((r) => r.json())
                    .then((data) => {
                        body.innerHTML = '';
                        pager.innerHTML = '';
                        if (!data.rows || !data.rows.length) {
                            body.appendChild(emptyNote(q ? 'Nothing matches that search.' : 'Nothing to show yet.'));
                            return;
                        }
                        body.appendChild(buildListTable(data));
                        buildPager(data);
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
                if (actions.length) hr.appendChild(document.createElement('th'));
                thead.appendChild(hr);
                const tbody = document.createElement('tbody');
                data.rows.forEach((row) => {
                    const tr = document.createElement('tr');
                    data.columns.forEach((c) => {
                        const td = document.createElement('td');
                        const raw = row.data ? row.data[c.name] : null;
                        if (c.render) setSafeHtml(td, renderCell(c.render, row.data));
                        else if (c.dataType === 'currency' && raw !== null && raw !== undefined && raw !== '')
                            td.innerText = fmtCurrency(raw, c.currency);
                        else td.innerText = displayValue(raw);
                        tr.appendChild(td);
                    });
                    if (actions.length) {
                        const td = document.createElement('td');
                        actions.forEach((a) => {
                            const b = document.createElement('button');
                            b.type = 'button';
                            b.className = 'baseport-btn';
                            b.innerText = a.label;
                            b.onclick = () => {
                                const url = safeEval(a.hrefExpr, row.data);
                                if (typeof url === 'string' && url && !isUnsafeUrl(url)) window.location.href = url;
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
                status.innerText = `Page ${data.page} of ${data.totalPages} · ${data.total} records`;

                pager.appendChild(status);
                pager.appendChild(prev);
                pager.appendChild(next);
            }

            wrap.appendChild(toolbar);
            wrap.appendChild(body);
            wrap.appendChild(pager);
            parent.appendChild(wrap);

            const qs = (new URLSearchParams(window.location.search).get('q') || '').trim();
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

        function renderForm(formConfig, table, parent) {
            const cfg = parseConfig(formConfig.configJson);
            const both = (formConfig.actions || []).includes('submit') && (formConfig.actions || []).includes('lookup');
            formEl = document.createElement('form');
            formEl.className = 'baseport-section';

            const shownTitle = editing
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

            layout.rows.forEach((row) => {
                const node = renderLayoutRow(row, table);
                if (!node) return;
                if (row.t === 'button' && row.action === 'submit') hasSubmitButton = true;
                if (row.t === 'button_bar' && (row.buttons || []).some((b) => b.action === 'submit'))
                    hasSubmitButton = true;
                formEl.appendChild(node);
            });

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
            if (!hasSubmitButton) {
                const saveBtn = document.createElement('button');
                saveBtn.type = 'submit';
                saveBtn.disabled = !!preview;
                saveBtn.innerText = editing ? 'Save changes' : 'Submit Data';
                formEl.appendChild(saveBtn);
            }

            formEl.addEventListener('input', (e) => {
                if (e.target && e.target.classList) {
                    e.target.classList.remove('baseport-invalid');
                    e.target.removeAttribute('aria-invalid');
                }
                triggerReactiveUpdate();
            });
            triggerReactiveUpdate();

            const original = editing ? extractFormData() : null;
            let pending = false;
            let session;
            let key;
            formEl.onsubmit = async (e) => {
                e.preventDefault();
                if (preview || pending) return;
                const result = validate();
                if (result.errors.length) {
                    markInvalid(result.invalid);
                    toast(result.errors, 'error');
                    return;
                }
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

                    const route = editing
                        ? 'form/' + encodeURIComponent(editing.recordId)
                        : linked
                          ? 'submissions'
                          : 'form';
                    const response = await fetch(`${apiBase}/api/forms/${formId}/${route}`, {
                        method: editing ? 'PATCH' : 'POST',
                        headers,
                        body
                    });
                    const res = await response.json();
                    const ok = response.ok && res.success && (!linked || res.receiptId);
                    if (ok) {
                        key = undefined;
                        if (editing) {
                            container.replaceChildren();
                            mountBaseportForm(container, formId, apiBase, editing.recordId);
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
                        toast('Thanks, your submission was received.', 'success');
                        if (res.recordId && formConfig.actions?.includes('view')) recordLink(formEl, res.recordId);
                        formEl.reset();
                        pendingChildTables.forEach((entry) => entry.reset());
                        triggerReactiveUpdate();
                    } else {
                        const block = pendingChildTables.find((entry) => entry.id === res.componentId);
                        const message = res.errors?.join(' ') || 'Submit failed. Please try again.';
                        if (block) {
                            invalidInput = block.markInvalid(res.rowIndex, res.invalid || []);
                            toast(`${block.name}, row ${res.rowIndex + 1}. ${message}`, 'error');
                        } else {
                            markInvalid(res.invalid || []);
                            toast(message, 'error');
                        }
                    }
                } catch {
                    toast(
                        linked
                            ? 'Submission could not be confirmed. Retry with the same answers.'
                            : 'Submit failed. Check whether it was received before retrying.',
                        'error'
                    );
                } finally {
                    pending = false;
                    controls.forEach((control) => (control.disabled = false));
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
            return 'text'; // also covers 'select': the server accepts any string for a line-item cell of that type
        }

        function renderLineItems(rowCfg, table) {
            const field = table.fields.find((f) => f.name === rowCfg.field);
            const columns = field ? arrayColumns(field) : null;
            if (!field || !columns) return null;

            const html = htm.bind(preact.h);

            const wrap = document.createElement('div');
            const caption = document.createElement('label');
            caption.innerText = field.label || field.name;
            wrap.appendChild(caption);

            const mount = document.createElement('div');
            wrap.appendChild(mount);

            const hidden = document.createElement('input');
            hidden.type = 'hidden';
            hidden.dataset.name = field.name;
            hidden.dataset.kind = 'json';
            wrap.appendChild(hidden);

            if (editing && !Object.hasOwn(readOnlyData, field.name)) return null;
            if (editing && field.isReadOnly) {
                wrap.appendChild(renderRecordTable([field], readOnlyData));
                return wrap;
            }
            let rows = Array.isArray(readOnlyData?.[field.name]) ? structuredClone(readOnlyData[field.name]) : [];

            function sync() {
                hidden.value = JSON.stringify(rows);
                hidden.dispatchEvent(
                    new Event('input', {
                        bubbles: true
                    })
                );
            }

            function setRows(next) {
                rows = next;
                sync();
                paint();
            }

            function cellInput(row, c) {
                const type = lineItemInputType(c.dataType);
                const onInput = (e) => {
                    row[c.name] =
                        type === 'checkbox'
                            ? e.target.checked
                            : type === 'number'
                              ? e.target.value === ''
                                  ? ''
                                  : Number(e.target.value)
                              : e.target.value;
                    sync();
                };
                return type === 'checkbox'
                    ? html`<input type="checkbox" checked=${!!row[c.name]} onInput=${onInput} />`
                    : html`<input type=${type} value=${row[c.name] == null ? '' : row[c.name]} onInput=${onInput} />`;
            }

            function Table() {
                return html`
                <div class="baseport-table-wrap">
                    <table class="baseport-table">
                        <thead>
                            <tr>
                                ${columns.map((c) => html`<th>${c.label || c.name}</th>`)}
                                <th></th>
                            </tr>
                        </thead>
                        <tbody>
                            ${rows.map(
                                (row, i) => html`
                                <tr key=${i}>
                                    ${columns.map((c) => html`<td>${cellInput(row, c)}</td>`)}
                                    <td><button type="button" class="baseport-btn-custom"
                                        onClick=${() => setRows(rows.filter((_, idx) => idx !== i))}>✕</button></td>
                                </tr>
                            `
                            )}
                        </tbody>
                    </table>
                </div>
                <button type="button" class="baseport-btn-custom" onClick=${() => setRows([...rows, {}])}>+ Add row</button>
            `;
            }

            function paint() {
                preact.render(html`<${Table} />`, mount);
            }

            paint();
            sync();
            return wrap;
        }

        function renderChildTable(row, table) {
            const childDef = ((table && table.childTables) || []).find((c) => c.id === row.table);
            if (!childDef || !childDef.columns.length) return null;

            const html = htm.bind(preact.h);

            const wrap = document.createElement('div');
            const caption = document.createElement('label');
            caption.innerText = childDef.name;
            wrap.appendChild(caption);

            const mount = document.createElement('div');
            wrap.appendChild(mount);

            const existing = editing?.children[childDef.componentId] || [];
            let rows = existing.map((line) => ({ ...line.data }));
            const original = new Map(rows.map((row, i) => [row, existing[i]]));
            let changedRows = [];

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

            function cellInput(r, c, index) {
                if (formIsReadOnly || c.isReadOnly || (original.has(r) && !Object.hasOwn(r, c.name)))
                    return displayValue(r[c.name]);
                const label = `${childDef.name}, row ${index + 1}, ${c.label || c.name}`;
                const type = lineItemInputType(c.dataType);
                const onInput = (e) => {
                    r[c.name] =
                        type === 'checkbox'
                            ? e.target.checked
                            : type === 'number'
                              ? e.target.value === ''
                                  ? ''
                                  : Number(e.target.value)
                              : e.target.value;
                };
                return type === 'checkbox'
                    ? html`<input aria-label=${label} type="checkbox" checked=${!!r[c.name]} onInput=${onInput} />`
                    : html`<input aria-label=${label} type=${type} value=${r[c.name] == null ? '' : r[c.name]} onInput=${onInput} />`;
            }

            function setRows(next) {
                rows = next;
                paint();
            }

            function Table() {
                return html`
                <div class="baseport-table-wrap">
                    <table class="baseport-table">
                        <thead>
                            <tr>
                                ${childDef.columns.map((c) => html`<th>${c.label || c.name}</th>`)}
                                <th></th>
                            </tr>
                        </thead>
                        <tbody>
                            ${rows.map(
                                (r, i) => html`
                                <tr key=${i}>
                                    ${childDef.columns.map((c) => html`<td>${cellInput(r, c, i)}</td>`)}
                                    <td><button type="button" class="baseport-btn-custom"
                                        aria-label=${`Remove row ${i + 1}`} onClick=${() => setRows(rows.filter((_, idx) => idx !== i))}>✕</button></td>
                                </tr>
                            `
                            )}
                        </tbody>
                    </table>
                </div>
                <button type="button" class="baseport-btn-custom" onClick=${() => setRows([...rows, {}])}>+ Add row</button>
            `;
            }

            function paint() {
                preact.render(html`<${Table} />`, mount);
            }

            paint();
            pendingChildTables.push({
                id: childDef.componentId,
                name: childDef.name,
                rows: operations,
                markInvalid: (index, invalid) => {
                    if (editing) index = changedRows[index];
                    const inputs = mount.querySelectorAll('tbody tr')[index]?.querySelectorAll('input');
                    let first;
                    inputs?.forEach((input, i) => {
                        if (!invalid.includes(childDef.columns[i].name)) return;
                        input.classList.add('baseport-invalid');
                        input.setAttribute('aria-invalid', 'true');
                        first ??= input;
                    });
                    return first;
                },
                reset: () => setRows([])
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
            const node = renderLayoutRowInner(row, table);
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
                (row.rows || []).forEach((nrow) => {
                    const node = renderLayoutRow(nrow, table);
                    if (node) wrap.appendChild(node);
                });
                return wrap;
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
            (row.cols || []).forEach((col) => {
                const colDiv = document.createElement('div');
                colDiv.className = 'baseport-col';
                const total = row.cols.length || 1;
                colDiv.style.flexGrow = col.w || 12 / total;
                (col.items || []).forEach((item) => {
                    if (typeof item === 'string') renderField(item, table, colDiv);
                });
                wrap.appendChild(colDiv);
            });
            return wrap;
        }

        function renderField(name, table, parent) {
            const field = table.fields.find((f) => f.name === name);
            if (!field) return;
            if (field.isHidden || field.dataType === 'derived') return;
            field.options = parseOptions(field);

            if (editing && !Object.hasOwn(readOnlyData, name)) return;
            const current = readOnlyData?.[name];
            let download;
            if (editing && field.dataType === 'file' && current?.startsWith(`/api/forms/${formId}/attachments/`)) {
                download = document.createElement('a');
                download.href = apiBase + current;
                download.textContent = 'Download current file';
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
                value.innerText =
                    field.dataType === 'currency' && raw !== null && raw !== undefined && raw !== ''
                        ? fmtCurrency(raw, field.currency)
                        : displayValue(raw);
                row.appendChild(label);
                row.appendChild(download || value);
                parent.appendChild(row);
                return;
            }
            const label = document.createElement('label');
            label.innerText = fieldLabel(field) + (download ? ' (replace file)' : field.isRequired ? ' *' : '');
            const input = createFieldInput(field);

            const help = field.helpText ? document.createElement('small') : null;
            if (help) {
                help.innerText = field.helpText;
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

        function createFieldInput(field) {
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
                    c.checked = readOnlyData?.[field.name]?.includes(o) || false;
                    lab.appendChild(c);
                    lab.appendChild(document.createTextNode(' ' + o));
                    el.appendChild(lab);
                });
                return el;
            } else if (type === 'file' || type === 'media') {
                el = document.createElement('input');
                el.type = 'file';
                el.disabled = !!preview;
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
                el.placeholder = '["a", "b"]';
                el.dataset.kind = 'json';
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
                const value = readOnlyData[field.name];
                if (el.type === 'checkbox') el.checked = !!value;
                else if (el.type === 'file') el.required = field.isRequired && !value;
                else if (el.dataset.kind === 'json' && value != null) el.value = JSON.stringify(value);
                else el.value = value ?? '';
                return el;
            }
            if (field.defaultValue && el.type !== 'file') {
                if (el.type === 'checkbox') el.defaultChecked = field.defaultValue === 'true';
                else if (el.tagName === 'SELECT') {
                    for (const option of el.options) option.defaultSelected = option.value === field.defaultValue;
                } else if (!el.value) el.defaultValue = field.defaultValue;
            }

            return el;
        }

        function createReferenceCombobox(field) {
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
            hidden.dataset.name = field.name;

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

            function selectOption(id, label) {
                hidden.value = id;
                hidden.dispatchEvent(
                    new Event('change', {
                        bubbles: true
                    })
                );
                showChip(label);
                search.classList.remove('baseport-invalid');
                closeList();
            }

            if (readOnlyData?.[field.name]) {
                hidden.value = readOnlyData[field.name];
                showChip(hidden.value);
            }
            chipRemove.addEventListener('click', (e) => {
                e.preventDefault();
                hidden.value = '';
                hidden.dispatchEvent(
                    new Event('change', {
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
                        `${apiBase}/api/forms/${formId}/reference/${encodeURIComponent(field.name)}?q=${encodeURIComponent(query)}`,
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
            const data = {};
            Object.keys(groups).forEach((name) => {
                const els = groups[name];
                if (els.length === 1 && !els[0].closest('[data-multiselect]')) {
                    const el = els[0];
                    if (el.type === 'checkbox') data[name] = el.checked;
                    else if (el.type === 'file') data[name] = el.files[0] || null;
                    else if (el.dataset.kind === 'num' || el.dataset.kind === 'calc') {
                        const v = el.value;
                        data[name] = v !== '' && !isNaN(Number(v)) ? Number(v) : v;
                    } else if (el.dataset.kind === 'json') {
                        if (el.value === '') data[name] = '';
                        else {
                            try {
                                data[name] = JSON.parse(el.value);
                            } catch (e) {
                                data[name] = el.value; // not valid json, let the server reject it
                            }
                        }
                    } else data[name] = el.value;
                } else {
                    data[name] = els.filter((el) => el.type === 'checkbox' && el.checked).map((el) => el.value);
                }
            });
            return data;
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

        let previewUpdate;
        function triggerReactiveUpdate() {
            if (!formEl) return;
            const data = { ...readOnlyData, ...extractFormData() };
            if (preview) {
                clearTimeout(previewUpdate);
                for (const field of tableSchema.fields)
                    if (['file', 'password'].includes(field.dataType)) delete data[field.name];
                previewUpdate = setTimeout(() => preview.update(formEl, data), 180);
                return;
            }
            formEl.querySelectorAll('[data-show-if]').forEach((el) => {
                el.hidden = !safeEval(el.dataset.showIf, data);
            });
            formEl.querySelectorAll('[data-show-if] :is(input, select, textarea)').forEach((el) => {
                if (el.closest('[hidden][data-show-if]')) {
                    if (!el.disabled) el.dataset.conditionDisabled = 'true';
                    el.disabled = true;
                } else if (el.dataset.conditionDisabled) {
                    delete el.dataset.conditionDisabled;
                    el.disabled = false;
                }
            });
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
        }

        function markInvalid(names) {
            (names || []).forEach((name) => {
                formEl.querySelectorAll('input, select, textarea').forEach((el) => {
                    if (el.dataset.name === name) el.classList.add('baseport-invalid');
                });
            });
        }

        function validate() {
            const errors = [];
            const invalid = [];
            const els = formEl.querySelectorAll('input, select, textarea');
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
                        errors.push(field.name + ' is required.');
                        invalid.push(field.name);
                    }
                    return;
                }
                const empty = group.every((el) => (el.type === 'checkbox' ? !el.checked : el.value === ''));
                if (empty) {
                    if (field.dataType === 'file' && readOnlyData?.[field.name]) return;
                    const slugAutoFills = field.dataType === 'slug' && slugSourceField(field);
                    if (field.isRequired && !slugAutoFills) {
                        errors.push(field.name + ' is required.');
                        invalid.push(field.name);
                    }
                    return;
                }
                if (field.dataType === 'json') {
                    try {
                        const parsed = JSON.parse(group[0].value);
                        if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) throw 0;
                    } catch (e) {
                        errors.push(field.name + ' must be a JSON object.');
                        invalid.push(field.name);
                        return;
                    }
                }
                if (field.dataType === 'array') {
                    try {
                        const parsed = JSON.parse(group[0].value);
                        if (!Array.isArray(parsed) || parsed.some((x) => x !== null && typeof x === 'object')) throw 0;
                    } catch (e) {
                        errors.push(field.name + ' must be a JSON array of text/number/boolean values.');
                        invalid.push(field.name);
                        return;
                    }
                }
                if (field.pattern) {
                    try {
                        if (!group.every((el) => el.type === 'checkbox' || new RegExp(field.pattern).test(el.value))) {
                            errors.push(field.name + ' does not match the required format.');
                            invalid.push(field.name);
                        }
                    } catch (e) {}
                }
                if (
                    (field.dataType === 'number' || field.dataType === 'currency') &&
                    !group.every((el) => el.value === '' || !isNaN(Number(el.value)))
                ) {
                    errors.push(field.name + ' must be a number.');
                    invalid.push(field.name);
                }
                if (field.dataType === 'select') {
                    const sel = group.find((el) => el.tagName === 'SELECT');
                    if (sel && sel.value && !(field.options || []).includes(sel.value)) {
                        errors.push(field.name + ' has an invalid selection.');
                        invalid.push(field.name);
                    }
                }
                if (field.dataType === 'multiselect') {
                    const chosen = group.filter((el) => el.type === 'checkbox' && el.checked).map((el) => el.value);
                    if (chosen.some((v) => !(field.options || []).includes(v))) {
                        errors.push(field.name + ' has an invalid selection.');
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
    } // end mountBaseportForm

    window.Baseport = window.Baseport || {};
    window.Baseport.mountForm = mountBaseportForm;
    window.Baseport.previewForm = (container, schema, update) =>
        mountBaseportForm(container, '', '', '', { schema, update });

    const script = document.currentScript;
    if (script && new URL(script.src).searchParams.get('id')) {
        const urlParams = new URL(script.src);
        const formId = urlParams.searchParams.get('id');
        const apiBase = urlParams.origin;
        const container = document.createElement('div');
        script.parentNode.insertBefore(container, script.nextSibling);
        mountBaseportForm(container, formId, apiBase, script.dataset.record);
    }
})();

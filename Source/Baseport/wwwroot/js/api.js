/* API explorer: the published OpenAPI document, in the console */

const API_METHODS = ['get', 'post', 'patch', 'put', 'delete'];
const API_METHOD_COLORS = { POST: 'badge-blue', PUT: 'badge-orange', PATCH: 'badge-orange', DELETE: 'badge-red' };
const API_SCHEMES = { ApiToken: 'an API token', UserJwt: 'a signed-in user' };
const API_FORMAT_SAMPLES = {
    'date-time': '2026-01-31T09:00:00Z',
    date: '2026-01-31',
    time: '09:00',
    email: 'name@example.com',
    uri: 'https://example.com',
    'uri-reference': '/api/v1/...'
};
const API_MAX_DEPTH = 5;

let apiSpec = null;
let apiGroups = [];
let apiGroupName = '';

async function loadApi(name) {
    const spec = await ui.send('/api/openapi.json', { failure: 'Could not load the API.' });
    if (!spec || currentSection !== 'api' || parseRoute().id !== name) return;
    apiSpec = spec;
    apiGroups = groupApi(spec);
    if (name && !apiGroups.some((g) => g.name === name)) return navigate('/api', { replace: true });
    apiGroupName = name || '';
    document.getElementById('apiVersion').textContent = `Version ${spec.info.version}`;
    const impersonate = document.getElementById('apiImpersonate');
    impersonate.disabled = !spec.components?.securitySchemes?.UserJwt;
    impersonate.title = impersonate.disabled
        ? 'Turn on public sign-in under Settings > Authentication first.'
        : 'Get a token to call the API as another user.';
    renderApi();
}

async function openImpersonate() {
    const accounts = await ui.send('/api/_admin/accounts', { failure: 'Could not load the accounts.' });
    if (!accounts) return;
    const choices = accounts.filter((a) => a.role !== 'admin' && !a.isDisabled);

    const account = ui.combobox('Account', {
        placeholder: 'Search by name or email',
        help: 'The token has the same access as this account. Admins cannot be impersonated.',
        browseAll: true,
        fetchOptions: (q) =>
            choices
                .filter((a) => `${a.username} ${a.email || ''}`.toLowerCase().includes(q.toLowerCase()))
                .slice(0, 50)
                .map((a) => ({ id: a.id, label: a.username }))
    });

    const actions = ui.el('div', 'form-actions');
    const get = ui.button('Get token', () =>
        ui.busy(get, async () => {
            if (!account.ctrl.value) return ui.toast('Choose an account.', 'error');
            const issued = await ui.send(`/api/_admin/accounts/${account.ctrl.value}/impersonate`, {
                method: 'POST',
                failure: 'Could not get a token.'
            });
            if (issued) showGeneratedToken(issued.authToken, issued.expiresAt);
        })
    );
    actions.append(ui.button('Cancel', ui.closeSheet, { variant: 'btn-outline' }), get);
    ui.sheet('Impersonate', account, actions);
}

function groupApi(spec) {
    const groups = (spec.tags || [])
        .filter((t) => t.kind !== 'nav')
        .map((t) => ({ name: t.name, title: t.summary || t.name, description: t.description || '', operations: [] }));
    for (const [path, item] of Object.entries(spec.paths || {}))
        for (const method of API_METHODS) {
            const group = item[method] && groups.find((g) => g.name === item[method].tags?.[0]);
            if (group) group.operations.push({ ...item[method], method: method.toUpperCase(), path });
        }
    return groups.filter((g) => g.operations.length);
}

function renderApi() {
    const shown = apiGroups.filter((g) => !apiGroupName || g.name === apiGroupName);
    const list = document.getElementById('apiList');
    if (!shown.length) {
        list.replaceChildren(
            ui.el('p', 'muted empty-hint', { textContent: 'Publish a table to see its endpoints here.' })
        );
        return;
    }
    list.replaceChildren(
        ...shown.map((group) => {
            const section = ui.el('section', 'api-group');
            section.append(ui.el('h2', '', { textContent: group.title }));
            if (group.description) section.append(...apiSummary(group.description));
            section.append(...group.operations.map(apiOperation));
            return section;
        })
    );
}

function apiOperation(op) {
    const row = ui.el('details', 'api-op');
    const head = ui.el('summary');
    const method = ui.el('span', 'api-method');
    method.append(ui.el('span', `badge ${API_METHOD_COLORS[op.method] || ''}`, { textContent: op.method }));
    head.append(
        ui.el('span', 'api-caret', { innerHTML: ui.icon('caret-right') }),
        method,
        ui.el('code', 'api-path', { textContent: op.path }),
        ui.el('span', 'muted', { textContent: op.summary || '' })
    );
    row.append(head);
    row.addEventListener('toggle', () => row.childElementCount === 1 && row.append(apiDetails(op)), { once: true });
    return row;
}

function apiDetails(op) {
    const body = ui.el('div', 'api-details');
    const access = (op.security || []).flatMap((s) => Object.keys(s)).map((s) => API_SCHEMES[s] || s);
    if (op.description) body.append(...apiMarkdown('', op.description));
    body.append(
        ui.el('p', 'muted', { textContent: access.length ? `Needs ${access.join(' or ')}.` : 'Open to anyone.' })
    );

    const input = apiContent(op.requestBody);
    const success = Object.entries(op.responses || {}).find(([status]) => status.startsWith('2'));
    const parameters = (op.parameters || []).map((p) => [
        p.name,
        `${apiType(p.schema)}, ${p.in}`,
        p.required,
        p.description
    ]);
    apiTable(body, 'Parameters', ['Name', 'Type', 'Required', 'Description'], parameters);
    apiTable(body, 'Request body', ['Field', 'Type', 'Required', 'Description'], apiFields(input?.schema));
    apiTable(
        body,
        'Response',
        ['Field', 'Type', 'Always set', 'Description'],
        apiFields(apiContent(success?.[1])?.schema)
    );
    apiTable(
        body,
        'Status codes',
        ['Code', 'Meaning'],
        Object.entries(op.responses || {}).map(([status, r]) => [status, r.description])
    );

    const command = apiCurl(op, input);
    body.append(
        ui.el('h3', '', { textContent: 'Example request' }),
        ui.copyable(ui.el('pre', 'code-block', { textContent: command }), command)
    );
    const output = apiContent(success?.[1]);
    if (['object', 'array'].includes(apiResolve(output?.schema).type)) {
        const json = JSON.stringify(apiSample(output.schema, true), null, 2);
        body.append(
            ui.el('h3', '', { textContent: 'Example response' }),
            ui.copyable(ui.el('pre', 'code-block', { textContent: json }), json)
        );
    }
    return body;
}

function apiSummary(text) {
    const [first, ...rest] = apiMarkdown('muted', text);
    if (!rest.length) return [first];
    const more = ui.el('details', 'api-more');
    more.append(ui.el('summary', '', { textContent: 'Read more' }), ...rest);
    return [first, more];
}

// shortcut: headings, paragraphs, lists, bold and inline code; use a parser when authors need more
function apiMarkdown(className, text) {
    return text
        .replace(/\r/g, '')
        .replace(/^#{1,6} .*$/gm, '\n$&\n')
        .split(/\n\s*\n/)
        .map((block) => block.trim())
        .filter(Boolean)
        .map((block) => {
            if (/^#{1,6} /.test(block)) return apiText('', block.replace(/^#+ /, ''), 'h3');
            if (!/^[-*] /.test(block)) return apiText(className, block);
            const list = ui.el('ul', className);
            list.append(...block.split(/\n(?=[-*] )/).map((item) => apiText('', item.slice(2), 'li')));
            return list;
        });
}

function apiText(className, text, tag = 'p') {
    const node = ui.el(tag, className);
    for (const part of text.split(/(`[^`]+`|\*\*[^*]+\*\*)/)) {
        if (/^`.+`$/s.test(part)) node.append(ui.el('code', '', { textContent: part.slice(1, -1) }));
        else if (/^\*\*.+\*\*$/s.test(part)) node.append(ui.el('strong', '', { textContent: part.slice(2, -2) }));
        else node.append(part);
    }
    return node;
}

function apiTable(parent, title, columns, rows) {
    if (!rows.length) return;
    const table = ui.el('table', 'table');
    const head = table.createTHead().insertRow();
    columns.forEach((c) => head.append(ui.el('th', '', { textContent: c })));
    const tbody = table.createTBody();
    for (const cells of rows) {
        const tr = tbody.insertRow();
        cells.forEach((value, i) => {
            const text = value === true ? 'Yes' : value || '';
            tr.insertCell().append(i ? apiText('', text, 'span') : ui.el('code', '', { textContent: text }));
        });
    }
    const wrap = ui.el('div', 'table-wrap');
    wrap.append(table);
    parent.append(ui.el('h3', '', { textContent: title }), wrap);
}

function apiContent(part) {
    const [type, media] = Object.entries(part?.content || {})[0] || [];
    return media && { type, schema: media.schema };
}

function apiResolve(schema) {
    return schema?.$ref ? apiSpec.components.schemas[schema.$ref.split('/').pop()] || {} : schema || {};
}

function apiType(schema) {
    const s = apiResolve(schema);
    if (s.enum) return s.enum.filter((v) => v !== null).join(' | ');
    const type = [s.type || 'any']
        .flat()
        .filter((t) => t !== 'null')
        .join(' | ');
    if (type === 'array') return `${apiType(s.items)}[]`;
    return s.format ? `${type} (${s.format})` : type;
}

function apiFields(schema, prefix = '', depth = 0) {
    const s = apiResolve(schema);
    if (s.type === 'array') return apiFields(s.items, `${prefix}[]`, depth);
    if (depth >= API_MAX_DEPTH) return [];
    return Object.entries(s.properties || {}).flatMap(([key, value]) => {
        const name = prefix ? `${prefix}.${key}` : key;
        const field = apiResolve(value);
        return [
            [name, apiType(value), (s.required || []).includes(key), value.description || field.description],
            ...apiFields(value, name, depth + 1)
        ];
    });
}

function apiSample(schema, response = false, depth = 0) {
    const s = apiResolve(schema);
    if (s.example !== undefined) return s.example;
    if (s.default !== undefined) return s.default;
    if (s.enum) return s.enum[0];
    const type = [s.type].flat()[0];
    if (type === 'array') return depth < API_MAX_DEPTH ? [apiSample(s.items, response, depth + 1)] : [];
    if (type === 'object')
        return Object.fromEntries(
            Object.entries(depth < API_MAX_DEPTH ? s.properties || {} : {})
                .filter(([key, value]) => {
                    const field = apiResolve(value);
                    if (!response) return !field.readOnly;
                    const onRequest = field.additionalProperties?.type && !field.properties && !s.required?.includes(key);
                    return !field.writeOnly && !onRequest;
                })
                .map(([key, value]) => [key, apiSample(value, response, depth + 1)])
        );
    return { boolean: true, integer: 1, number: 1 }[type] ?? API_FORMAT_SAMPLES[s.format] ?? s.format ?? 'text';
}

function apiCurl(op, input) {
    const quote = (text) => `'${text.replaceAll("'", "'\\''")}'`;
    const base = new URL(apiSpec.servers?.[0]?.url || '/', location.origin).href.replace(/\/$/, '');
    const parts = [`curl -X ${op.method} ${quote(base + op.path)}`];
    if (op.security?.length) parts.push(`-H 'Authorization: Bearer YOUR_TOKEN'`);
    if (input?.type === 'multipart/form-data') parts.push(`-F 'file=@photo.jpg'`);
    else if (input)
        parts.push(`-H 'Content-Type: ${input.type}'`, `-d ${quote(JSON.stringify(apiSample(input.schema), null, 2))}`);
    return parts.join(' \\\n  ');
}

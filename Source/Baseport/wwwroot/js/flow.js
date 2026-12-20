// The step canvas and the panel of the action editor. The definition has the shape that the server stores.

const FLOW_TRIGGERS = [
    ['onCreate', 'A record is created'],
    ['onUpdate', 'A record is updated'],
    ['onDelete', 'A record is deleted'],
    ['schedule', 'On a schedule'],
    ['button', 'Someone presses a button in an app'],
    ['webhook', 'Another system sends a webhook']
];

const FLOW_STEPS = {
    branch: ['Branch', 'tree-structure'],
    filter: ['Continue only if', 'check-circle'],
    query: ['Find records', 'magnifying-glass'],
    create: ['Create a record', 'plus'],
    update: ['Update a record', 'pencil-simple'],
    http: ['Send a request', 'globe'],
    forEach: ['Repeat for each', 'list-bullets'],
    review: ['Ask for a decision', 'user'],
    wait: ['Wait', 'clock'],
    compute: ['Calculate a value', 'function']
};

const FLOW_TYPES = [
    ['text', 'Text'],
    ['number', 'Number'],
    ['boolean', 'Yes or no'],
    ['date', 'Date']
];

const FLOW_COMPARE = [
    ['===', 'is'],
    ['!==', 'is not'],
    ['>', 'is more than'],
    ['>=', 'is at least'],
    ['<', 'is less than'],
    ['<=', 'is at most']
];

function flowTrigger(type) {
    if (type === 'schedule')
        return { type, cron: '0 6 * * *', zone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC' };
    return type === 'webhook' ? { type, fields: [{ name: 'reference', type: 'text' }] } : { type };
}

function flowStepList(steps) {
    return (steps || []).flatMap((s) => [
        s,
        ...(s.branches || []).flatMap((b) => flowStepList(b.steps)),
        ...flowStepList(s.otherwise),
        ...flowStepList(s.steps)
    ]);
}

function flowStepName(step) {
    return step.name || FLOW_STEPS[step.type]?.[0] || step.type;
}

function flowTable(id) {
    return currentTables.find((t) => t.id === id);
}

function flowFields(table) {
    return (table?.fields || []).filter((f) => f.dataType !== 'password');
}

function flowSettable(table) {
    return flowFields(table).filter((f) => !['calculated', 'derived', 'systemid'].includes(f.dataType));
}

/* available values */

function flowRef(path) {
    const part = (name) => (/^[A-Za-z_$][\w$]*$/.test(name) ? `.${name}` : `[${JSON.stringify(name)}]`);
    return path[0] + path.slice(1).map(part).join('');
}

// Values a step can use: from the trigger and from steps that always ran before it. Returns null when the step is gone.
function flowScope(doc, table, stepId) {
    const start = [];
    const { type } = doc.trigger;
    if (type.startsWith('on') || type === 'button')
        for (const f of flowFields(table)) start.push([flowRef(['data', f.name]), f.label || f.name, 'Record']);
    const events = {
        schedule: [
            ['date', 'Date'],
            ['occurrence', 'Date and time']
        ],
        webhook: [['id', 'Event ID'], ...(doc.trigger.fields || []).map((f) => [f.name, f.name])],
        button: [
            ['recordId', 'Record ID'],
            ['user', 'User']
        ]
    }[type] || [['recordId', 'Record ID']];
    for (const [name, label] of events) start.push([flowRef(['event', name]), label, 'Trigger']);

    const outputs = (step) => {
        const named = (list) =>
            list.map(([name, label]) => [flowRef(['steps', step.id, name]), label, flowStepName(step)]);
        if (step.type === 'query')
            return [
                ...named([['count', 'Number found']]),
                [flowRef(['steps', step.id, 'first', 'id']), 'First: record ID', flowStepName(step)],
                ...flowFields(flowTable(step.table)).map((f) => [
                    flowRef(['steps', step.id, 'first', f.name]),
                    `First: ${f.label || f.name}`,
                    flowStepName(step)
                ])
            ];
        return named(
            {
                compute: [['value', 'Value']],
                create: [['id', 'New record ID']],
                update: [
                    ['id', 'Record ID'],
                    ['changed', 'Something changed']
                ],
                review: [
                    ['outcome', 'Decision'],
                    ['reason', 'Reason'],
                    ['reviewer', 'Reviewer']
                ],
                forEach: [['count', 'Number processed']],
                http: [
                    ['status', 'Status code'],
                    ...(step.items != null
                        ? [['count', 'Number received']]
                        : (step.fields || []).map((f) => [f.name, f.name]))
                ]
            }[step.type] || []
        );
    };
    const walk = (steps, known) => {
        for (const step of steps || []) {
            if (step.id === stepId) return known;
            for (const path of [...(step.branches || []).map((b) => b.steps), step.otherwise]) {
                const found = walk(path, [...known]);
                if (found) return found;
            }
            const found = walk(step.steps, [
                ...known,
                ...flowItems(doc, step).map((n) => [flowRef(['item', n]), n, 'Item'])
            ]);
            if (found) return found;
            known.push(...outputs(step));
        }
        return null;
    };
    return walk(doc.steps, start);
}

function flowItems(doc, step) {
    const source = step.type === 'forEach' && flowStepList(doc.steps).find((s) => s.id === step.source);
    if (!source) return [];
    if (source.type === 'http') return (source.fields || []).map((f) => f.name);
    return ['id', ...flowFields(flowTable(source.table)).map((f) => f.name)];
}

// Steps that return a list and run before this one.
function flowLists(doc, stepId) {
    const before = [];
    const walk = (steps, known) => {
        for (const step of steps || []) {
            if (step.id === stepId) return before.push(...known);
            for (const path of [...(step.branches || []).map((b) => b.steps), step.otherwise, step.steps])
                walk(path, [...known]);
            if (step.type === 'query' || (step.type === 'http' && step.items != null)) known.push(step);
        }
    };
    walk(doc.steps, []);
    return before;
}

/* expressions */

function quoteText(text) {
    return `'${String(text).replace(/\\/g, '\\\\').replace(/'/g, "\\'")}'`;
}

// The text of a quoted literal, or null for anything else.
function readText(expression) {
    const match = /^'((?:[^'\\]|\\.)*)'$/s.exec(expression || '') || /^"((?:[^"\\]|\\.)*)"$/s.exec(expression || '');
    return match ? match[1].replace(/\\(.)/gs, '$1') : null;
}

function flowLabel(expression, scope) {
    const known = (scope || []).find(([ref]) => ref === expression);
    if (known) return known[2] === 'Record' ? known[1] : `${known[2]}: ${known[1]}`;
    const text = readText(expression);
    return text === null ? expression || '...' : text === '' ? 'empty' : text;
}

function flowCondition(expression) {
    const value = String.raw`(?:data|event|item|steps)(?:\.[\w$]+|\["[^"]*"\])+`;
    const match = new RegExp(
        String.raw`^(${value}) (===|!==|>=|<=|>|<) (${value}|-?\d+(?:\.\d+)?|'(?:[^'\\]|\\.)*')$`,
        's'
    ).exec(expression || '');
    return match && match.slice(1);
}

function flowConditionLabel(expression, scope) {
    const parts = flowCondition(expression);
    if (!parts) return expression || 'no condition yet';
    return `${flowLabel(parts[0], scope)} ${FLOW_COMPARE.find(([op]) => op === parts[1])[1]} ${flowLabel(parts[2], scope)}`;
}

/* canvas */

function flowChanged(redraw = true) {
    renderActionState();
    actionSession.traces = null;
    if (redraw) return renderFlow();
    clearTimeout(actionSession.timer);
    const session = actionSession;
    session.timer = setTimeout(() => session === actionSession && renderFlowCanvas(), 200);
}

function selectFlowStep(id) {
    actionSession.step = id;
    renderFlow();
    document.getElementById('actionPanel').scrollIntoView({ block: 'nearest' });
}

function renderFlow() {
    renderFlowCanvas();
    const panel = document.getElementById('actionPanel');
    const { doc, step } = actionSession;
    const found = flowStepList(doc.steps).find((s) => s.id === step);
    panel.replaceChildren(...(step === 'test' ? flowTestPanel() : found ? flowStepPanel(found) : flowTriggerPanel()));
}

function renderFlowCanvas() {
    const { doc, editor } = actionSession;
    const table = flowTable(editor.tableId);
    const canvas = document.getElementById('actionSteps');
    const focused = canvas.contains(document.activeElement) && document.activeElement.dataset.step;
    canvas.replaceChildren(
        flowCard('trigger', 'lightning', 'Trigger', flowTriggerLabel(doc.trigger, table)),
        ...flowPath(doc.steps, 0)
    );
    if (focused) canvas.querySelector(`[data-step="${focused}"]`)?.focus();
}

function flowPath(steps, depth) {
    const nodes = steps.map((step) => {
        const node = ui.el('div', 'flow-step');
        node.append(flowCard(step.id, FLOW_STEPS[step.type]?.[1], flowStepName(step), flowSummary(step), steps));
        const paths = ui.el('div', 'flow-paths');
        const add = (label, list) => {
            const path = ui.el('div', 'flow-path');
            path.append(ui.el('p', 'flow-path-label', { textContent: label }), ...flowPath(list, depth + 1));
            paths.append(path);
        };
        const scope = flowScope(actionSession.doc, flowTable(actionSession.editor.tableId), step.id);
        if (step.type === 'branch') {
            for (const [i, b] of step.branches.entries())
                add(b.name || `${i ? 'Else if' : 'If'} ${flowConditionLabel(b.when, scope)}`, b.steps);
            add('Otherwise', step.otherwise);
        } else if (step.type === 'forEach') add('For each item', step.steps);
        if (paths.children.length) node.append(paths);
        return node;
    });
    const button = ui.button('Add step', (event) => ui.menu(event, flowChoices(steps, depth)), {
        variant: 'btn-ghost',
        size: 'btn-sm'
    });
    button.insertAdjacentHTML('afterbegin', ui.icon('plus'));
    button.setAttribute('aria-haspopup', 'menu');
    nodes.push(button);
    return nodes;
}

function flowCard(id, icon, title, summary, siblings) {
    const { step, editor, traces } = actionSession;
    const card = ui.el('button', 'flow-card', { type: 'button' });
    card.dataset.step = id;
    card.setAttribute('aria-pressed', String(step === id));
    card.onclick = () => selectFlowStep(id);
    const text = ui.el('span', 'flow-card-text');
    text.append(ui.el('strong', '', { textContent: title }), ui.el('span', 'muted', { textContent: summary }));
    const issue = !actionChanged() && editor.issues.find((i) => i.stepId === id);
    if (issue) text.append(ui.el('span', 'status-bad', { textContent: issue.message }));
    const results = (traces || []).filter((t) => t.stepId === id);
    if (results.length) {
        const failed = results.filter((t) => t.result === 'failed').length;
        const times = results.length > 1 ? `, ${results.length} times` : '';
        text.append(
            ui.el('span', failed ? 'status-bad' : 'status-ok', {
                textContent: failed ? `Test failed: ${results.find((t) => t.error).error}` : `Test passed${times}`
            })
        );
    }
    card.innerHTML = ui.icon(icon || 'warning-circle');
    card.append(text);
    if (siblings)
        card.oncontextmenu = (event) => {
            event.preventDefault();
            ui.menu(event, flowStepActions(siblings.find((s) => s.id === id)));
        };
    return card;
}

function flowChoices(steps, depth) {
    const inLoop = flowInside(steps);
    return Object.entries(FLOW_STEPS)
        .filter(([type]) => depth < 4 && !(inLoop && (type === 'forEach' || type === 'review')))
        .filter(([type]) => type !== 'review' || hasFlowRecord())
        .map(([type, [label]]) => [label, () => addFlowStep(steps, type)]);
}

function flowInside(steps) {
    return flowStepList(actionSession.doc.steps).some(
        (s) =>
            s.type === 'forEach' &&
            (s.steps === steps ||
                flowStepList(s.steps).some((x) => x.otherwise === steps || x.branches?.some((b) => b.steps === steps)))
    );
}

function hasFlowRecord() {
    return ['onCreate', 'onUpdate', 'button'].includes(actionSession.doc.trigger.type);
}

function newFlowId() {
    const ids = new Set(
        flowStepList(actionSession.doc.steps).flatMap((s) => [s.id, ...(s.branches || []).map((b) => b.id)])
    );
    let n = ids.size + 1;
    while (ids.has(`step${n}`)) n++;
    return `step${n}`;
}

function addFlowStep(steps, type) {
    const { doc, editor } = actionSession;
    const id = newFlowId();
    const own = flowTable(editor.tableId);
    const hasRecord = hasFlowRecord();
    const branch = `${id}a`;
    const step = {
        id,
        type,
        ...{
            branch: () => ({ branches: [{ id: branch, name: '', when: '', steps: [] }], otherwise: [] }),
            filter: () => ({ when: '' }),
            query: () => ({ table: own.id, filters: [], limit: 100 }),
            create: () => ({ table: own.id, set: {} }),
            update: () => (hasRecord ? { set: {} } : { table: own.id, filters: [], set: {}, skipMissing: false }),
            http: () => ({ method: 'POST', url: '', body: {}, supportsIdempotency: false }),
            forEach: () => ({ max: 500, continueOnError: true, steps: [] }),
            review: () => ({
                assignee: '',
                show: flowFields(own)
                    .filter((f) => !f.isHidden)
                    .map((f) => f.name),
                due: 1440,
                expire: 4320
            }),
            wait: () => ({ minutes: 60 }),
            compute: () => ({ expr: '' })
        }[type]()
    };
    steps.push(step);
    if (type === 'forEach') step.source = flowLists(doc, id).at(-1)?.id || '';
    // A decision is useless without a path that uses it.
    if (type === 'review') {
        const when = `steps.${id}.outcome === 'approved'`;
        steps.splice(steps.indexOf(step) + 1, 0, {
            id: `${id}b`,
            type: 'branch',
            branches: [{ id: branch, name: 'Approved', when, steps: [] }],
            otherwise: []
        });
    }
    actionSession.traces = null;
    renderActionState();
    selectFlowStep(id);
    document.querySelector('#actionPanel :is(input, select)')?.focus();
}

function flowSiblings(step, steps = actionSession.doc.steps) {
    if (steps.includes(step)) return steps;
    for (const s of steps)
        for (const path of [...(s.branches || []).map((b) => b.steps), s.otherwise, s.steps]) {
            const found = path && flowSiblings(step, path);
            if (found) return found;
        }
    return null;
}

function flowStepActions(step) {
    const steps = flowSiblings(step);
    const at = steps.indexOf(step);
    const move = (to) => () => {
        steps.splice(at, 1);
        steps.splice(to, 0, step);
        flowChanged();
    };
    return [
        ['Move up', at > 0 && move(at - 1)],
        ['Move down', at < steps.length - 1 && move(at + 1)],
        [
            'Delete',
            () => {
                steps.splice(at, 1);
                actionSession.step = 'trigger';
                flowChanged();
            }
        ]
    ];
}

function flowOutcome(status) {
    return (
        {
            pending: 'Waiting for a decision',
            approved: 'Approved',
            rejected: 'Rejected',
            returned: 'Returned',
            expired: 'Expired',
            superseded: 'Changed',
            reassigned: 'Reassigned'
        }[status] || status
    );
}

/* summaries */

function flowTriggerLabel(trigger, table) {
    const name = table?.name || 'a deleted table';
    if (trigger.type === 'schedule') return `${flowRepeat(trigger.cron)}, ${trigger.zone}`;
    if (trigger.type === 'webhook') return 'Another system sends a webhook';
    if (trigger.type === 'button') return `A button on a row of ${name}`;
    return `${FLOW_TRIGGERS.find(([t]) => t === trigger.type)?.[1] || trigger.type} in ${name}`;
}

function flowRepeat(cron) {
    const daily = /^(\d{1,2}) (\d{1,2}) \* \* (\*|1-5)$/.exec(cron || '');
    if (daily)
        return `Every ${daily[3] === '*' ? 'day' : 'weekday'} at ${daily[2].padStart(2, '0')}:${daily[1].padStart(2, '0')}`;
    return cron === '0 * * * *' ? 'Every hour' : `Schedule ${cron}`;
}

function flowSummary(step) {
    const scope = flowScope(actionSession.doc, flowTable(actionSession.editor.tableId), step.id);
    const table = flowTable(step.table)?.name || 'a deleted table';
    const fields = Object.keys(step.set || {});
    const sets = fields.length ? `Sets ${fields.join(', ')}` : 'No fields yet';
    switch (step.type) {
        case 'branch':
            return 'Takes the first path that matches';
        case 'filter':
            return flowConditionLabel(step.when, scope);
        case 'query':
            return `Up to ${step.limit} from ${table}`;
        case 'create':
            return `In ${table}. ${sets}`;
        case 'update':
            return `${step.table ? `In ${table}` : 'The record from the trigger'}. ${sets}`;
        case 'http': {
            const connection = actionSession.connections.find((c) => c.id === step.connection);
            return `${step.method} ${connection ? `${connection.name}: ` : ''}${step.url || 'no address yet'}`;
        }
        case 'forEach':
            return `Up to ${step.max} items`;
        case 'review': {
            const account = actionSession.accounts.find((a) => a.id === step.assignee);
            return `${account?.username || 'No reviewer yet'}, expires after ${flowDuration(step.expire)}`;
        }
        case 'wait':
            return flowDuration(step.minutes);
        default:
            return flowLabel(step.expr, scope);
    }
}

function flowDuration(minutes) {
    const [value, unit] =
        minutes % 1440 === 0
            ? [minutes / 1440, 'day']
            : minutes % 60 === 0
              ? [minutes / 60, 'hour']
              : [minutes, 'minute'];
    return `${value} ${unit}${value === 1 ? '' : 's'}`;
}

/* panel */

function flowHeading(text) {
    return ui.el('h2', '', { textContent: text });
}

function flowInput(label, object, key, options = {}) {
    const field = ui.field(label, { value: object[key], ...options });
    field.ctrl.addEventListener('input', () => {
        const value = options.type === 'checkbox' ? field.ctrl.checked : field.ctrl.value;
        object[key] = options.type === 'number' ? Number(value) : value;
        flowChanged(options.type === 'select' || options.type === 'checkbox');
    });
    return field;
}

function flowTriggerPanel() {
    const { doc, editor } = actionSession;
    const { trigger } = doc;
    const name = ui.field('Name', { value: actionSession.name });
    name.ctrl.oninput = () => {
        actionSession.name = name.ctrl.value;
        renderActionState();
    };
    const type = ui.field('Starts when', { type: 'select', value: trigger.type, options: FLOW_TRIGGERS });
    type.ctrl.onchange = () => {
        doc.trigger = flowTrigger(type.ctrl.value);
        flowChanged();
    };
    const table = ui.field('Table', { value: flowTable(editor.tableId)?.name || '' });
    table.ctrl.disabled = true;
    const parts = [flowHeading('Trigger'), name, type, table];
    if (trigger.type === 'schedule') parts.push(...flowSchedulePanel(trigger));
    if (trigger.type === 'webhook') parts.push(...flowWebhookPanel(trigger));
    if (trigger.type === 'button')
        parts.push(
            ui.el('p', 'muted', {
                textContent:
                    'After publishing, open an app, add a button and let it run this action for the rows of a list.'
            })
        );
    return parts;
}

function flowSchedulePanel(trigger) {
    const match = /^(\d{1,2}) (\d{1,2}) \* \* (\*|1-5)$/.exec(trigger.cron);
    const kind = match ? (match[3] === '*' ? 'day' : 'weekday') : trigger.cron === '0 * * * *' ? 'hour' : 'custom';
    const repeat = ui.field('Repeats', {
        type: 'select',
        value: kind,
        options: [
            ['day', 'Every day'],
            ['weekday', 'Every weekday'],
            ['hour', 'Every hour'],
            ['custom', 'Custom']
        ]
    });
    repeat.ctrl.onchange = () => {
        const time = match ? `${match[1]} ${match[2]}` : '0 6';
        trigger.cron = { day: `${time} * * *`, weekday: `${time} * * 1-5`, hour: '0 * * * *', custom: '*/30 * * * *' }[
            repeat.ctrl.value
        ];
        flowChanged();
    };
    const parts = [repeat];
    if (match) {
        const time = ui.field('Time', {
            type: 'time',
            value: `${match[2].padStart(2, '0')}:${match[1].padStart(2, '0')}`
        });
        time.ctrl.onchange = () => {
            const [hour, minute] = time.ctrl.value.split(':').map(Number);
            if (Number.isNaN(hour)) return;
            trigger.cron = `${minute} ${hour} * * ${match[3]}`;
            flowChanged();
        };
        parts.push(time);
    } else if (kind === 'custom')
        parts.push(
            flowInput('Cron expression', trigger, 'cron', { mono: true, help: 'Minute, hour, day, month, weekday.' })
        );
    const zone = ui.field('Time zone', { type: 'select' });
    ui.fillOptions(zone.ctrl, ui.timeZoneOptions(), trigger.zone);
    zone.ctrl.onchange = () => {
        trigger.zone = zone.ctrl.value;
        flowChanged();
    };
    return [...parts, zone];
}

function flowWebhookPanel(trigger) {
    const { id, editor } = actionSession;
    trigger.fields ||= [];
    const url = `${location.origin}/api/hooks/${id}`;
    const address = ui.el('div', 'field');
    address.append(
        ui.el('span', 'field-label-text', { textContent: 'Address' }),
        ui.copyable(ui.el('pre', 'mono', { textContent: url }), url)
    );
    const key = ui.button(editor.hasKey ? 'Replace key' : 'Create key', createHookKey, {
        variant: 'btn-outline',
        size: 'btn-sm'
    });
    return [
        address,
        ui.el('p', 'muted', {
            textContent: 'Send a POST request with the key as a bearer token and a unique event ID in X-Event-Id.'
        }),
        flowRow(key),
        flowFieldList('Fields to read', trigger.fields)
    ];
}

async function createHookKey() {
    const session = actionSession;
    if (session.editor.hasKey) {
        const replace = await ui.confirm({
            title: 'Replace key?',
            message: 'The current key stops working immediately.',
            confirmLabel: 'Replace',
            danger: true
        });
        if (!replace || session !== actionSession) return;
    }
    const made = await ui.send(`/api/_admin/actions/${session.id}/key`, {
        method: 'POST',
        failure: 'Could not create a key.'
    });
    if (!made || session !== actionSession) return;
    Object.assign(session.editor, { hasKey: true, updatedAt: made.updatedAt });
    session.editor.issues = session.editor.issues.filter((i) => i.message !== 'Create the webhook key.');
    renderAction();
    const body = ui.el('div');
    body.append(
        ui.el('p', 'muted', { textContent: 'Copy the key now. It is not shown again.' }),
        ui.copyable(ui.el('pre', 'mono', { textContent: made.key }), made.key)
    );
    ui.sheet('Webhook key', body, ui.button('Done', ui.closeSheet), { trackChanges: false });
}

function flowRow(...items) {
    const row = ui.el('div', 'row');
    row.append(...items);
    return row;
}

function flowStepPanel(step) {
    const { doc, editor, traces } = actionSession;
    const own = flowTable(editor.tableId);
    const scope = flowScope(doc, own, step.id) || [];
    const name = flowInput('Name', step, 'name', { placeholder: FLOW_STEPS[step.type]?.[0] });
    const parts = [flowHeading(FLOW_STEPS[step.type]?.[0] || step.type), name];
    const tables = currentTables.filter((t) => !t.isProxy).map((t) => [t.id, t.name]);
    const pickTable = (first = []) => {
        const field = ui.field('Table', { type: 'select', value: step.table || '', options: [...first, ...tables] });
        field.ctrl.onchange = () => {
            if (field.ctrl.value) Object.assign(step, { table: field.ctrl.value, filters: [] });
            else {
                delete step.table;
                delete step.filters;
                delete step.skipMissing;
            }
            if (step.set) step.set = {};
            flowChanged();
        };
        return field;
    };
    const target = step.table ? flowTable(step.table) : own;

    if (step.type === 'branch') parts.push(...flowBranchPanel(step, scope));
    else if (step.type === 'filter')
        parts.push(
            flowConditionField('Continue if', step, 'when', scope),
            flowHelp('Otherwise the run, or the current item, stops here.')
        );
    else if (step.type === 'compute') parts.push(flowValueField('Value', step, 'expr', scope));
    else if (step.type === 'review') parts.push(...flowReviewPanel(step, own));
    else if (step.type === 'wait') parts.push(flowDurationField('Wait', step, 'minutes'));
    else if (step.type === 'query')
        parts.push(
            pickTable(),
            ...flowFilters('Only records where', step, target, scope),
            flowInput('At most', step, 'limit', { type: 'number', help: 'Between 1 and 200 records.' })
        );
    else if (step.type === 'create') parts.push(pickTable(), ...flowValues('Fields', step, 'set', target, scope));
    else if (step.type === 'update') {
        const hasRecord = hasFlowRecord();
        parts.push(pickTable(hasRecord || !step.table ? [['', 'The record from the trigger']] : []));
        if (step.table)
            parts.push(
                ...flowFilters('Find the record where', step, target, scope),
                flowInput('Skip when no record matches', step, 'skipMissing', { type: 'checkbox' })
            );
        parts.push(...flowValues('Fields', step, 'set', target, scope));
    } else if (step.type === 'http') parts.push(...flowRequestPanel(step, scope));
    else if (step.type === 'forEach')
        parts.push(
            flowInput('List', step, 'source', {
                type: 'select',
                options: [
                    ['', 'Choose an earlier step'],
                    ...flowLists(doc, step.id).map((s) => [s.id, flowStepName(s)])
                ]
            }),
            flowInput('At most', step, 'max', {
                type: 'number',
                help: 'Between 1 and 1000 items. A longer list stops the run.'
            }),
            flowInput('Continue when an item fails', step, 'continueOnError', { type: 'checkbox' }),
            flowHelp('A retry processes only the items that failed.')
        );

    parts.push(
        flowRow(
            ...flowStepActions(step).map(([label, run]) => {
                const button = ui.button(label, run || null, {
                    variant: label === 'Delete' ? 'btn-outline btn-danger' : 'btn-outline',
                    size: 'btn-sm'
                });
                button.disabled = !run;
                return button;
            }),
            ui.button('Test up to here', () => runFlowTest(step.id), { variant: 'btn-outline', size: 'btn-sm' })
        )
    );
    const results = (traces || []).filter((t) => t.stepId === step.id);
    if (results.length)
        parts.push(flowHeading('Last test'), ...results.slice(0, 20).map((t) => traceDetails(t, [step])));
    return parts;
}

function flowHelp(text) {
    return ui.el('p', 'muted', { textContent: text });
}

function flowReviewPanel(step, table) {
    const { accounts } = actionSession;
    const known = accounts.some((a) => a.id === step.assignee);
    const texts = flowFields(table).filter((f) => f.dataType === 'text');
    const lines = currentTables.filter((t) =>
        (t.fields || []).some((f) => f.dataType === 'reference' && (f.optionsJson || '').includes(table.id))
    );
    const optional = (label, key, none, options, help) => {
        const field = ui.field(label, {
            type: 'select',
            value: step[key] || '',
            options: [['', none], ...options],
            help
        });
        field.ctrl.onchange = () => {
            if (field.ctrl.value) step[key] = field.ctrl.value;
            else delete step[key];
            flowChanged();
        };
        return field;
    };
    const show = ui.el('fieldset', 'flow-group');
    show.append(ui.el('legend', '', { textContent: 'The reviewer sees' }));
    for (const f of flowFields(table)) {
        const label = ui.el('label', 'flow-check');
        const box = ui.el('input', '', { type: 'checkbox', checked: step.show.includes(f.name) });
        box.onchange = () => {
            step.show = flowFields(table)
                .map((x) => x.name)
                .filter((name) => (name === f.name ? box.checked : step.show.includes(name)));
            flowChanged(false);
        };
        label.append(box, f.label || f.name);
        show.append(label);
    }
    const remind = ui.field('Show a reminder first', { type: 'checkbox', value: !!step.remind });
    remind.ctrl.onchange = () => {
        if (remind.ctrl.checked) step.remind = Math.max(1, Math.round(step.due / 2));
        else delete step.remind;
        flowChanged();
    };
    return [
        optional(
            'Reviewer',
            'assignee',
            'Choose an account',
            [
                ...accounts.map((a) => [a.id, a.username]),
                ...(step.assignee && !known ? [[step.assignee, 'Unavailable account']] : [])
            ],
            'The reviewer signs in and opens Requests. People who submitted or changed the request cannot decide.'
        ),
        show,
        optional(
            'Lines',
            'lines',
            'None',
            lines.map((t) => [t.id, t.name]),
            'Records that belong to this request, such as order lines.'
        ),
        optional(
            'Requester field',
            'requester',
            'The account that submitted the form',
            texts.map((f) => [f.name, f.label || f.name]),
            'A text field that holds an account ID. This person sees the decision.'
        ),
        flowDurationField('Due after', step, 'due'),
        remind,
        ...(step.remind ? [flowDurationField('Remind after', step, 'remind')] : []),
        flowDurationField('Expires after', step, 'expire'),
        flowHelp('An expired request is never approved. Add a path for the decision "expired" to escalate it.')
    ];
}

function flowDurationField(label, step, key) {
    const units = { 1: 'minutes', 60: 'hours', 1440: 'days' };
    const size = step[key] % 1440 === 0 ? 1440 : step[key] % 60 === 0 ? 60 : 1;
    const amount = ui.field(label, { type: 'number', value: step[key] / size });
    const unit = ui.field('Unit', { type: 'select', value: String(size), options: Object.entries(units) });
    const update = () => {
        step[key] = Math.round(Number(amount.ctrl.value) * Number(unit.ctrl.value));
        flowChanged(false);
    };
    amount.ctrl.oninput = unit.ctrl.onchange = update;
    const row = ui.el('div', 'flow-pair');
    row.append(amount, unit);
    return row;
}

function flowBranchPanel(step, scope) {
    const parts = [];
    step.branches.forEach((branch, i) => {
        const group = ui.el('fieldset', 'flow-group');
        group.append(
            ui.el('legend', '', { textContent: `Path ${i + 1}` }),
            flowConditionField(i ? 'Else if' : 'If', branch, 'when', scope),
            flowInput('Label', branch, 'name', { placeholder: 'Optional' })
        );
        if (step.branches.length > 1)
            group.append(
                ui.button(
                    'Delete path',
                    () => {
                        step.branches.splice(i, 1);
                        flowChanged();
                    },
                    { variant: 'btn-outline btn-danger', size: 'btn-sm' }
                )
            );
        parts.push(group);
    });
    const add = ui.button(
        'Add path',
        () => {
            let n = 1;
            while (step.branches.some((b) => b.id === `${step.id}p${n}`)) n++;
            step.branches.push({ id: `${step.id}p${n}`, name: '', when: '', steps: [] });
            flowChanged();
        },
        { variant: 'btn-outline', size: 'btn-sm' }
    );
    add.disabled = step.branches.length >= 10;
    return [
        ...parts,
        flowRow(add),
        flowHelp('The first path that matches runs. Without a match, the steps under Otherwise run.')
    ];
}

// One control for a fixed value, a value from an earlier step, or a formula.
function flowValueControl(label, get, set, scope, formula = false) {
    const wrap = ui.el('div', 'flow-value');
    const expression = get() || '';
    const isRef = scope.some(([ref]) => ref === expression);
    const text = readText(expression);
    const kind = isRef ? expression : text !== null || !expression ? 'text' : 'formula';
    const source = ui.el('select', 'input');
    source.setAttribute('aria-label', `${label}: source`);
    const own = ui.el('optgroup', '', { label: 'Enter' });
    own.append(
        ui.el('option', '', { value: 'text', textContent: 'Fixed value' }),
        ui.el('option', '', { value: 'formula', textContent: 'Formula' })
    );
    source.append(own);
    for (const group of new Set(scope.map(([, , g]) => g))) {
        const options = ui.el('optgroup', '', { label: group });
        for (const [ref, name] of scope.filter(([, , g]) => g === group))
            options.append(ui.el('option', '', { value: ref, textContent: name }));
        source.append(options);
    }
    source.value = kind;
    source.onchange = () => {
        const current = get() || '';
        set(
            source.value === 'text'
                ? quoteText(readText(current) ?? '')
                : source.value === 'formula'
                  ? current || "''"
                  : source.value
        );
        wrap.replaceWith(flowValueControl(label, get, set, scope, source.value === 'formula'));
    };
    wrap.append(source);
    if (isRef) return wrap;
    formula ||= kind === 'formula';
    if (formula) source.value = 'formula';
    const input = ui.el('input', 'input' + (formula ? ' mono' : ''), {
        type: 'text',
        value: formula ? expression : (text ?? '')
    });
    input.setAttribute('aria-label', label);
    input.placeholder = formula ? 'data.Total * 1.21' : '';
    input.oninput = () => set(formula ? input.value : quoteText(input.value));
    wrap.append(input);
    return wrap;
}

function flowValueField(label, object, key, scope) {
    const field = ui.el('div', 'field');
    field.append(
        ui.el('span', 'field-label-text', { textContent: label }),
        flowValueControl(
            label,
            () => object[key],
            (value) => {
                object[key] = value;
                flowChanged(false);
            },
            scope
        )
    );
    return field;
}

function flowConditionField(label, object, key, scope) {
    const field = ui.el('div', 'field');
    field.append(ui.el('span', 'field-label-text', { textContent: label }));
    const parts = flowCondition(object[key]);
    const store = (value) => {
        object[key] = value;
        flowChanged(false);
    };
    if (object[key] && !parts) {
        const input = ui.el('input', 'input mono', { type: 'text', value: object[key] });
        input.setAttribute('aria-label', label);
        input.oninput = () => store(input.value);
        field.append(input, flowHelp('A formula that is true or false. Clear it to pick values.'));
        return field;
    }
    const state = parts || ['', '===', ''];
    const left = ui.el('select', 'input');
    left.setAttribute('aria-label', `${label}: value`);
    left.append(ui.el('option', '', { value: '', textContent: 'Choose a value' }));
    for (const [ref, name, group] of scope)
        left.append(ui.el('option', '', { value: ref, textContent: group === 'Record' ? name : `${group}: ${name}` }));
    const compare = ui.el('select', 'input');
    compare.setAttribute('aria-label', `${label}: comparison`);
    ui.fillOptions(compare, FLOW_COMPARE, state[1]);
    left.value = state[0];
    const literal = readText(state[2]);
    const right = ui.el('input', 'input', { type: 'text', value: literal ?? state[2] });
    right.setAttribute('aria-label', `${label}: compare with`);
    const known = scope.some(([ref]) => ref === state[2]);
    const update = () => {
        const value = right.value.trim();
        const number = /^-?\d+(\.\d+)?$/.test(value) && !/^0\d/.test(value);
        const other = known && value === state[2] ? value : number ? value : quoteText(right.value);
        store(left.value ? `${left.value} ${compare.value} ${other}` : '');
    };
    left.onchange = compare.onchange = right.oninput = update;
    const formula = ui.button(
        'Use a formula',
        () => {
            store(object[key] || 'true && true');
            renderFlow();
        },
        { variant: 'btn-ghost', size: 'btn-sm' }
    );
    field.append(left, compare, right, formula);
    return field;
}

function flowRemove(label, run) {
    const button = ui.el('button', 'icon-btn danger', { type: 'button', title: label, innerHTML: ui.icon('x') });
    button.setAttribute('aria-label', label);
    button.onclick = run;
    return button;
}

function flowFilters(label, step, table, scope) {
    step.filters ||= [];
    const fields = flowFields(table);
    const rows = step.filters.map((filter, i) => {
        const group = ui.el('div', 'flow-entry');
        const pair = ui.el('div', 'flow-pair');
        const field = ui.el('select', 'input');
        field.setAttribute('aria-label', `${label}: field`);
        ui.fillOptions(
            field,
            fields.map((f) => [f.name, f.label || f.name]),
            filter.field
        );
        const op = ui.el('select', 'input');
        op.setAttribute('aria-label', `${label}: comparison`);
        ui.fillOptions(
            op,
            [
                ['eq', 'is'],
                ['ne', 'is not'],
                ['gt', 'is more than'],
                ['lt', 'is less than'],
                ['contains', 'contains']
            ],
            filter.op
        );
        field.onchange = op.onchange = () => {
            Object.assign(filter, { field: field.value, op: op.value });
            flowChanged(false);
        };
        pair.append(
            field,
            op,
            flowRemove('Remove filter', () => {
                step.filters.splice(i, 1);
                flowChanged();
            })
        );
        group.append(
            pair,
            flowValueControl(
                `${filter.field} value`,
                () => filter.value,
                (value) => {
                    filter.value = value;
                    flowChanged(false);
                },
                scope
            )
        );
        return group;
    });
    const add = ui.button(
        'Add filter',
        () => {
            step.filters.push({ field: fields[0].name, op: 'eq', value: "''" });
            flowChanged();
        },
        { variant: 'btn-outline', size: 'btn-sm' }
    );
    add.disabled = !fields.length;
    return [ui.el('span', 'field-label-text', { textContent: label }), ...rows, flowRow(add)];
}

// A map from field names to expressions. With a table the names are its fields, otherwise they are typed.
function flowValues(label, step, key, table, scope) {
    const values = (step[key] ||= {});
    const fields = table && flowSettable(table);
    const rename = (from, to) => {
        if (!to || to in values) return flowChanged();
        step[key] = Object.fromEntries(
            Object.entries(values).map(([name, value]) => [name === from ? to : name, value])
        );
        flowChanged();
    };
    const rows = Object.keys(values).map((name) => {
        const group = ui.el('div', 'flow-entry');
        const pair = ui.el('div', 'flow-pair');
        const control = ui.el(fields ? 'select' : 'input', 'input');
        control.setAttribute('aria-label', `${label}: name`);
        if (fields)
            ui.fillOptions(
                control,
                fields.filter((f) => f.name === name || !(f.name in values)).map((f) => [f.name, f.label || f.name]),
                name
            );
        else control.value = name;
        control.onchange = () => rename(name, control.value.trim());
        pair.append(
            control,
            flowRemove(`Remove ${name}`, () => {
                delete values[name];
                flowChanged();
            })
        );
        group.append(
            pair,
            flowValueControl(
                name,
                () => values[name],
                (value) => {
                    values[name] = value;
                    flowChanged(false);
                },
                scope
            )
        );
        return group;
    });
    const free = fields?.find((f) => !(f.name in values));
    const add = ui.button(
        'Add field',
        () => {
            let name = free?.name || 'field';
            for (let n = 2; name in values; n++) name = `field${n}`;
            values[name] = "''";
            flowChanged();
        },
        { variant: 'btn-outline', size: 'btn-sm' }
    );
    add.disabled = !!fields && !free;
    return [ui.el('span', 'field-label-text', { textContent: label }), ...rows, flowRow(add)];
}

function flowFieldList(label, fields) {
    const list = ui.el('div', 'field');
    list.append(ui.el('span', 'field-label-text', { textContent: label }));
    fields.forEach((field, i) => {
        const pair = ui.el('div', 'flow-pair');
        const name = ui.el('input', 'input', { type: 'text', value: field.name });
        name.setAttribute('aria-label', `${label}: name`);
        name.onchange = () => {
            field.name = name.value.trim();
            flowChanged();
        };
        const type = ui.el('select', 'input');
        type.setAttribute('aria-label', `${label}: type`);
        ui.fillOptions(type, FLOW_TYPES, field.type);
        type.onchange = () => {
            field.type = type.value;
            flowChanged();
        };
        pair.append(
            name,
            type,
            flowRemove('Remove field', () => {
                fields.splice(i, 1);
                flowChanged();
            })
        );
        list.append(pair);
    });
    list.append(
        flowRow(
            ui.button(
                'Add field',
                () => {
                    let n = fields.length + 1;
                    while (fields.some((f) => f.name === `field${n}`)) n++;
                    fields.push({ name: `field${n}`, type: 'text' });
                    flowChanged();
                },
                { variant: 'btn-outline', size: 'btn-sm' }
            )
        )
    );
    return list;
}

function flowRequestPanel(step, scope) {
    const web = actionSession.connections.filter((c) => !['sqlite', 'sqlserver', 'postgres'].includes(c.protocol));
    const connection = ui.field('Connection', {
        type: 'select',
        value: step.connection || '',
        options: [['', 'None'], ...web.map((c) => [c.id, c.name])],
        help: 'A connection adds its address and credential on the server.'
    });
    connection.ctrl.onchange = () => {
        if (connection.ctrl.value) step.connection = connection.ctrl.value;
        else delete step.connection;
        flowChanged();
    };
    const parts = [
        connection,
        flowInput('Method', step, 'method', {
            type: 'select',
            options: ['GET', 'POST', 'PUT', 'PATCH', 'DELETE'].map((m) => [m, m])
        }),
        flowInput(step.connection ? 'Path' : 'Address', step, 'url', {
            placeholder: step.connection ? 'stock' : 'https://example.com/hook',
            help: 'Put a value in braces, such as {data.Code}.'
        })
    ];
    if (step.method !== 'GET')
        parts.push(
            ...flowValues('Body', step, 'body', null, scope),
            flowInput('The receiver supports Idempotency-Key', step, 'supportsIdempotency', { type: 'checkbox' }),
            flowHelp('With this on, a failed delivery is retried. Otherwise you decide.')
        );
    for (const [name, value] of Object.entries(step.headers || {})) {
        const header = ui.field(`Header ${name}`, { value });
        header.ctrl.oninput = () => {
            step.headers[name] = header.ctrl.value;
            flowChanged(false);
        };
        parts.push(header);
    }
    const reads = step.items != null ? 'list' : step.fields?.length ? 'object' : 'none';
    const response = ui.field('Response', {
        type: 'select',
        value: reads,
        options: [
            ['none', 'Not used'],
            ['object', 'Read fields'],
            ['list', 'Read a list']
        ]
    });
    response.ctrl.onchange = () => {
        delete step.items;
        if (response.ctrl.value === 'none') delete step.fields;
        else step.fields = step.fields?.length ? step.fields : [{ name: 'id', type: 'text' }];
        if (response.ctrl.value === 'list') step.items = '';
        flowChanged();
    };
    parts.push(response);
    if (reads === 'list')
        parts.push(
            flowInput('Place of the list', step, 'items', {
                placeholder: 'data.rows',
                help: 'Leave empty when the response is the list.'
            })
        );
    if (reads !== 'none') parts.push(flowFieldList(reads === 'list' ? 'Fields of each item' : 'Fields', step.fields));
    return parts;
}

/* testing */

// The trigger values that some step refers to. Only these need a sample.
function flowUsed() {
    const { doc, editor } = actionSession;
    const text = JSON.stringify(doc.steps).replace(/\\"/g, '"');
    const start = flowScope({ ...doc, steps: [{ id: '?' }] }, flowTable(editor.tableId), '?');
    return start.filter(([ref]) => text.includes(ref));
}

function openFlowTest() {
    Object.assign(actionSession, { step: 'test', tab: 'steps' });
    renderAction();
}

function flowTestPanel() {
    const session = actionSession;
    const parts = [flowHeading('Test'), flowHelp('A test reads existing records. It saves nothing and sends nothing.')];
    for (const [ref, label, group] of flowUsed()) {
        const field = ui.field(group === 'Record' ? label : `${group}: ${label}`, {
            value: session.samples[ref] ?? ''
        });
        field.ctrl.oninput = () => (session.samples[ref] = field.ctrl.value);
        parts.push(field);
    }
    for (const step of flowStepList(session.doc.steps).filter((s) => s.type === 'review')) {
        const field = ui.field(flowStepName(step), {
            type: 'select',
            value: session.responses[step.id] || '{"outcome":"approved"}',
            options: ['approved', 'rejected', 'expired'].map((o) => [JSON.stringify({ outcome: o }), flowOutcome(o)])
        });
        field.ctrl.onchange = () => (session.responses[step.id] = field.ctrl.value);
        parts.push(field);
    }
    for (const step of flowStepList(session.doc.steps).filter((s) => s.type === 'http' && s.fields?.length)) {
        const field = ui.field(`Response to ${flowStepName(step)}`, {
            type: 'textarea',
            mono: true,
            rows: 4,
            value: session.responses[step.id] ?? '',
            help: 'JSON. Leave empty for a made-up response.'
        });
        field.ctrl.oninput = () => (session.responses[step.id] = field.ctrl.value);
        parts.push(field);
    }
    const run = ui.button('Run test', () => ui.busy(run, () => runFlowTest()));
    parts.push(flowRow(run));
    if (session.traces?.length) {
        const steps = flowStepList(session.doc.steps);
        parts.push(flowHeading('Result'), ...session.traces.slice(0, 100).map((t) => traceDetails(t, steps)));
    }
    return parts;
}

function flowSamples() {
    const { samples, doc, editor } = actionSession;
    const table = flowTable(editor.tableId);
    const sample = { data: {}, event: {} };
    const name = (ref, root) =>
        ref.startsWith(`${root}[`) ? JSON.parse(ref.slice(root.length + 1, -1)) : ref.slice(root.length + 1);
    const typed = (value, type) =>
        ['number', 'currency'].includes(type) && value.trim() !== '' && !Number.isNaN(Number(value))
            ? Number(value)
            : type === 'boolean'
              ? /^(true|yes|1)$/i.test(value)
              : value;
    for (const [ref] of flowUsed()) {
        const value = samples[ref] ?? '';
        const root = ref.startsWith('data') ? 'data' : 'event';
        const key = name(ref, root);
        const type =
            root === 'data'
                ? table.fields.find((f) => f.name === key)?.dataType
                : doc.trigger.fields?.find((f) => f.name === key)?.type;
        if (value !== '') sample[root][key] = typed(value, type);
    }
    return sample;
}

async function runFlowTest(until) {
    const session = actionSession;
    const responses = {};
    for (const step of flowStepList(session.doc.steps)) {
        const text = session.responses[step.id]?.trim();
        if (!text) continue;
        try {
            responses[step.id] = JSON.parse(text);
        } catch {
            return ui.toast(`The response to ${flowStepName(step)} is not valid JSON.`, 'error');
        }
    }
    const traces = await ui.send(`/api/_admin/actions/${session.id}/test`, {
        method: 'POST',
        body: { definition: session.doc, ...flowSamples(), responses, until: until || null },
        failure: 'The test did not run.'
    });
    if (!traces || session !== actionSession) return;
    session.traces = traces;
    renderFlow();
}

function traceDetails(trace, steps) {
    const step = steps.find((s) => s.id === trace.stepId);
    const details = ui.el('details', 'flow-trace');
    const failed = trace.result === 'failed';
    const summary = ui.el('summary');
    summary.append(
        ui.el('span', '', {
            textContent: `${step ? flowStepName(step) : trace.stepId}${trace.item == null ? '' : `, item ${trace.item + 1}`}`
        }),
        ui.el('span', failed ? 'status-bad' : 'status-ok', { textContent: failed ? 'Failed' : 'Done' })
    );
    details.append(summary);
    details.open = failed;
    if (trace.error) details.append(ui.el('p', 'status-bad', { textContent: trace.error }));
    const meta = [
        trace.attempt > 1 && `Attempt ${trace.attempt}`,
        `${trace.durationMs} ms`,
        trace.createdAt && ui.when(trace.createdAt)
    ];
    const path = step?.type === 'branch' && trace.output?.path;
    if (path) {
        const branch = step.branches.find((b) => b.id === path);
        meta.unshift(branch ? `Path: ${branch.name || flowConditionLabel(branch.when)}` : 'Path: Otherwise');
    }
    details.append(ui.el('p', 'muted', { textContent: meta.filter(Boolean).join(' · ') }));
    for (const [label, value] of [
        ['Input', trace.input],
        ['Output', trace.output]
    ])
        if (value && !(path && label === 'Output'))
            details.append(
                ui.el('span', 'field-label-text', { textContent: label }),
                ui.el('pre', 'mono', { textContent: JSON.stringify(value, null, 2) })
            );
    return details;
}

const assert = require('node:assert/strict');
const fs = require('node:fs');
const { spawn } = require('node:child_process');
const { firefox } = require('playwright');

// node Scripts/tests/test-form-editor.js --width=375 runs one width, so both can run at the same time.
const only = Number(process.argv.find((arg) => arg.startsWith('--width='))?.slice(8));
const before = process.argv.includes('--baseline');
let legacy = before;
const root = 'Source/Baseport/wwwroot';
const asset = (path) => fs.readFileSync((legacy ? 'TestResults/form-editor/' : '') + root + path);
const parts = fs
    .readFileSync('Source/Baseport/Api/Endpoints/ConsoleEndpoints.cs', 'utf8')
    .split('string[] Parts =')[1]
    .split('};')[0];
const html = () =>
    Array.from(parts.matchAll(/"(admin\/[^"]+)"/g), (m) => asset('/' + m[1]))
        .join('\n')
        .replace(/<script src=['"]\/js\/(auth|connection).js['"]><\/script>/g, '');
const output = 'TestResults/form-editor';
fs.mkdirSync(output, { recursive: true });
const host = spawn('dotnet', ['run', '--no-build', '--file', 'Scripts/tests/FormBrowser.cs'], {
    stdio: ['pipe', 'pipe', 'inherit']
});
const lines = require('node:readline').createInterface({ input: host.stdout })[Symbol.asyncIterator]();
async function read() {
    const line = await lines.next();
    assert.ok(!line.done, 'FormBrowser stopped');
    return JSON.parse(line.value);
}
async function run() {
    const { Id, username, password } = await read();
    console.log('PASS allowed and denied embed preflight');
    const browser = await firefox.launch();
    console.log('Firefox', browser.version());
    const failures = [];
    try {
        for (const width of only ? [only] : [1280, 375]) {
            const p = await browser.newPage({ viewport: { width, height: 840 }, hasTouch: width === 375 });
            p.setDefaultTimeout(5000);
            const errors = [],
                trace = [];
            p.on('pageerror', (err) => {
                errors.push(err.message);
                console.error(err);
            });
            let records,
                effects,
                failSave = false,
                holdPreview,
                holdSave;
            await p.route('**/*', async (r) => {
                const req = r.request(),
                    url = new URL(req.url()),
                    path = url.pathname;
                if (url.origin !== 'https://baseport.test') {
                    errors.push(url.origin);
                    return r.abort();
                }
                if (path.startsWith('/_/admin/')) return r.fulfill({ contentType: 'text/html', body: html() });
                if (/\.(woff2|js|css)$/.test(path))
                    return r.fulfill({
                        contentType: path.endsWith('js')
                            ? 'application/javascript'
                            : path.endsWith('css')
                              ? 'text/css'
                              : 'font/woff2',
                        body: asset(path)
                    });
                if (path === '/embed-test')
                    return r.fulfill({
                        contentType: 'text/html',
                        body:
                            '<!doctype html><body><script src="/embed.js?id=' +
                            url.searchParams.get('id') +
                            '"></script></body>'
                    });
                if (!path.startsWith('/api/') && !path.startsWith('/f/')) return r.abort();
                if (failSave && req.method() === 'PUT') {
                    failSave = false;
                    trace.push(['PUT', path, 503]);
                    return r.fulfill({ status: 503, json: { errors: ['Test offline'] } });
                }
                const headers = await req.allHeaders();
                if (headers['x-test-cross-origin']) {
                    headers['sec-fetch-site'] = 'cross-site';
                    headers.origin = 'https://other.test';
                }
                host.stdin.write(
                    JSON.stringify({
                        method: req.method(),
                        headers,
                        path,
                        query: url.search,
                        body:
                            path.startsWith('/api/forms/') && path.endsWith('/form') && req.method() === 'POST'
                                ? Buffer.from(JSON.stringify({ ...req.postDataJSON(), Status: 'Forged' })).toString(
                                      'base64'
                                  )
                                : req.postDataBuffer()?.toString('base64') || ''
                    }) + '\n'
                );
                const result = await read();
                if (holdSave && req.method() === 'PUT') await holdSave;
                if (holdPreview && path.endsWith('/preview')) await holdPreview;
                records = result.records.map(JSON.parse);
                effects = result.effects;
                if (result.status >= 400 && ![401, 403, 404, 412].includes(result.status))
                    console.log(result.status, result.body.slice(0, 300));
                trace.push([req.method(), path, result.status]);
                return r.fulfill({
                    status: result.status,
                    contentType: path.includes('fragment') || path.startsWith('/f/') ? 'text/html' : 'application/json',
                    headers: {
                        ETag: result.tag,
                        ...(result.cookies.length && { 'set-cookie': result.cookies.join('\n') })
                    },
                    body: result.body
                });
            });
            const open = async (id) => {
                await p.goto('https://baseport.test/_/admin/forms/' + id);
                await p.evaluate(async () => {
                    document.getElementById('appShell').hidden = false;
                    window.connectionOk = true;
                    await loadTables();
                    await render();
                });
            };
            await p.goto('https://baseport.test/_/admin/forms');
            const access = () => p.evaluate(async () => (await fetch('/api/_admin/forms')).status);
            assert.equal(await access(), 401);
            assert.equal(
                await p.evaluate(
                    async (credentials) =>
                        (
                            await fetch('/api/auth/login', {
                                method: 'POST',
                                headers: { 'Content-Type': 'application/json' },
                                body: JSON.stringify(credentials)
                            })
                        ).status,
                    { username, password }
                ),
                200
            );
            const cookies = await p.context().cookies();
            assert.ok(
                ['baseport_auth', 'baseport_refresh'].every((name) =>
                    cookies.some((c) => c.name === name && c.httpOnly && c.secure)
                )
            );
            assert.equal(await access(), 200);
            assert.equal(
                await p.evaluate(
                    async () =>
                        (
                            await fetch('/api/_admin/forms/drafts', {
                                method: 'POST',
                                headers: { 'Content-Type': 'application/json', 'X-Test-Cross-Origin': '1' },
                                body: '{}'
                            })
                        ).status
                ),
                403
            );
            const opening = trace.length;
            await open(Id);
            const first = p.locator((before ? '#layoutCanvas' : '#formCanvas') + ' [data-field-name=Name]');
            await first.waitFor();
            await p.evaluate(() => document.fonts.ready);
            const shot = async (label) =>
                p.screenshot({ path: output + '/' + label + '-' + width + '.png', animations: 'disabled' });
            await shot(before ? 'before' : 'after');
            const geometry = await first.evaluate((button) => {
                const canvas = button.closest('#layoutCanvas,#formCanvas');
                const rect = (button.closest('[data-design-field]') || button.closest('.chip')).getBoundingClientRect();
                const style = getComputedStyle(canvas);
                return {
                    width: canvas.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight),
                    top: rect.top,
                    bottom: rect.bottom,
                    fields: canvas.querySelectorAll('[data-field-name]').length,
                    overflow: document.documentElement.scrollWidth - innerWidth
                };
            });
            console.log(width, geometry);
            assert.equal(geometry.fields, 5);
            if (width === 1280 && geometry.width < width * 0.6) failures.push('desktop canvas too narrow');
            if (geometry.top < 0 || geometry.bottom > 840) failures.push(width + ' first field outside viewport');
            assert.equal(geometry.overflow, 0);
            if (!before) {
                const phone = width === 375;
                const click = async (id) => p.locator('#' + id).click();
                const button = (name) => p.getByRole('button', { name, exact: true }).last();
                const field = (name) => p.locator('#formCanvas [data-field-name=' + name + ']');
                const tool = p.locator(phone ? '.sheet' : '#formPanel');
                const phoneWidth = async () => {
                    if (phone) await click('formMore');
                    await p.getByLabel('Device width').filter({ visible: true }).selectOption('mobile');
                };
                const settings = async () => {
                    await p.evaluate(() => document.querySelectorAll('.toast').forEach((toast) => toast.remove()));
                    if (!phone) return click('formOptionsBtn');
                    await click('formMore');
                    await button('Settings').click();
                };
                const choose = async (name) => (phone ? field(name).tap() : field(name).press('Enter'));
                const save = async () => {
                    if (await p.locator('#saveFormBtn').isVisible()) await click('saveFormBtn');
                    await p.waitForFunction(() => !hasUnsavedFormChanges() && !formSession.saving);
                };
                const dismiss = async () => p.keyboard.press('Escape');
                const state = () => p.evaluate(() => JSON.stringify(formSnapshot()));
                const untouched = await state();
                assert.equal(await p.locator('#formCanvas [data-name=Email]').getAttribute('type'), 'email');
                assert.equal(await p.locator('#formCanvas [data-name=SignedUp]').getAttribute('type'), 'date');
                assert.equal(await p.locator('#formCanvas select[data-name=Country]').count(), 1);
                assert.equal(await p.locator('#formCanvas input:required').count(), 2);
                assert.equal(await p.locator('#formCanvas .brow-head').count(), 0);
                assert.equal(await p.locator('#sidebar').isVisible(), false);
                await choose('Name');
                await tool.getByLabel('Label', { exact: true }).waitFor();
                if (phone) await p.locator('.sheet.open').waitFor();
                await shot('properties');
                await dismiss();
                assert.equal(await p.evaluate(() => document.activeElement.dataset.fieldName), 'Name');
                if (!phone) {
                    for (const cssWidth of [1024, 1023, 640, 320]) {
                        await p.setViewportSize({ width: cssWidth, height: 840 });
                        assert.equal(await p.locator('#formPanel').isVisible(), cssWidth >= 1024);
                        assert.equal(await p.evaluate(() => document.documentElement.scrollWidth), cssWidth);
                    }
                    await p.setViewportSize({ width, height: 840 });
                }
                await phoneWidth();
                assert.equal(await state(), untouched);
                assert.equal(await p.locator('#formCanvas [data-name=Name]').inputValue(), '');
                assert.ok(trace.slice(opening).every(([method]) => method === 'GET'));
                assert.ok(!trace.some(([, path]) => path.startsWith('/api/forms/')));
                const variant = async (doc, kind = 'form') =>
                    p.evaluate(
                        ({ doc, kind }) => {
                            const editor = structuredClone(formSession.editor);
                            editor.kind = kind;
                            editor.document = { ...editor.document, config: {}, isReadOnly: false, ...doc };
                            showDraft(editor, formSession.tag);
                        },
                        { doc, kind }
                    );
                await variant({ actions: ['submit'], layout: [['Name', 'spacer', 'Email']] });
                await field('Name').waitFor();
                assert.equal(await p.locator('#formCanvas .baseport-col').count(), 3);
                await variant({
                    isReadOnly: true,
                    layout: {
                        rows: [
                            {
                                t: 'container',
                                title: 'Parent',
                                rows: [{ t: 'row', cols: [{ items: ['Name', 'Gone'] }] }]
                            },
                            { t: 'button', label: 'Unsafe', action: 'run', expr: 'window.authoredCodeRan=true' },
                            { t: 'unsupported' }
                        ]
                    }
                });
                await p.locator('#formCanvas .baseport-readonly').waitFor();
                await p.locator('#formCanvas [data-repair]').waitFor();
                assert.ok(await p.locator('#formCanvas .baseport-btn-custom').isDisabled());
                assert.equal(await field('Gone').count(), 1);
                await variant({
                    layout: { rows: [{ id: 'nameRow00001', t: 'row', cols: [{ t: 'col', w: 12, items: ['Name'] }] }] }
                });
                await choose('Name');
                await dismiss();
                const addBlock = async (hint) => {
                    await click('formAdd');
                    await tool.locator('.palette-item').filter({ hasText: hint }).click();
                };
                const blocks = () => p.evaluate(() => layout.rows.map((row) => row.t));
                await addBlock('A heading or instructions');
                await tool.getByLabel('Heading').fill('Before you start');
                await p.locator('#formCanvas .baseport-text').getByText('Before you start').waitFor();
                await tool.getByRole('button', { name: 'Move up' }).click();
                await p.waitForFunction(() => layout.rows[0].t === 'text');
                await dismiss();
                await addBlock('Fields in a titled box');
                await p.locator('#formCanvas [data-slot]').click();
                await tool.locator('.palette-item').filter({ hasText: 'City' }).click();
                await field('City').waitFor();
                assert.deepEqual(await blocks(), ['text', 'group', 'row']);
                assert.equal(await p.locator('#formOptions').isVisible(), false, 'a block opened the settings');
                await dismiss();
                await p.locator('#formCanvas [data-block-id=submit]').click();
                await tool.getByLabel('Button text').fill('Send request');
                await tool.getByLabel('Message after sending').fill('We reply today.');
                await p.locator('#formCanvas').getByText('Send request').waitFor();
                assert.equal(await p.evaluate(() => formSnapshot().config.successMessage), 'We reply today.');
                await dismiss();
                await p.locator('#formCanvas [data-block-id]').first().click();
                await tool.getByRole('button', { name: 'Remove' }).click();
                await p.waitForFunction(() => layout.rows.length === 2);
                await variant({
                    actions: ['lookup'],
                    layout: { rows: [] },
                    config: { matchFields: ['Email'], resultFields: ['City'] }
                });
                await p.locator('#formCanvas .baseport-record').waitFor();
                await variant(
                    {
                        actions: [],
                        layout: { rows: [] },
                        config: { columns: ['Email'], renderers: { Email: 'window.authoredCodeRan=true' } }
                    },
                    'list'
                );
                await p.locator('#formCanvas .baseport-table').waitFor();
                assert.equal(await p.evaluate(() => window.authoredCodeRan), undefined);
                assert.ok(trace.slice(opening).every(([method]) => method === 'GET'));
                await button('Back').click();
                await p.locator('#formsOverview').waitFor();
                if (!phone) await p.locator('#sidebar').waitFor();
                await button('New form').click();
                await p.locator('#formTable').selectOption({ label: 'Contacts' });
                const title = p.locator('#formTitle');
                await title.fill('Customer enquiry');
                await click('saveFormBtn');
                await field('Name').waitFor();
                const id = await p.evaluate(() => formEditingId);
                const start = await state();
                const initialCount = records.length,
                    initialEffects = effects;
                let resume;
                holdPreview = new Promise((done) => (resume = done));
                const preview = p.waitForRequest((r) => r.url().endsWith('/preview'));
                await click('formPreviewBtn');
                await preview;
                await title.fill('Newer draft');
                resume();
                holdPreview = null;
                holdSave = new Promise((done) => (resume = done));
                const put = p.waitForRequest((r) => r.method() === 'PUT');
                await click('saveFormBtn');
                await put;
                await title.fill('Customer enquiry');
                resume();
                holdSave = null;
                await p.waitForFunction(() => !formSession.saving && !hasUnsavedFormChanges());
                assert.equal(await state(), start);
                assert.equal(await field('Name').count(), 1);
                const saves = trace.filter(([method]) => method === 'PUT').length;
                await title.fill('Not kept');
                await p.getByText('Unsaved changes').waitFor();
                await click('discardFormBtn');
                await p.locator('.modal-actions').getByText('Discard').click();
                await p.waitForFunction(() => !hasUnsavedFormChanges());
                assert.equal(await title.inputValue(), 'Customer enquiry');
                assert.equal(trace.filter(([method]) => method === 'PUT').length, saves);
                await field('Name').waitFor();
                if (!phone) {
                    const order = () => p.evaluate(() => placedFields().map((f) => f.key));
                    const before = await order();
                    await field('Email').dragTo(field('Name'), { targetPosition: { x: 40, y: 4 } });
                    await p.waitForFunction(() => placedFields()[0].key === 'Email');
                    await field('Email').click({ button: 'right' });
                    await shot('menu');
                    await p.getByRole('menuitem', { name: 'Move down' }).press('Enter');
                    await p.waitForFunction(() => placedFields()[0].key === 'Name');
                    assert.deepEqual(await order(), before);
                    // Keyboard menu keys send this event without a pointer position.
                    await field('Name').focus();
                    await field('Name').dispatchEvent('contextmenu');
                    await p.getByRole('menu').waitFor();
                    await p.keyboard.press('Escape');
                    await p.getByRole('menu').waitFor({ state: 'detached' });
                    assert.equal(await p.evaluate(() => document.activeElement.dataset.fieldName), 'Name');
                    await click('discardFormBtn');
                    await p.locator('.modal-actions').getByText('Discard').click();
                    await p.waitForFunction(() => !hasUnsavedFormChanges());
                    await field('Name').waitFor();
                    assert.equal(await state(), start);
                }
                await choose('Status');
                await tool.getByRole('button', { name: 'Remove' }).press('Enter');
                await field('Status').waitFor({ state: 'detached' });
                await click('builderUndo');
                await field('Status').waitFor();
                assert.equal(await p.evaluate(() => document.activeElement.dataset.fieldName), 'Status');
                assert.equal(await state(), start);
                await click('builderRedo');
                await field('Status').waitFor({ state: 'detached' });
                await click('formAdd');
                const search = tool.getByLabel('Search fields and components');
                await search.fill('Status');
                await tool.locator('li').filter({ hasText: 'Status' }).press('Space');
                await field('Status').waitFor();
                await click('builderUndo');
                await field('Status').waitFor({ state: 'detached' });
                await choose('Name');
                const label = tool.getByLabel('Label', { exact: true });
                await label.fill('Long'.repeat(34));
                await label.press('Tab');
                await dismiss();
                assert.equal(await p.evaluate(() => document.documentElement.scrollWidth), width);
                await click('formReviewBtn');
                await p
                    .locator('.sheet')
                    .getByRole('button', { name: /label, help text/i })
                    .click();
                await label.fill('Account name');
                await label.press('Tab');
                await dismiss();
                assert.equal(await p.evaluate(() => document.activeElement.dataset.fieldName), 'Name');
                await choose('Country');
                await tool.getByRole('button', { name: 'Move', exact: true }).press('Space');
                await tool.getByLabel('Position').selectOption('beside');
                await tool.getByLabel('Destination').selectOption('City');
                await tool.getByRole('button', { name: 'Move field' }).press('Enter');
                await p
                    .locator('#formCanvas .baseport-row:has([data-field-name=Country]):has([data-field-name=City])')
                    .waitFor();
                await choose('City');
                await tool.getByLabel('Group title').fill('Location');
                await tool.getByLabel('Group title').press('Tab');
                await p.locator('#formCanvas legend').waitFor();
                await dismiss();
                await choose('City');
                await tool.getByRole('button', { name: 'Conditions' }).click();
                await p.getByLabel('Show this group when').waitFor();
                await button('Cancel').click();
                await choose('Details');
                await tool.getByRole('button', { name: 'Conditions' }).click();
                const conditions = p.getByRole('dialog', { name: 'Conditions' });
                await conditions.getByLabel('Show this field when').selectOption('field:Country');
                await conditions.getByLabel('Answer is').selectOption('Other');
                await p.locator('.sheet.open').waitFor();
                await shot('conditions');
                await button('Apply conditions').press('Enter');
                await p.locator('#formCanvas [data-condition]').waitFor();
                await choose('Details');
                await tool.locator('label').filter({ hasText: 'Required when visible' }).locator('.switch').click();
                await dismiss();
                await shot('design');
                const draft = await state();
                assert.equal(JSON.parse(draft).layout.fieldSettings.Details.required, true);
                await choose('Details');
                await tool.getByRole('button', { name: 'Move', exact: true }).click();
                await tool.getByRole('button', { name: 'Move field' }).click();
                await p
                    .locator('.modal')
                    .getByText(/destination’s conditions/)
                    .waitFor();
                await p.locator('.modal').getByText('Cancel').click();
                await dismiss();
                assert.equal(await state(), draft);
                await phoneWidth();
                await click('formPreviewBtn');
                const answer = (name) => p.locator('.baseport-embed [data-name=' + name + ']');
                await p.locator('.baseport-embed [data-check-answers]:visible').waitFor();
                assert.equal(await p.locator('#formCanvas button[type=submit]').count(), 0);
                assert.equal(await field('Name').count(), 0);
                // The server evaluates conditions in Test, so the button moves when Details hides.
                await answer('Details').waitFor({ state: 'hidden' });
                await p.locator('.baseport-embed [data-check-answers]:visible').click();
                await p.locator('[data-name=Name].baseport-invalid').waitFor();
                await p.getByText(/Account name is required/).waitFor();
                await answer('Name').fill('Sample only');
                await answer('Country').selectOption('Belgium');
                await answer('Details').waitFor({ state: 'hidden' });
                await answer('Country').selectOption('Other');
                await answer('Details').waitFor();
                await answer('Details').fill('Discard this');
                await answer('Country').selectOption('Belgium');
                await answer('Details').waitFor({ state: 'hidden' });
                await answer('Country').selectOption('Other');
                await answer('Details').waitFor();
                assert.equal(await answer('Details').inputValue(), '');
                await p.locator('.baseport-embed [data-check-answers]:visible').click();
                await p.locator('[data-name=Details].baseport-invalid').waitFor();
                await shot('test');
                await click('formPreviewBtn');
                await field('Details').waitFor();
                assert.equal(await answer('Name').inputValue(), '');
                assert.equal(await state(), draft);
                assert.equal(await p.locator('#formCanvas legend').innerText(), 'Location');
                assert.equal(records.length, initialCount);
                assert.equal(effects, initialEffects);
                assert.ok(!trace.some(([, path]) => path.startsWith('/api/forms/')));
                const publish = async () => {
                    await click('formReviewBtn');
                    await button('Publish').waitFor();
                    if (await button('Publish').isDisabled()) await p.locator('.sheet .switch').click();
                    await button('Publish').press('Enter');
                    await p.locator('.sheet').waitFor({ state: 'detached' });
                    await p.waitForFunction(() => formSession.editor.isPublished);
                };
                await save();
                if (process.argv.includes('--compat')) {
                    legacy = true;
                    await open(id);
                    await p.locator('#layoutCanvas [data-field-name=Country]').waitFor();
                    const previous = JSON.parse(await state());
                    const expected = JSON.parse(draft);
                    assert.deepEqual(previous.layout, expected.layout);
                    assert.deepEqual(previous.actions, expected.actions);
                    legacy = false;
                    console.log('PASS', width, 'prior editor reads saved layout');
                }

                await open(id);
                await field('Details').waitFor();
                assert.deepEqual(JSON.parse(await state()).layout, JSON.parse(draft).layout);
                await publish();
                console.log('Published', width);
                const savedTitle = async (expected) =>
                    p.waitForFunction((t) => formSession.editor.document.title === t && !formSession.saving, expected);
                const live = () =>
                    p.evaluate(async (id) => {
                        const r = await fetch('/api/forms/' + id + '/schema');
                        return r.status === 200 ? (await r.json()).form.title : r.status;
                    }, id);
                const separateSave = () =>
                    p.evaluate(async (id) => {
                        const url = '/api/_admin/forms/' + id + '/draft';
                        const res = await fetch(url);
                        const doc = (await res.json()).document;
                        doc.title = 'Other tab';
                        const saved = await fetch(url, {
                            method: 'PUT',
                            headers: { 'Content-Type': 'application/json', 'If-Match': res.headers.get('etag') },
                            body: JSON.stringify(doc)
                        });
                        return saved.status;
                    }, id);
                const reload = async () => {
                    await button('Compare drafts').click();
                    await p.locator('.sheet.open').waitFor();
                    await shot('conflict');
                    await p.locator('.sheet-actions').getByText('Reload saved draft').click();
                    await button('Reload').click();
                    await savedTitle('Other tab');
                };
                failSave = true;
                await title.fill('Offline edit');
                await click('saveFormBtn');
                await button('Retry save').waitFor();
                assert.equal(await title.inputValue(), 'Offline edit');
                await button('Retry save').click();
                await savedTitle('Offline edit');
                assert.equal(await live(), 'Customer enquiry');
                assert.equal(await separateSave(), 200);
                await title.fill('Keep this edit');
                await click('saveFormBtn');
                await button('Compare drafts').waitFor();
                assert.equal(await title.inputValue(), 'Keep this edit');
                await reload();
                await title.fill('Stale review');
                await click('formReviewBtn');
                await button('Publish').waitFor();
                assert.equal(await separateSave(), 200);
                await button('Publish').press('Enter');
                await reload();
                assert.equal(await live(), 'Customer enquiry');
                await publish();
                assert.equal(await live(), 'Other tab');
                await settings();
                await click('formHistoryBtn');
                await p.locator('.sheet').getByText('Version 1', { exact: true }).waitFor();
                await button('Inspect').click();
                await button('Restore to draft').click();
                await button('Replace draft').press('Enter');
                await savedTitle('Customer enquiry');
                assert.equal(await live(), 'Other tab');
                await settings();
                await button('Withdraw').click();
                await p.locator('.modal-actions').getByText('Withdraw').click();
                await p.locator('#formLive').waitFor({ state: 'hidden' });
                assert.equal(await live(), 404);
                await publish();
                assert.equal(await live(), 'Customer enquiry');
                console.log('PASS', width, 'offline, reload, restore, withdraw, republish');
                const orderId = await p.evaluate(async (doc) => {
                    const tableId = currentTables.find((t) => t.name === 'Orders').id;
                    doc.title = 'Order request';
                    doc.layout.rows.splice(
                        -1,
                        0,
                        { t: 'line_items', field: 'Items', showIf: "data.City !== 'Pickup'" },
                        { t: 'subtotal', label: 'Total quantity', expr: "SUM(Items, 'Quantity')", format: 'plain' },
                        {
                            t: 'child_table',
                            table: currentTables.find((t) => t.name === 'Deliveries').id,
                            refField: 'Order',
                            columns: ['Street']
                        }
                    );
                    const response = await fetch('/api/_admin/forms/drafts', {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify({ tableId, document: doc })
                    });
                    return (await response.json()).id;
                }, JSON.parse(draft));
                assert.ok(orderId);
                await open(orderId);
                const step = async (name, text) => {
                    await choose(name);
                    const input = tool.locator('[data-step-title]');
                    await input.fill(text);
                    await input.press('Tab');
                    await dismiss();
                };
                await step('Name', 'Contact');
                await step('City', 'Delivery');
                await step('Details', 'Extra details');
                const stepIds = () =>
                    p.locator('#formCanvas [data-step-id]').evaluateAll((els) => els.map((el) => el.dataset.stepId));
                const ids = await stepIds();
                assert.equal(new Set(ids).size, 3);
                await choose('Details');
                await button('Move step up').click();
                assert.deepEqual(await stepIds(), [ids[0], ids[2], ids[1]]);
                await choose('Details');
                await button('Move step down').click();
                await step('Details', 'Request details');
                assert.deepEqual(await stepIds(), ids);
                await save();
                if (process.argv.includes('--compat')) {
                    legacy = true;
                    await open(orderId);
                    await p.locator('#layoutCanvas [data-field-name=Country]').waitFor();
                    assert.deepEqual(
                        JSON.parse(await state())
                            .layout.rows.filter((row) => row.step)
                            .map((row) => row.step.id),
                        ids
                    );
                    legacy = false;
                }
                await open(orderId);
                await field('Name').waitFor();
                assert.deepEqual(await stepIds(), ids);
                await shot('steps-design');
                const next = p.locator('.baseport-embed [data-next-step]');
                const review = p.locator('.baseport-embed [data-review]');
                const back = p.locator('.baseport-embed').getByRole('button', { name: 'Back', exact: true });
                const writes = () =>
                    trace.filter(([method, path]) => method === 'POST' && path.startsWith('/api/forms/')).length;
                await click('formPreviewBtn');
                await next.waitFor();
                await answer('Name').fill('Sample only');
                await answer('Email').fill('preview@example.com');
                await next.click();
                await answer('Country').selectOption('Other');
                await next.click();
                await answer('Details').fill('Test');
                await next.click();
                await review.getByText('Test', { exact: true }).waitFor();
                await p.locator('.baseport-embed [data-check-answers]:visible').click();
                assert.equal(writes(), 0);
                await click('formPreviewBtn');
                await field('Name').waitFor();
                await publish();
                console.log('PASS', width, 'step titles, order, Test, publish');
                holdPreview = new Promise((done) => (resume = done));
                const delayed = p.waitForRequest((r) => r.url().endsWith('/preview'));
                const response = p.waitForResponse((r) => r.url().endsWith('/preview'));
                await click('formPreviewBtn');
                await delayed;
                await button('Back').click();
                await p.locator('#formsOverview').waitFor();
                await p.evaluate((id) => navigate('/forms/' + id), Id);
                await field('SignedUp').waitFor();
                resume();
                holdPreview = null;
                await (await response).finished();
                await p.evaluate(
                    () => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)))
                );
                assert.equal(await state(), untouched);
                assert.equal(await p.locator('#formCanvas [aria-pressed=true]').count(), 0);
                assert.equal(await field('SignedUp').count(), 1);
                assert.equal(
                    await p.evaluate(async () => (await fetch('/api/auth/logout', { method: 'POST' })).status),
                    200
                );
                await p.context().addCookies(cookies);
                assert.equal(await access(), 401);
                await p.context().clearCookies();
                console.log('PASS', width, 'admin sign-in, same-origin check, session revocation');
                for (const path of ['/f/' + id, '/embed-test?id=' + id]) {
                    await p.goto('https://baseport.test' + path);
                    await answer('Name').waitFor();
                    assert.equal(await answer('Status').count(), 0);
                    assert.ok(await answer('Name').evaluate((e) => e.labels[0].textContent.includes('Account name')));
                    await answer('Name').fill('Visitor');
                    await answer('Email').fill('test@example.com');
                    await answer('Country').selectOption('Other');
                    await answer('Details').fill('Discard this');
                    await answer('Country').selectOption('Belgium');
                    await answer('Details').waitFor({ state: 'hidden' });
                    await answer('Country').selectOption('Other');
                    assert.equal(await answer('Details').inputValue(), '');
                    assert.equal(await answer('Details').evaluate((el) => el.validity.valueMissing), true);
                    await answer('Details').fill('Send a quote');
                    await shot(path.startsWith('/f/') ? 'hosted' : 'embed');
                    const count = records.length;
                    const contactCount = records.filter(
                        (row) => row.Status === 'Pending' && row.Details === 'Send a quote'
                    ).length;
                    const pending = p.waitForResponse(
                        (r) => r.request().method() === 'POST' && r.url().includes('/api/forms/')
                    );
                    await p.locator('.baseport-embed button[type=submit]').click();
                    assert.equal((await pending).status(), 200);
                    await answer('Details').waitFor({ state: 'hidden' });
                    assert.ok(await answer('Details').isDisabled());
                    assert.equal(records.length, count + 1);
                    assert.equal(
                        records.filter((row) => row.Status === 'Pending' && row.Details === 'Send a quote').length,
                        contactCount + 1
                    );
                }
                for (const path of ['/f/' + orderId, '/embed-test?id=' + orderId]) {
                    const count = writes(),
                        beforeRows = records.length,
                        beforeEffects = effects;
                    await p.goto('https://baseport.test' + path);
                    await next.click();
                    await p.locator('[data-name=Name].baseport-invalid').waitFor();
                    await answer('Name').fill('Visitor');
                    await answer('Email').fill('wrong');
                    await next.click();
                    assert.ok(await answer('Email').isVisible());
                    await answer('Email').fill('test@example.com');
                    await answer('Email').press('Enter');
                    await answer('Country').selectOption('Other');
                    const items = p.locator('[data-lines=Items]');
                    const addItem = items.getByRole('button', { name: 'Add row' });
                    await answer('City').fill('Brussels');
                    await addItem.click();
                    await p.getByLabel('Items, row 1, Quantity').fill('9');
                    assert.equal(await p.locator('.baseport-subtotal-value').textContent(), '9');
                    await answer('City').fill('Pickup');
                    assert.ok(await items.isHidden());
                    assert.equal(await p.locator('.baseport-subtotal-value').textContent(), '0');
                    await answer('City').fill('Brussels');
                    assert.equal(await items.locator('tbody tr').count(), 0);
                    await addItem.click();
                    await next.click();
                    assert.equal(
                        await p.evaluate(() => document.activeElement.getAttribute('aria-label')),
                        'Items, row 1, Item'
                    );
                    await p.getByLabel('Items, row 1, Item').fill('Remove me');
                    await addItem.click();
                    assert.ok(await addItem.isDisabled());
                    await p.getByLabel('Items, row 2, Item').fill('Chair');
                    await p.getByLabel('Items, row 2, Quantity').fill('3');
                    const retained = await p.getByLabel('Items, row 2, Item').elementHandle();
                    await items.getByRole('button', { name: 'Remove row 1' }).click();
                    assert.ok(await retained.evaluate((el) => el.isConnected));
                    await p.locator('[data-lines=Deliveries]').getByRole('button', { name: 'Add row' }).click();
                    await p.getByLabel('Deliveries, row 1, Street').fill('Oak Street');
                    assert.ok(
                        await items
                            .getByRole('button', { name: 'Remove row 1' })
                            .evaluate((el) => el.offsetHeight <= 48)
                    );
                    assert.equal(await p.locator('.baseport-subtotal-value').textContent(), '3');
                    await shot('lines');
                    await next.click();
                    await next.click();
                    await p.locator('[data-name=Details].baseport-invalid').waitFor();
                    await answer('Details').fill('Discard this');
                    await back.click();
                    await next.click();
                    assert.equal(await answer('Details').inputValue(), 'Discard this');
                    await next.click();
                    await review.getByText('Discard this').waitFor();
                    await button('Edit Delivery').click();
                    await p.getByLabel('Items, row 1, Quantity').fill('4');
                    await answer('Country').selectOption('Belgium');
                    assert.equal(await next.textContent(), 'Review answers');
                    await next.click();
                    await review.getByText(/Chair.*4/).waitFor();
                    await review.getByText('Total quantity', { exact: true }).waitFor();
                    await review.getByText('4', { exact: true }).waitFor();
                    assert.ok((await review.innerText()).includes('Oak Street'));
                    assert.ok(!(await review.innerText()).includes('Discard this'));
                    assert.equal(await p.locator('.baseport-embed h4').innerText(), 'Step 3 of 3 · Review answers');
                    assert.equal(await p.locator('.baseport-toast-error').count(), 0);
                    await shot('review');
                    assert.equal(await p.evaluate(() => document.documentElement.scrollWidth), width);
                    assert.equal(writes(), count);
                    const response = () =>
                        p.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/submissions'));
                    const reject = path.startsWith('/f/');
                    if (reject) {
                        await button('Edit Delivery').click();
                        const street = p.getByLabel('Deliveries, row 1, Street');
                        await street.fill('X');
                        await next.click();
                        const refused = response();
                        await button('Submit').click();
                        assert.equal((await refused).status(), 422);
                        await p.locator('[data-column=Street].baseport-invalid:focus').waitFor();
                        assert.equal(records.length, beforeRows);
                        assert.equal(effects, beforeEffects);
                        assert.equal(await p.getByLabel('Items, row 1, Quantity').inputValue(), '4');
                        await street.fill('Oak Street');
                        await next.click();
                        assert.equal(await p.locator('.baseport-toast-error').count(), 0);
                    }
                    const pending = response();
                    await button('Submit').click();
                    assert.equal((await pending).status(), 200);
                    await p.getByText('Thank you').waitFor();
                    await button('Send another response').click();
                    await answer('Name').waitFor();
                    assert.equal(await answer('Name').inputValue(), '');
                    assert.equal(await items.locator('tbody tr').count(), 0);
                    assert.equal(writes(), count + 1 + Number(reject));
                    assert.equal(records.length, beforeRows + 2);
                    assert.equal(effects, beforeEffects + 1);
                    const order = records.filter((row) => row.Items?.length).at(-1);
                    assert.deepEqual(order.Items, [{ Item: 'Chair', Quantity: 4 }]);
                    assert.equal(order.Details, undefined);
                    assert.ok(records.some((row) => row.Street === 'Oak Street'));
                }
                console.log('PASS', width, 'hosted and embedded step validation, review, linked receipt and rows');
                fs.writeFileSync(output + '/requests-' + width + '.json', JSON.stringify(trace, null, 2));
                console.log('PASS', width, 'customer form, hosted and embedded writes');
            }
            assert.deepEqual(errors, []);
            await p.close();
        }
        assert.deepEqual(failures, []);
    } catch (e) {
        console.error(e);
        const page = browser.contexts().at(-1)?.pages().at(-1);
        if (page) await page.screenshot({ path: output + '/error-' + (only || 'all') + '.png' });
        throw e;
    } finally {
        await browser.close();
    }
}
run()
    .catch((e) => {
        console.error(e);
        process.exitCode = 1;
    })
    .finally(() => host.stdin.end());

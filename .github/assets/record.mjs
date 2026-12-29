import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const { WORK, BASE_URL, ADMIN_NEW_PASSWORD } = process.env;
const fps = 25;
const view = { width: 1100, height: 680 };

const browser = await chromium.launch();
const context = await browser.newContext({
    viewport: view,
    deviceScaleFactor: 2,
    colorScheme: 'light',
    reducedMotion: 'reduce'
});
context.setDefaultTimeout(10000);
// the build number would date the recording
await context.addInitScript(() => {
    const sheet = new CSSStyleSheet();
    sheet.replaceSync('.account-version { visibility: hidden }');
    document.adoptedStyleSheets = [sheet];
});
const page = await context.newPage();

let now = 0;
const shots = [];
const moves = [{ from: 0, to: 0, x: 640, y: 560 }];
const clicks = [];
const zooms = [{ from: 0, to: 0, scale: 1, x: 550, y: 340 }];

const hold = (ms) => (now += ms);
const snap = async (fade = 0, settle = 250) => {
    await page.waitForTimeout(settle);
    shots.push({ at: now, fade, png: (await page.screenshot()).toString('base64') });
};
const zoom = (scale, x, y, ms) => zooms.push({ from: now, to: now + ms, scale, x, y });
const moveTo = async (target, ms = 640) => {
    const box = await target.boundingBox();
    const x = box.x + Math.min(box.width / 2, 120);
    const y = box.y + box.height / 2;
    moves.push({ from: now, to: now + ms, x, y });
    hold(ms);
    await page.mouse.move(x, y);
    await snap(80);
    hold(120);
};
const click = async (target, fade = 160, settle = 500) => {
    await moveTo(target);
    clicks.push(now);
    await target.click();
    hold(100);
    await snap(fade, settle);
};
const type = async (text) => {
    for (const key of text) {
        await page.keyboard.type(key);
        hold(64);
        await snap(0, 60);
    }
};

const get = async (path) => {
    const response = await context.request.get(BASE_URL + path);
    assert.ok(response.ok(), `${path}: ${response.status()}`);
    return response.json();
};
const button = (name) => page.getByRole('button', { name, exact: true }).and(page.locator(':visible')).first();
const clearToasts = () => page.evaluate(() => document.querySelectorAll('.toast').forEach((toast) => toast.remove()));

const signIn = await context.request.post(`${BASE_URL}/api/auth/login`, {
    data: { username: 'admin', password: ADMIN_NEW_PASSWORD },
    headers: { Origin: BASE_URL }
});
assert.ok(signIn.ok(), `sign in: ${signIn.status()}`);

// Stills: the filled demo workspace
const tables = await get('/api/_admin/tables');
const forms = await get('/api/_admin/forms');
const [app] = await get('/api/_admin/apps');
const orders = tables.find((table) => table.name === 'Orders').id;
const orderForm = forms.find((form) => form.title === 'Place an order').id;
const stills = {};
const still = async (name, path, prepare) => {
    await page.goto(BASE_URL + path);
    await prepare?.();
    await page.waitForTimeout(1500);
    stills[name] = (await page.screenshot()).toString('base64');
};
await still('screenshot', `/_/admin/tables/${orders}`, () => button('Records').click());
await still('screenshot-form', `/_/admin/forms/${orderForm}`);
await still('screenshot-app', `/portal/${app.id}`);
await still('screenshot-schema', '/_/admin/schema');
await page.setViewportSize({ width: 1280, height: 815 });
await still('screenshot-site', `/_/admin/tables/${orders}`, () => button('Records').click());
await page.setViewportSize(view);

// Table: two fields, then an API route
const nav = (name) => page.getByText(name, { exact: true }).and(page.locator('nav *:visible')).first();
await page.goto(`${BASE_URL}/_/admin/tables`);
await page.getByText('StockLevels').and(page.locator(':visible')).first().waitFor();
await snap(0, 800);
hold(700);
await click(button('New table'), 120, 300);
await click(page.locator('.dropdown-menu:visible [data-click="newTable"]'), 200, 500);
await type('Returns');
await click(button('Create'), 200, 900);
hold(200);
await click(page.locator('#fieldName'), 80, 150);
await type('Order');
await click(button('Add field'), 120, 400);
await click(page.locator('#fieldName'), 80, 150);
await type('Reason');
await click(button('Add field'), 120, 400);
await click(button('Save fields'), 160, 700);
await clearToasts();
await snap(120);
hold(500);
await click(button('Configure'), 200, 700);
await click(page.locator('.sheet label.switch').first(), 120, 300);
await click(page.locator('#sheetApiName'), 80, 150);
await type('returns');
await click(page.locator('.sheet').getByRole('button', { name: 'Save', exact: true }), 200, 900);
await clearToasts();
await snap(120);
hold(400);

// SQL: every table is a view
await click(nav('SQL'), 200, 700);
await click(page.locator('#breadcrumb button'), 120, 400);
await click(page.getByText('Revenue by country (virtual)').and(page.locator(':visible')).first(), 200, 700);
hold(900);
await click(button('Execute'), 200, 900);
await page.locator('#sqlResult').getByText('Netherlands').waitFor();
hold(1800);

// API: the new table is published
await click(nav('API'), 200, 1200);
hold(300);
const route = page.getByText('/api/v1/returns/records', { exact: true }).first();
await route.evaluate((node) => {
    let pane = node.parentElement;
    while (pane.scrollHeight <= pane.clientHeight + 20 || !/auto|scroll/.test(getComputedStyle(pane).overflowY))
        pane = pane.parentElement;
    pane.scrollTop += node.getBoundingClientRect().top - 170;
});
await snap(300);
hold(500);
await click(route, 200, 700);
hold(1800);

// App: the same data for signed-in people
await click(nav('Apps'), 200, 700);
await click(page.locator('#appsRows').getByText('Sales desk'), 200, 1500);
hold(1500);
await page.goto(`${BASE_URL}/portal/${app.id}`);
await page.getByText('Orders to ship').waitFor();
await snap(320, 1200);
hold(1300);
await click(page.getByText('New order', { exact: true }).last(), 200, 1200);
hold(2000);

moves.push({ from: now, to: now + 700, x: moves[0].x, y: moves[0].y });
hold(100);
shots.push({ at: now, fade: 500, png: shots[0].png });
hold(600);

const openStage = async (deviceScaleFactor) => {
    const stage = await browser.newPage({ viewport: { width: 1200, height: 795 }, deviceScaleFactor });
    await stage.setContent(`<!doctype html><style>
* { margin: 0; box-sizing: border-box; }
body { width: 1200px; height: 795px; overflow: hidden; background:
  radial-gradient(60% 70% at 12% 4%, #a3dcc4 0%, #a3dcc400 100%),
  radial-gradient(55% 60% at 100% 100%, #8ad3c0 0%, #8ad3c000 100%),
  radial-gradient(60% 60% at 95% 0%, #eefaf4 0%, #eefaf400 100%), #d3eee2; }
#window { position: absolute; left: 90px; top: 69px; width: 1020px; height: 657px; border-radius: 12px; overflow: hidden; background: #fff; }
#shade { position: absolute; left: 90px; top: 69px; width: 1020px; height: 657px; border-radius: 12px; box-shadow: 0 24px 56px -8px #0b3b2a59; }
#bar { height: 26px; background: #e8f1ed; display: flex; align-items: center; gap: 7px; padding-left: 12px; }
#bar i { width: 8px; height: 8px; border-radius: 50%; background: #b9cfc5; }
#screen { position: relative; width: 1020px; height: 631px; }
#screen img { position: absolute; inset: 0; width: 100%; height: 100%; }
#cursor { position: absolute; left: 0; top: 0; width: 24px; height: 24px; transform-origin: 4px 3px; filter: drop-shadow(0 1px 2px #0006); }
#ring { position: absolute; width: 32px; height: 32px; margin: -16px; border-radius: 50%; background: #047857; }
#camera { position: absolute; inset: 0; }
</style><div id="camera"><div id="shade"></div><div id="window"><div id="bar"><i></i><i></i><i></i></div>
<div id="screen"><img id="under"><img id="over"><div id="ring"></div>
<svg id="cursor" viewBox="0 0 24 24"><path d="M4 3v16.5l4.3-4 2.7 6.2 3-1.3-2.7-6.1H17z" fill="#0c1f18" stroke="#fff" stroke-width="1.5" stroke-linejoin="round"/></svg></div></div></div>`);
    await stage.evaluate(
        async (data) => {
            const images = await Promise.all(
                data.shots.map(async ({ png }) => {
                    const image = new Image();
                    image.src = `data:image/png;base64,${png}`;
                    await image.decode();
                    return image.src;
                })
            );
            const $ = (id) => document.getElementById(id);
            const ease = (p) => (p < 0.5 ? 4 * p ** 3 : 1 - (2 - 2 * p) ** 3 / 2);
            const at = (keys, time, props) => {
                const index = keys.findLastIndex((key) => key.from <= time);
                const key = keys[index];
                const previous = keys[index - 1] ?? key;
                const p = key.to > key.from ? ease(Math.min(1, (time - key.from) / (key.to - key.from))) : 1;
                return props.map((prop) => previous[prop] + (key[prop] - previous[prop]) * p);
            };
            const ratio = 1020 / data.width;
            window.render = async (time) => {
                const index = data.shots.findLastIndex((shot) => shot.at <= time);
                const { at: start, fade } = data.shots[index];
                $('under').src = images[Math.max(0, index - 1)];
                $('over').src = images[index];
                $('over').style.opacity = fade ? Math.min(1, (time - start) / fade) : 1;
                const [x, y] = at(data.moves, time, ['x', 'y']);
                const since = time - (data.clicks.findLast((click) => click <= time) ?? -1e9);
                const press = since < 200 ? 1 - 0.14 * Math.sin((Math.PI * since) / 200) : 1;
                $('cursor').style.transform = `translate(${x * ratio - 4}px, ${y * ratio - 3}px) scale(${press})`;
                $('ring').style.cssText =
                    `left:${x * ratio}px;top:${y * ratio}px;opacity:${since < 360 ? 0.28 * (1 - since / 360) : 0};transform:scale(${0.4 + Math.min(1, since / 360) * 0.8})`;
                const [scale, cx, cy] = at(data.zooms, time, ['scale', 'x', 'y']);
                $('camera').style.transformOrigin = `${90 + cx * ratio}px ${95 + cy * ratio}px`;
                $('camera').style.transform = `scale(${scale})`;
                await Promise.all([$('under').decode(), $('over').decode()]);
            };
        },
        { shots, moves, clicks, zooms, width: view.width }
    );
    return stage;
};

const poster = await openStage(2);
await poster.addStyleTag({ content: '#cursor, #ring { display: none; }' });
for (const [name, png] of Object.entries(stills)) {
    if (name === 'screenshot-site') {
        await poster.setViewportSize({ width: 1200, height: 900 });
        await poster.addStyleTag({ content: 'body { height: 900px } #window, #shade { left: 36px; top: 78px; width: 1128px; height: 744px } #screen { width: 1128px; height: 718px }' });
    }
    await poster.evaluate(async (data) => {
        const over = document.getElementById('over');
        over.src = `data:image/png;base64,${data}`;
        over.style.opacity = 1;
        await over.decode();
    }, png);
    await poster.screenshot({ path: `${WORK}/${name}.png` });
}
await poster.close();

const frames = Math.floor((now / 1000) * fps);
const workers = 4;
await Promise.all(
    Array.from({ length: workers }, async (_, worker) => {
        const stage = await openStage(1);
        for (let frame = worker; frame < frames; frame += workers) {
            await stage.evaluate((time) => window.render(time), (frame * 1000) / fps);
            await stage.screenshot({ path: `${WORK}/frames/${String(frame).padStart(4, '0')}.png` });
        }
    })
);
await browser.close();
console.log(`${frames} frames, ${(now / 1000).toFixed(1)} s`);

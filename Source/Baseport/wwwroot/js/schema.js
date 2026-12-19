/* schema canvas: interactive pan / zoom / drag */

const pencilIcon =
    '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M17 3a2.85 2.83 0 1 1 4 4L7.5 20.5 2 22l1.5-5.5Z"/></svg>';
const trashIcon =
    '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 6h18"/><path d="M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6"/><path d="M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2"/></svg>';

let savedQueries = [];
let settingsCurrentPage = 'host';
let schemaNodes = {};
let schemaLayout = {};
let schemaZoomLevel = 1;
let schemaPan = {
    x: 48,
    y: 48
};
let schemaDrag = null;
let schemaContext = null;

function applySchemaTransform() {
    const stage = document.getElementById('schemaStage');
    if (stage) stage.style.transform = `translate(${schemaPan.x}px, ${schemaPan.y}px) scale(${schemaZoomLevel})`;
    const pct = document.getElementById('schemaZoomPct');
    if (pct) pct.innerText = Math.round(schemaZoomLevel * 100) + '%';
}

function schemaZoom(factor) {
    schemaZoomLevel = Math.min(2.5, Math.max(0.25, schemaZoomLevel * factor));
    applySchemaTransform();
    renderSchemaLinks();
}

function positionSchemaNodes() {
    document.querySelectorAll('.schema-node').forEach((el) => {
        const n = schemaNodes[el.dataset.pid];
        if (n) {
            el.style.left = n.x + 'px';
            el.style.top = n.y + 'px';
        }
    });
}

async function loadSchema() {
    const tables = await fetch('/api/_admin/tables').then((r) => r.json());
    schemaNodes = {};
    schemaZoomLevel = 1;
    schemaPan = {
        x: 48,
        y: 48
    };
    const nodesEl = document.getElementById('schemaNodes');
    const linksEl = document.getElementById('schemaLinks');
    nodesEl.innerHTML = '';
    if (!tables.length) {
        linksEl.innerHTML = '';
        applySchemaTransform();
        return;
    }
    collectSchemaRefs(tables);
    const cards = {};
    tables.forEach((t) => {
        const card = document.createElement('div');
        card.className = 'schema-node';
        card.dataset.pid = t.id;
        let head = `<div class="schema-node-head"><span class="schema-node-name">${escapeHtml(t.name)}</span>${t.isProxy ? '<span class="type-badge">proxy</span>' : ''}</div>`;
        let body = '<div class="schema-node-body">';
        t.fields.forEach((f) => {
            const flags = [];
            if (f.isRequired) flags.push('required');
            if (f.isHidden) flags.push('hidden');
            if (f.dataType === 'calculated' || f.dataType === 'derived') flags.push(f.dataType);
            body += `<div class="schema-field" data-field="${escapeHtml(f.name)}"><code>${escapeHtml(f.name)}</code><span class="type-badge">${escapeHtml(f.dataType)}</span>${flags.length ? `<span class="flag-badge"> · ${escapeHtml(flags.join(' · '))}</span>` : ''}</div>`;
        });
        body += '</div>';
        card.innerHTML = head + body;
        card.addEventListener('pointerdown', (ev) => {
            if (ev.button !== 0) return;
            ev.preventDefault();
            const n = schemaNodes[t.id];
            schemaDrag = {
                type: 'node',
                pid: t.id,
                sx: ev.clientX,
                sy: ev.clientY,
                ox: n.x,
                oy: n.y
            };
            document.addEventListener('pointermove', onSchemaDragMove);
            document.addEventListener('pointerup', onSchemaDragEnd);
        });
        nodesEl.appendChild(card);
        cards[t.id] = card;
    });
    Object.assign(
        schemaNodes,
        layoutSchema(tables, (id) => cards[id].offsetHeight)
    );
    positionSchemaNodes();
    schemaLayout = JSON.parse(JSON.stringify(schemaNodes));
    applySchemaTransform();
    renderSchemaLinks();
}

// referencing tables left of what they reference, so every link runs left to right
function layoutSchema(tables, heightOf) {
    const ids = tables.map((t) => t.id);
    const targets = (id) =>
        [...new Set(Object.values(schemaRefs[id] || {}))].filter((x) => x !== id && ids.includes(x));
    const level = {};
    const depth = (id, seen) => {
        if (level[id] !== undefined) return level[id];
        if (seen.has(id)) return 0;
        seen.add(id);
        const d = targets(id).reduce((m, x) => Math.max(m, depth(x, seen) + 1), 0);
        seen.delete(id);
        return (level[id] = d);
    };
    ids.forEach((id) => depth(id, new Set()));

    const deepest = Math.max(...ids.map((id) => level[id]));
    const columns = Array.from({ length: deepest + 1 }, () => []);
    const name = Object.fromEntries(tables.map((t) => [t.id, t.name]));
    ids.forEach((id) => columns[level[id]].push(id));

    const links = ids.flatMap((id) => targets(id).map((x) => [id, x]));
    const linkCount = Object.fromEntries(ids.map((id) => [id, links.filter((l) => l.includes(id)).length]));
    const loose = ids.filter((id) => !linkCount[id]).sort((a, b) => name[a].localeCompare(name[b]));

    // most linked table in the middle, the rest alternating around it
    columns.forEach((column, lvl) => {
        const middleOut = [];
        column
            .filter((id) => linkCount[id])
            .sort((a, b) => linkCount[b] - linkCount[a] || name[a].localeCompare(name[b]))
            .forEach((id, i) => (i % 2 ? middleOut.unshift(id) : middleOut.push(id)));
        columns[lvl] = middleOut;
    });

    const height = Object.fromEntries(ids.map((id) => [id, heightOf(id)]));
    const place = () => {
        const nodes = {};
        const tall = columns.map((column) => column.reduce((sum, id) => sum + height[id] + 44, 0));
        const tallest = Math.max(...tall);
        columns.forEach((column, lvl) => {
            let y = Math.round((tallest - tall[lvl]) / 2);
            [...column, ...(lvl ? [] : loose)].forEach((id) => {
                nodes[id] = { x: (deepest - lvl) * 320, y, w: 240, h: height[id] };
                y += height[id] + 44;
            });
        });
        return nodes;
    };
    const middle = (n) => n.y + n.h / 2;

    let best = place();
    let bestScore = scoreSchemaLinks(best, links);
    const keepBetter = () => {
        const nodes = place();
        const score = scoreSchemaLinks(nodes, links);
        const fewer = score.crossings - bestScore.crossings || score.length - bestScore.length;
        if (fewer >= 0) return false;
        best = nodes;
        bestScore = score;
        return true;
    };
    for (let sweep = 0; sweep < 8; sweep++) {
        const leftward = sweep % 2 === 0;
        const order = columns.map((_, lvl) => lvl);
        (leftward ? order : order.reverse()).forEach((lvl) => {
            const nodes = place();
            const weight = {};
            columns[lvl].forEach((id) => {
                const near = links
                    .filter((l) => l.includes(id))
                    .map(([from, to]) => (from === id ? to : from))
                    .filter((x) => (leftward ? level[x] < lvl : level[x] > lvl));
                weight[id] = near.length
                    ? near.reduce((sum, x) => sum + middle(nodes[x]), 0) / near.length
                    : middle(nodes[id]);
            });
            columns[lvl].sort((a, b) => weight[a] - weight[b]);
        });
        keepBetter();
    }

    // shortcut: swapping rescores every pair of links, so it stops at 150 links; score incrementally past that
    let improved = links.length <= 150;
    if (improved) columns.forEach((column) => column.sort((a, b) => best[a].y - best[b].y));
    while (improved) {
        improved = false;
        columns.forEach((column) => {
            for (let i = 1; i < column.length; i++) {
                [column[i - 1], column[i]] = [column[i], column[i - 1]];
                if (keepBetter()) improved = true;
                else [column[i - 1], column[i]] = [column[i], column[i - 1]];
            }
        });
    }
    return best;
}

// treats each link as a straight line between card centres
function scoreSchemaLinks(nodes, links) {
    const lines = links.map((link) => {
        const [a, b] = link.map((id) => nodes[id]).sort((m, n) => m.x - n.x);
        const ay = a.y + a.h / 2;
        const by = b.y + b.h / 2;
        return {
            link,
            x1: a.x,
            x2: b.x,
            rise: Math.abs(by - ay),
            at: (x) => ay + ((by - ay) * (x - a.x)) / (b.x - a.x)
        };
    });
    let crossings = 0;
    lines.forEach((p, i) =>
        lines.slice(i + 1).forEach((q) => {
            if (p.link.some((id) => q.link.includes(id))) return;
            const from = Math.max(p.x1, q.x1);
            const to = Math.min(p.x2, q.x2);
            if (from < to && (p.at(from) - q.at(from)) * (p.at(to) - q.at(to)) < 0) crossings++;
        })
    );
    return { crossings, length: lines.reduce((sum, l) => sum + l.rise, 0) };
}

function renderSchemaLinks() {
    const svg = document.getElementById('schemaLinks');
    if (!svg) return;
    let paths = '';
    let maxX = 0,
        maxY = 0;
    for (const pid in schemaNodes) {
        const n = schemaNodes[pid];
        maxX = Math.max(maxX, n.x + n.w);
        maxY = Math.max(maxY, n.y + n.h);
    }
    const nodeEls = document.querySelectorAll('.schema-node');
    nodeEls.forEach((nodeEl) => {
        const n = schemaNodes[nodeEl.dataset.pid];
        if (!n) return;
        nodeEl.querySelectorAll('.schema-field').forEach((fieldEl) => {
            const fr = fieldEl.getBoundingClientRect();
            const nr = nodeEl.getBoundingClientRect();
            const sx = n.x + (fr.right - nr.left) / schemaZoomLevel;
            const sy = n.y + (fr.top - nr.top + fr.height / 2) / schemaZoomLevel;
            const target = schemaRefs[nodeEl.dataset.pid]?.[fieldEl.dataset.field];
            if (!target || !schemaNodes[target]) return;
            const t = schemaNodes[target];
            const tx = t.x;
            const ty = t.y + t.h / 2;
            const dx = Math.max(40, (tx - sx) / 2);
            paths += `<path d="M ${sx.toFixed(1)} ${sy.toFixed(1)} C ${(sx + dx).toFixed(1)} ${sy.toFixed(1)}, ${(tx - dx).toFixed(1)} ${ty.toFixed(1)}, ${tx.toFixed(1)} ${ty.toFixed(1)}" fill="none" stroke="hsl(var(--muted-foreground) / .55)" stroke-width="1.5"/>`;
        });
    });
    svg.innerHTML = paths;
    svg.setAttribute('width', maxX + 400);
    svg.setAttribute('height', maxY + 400);
}

let schemaRefs = {};

function collectSchemaRefs(tables) {
    schemaRefs = {};
    tables.forEach((t) => {
        schemaRefs[t.id] = {};
        t.fields.forEach((f) => {
            if (f.dataType !== 'reference') return;
            try {
                const o = JSON.parse(f.optionsJson || '[]');
                if (Array.isArray(o)) return;
                if (o && o.tableId) schemaRefs[t.id][f.name] = o.tableId;
            } catch (e) {}
        });
    });
}

function onSchemaDragMove(ev) {
    if (!schemaDrag) return;
    if (schemaDrag.type === 'node') {
        const n = schemaNodes[schemaDrag.pid];
        n.x = schemaDrag.ox + (ev.clientX - schemaDrag.sx) / schemaZoomLevel;
        n.y = schemaDrag.oy + (ev.clientY - schemaDrag.sy) / schemaZoomLevel;
        positionSchemaNodes();
        renderSchemaLinks();
    } else {
        schemaPan.x = schemaDrag.ox + (ev.clientX - schemaDrag.sx);
        schemaPan.y = schemaDrag.oy + (ev.clientY - schemaDrag.sy);
        applySchemaTransform();
    }
}

function onSchemaDragEnd() {
    schemaDrag = null;
    document.removeEventListener('pointermove', onSchemaDragMove);
    document.removeEventListener('pointerup', onSchemaDragEnd);
}

function closeSchemaContext() {
    if (schemaContext) {
        schemaContext.remove();
        schemaContext = null;
    }
}

function openSchemaContext(clientX, clientY) {
    const canvas = document.getElementById('schemaCanvas');
    if (!canvas) return;
    closeSchemaContext();
    const menu = document.createElement('div');
    menu.className = 'schema-context';
    menu.innerHTML =
        "<button type='button' class='btn btn-ghost btn-sm' data-click='resetSchemaLayout'>Reset layout</button>" +
        "<button type='button' class='btn btn-ghost btn-sm' data-click='exportSchemaWebp'>Export as WebP</button>";
    canvas.appendChild(menu);
    const rect = canvas.getBoundingClientRect();
    menu.style.left = Math.min(clientX - rect.left, rect.width - menu.offsetWidth - 8) + 'px';
    menu.style.top = Math.min(clientY - rect.top, rect.height - menu.offsetHeight - 8) + 'px';
    schemaContext = menu;
}

function resetSchemaLayout() {
    for (const pid in schemaNodes) {
        if (schemaLayout[pid]) {
            schemaNodes[pid].x = schemaLayout[pid].x;
            schemaNodes[pid].y = schemaLayout[pid].y;
        }
    }
    schemaZoomLevel = 1;
    schemaPan = {
        x: 48,
        y: 48
    };
    positionSchemaNodes();
    applySchemaTransform();
    renderSchemaLinks();
}

function exportSchemaWebp() {
    const canvas = document.getElementById('schemaCanvas');
    if (!canvas || !canvas.clientWidth) return;
    const ratio = Math.max(2, window.devicePixelRatio || 1);
    const W = canvas.clientWidth;
    const H = canvas.clientHeight;
    const z = schemaZoomLevel;
    const out = document.createElement('canvas');
    out.width = Math.round(W * ratio);
    out.height = Math.round(H * ratio);
    const ctx = out.getContext('2d');
    const view = canvas.getBoundingClientRect();
    const left = view.left + canvas.clientLeft;
    const top = view.top + canvas.clientTop;
    const styles = getComputedStyle(canvas);

    ctx.scale(ratio, ratio);
    ctx.fillStyle = getComputedStyle(document.body).backgroundColor;
    ctx.fillRect(0, 0, W, H);
    ctx.fillStyle = styles.backgroundColor;
    ctx.fillRect(0, 0, W, H);
    ctx.fillStyle = `hsl(${styles.getPropertyValue('--border').trim()})`;
    for (let x = 12; x < W; x += 24) {
        for (let y = 12; y < H; y += 24) {
            ctx.beginPath();
            ctx.arc(x, y, 1, 0, Math.PI * 2);
            ctx.fill();
        }
    }

    ctx.save();
    ctx.translate(schemaPan.x, schemaPan.y);
    ctx.scale(z, z);
    document.querySelectorAll('#schemaLinks path').forEach((path) => {
        const link = getComputedStyle(path);
        ctx.strokeStyle = link.stroke;
        ctx.lineWidth = parseFloat(link.strokeWidth);
        ctx.stroke(new Path2D(path.getAttribute('d')));
    });
    ctx.restore();

    document.querySelectorAll('.schema-node').forEach((node) => {
        [node, ...node.querySelectorAll('*')].forEach((el) => paintSchemaElement(ctx, el, left, top, z));
    });

    out.toBlob(
        (blob) => {
            if (!blob) return;
            const url = URL.createObjectURL(blob);
            const a = document.createElement('a');
            a.href = url;
            a.download = 'schema.webp';
            a.click();
            URL.revokeObjectURL(url);
        },
        'image/webp',
        1
    );
}

// paints the box and text the browser laid out, so the export follows the stylesheet
function paintSchemaElement(ctx, el, left, top, z) {
    const cs = getComputedStyle(el);
    const box = el.getBoundingClientRect();
    const x = box.left - left;
    const y = box.top - top;
    const line = parseFloat(cs.borderBottomWidth) * z;

    ctx.save();
    ctx.beginPath();
    ctx.roundRect(x, y, box.width, box.height, parseFloat(cs.borderTopLeftRadius) * z);
    if (cs.boxShadow !== 'none') {
        // canvas shadows ignore the transform, so they are sized in output pixels
        const scale = ctx.getTransform().a * z;
        ctx.shadowColor = 'rgb(0 0 0 / 0.08)';
        ctx.shadowOffsetY = 4 * scale;
        ctx.shadowBlur = 12 * scale;
    }
    ctx.fillStyle = cs.backgroundColor;
    ctx.fill();
    ctx.shadowColor = 'transparent';
    if (line) {
        ctx.strokeStyle = cs.borderBottomColor;
        ctx.lineWidth = line;
        ctx.beginPath();
        if (parseFloat(cs.borderTopWidth)) {
            const radius = Math.max(0, parseFloat(cs.borderTopLeftRadius) * z - line / 2);
            ctx.roundRect(x + line / 2, y + line / 2, box.width - line, box.height - line, radius);
        } else {
            ctx.moveTo(x, y + box.height - line / 2);
            ctx.lineTo(x + box.width, y + box.height - line / 2);
        }
        ctx.stroke();
    }

    ctx.fillStyle = cs.color;
    ctx.font = `${cs.fontWeight} ${parseFloat(cs.fontSize) * z}px ${cs.fontFamily}`;
    const room = box.width - (parseFloat(cs.paddingLeft) + parseFloat(cs.paddingRight)) * z;
    el.childNodes.forEach((child) => {
        if (child.nodeType !== Node.TEXT_NODE) return;
        const range = document.createRange();
        range.selectNodeContents(child);
        const clipped = cs.textOverflow === 'ellipsis' && el.scrollWidth > el.clientWidth;
        const full = child.textContent;
        // a wrapped label has one rect per line, so each character goes to the line it sits on
        const lines = [];
        for (let i = 0; i < full.length; i++) {
            range.setStart(child, i);
            range.setEnd(child, i + 1);
            const at = range.getClientRects()[0];
            if (!at?.width) continue;
            const last = lines[lines.length - 1];
            if (last && Math.abs(last.top - at.top) < 1) last.text += full[i];
            else lines.push({ text: full[i], left: at.left, top: at.top });
        }
        lines.forEach((row) => {
            let text = row.text;
            if (clipped) {
                while (text && ctx.measureText(text + '…').width > room) text = text.slice(0, -1);
                text += '…';
            }
            ctx.fillText(text, row.left - left, row.top - top + ctx.measureText(text).fontBoundingBoxAscent);
        });
    });
    ctx.restore();
}

(function initSchemaCanvas() {
    const canvas = document.getElementById('schemaCanvas');
    if (!canvas) return;
    canvas.addEventListener('pointerdown', (ev) => {
        if (ev.button !== 0) return;
        if (ev.target.closest('.schema-node') || ev.target.closest('.schema-zoom')) return;
        ev.preventDefault();
        schemaDrag = {
            type: 'pan',
            sx: ev.clientX,
            sy: ev.clientY,
            ox: schemaPan.x,
            oy: schemaPan.y
        };
        document.addEventListener('pointermove', onSchemaDragMove);
        document.addEventListener('pointerup', onSchemaDragEnd);
    });
    canvas.addEventListener('contextmenu', (ev) => {
        ev.preventDefault();
        openSchemaContext(ev.clientX, ev.clientY);
    });
    document.addEventListener('click', closeSchemaContext);
    canvas.addEventListener(
        'wheel',
        (ev) => {
            ev.preventDefault();
            closeSchemaContext();
            const rect = canvas.getBoundingClientRect();
            const mx = ev.clientX - rect.left,
                my = ev.clientY - rect.top;
            const next = Math.min(2.5, Math.max(0.25, schemaZoomLevel * Math.exp(-ev.deltaY * 0.0015)));
            const k = next / schemaZoomLevel;
            schemaPan.x = mx - (mx - schemaPan.x) * k;
            schemaPan.y = my - (my - schemaPan.y) * k;
            schemaZoomLevel = next;
            applySchemaTransform();
            renderSchemaLinks();
        },
        {
            passive: false
        }
    );
})();

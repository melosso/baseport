/* Order pricing: names the trusted fields and rates. The server calculates every amount. */

function pricingLines() {
    return (layout?.rows || [])
        .filter((row) => row.t === 'child_table' && row.id)
        .map((row) => ({ id: row.id, table: currentTables.find((t) => t.id === row.table) }))
        .filter((line) => line.table);
}

function pricingChoices(fields, types, current, empty) {
    const choices = fields.filter((f) => types.includes(f.dataType)).map((f) => [f.name, f.label || f.name]);
    if (current && !choices.some(([name]) => name === current)) choices.push([current, current + ' (unavailable)']);
    return [['', empty], ...choices];
}

// Picks the only sensible field, so most orders need no further choices.
function defaultPricing(line) {
    const fields = line.table.fields || [];
    const first = (list, type) => list.find((f) => f.dataType === type)?.name || '';
    const product = fields.find(
        (f) => f.dataType === 'reference' && refTargetId(f.optionsJson) !== document.getElementById('formTable').value
    );
    const catalog = currentTables.find((t) => t.id === refTargetId(product?.optionsJson))?.fields || [];
    const price = catalog.find((f) => f.dataType === 'currency');
    return {
        component: line.id,
        product: product?.name || '',
        quantity: first(fields, 'number'),
        price: price?.name || '',
        currency: price?.currency || settingsData?.currency || 'EUR'
    };
}

function renderFormPricing() {
    const panel = document.getElementById('formPricing');
    const pricing = formConfigDraft.pricing;
    const lines = pricingLines();
    const offered = formActions.includes('submit') || formActions.includes('update');
    const shown = !!pricing || (offered && !!formConfigDraft.ownerField && lines.length > 0);
    panel.classList.toggle('hidden', !shown);
    panel.replaceChildren();
    if (!shown) return;

    const set = (next) => {
        formConfigDraft = { ...formConfigDraft };
        if (next) formConfigDraft.pricing = next;
        else delete formConfigDraft.pricing;
        scheduleDraftSave();
    };
    const component = ui.field('Order pricing', {
        id: 'formPricingLines',
        type: 'select',
        value: pricing?.component || '',
        options: [
            ['', 'Off'],
            ...lines.map((l) => [l.id, 'Price lines in ' + l.table.name]),
            ...(pricing && !lines.some((l) => l.id === pricing.component)
                ? [[pricing.component, 'Unavailable order lines']]
                : [])
        ],
        help: 'Visitors confirm a total calculated by the server before they order.'
    });
    component.ctrl.onchange = () => {
        const line = lines.find((l) => l.id === component.ctrl.value);
        set(line && defaultPricing(line));
        renderFormPricing();
        document.getElementById('formPricingLines').focus();
    };
    panel.append(component);
    if (!pricing) return;

    const line = lines.find((l) => l.id === pricing.component)?.table.fields || [];
    const productField = line.find((f) => f.name === pricing.product);
    const catalog = currentTables.find((t) => t.id === refTargetId(productField?.optionsJson))?.fields || [];
    const amount = ['currency', 'number'];
    const add = (parent, key, label, options = {}) => {
        const control = ui.field(label, { value: pricing[key] ?? options.fallback ?? '', ...options });
        control.ctrl.onchange = () => {
            const next = { ...formConfigDraft.pricing };
            const value = control.ctrl.value.trim();
            if (value === '') delete next[key];
            else next[key] = options.type === 'number' ? Number(value) : value;
            set(next);
            if (key === 'product') renderFormPricing();
        };
        parent.append(control);
    };
    const pick = (parent, key, label, fields, types, empty, help) =>
        add(parent, key, label, { type: 'select', options: pricingChoices(fields, types, pricing[key], empty), help });

    pick(panel, 'product', 'Product', line, ['reference'], 'Choose a reference');
    pick(panel, 'quantity', 'Quantity', line, ['number'], 'Choose a number');
    pick(panel, 'price', 'Unit price', catalog, amount, 'Choose a product field');
    add(panel, 'currency', 'Currency', { placeholder: 'EUR' });
    add(panel, 'discountPercent', 'Order discount (%)', { type: 'number', fallback: 0 });
    add(panel, 'taxPercent', 'Tax (%)', { type: 'number', fallback: 0, help: 'Added after the discount.' });

    const section = (title) => {
        const details = ui.el('details');
        const fields = ui.el('div', 'form-shape');
        details.append(ui.el('summary', '', { textContent: title }), fields);
        panel.append(details);
        return fields;
    };
    const limits = section('Limits');
    pick(limits, 'available', 'Product is available', catalog, ['boolean'], 'Always available');
    pick(limits, 'multiple', 'Sold in multiples of', catalog, ['number'], 'Any quantity');
    add(limits, 'maxQuantity', 'Maximum quantity per line', { type: 'number', fallback: 1000 });
    add(limits, 'quoteMinutes', 'Total stays valid (minutes)', { type: 'number', fallback: 15 });

    const stored = section('Save amounts to fields');
    pick(stored, 'linePrice', 'Line unit price', line, amount, 'Not saved');
    pick(stored, 'lineTotal', 'Line total', line, amount, 'Not saved');
    for (const [key, label] of [
        ['subtotal', 'Subtotal'],
        ['discount', 'Discount'],
        ['tax', 'Tax'],
        ['total', 'Total']
    ])
        pick(stored, key, label, formTableFields, amount, 'Not saved');
}

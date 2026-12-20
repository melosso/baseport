// Going back keeps the search and page of the list the visitor came from.
document.querySelector('[data-back]')?.addEventListener('click', (event) => {
    if (event.ctrlKey || event.metaKey || event.shiftKey || !document.referrer) return;
    if (new URL(document.referrer).pathname !== new URL(event.currentTarget.href).pathname) return;
    event.preventDefault();
    history.back();
});
addEventListener('pageshow', (event) => {
    if (event.persisted) location.reload();
});

for (const money of document.querySelectorAll('[data-money]'))
    money.textContent = new Intl.NumberFormat(undefined, {
        style: 'currency',
        currency: money.dataset.currency
    }).format(money.dataset.money);

// A repeated press after a lost answer keeps its key, so a decision counts once.
const reviewForm = document.querySelector('form[data-review]');
if (reviewForm) {
    const status = reviewForm.querySelector('[role=status]');
    const reason = reviewForm.querySelector('textarea');
    const keys = {};
    // randomUUID is missing on plain HTTP. The server accepts any 128-bit value in this form.
    const decisionKey = () =>
        Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, '0')).join('');
    reviewForm.addEventListener('submit', async (event) => {
        event.preventDefault();
        const outcome = event.submitter?.value || 'approved';
        if (outcome !== 'approved' && !reason.value.trim()) {
            reason.setAttribute('aria-invalid', 'true');
            status.textContent = 'Enter a reason.';
            reason.focus();
            return;
        }
        reason.removeAttribute('aria-invalid');
        const buttons = reviewForm.querySelectorAll('button');
        buttons.forEach((b) => (b.disabled = true));
        status.textContent = 'Saving...';
        try {
            const response = await fetch(`/api/portal/reviews/${reviewForm.dataset.review}/decision`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    'If-Match': reviewForm.dataset.tag,
                    'Idempotency-Key': (keys[outcome + reason.value] ||= decisionKey())
                },
                body: JSON.stringify({ outcome, reason: reason.value })
            });
            if (response.ok) return location.reload();
            const problem = await response.json().catch(() => null);
            status.textContent = problem?.detail || 'Could not save the decision. Reload the page.';
        } catch {
            status.textContent = 'Could not reach the server. Try again.';
        }
        buttons.forEach((b) => (b.disabled = false));
    });
}

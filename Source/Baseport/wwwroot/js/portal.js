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

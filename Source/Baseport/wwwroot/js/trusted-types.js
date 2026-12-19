if (window.trustedTypes && window.DOMPurify) {
    const options = { ADD_ATTR: ['target'] };
    const fragmentParent = {
        tr: 'tbody',
        td: 'tr',
        th: 'tr',
        tbody: 'table',
        thead: 'table',
        tfoot: 'table',
        caption: 'table',
        colgroup: 'table',
        col: 'colgroup',
        path: 'svg'
    };
    const wrapper = {
        table: ['<table>', '</table>'],
        tbody: ['<table><tbody>', '</tbody></table>'],
        tr: ['<table><tbody><tr>', '</tr></tbody></table>'],
        colgroup: ['<table><colgroup>', '</colgroup></table>'],
        svg: ['<svg>', '</svg>']
    };
    const sanitize = (html) => {
        const parent = fragmentParent[/^\s*<([a-z]+)/i.exec(html)?.[1].toLowerCase()];
        if (!parent) return DOMPurify.sanitize(html, options);
        const [open, close] = wrapper[parent];
        return DOMPurify.sanitize(open + html + close, { ...options, RETURN_DOM: true }).querySelector(parent)
            .innerHTML;
    };
    const scriptURL = (url) => {
        const target = new URL(url, location.href);
        if (target.origin === location.origin && /^\/(js|vendor)\//.test(target.pathname)) return url;
        throw new TypeError(`Script URL outside this site's script folders: ${url}`);
    };
    trustedTypes.createPolicy('default', { createHTML: sanitize, createScriptURL: scriptURL });
}

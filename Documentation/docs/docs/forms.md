---
title: Forms and embeds
description: "Public pages and script-tag embeds over a table"
---

# Forms and embeds

A form gives its audience access to selected operations on a table. Forms are managed under **Forms**, separately from tables, and served from `/api/forms/{formId}`.

The console generates an embed tag for each form:

```html
<script src="https://baseport.example.com/embed.js?id=Kf3nQ8xR2vLm"></script>
```

The form renders at the tag's position.

## Drafts and publication

The editor API requires an administrator session. All paths below start with `/api/_admin/forms`. Use the same form ID for the lifetime of a link or embed.

| Request                | Effect                                                                                                                                                                            |
| ---------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `POST /drafts`         | Create an unpublished form. Send `tableId`, an optional `kind` and `title`, and optionally a complete `document`. Omit the document to generate a starting layout from the table. |
| `GET /{id}/draft`      | Read the saved draft, or the current definition if there is no draft.                                                                                                             |
| `PUT /{id}/draft`      | Replace the draft with the edited document. Incomplete drafts can be saved.                                                                                                       |
| `POST /{id}/preview`   | Send the edited document to get a rendering schema without saving, submitting or contacting a proxy. The preview has no public form ID.                                           |
| `POST /{id}/publish`   | Validate the saved revision against the current tables and make it live atomically.                                                                                               |
| `POST /{id}/unpublish` | Close public routes immediately and keep the draft.                                                                                                                               |

Creation and draft reads return an editor envelope with `document`, `diagnostics` and an `ETag` response header. For a draft save or preview, send just the `document` as JSON. Keep the table and kind fixed.

```json
{
    "version": 1,
    "title": "Contact us",
    "description": "",
    "actions": ["submit"],
    "isReadOnly": false,
    "layout": {
        "rows": [{ "t": "row", "cols": [{ "w": 12, "items": ["Email"] }] }]
    },
    "config": {}
}
```

Send the latest editor ETag, including its quotes, in `If-Match` on save, publish and unpublish. Retain the new ETag after each successful change. A missing header returns 400. A stale revision returns 412. Reload the draft and reconcile local edits before retrying. A failed publication returns 422 and leaves the previous public definition in place. The older `PATCH /{id}` route returns 409 while a draft exists.

Public submissions accept editable fields in the published layout. The server discards values for inactive inputs and applies table defaults. A lookup result field alone does not grant write access.

## Kinds

A form has one of two kinds, fixed at creation:

- **form**: submits or looks up one record. Actions: `submit`, `lookup`, or both.
- **list**: a paged, searchable table over the configured columns.

**Read only** renders values instead of inputs and refuses writes. An unpublished form returns `404`.

## Who can use a form

Set the audience in the editor API before publishing. For example, a form restricted to signed-in users has this setting in its document.

```json
{
    "config": { "audience": "authenticated" }
}
```

- `public` runs without a user, role or customer scope. This is the default when the setting is absent, including on existing forms. Even an operator visiting a public form acts as a visitor.
- `authenticated` requires public authentication to be enabled and a current user session. Send the user access token as a Bearer token or use a same-origin session cookie. Anonymous accounts, disabled accounts, expired or revoked sessions, accounts requiring a password change and static API keys do not qualify. The script embed uses same-origin cookies and has no built-in sign-in flow.

The audience applies to the whole form, including the hosted page, schema, references and child requests. Use separate forms for public intake and private lookup. A protected form returns 404 to an unauthenticated caller. Once you set an audience, include it in subsequent edits. Explicitly select `public` to reopen a protected form.

Table and field rules still apply. The server filters rows before lookup and paging, hides restricted values, checks submitted references and enforces customer scope on writes. A scoped table requires an authenticated form. If a form stops working after an upgrade, check the audience, access rules and proxy method before republishing.

## Action methods

Publishing a form leaves the records API and account token permissions unchanged. Under `/api/forms/{formId}`, submit uses `POST /form`, lookup uses `GET /form`, and list uses `GET /list`. A combined form accepts both methods on `/form`. Configured child routes follow the parent action. Reference search requires an editable input on a submission form.

A proxy must have a GET operation for lookup or list and a POST, PUT or PATCH target for submission. PUT and PATCH proxy targets require an authenticated audience. The upstream service receives the configured proxy credential. The visitor still submits with POST. A proxy's PATCH setting gives visitors no direct editing permission. Change or withdraw dependent forms before removing a required operation.

## Child tables

A **Child table** block lists rows of another table whose reference field points at this form's table, such as the lines of an order. The block names the child table, the reference field and the columns to show.

| Action | Behavior                                                                                             |
| ------ | ---------------------------------------------------------------------------------------------------- |
| Submit | Rows entered in the block are saved after the record, each with the reference set to the new record  |
| Lookup | The found record's existing rows are listed below it, ordered by the block's first column, read-only |

Rows come from `/api/forms/{formId}/child/{tableId}?refId={recordId}`, which requires the `childToken` from the successful parent submission or lookup in the `X-Form-Parent` header. The embed sends it automatically. It expires after ten minutes and applies only to that parent, caller, form revision and HTTP method. A lookup token cannot add rows. Password fields are never returned.

## The hosted page

Every form also has a server-rendered page at `/f/{formId}`, for links and search engines:

```
https://baseport.example.com/f/Kf3nQ8xR2vLm
```

For a list, the HTML contains the first page of rows and works without JavaScript. The embed replaces it with the interactive version once loaded.

The server-rendered page uses the same column projection as the JSON route. Custom renderers and row actions are JavaScript expressions and are omitted.

For a submit form, the page contains the heading and description only.

## Styling

The embed exposes CSS variables on `.baserow-embed`. Its styles are added once per page; overrides need higher specificity.

## Allowed sites

**Settings > Sites** lists the origins allowed to embed forms, one per line:

```
https://shop.example.com
https://portal.example.org
```

An empty list allows every origin. The list drives the `embed` CORS policy and `frame-ancestors`, so browsers block embeds from other origins. It is a browser policy, not access control.

## Rate limits

Public form routes are rate limited per client and per form.

| Route                  | Per minute |
| ---------------------- | ---------- |
| Submit                 | 20         |
| Lookup                 | 10         |
| List and `/f/{formId}` | 60         |
| Schema                 | 60         |

Behind a reverse proxy, `Baseport__TrustForwardedHeaders=true` is required; without it every visitor shares one budget. See [Going to production](/docs/going-to-production).
